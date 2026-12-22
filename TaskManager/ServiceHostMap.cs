using System.ComponentModel;
using System.Runtime.InteropServices;

namespace TaskManager;

/// <summary>One running Windows service and the process that hosts it.</summary>
internal readonly record struct HostedService(string Name, string DisplayName);

/// <summary>
/// Which services each process hosts, the same list `tasklist /svc` prints. Shared hosts such as
/// svchost.exe carry many services, so their names are what tell one svchost apart from another.
/// Read from the Service Control Manager, which needs no administrator rights.
/// </summary>
internal sealed class ServiceHostMap
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(10);
    private IReadOnlyDictionary<int, IReadOnlyList<HostedService>> servicesByPid = new Dictionary<int, IReadOnlyList<HostedService>>();
    private DateTime lastReadUtc = DateTime.MinValue;

    public IReadOnlyList<HostedService> Get(int processId)
    {
        return servicesByPid.TryGetValue(processId, out var services) ? services : [];
    }

    /// <summary>Re-reads the service list if it is older than the refresh interval. Safe to call often.</summary>
    public void RefreshIfStale()
    {
        if (DateTime.UtcNow - lastReadUtc < RefreshInterval)
        {
            return;
        }

        lastReadUtc = DateTime.UtcNow;
        try
        {
            servicesByPid = ReadRunningServices()
                .GroupBy(pair => pair.ProcessId)
                .ToDictionary(
                    group => group.Key,
                    group => (IReadOnlyList<HostedService>)group
                        .Select(pair => pair.Service)
                        .OrderBy(service => service.Name, StringComparer.OrdinalIgnoreCase)
                        .ToList());
        }
        catch (Win32Exception)
        {
            // Keep the previous list; the next refresh tries again.
        }
    }

    /// <summary>Short label for a process's services, e.g. "Dnscache" or "BFE, mpssvc +3".</summary>
    internal static string Describe(IReadOnlyList<HostedService> services, int maxNames = 2)
    {
        if (services.Count == 0)
        {
            return string.Empty;
        }

        var shown = string.Join(", ", services.Take(maxNames).Select(service => service.Name));
        return services.Count > maxNames ? $"{shown} +{services.Count - maxNames}" : shown;
    }

    private static List<(int ProcessId, HostedService Service)> ReadRunningServices()
    {
        var manager = OpenSCManager(null, null, ScManagerEnumerateService);
        if (manager == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        try
        {
            var results = new List<(int, HostedService)>();
            uint resumeHandle = 0;
            var bufferSize = 64 * 1024;
            while (true)
            {
                var buffer = Marshal.AllocHGlobal(bufferSize);
                try
                {
                    var ok = EnumServicesStatusEx(manager, ScEnumProcessInfo, ServiceWin32, ServiceActive, buffer, (uint)bufferSize,
                        out var bytesNeeded, out var count, ref resumeHandle, null);
                    var error = ok ? 0 : Marshal.GetLastWin32Error();
                    if (!ok && error != ErrorMoreData)
                    {
                        throw new Win32Exception(error);
                    }

                    var entrySize = Marshal.SizeOf<EnumServiceStatusProcess>();
                    for (var index = 0; index < count; index++)
                    {
                        var entry = Marshal.PtrToStructure<EnumServiceStatusProcess>(buffer + (index * entrySize));
                        if (entry.ServiceStatus.ProcessId != 0)
                        {
                            results.Add(((int)entry.ServiceStatus.ProcessId, new HostedService(
                                Marshal.PtrToStringUni(entry.ServiceName) ?? string.Empty,
                                Marshal.PtrToStringUni(entry.DisplayName) ?? string.Empty)));
                        }
                    }

                    if (ok)
                    {
                        return results;
                    }

                    // More entries remain: resumeHandle carries on from here; grow the buffer if one didn't fit.
                    bufferSize = Math.Max(bufferSize, (int)bytesNeeded);
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
        }
        finally
        {
            CloseServiceHandle(manager);
        }
    }

    private const uint ScManagerEnumerateService = 0x0004;
    private const int ScEnumProcessInfo = 0;
    private const uint ServiceWin32 = 0x30;
    private const uint ServiceActive = 0x1;
    private const int ErrorMoreData = 234;

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatusProcess
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
        public uint ProcessId;
        public uint ServiceFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EnumServiceStatusProcess
    {
        public IntPtr ServiceName;
        public IntPtr DisplayName;
        public ServiceStatusProcess ServiceStatus;
    }

    [DllImport("advapi32.dll", EntryPoint = "OpenSCManagerW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManager(string? machineName, string? databaseName, uint desiredAccess);

    [DllImport("advapi32.dll", EntryPoint = "EnumServicesStatusExW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumServicesStatusEx(IntPtr manager, int infoLevel, uint serviceType, uint serviceState,
        IntPtr services, uint bufferSize, out uint bytesNeeded, out uint servicesReturned, ref uint resumeHandle, string? groupName);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr handle);
}
