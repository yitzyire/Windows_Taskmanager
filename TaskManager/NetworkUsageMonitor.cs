using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

namespace TaskManager;

/// <summary>Traffic between one process and one remote address (all ports and protocols combined).</summary>
internal readonly record struct EndpointKey(int ProcessId, string RemoteAddress);

internal sealed record EndpointUsage(
    double UploadBytesPerSecond,
    double DownloadBytesPerSecond,
    ulong UploadedBytes,
    ulong DownloadedBytes,
    DateTime LastActivityUtc,
    string Ports,
    long Generation);

/// <summary>
/// Kernel network trace (ETW NetworkTCPIP, TCP and UDP over IPv4/IPv6). Counts payload bytes per
/// process and per process + remote address, the same breakdown Resource Monitor shows. Needs
/// administrator rights; without them nothing is traced and every figure stays at zero.
/// </summary>
internal sealed class NetworkUsageMonitor : IDisposable
{
    /// <summary>Endpoints with no traffic for this long are forgotten.</summary>
    private static readonly TimeSpan EndpointRetention = TimeSpan.FromMinutes(10);
    private const int MaxPortsPerEndpoint = 8;

    private readonly object sync = new();
    private readonly Dictionary<int, (ulong UploadBytes, ulong DownloadBytes)> cumulativeBytes = [];
    private readonly Dictionary<int, (ulong UploadBytes, ulong DownloadBytes, DateTime SampleUtc)> lastSamples = [];
    private readonly Dictionary<EndpointKey, EndpointCounter> endpoints = [];
    private readonly string sessionName = $"TaskManager-Network-{Environment.ProcessId}";
    private HashSet<IPAddress> localAddresses = [];
    private DateTime localAddressesReadUtc = DateTime.MinValue;
    private DateTime lastEndpointSampleUtc = DateTime.MinValue;
    private TraceEventSession? session;
    private Task? processingTask;
    private bool started;

    private long nextGeneration;

    private sealed class EndpointCounter
    {
        /// <summary>Changes whenever the counter is recreated, so consumers can tell a restart from growth.</summary>
        public long Generation;
        public ulong UploadBytes;
        public ulong DownloadBytes;
        public ulong UploadAtLastSample;
        public ulong DownloadAtLastSample;
        public DateTime LastActivityUtc;
        public readonly SortedSet<string> Ports = new(StringComparer.Ordinal);
    }

    /// <summary>True once the kernel network trace is running (requires administrator rights).</summary>
    public bool IsTracing => session is not null && processingTask is { IsCompleted: false };

    /// <summary>Events Windows discarded because the trace buffers filled; non-zero means undercounting.</summary>
    public int EventsLost
    {
        get
        {
            try
            {
                return session?.EventsLost ?? 0;
            }
            catch
            {
                return 0;
            }
        }
    }

    /// <summary>Sum of all per-process rates from the last sample.</summary>
    public (double Upload, double Download) LastAttributedRates { get; private set; }

    /// <summary>Per process + remote address usage, as of the last sample.</summary>
    public IReadOnlyDictionary<EndpointKey, EndpointUsage> LastEndpointUsage { get; private set; } = new Dictionary<EndpointKey, EndpointUsage>();

    public IReadOnlyDictionary<int, ProcessNetworkRate> ReadCurrentRates()
    {
        EnsureStarted();

        lock (sync)
        {
            var sampledAtUtc = DateTime.UtcNow;
            var rates = new Dictionary<int, ProcessNetworkRate>(cumulativeBytes.Count);

            foreach (var (pid, totals) in cumulativeBytes)
            {
                var uploadRate = 0d;
                var downloadRate = 0d;

                if (lastSamples.TryGetValue(pid, out var previous))
                {
                    var elapsedSeconds = (sampledAtUtc - previous.SampleUtc).TotalSeconds;
                    if (elapsedSeconds > 0)
                    {
                        uploadRate = totals.UploadBytes >= previous.UploadBytes ? (totals.UploadBytes - previous.UploadBytes) / elapsedSeconds : 0;
                        downloadRate = totals.DownloadBytes >= previous.DownloadBytes ? (totals.DownloadBytes - previous.DownloadBytes) / elapsedSeconds : 0;
                    }
                }

                lastSamples[pid] = (totals.UploadBytes, totals.DownloadBytes, sampledAtUtc);
                rates[pid] = new ProcessNetworkRate(uploadRate, downloadRate, uploadRate + downloadRate, totals.UploadBytes, totals.DownloadBytes);
            }

            LastAttributedRates = (
                rates.Values.Sum(rate => rate.UploadBytesPerSecond),
                rates.Values.Sum(rate => rate.DownloadBytesPerSecond));
            LastEndpointUsage = SampleEndpoints(sampledAtUtc);
            return rates;
        }
    }

    public void CleanupState(IEnumerable<int> activePids)
    {
        lock (sync)
        {
            var activePidSet = activePids.ToHashSet();
            foreach (var stalePid in cumulativeBytes.Keys.Where(pid => !activePidSet.Contains(pid)).ToArray())
            {
                cumulativeBytes.Remove(stalePid);
                lastSamples.Remove(stalePid);
            }
        }
    }

    public void Dispose()
    {
        try
        {
            session?.Dispose();
        }
        catch
        {
        }

        if (processingTask is { IsCompleted: false })
        {
            try
            {
                processingTask.Wait(TimeSpan.FromSeconds(1));
            }
            catch
            {
            }
        }
    }

    /// <summary>
    /// Works out which side of a packet is the far end. Kernel events report source and destination
    /// from the connection's point of view, but checking against this machine's own addresses makes
    /// it robust for both directions. When both ends are local (loopback) the destination is used.
    /// </summary>
    internal static (string Address, int Port) PickRemoteEndpoint(
        IPAddress? destination,
        int destinationPort,
        IPAddress? source,
        int sourcePort,
        IReadOnlySet<IPAddress> localAddresses)
    {
        var destinationIsLocal = destination is null || IsLocal(destination, localAddresses);
        var sourceIsLocal = source is null || IsLocal(source, localAddresses);
        return destinationIsLocal && !sourceIsLocal
            ? (NormalizeAddress(source), sourcePort)
            : (NormalizeAddress(destination), destinationPort);
    }

    /// <summary>"::ffff:1.2.3.4" and "1.2.3.4" are the same host; IPv6 scope ids are dropped.</summary>
    internal static string NormalizeAddress(IPAddress? address)
    {
        if (address is null)
        {
            return "?";
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }
        else if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 && address.ScopeId != 0)
        {
            address = new IPAddress(address.GetAddressBytes());
        }

        return address.ToString();
    }

    internal static string NormalizeAddress(string address)
    {
        return IPAddress.TryParse(address, out var parsed) ? NormalizeAddress(parsed) : address;
    }

    private static bool IsLocal(IPAddress address, IReadOnlySet<IPAddress> localAddresses)
    {
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
        {
            return true;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        return localAddresses.Contains(address)
            || (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6
                && localAddresses.Contains(new IPAddress(address.GetAddressBytes())));
    }

    private Dictionary<EndpointKey, EndpointUsage> SampleEndpoints(DateTime sampledAtUtc)
    {
        var elapsedSeconds = lastEndpointSampleUtc == DateTime.MinValue ? 0 : (sampledAtUtc - lastEndpointSampleUtc).TotalSeconds;
        lastEndpointSampleUtc = sampledAtUtc;

        var usage = new Dictionary<EndpointKey, EndpointUsage>(endpoints.Count);
        foreach (var (key, counter) in endpoints.ToArray())
        {
            if (sampledAtUtc - counter.LastActivityUtc > EndpointRetention)
            {
                endpoints.Remove(key);
                continue;
            }

            var uploadRate = elapsedSeconds > 0 ? (counter.UploadBytes - counter.UploadAtLastSample) / elapsedSeconds : 0;
            var downloadRate = elapsedSeconds > 0 ? (counter.DownloadBytes - counter.DownloadAtLastSample) / elapsedSeconds : 0;
            counter.UploadAtLastSample = counter.UploadBytes;
            counter.DownloadAtLastSample = counter.DownloadBytes;
            usage[key] = new EndpointUsage(
                uploadRate,
                downloadRate,
                counter.UploadBytes,
                counter.DownloadBytes,
                counter.LastActivityUtc,
                string.Join(", ", counter.Ports),
                counter.Generation);
        }

        return usage;
    }

    private void EnsureStarted()
    {
        if (started || !RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return;
        }

        started = true;

        try
        {
            if (TraceEventSession.IsElevated() == false)
            {
                return;
            }

            session = new TraceEventSession(sessionName, null)
            {
                StopOnDispose = true,
                // Busy links produce a lot of events; larger buffers keep Windows from dropping them.
                BufferSizeMB = 128
            };
            session.EnableKernelProvider(KernelTraceEventParser.Keywords.NetworkTCPIP);

            processingTask = Task.Run(() =>
            {
                try
                {
                    var kernel = session.Source.Kernel;
                    kernel.TcpIpSend += data => RecordTransfer(data.ProcessID, data.size, true, false, data.daddr, data.dport, data.saddr, data.sport);
                    kernel.TcpIpRecv += data => RecordTransfer(data.ProcessID, data.size, false, false, data.daddr, data.dport, data.saddr, data.sport);
                    kernel.TcpIpSendIPV6 += data => RecordTransfer(data.ProcessID, data.size, true, false, data.daddr, data.dport, data.saddr, data.sport);
                    kernel.TcpIpRecvIPV6 += data => RecordTransfer(data.ProcessID, data.size, false, false, data.daddr, data.dport, data.saddr, data.sport);
                    // Browsers move most video and bulk downloads over QUIC (HTTP/3), which is UDP.
                    kernel.UdpIpSend += data => RecordTransfer(data.ProcessID, data.size, true, true, data.daddr, data.dport, data.saddr, data.sport);
                    kernel.UdpIpRecv += data => RecordTransfer(data.ProcessID, data.size, false, true, data.daddr, data.dport, data.saddr, data.sport);
                    kernel.UdpIpSendIPV6 += data => RecordTransfer(data.ProcessID, data.size, true, true, data.daddr, data.dport, data.saddr, data.sport);
                    kernel.UdpIpRecvIPV6 += data => RecordTransfer(data.ProcessID, data.size, false, true, data.daddr, data.dport, data.saddr, data.sport);
                    session.Source.Process();
                }
                catch
                {
                }
            });
        }
        catch
        {
            try
            {
                session?.Dispose();
            }
            catch
            {
            }

            session = null;
        }
    }

    private void RecordTransfer(int processId, int size, bool isUpload, bool isUdp, IPAddress? destination, int destinationPort, IPAddress? source, int sourcePort)
    {
        if (processId <= 0 || size <= 0)
        {
            return;
        }

        var bytes = (ulong)size;
        var nowUtc = DateTime.UtcNow;
        lock (sync)
        {
            cumulativeBytes.TryGetValue(processId, out var totals);
            cumulativeBytes[processId] = isUpload
                ? (totals.UploadBytes + bytes, totals.DownloadBytes)
                : (totals.UploadBytes, totals.DownloadBytes + bytes);

            var (address, port) = PickRemoteEndpoint(destination, destinationPort, source, sourcePort, GetLocalAddresses(nowUtc));
            var key = new EndpointKey(processId, address);
            if (!endpoints.TryGetValue(key, out var counter))
            {
                counter = new EndpointCounter { Generation = ++nextGeneration };
                endpoints[key] = counter;
            }

            if (isUpload)
            {
                counter.UploadBytes += bytes;
            }
            else
            {
                counter.DownloadBytes += bytes;
            }

            counter.LastActivityUtc = nowUtc;
            if (counter.Ports.Count < MaxPortsPerEndpoint)
            {
                counter.Ports.Add($"{(isUdp ? "UDP" : "TCP")} {port}");
            }
        }
    }

    private HashSet<IPAddress> GetLocalAddresses(DateTime nowUtc)
    {
        if (nowUtc - localAddressesReadUtc < TimeSpan.FromSeconds(30))
        {
            return localAddresses;
        }

        localAddressesReadUtc = nowUtc;
        var addresses = new HashSet<IPAddress>();
        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                foreach (var unicast in adapter.GetIPProperties().UnicastAddresses)
                {
                    var address = unicast.Address;
                    addresses.Add(address);
                    if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 && address.ScopeId != 0)
                    {
                        addresses.Add(new IPAddress(address.GetAddressBytes()));
                    }
                }
            }
        }
        catch
        {
            return localAddresses;
        }

        localAddresses = addresses;
        return localAddresses;
    }
}
