using System.Diagnostics;
using Xunit;

namespace TaskManager.Tests;

public class ProcessLogicTests
{
    private static readonly Dictionary<int, (long StartTimeTicks, string? Path)> Identities = new()
    {
        [100] = (1_000, "parent.exe"),
        [200] = (2_000, "child.exe"),
        [300] = (3_000, "reused.exe"),
        [400] = (0, null),
    };

    [Fact]
    public void Parent_started_before_child_is_accepted()
    {
        Assert.Equal(100, ProcessSnapshotReader.ValidateParent(200, 2_000, 100, Identities));
    }

    [Fact]
    public void Parent_started_after_child_is_a_recycled_pid_and_rejected()
    {
        Assert.Null(ProcessSnapshotReader.ValidateParent(200, 2_000, 300, Identities));
    }

    [Fact]
    public void Self_parent_is_rejected()
    {
        Assert.Null(ProcessSnapshotReader.ValidateParent(200, 2_000, 200, Identities));
    }

    [Fact]
    public void Exited_parent_keeps_reported_pid()
    {
        Assert.Equal(999, ProcessSnapshotReader.ValidateParent(200, 2_000, 999, Identities));
    }

    [Fact]
    public void Unknown_start_times_do_not_reject_the_parent()
    {
        Assert.Equal(400, ProcessSnapshotReader.ValidateParent(200, 2_000, 400, Identities));
        Assert.Equal(300, ProcessSnapshotReader.ValidateParent(200, 0, 300, Identities));
    }

    [Theory]
    [InlineData(0x0000BB01u, 443)]
    [InlineData(0xDEADBB01u, 443)] // upper 16 bits are undefined and must be ignored
    [InlineData(0x00005000u, 80)]
    [InlineData(0x0000FFFFu, 65535)]
    public void Ports_are_decoded_from_network_byte_order(uint raw, int expected)
    {
        Assert.Equal(expected, NativeProcessMethods.ConvertPort(raw));
    }

    [Theory]
    [InlineData("chrome.exe", "chr", true)]
    [InlineData("chrome.exe", "CHRM", true)]
    [InlineData("svchost.exe", "svh", true)]
    [InlineData("svchost.exe", "xyz", false)]
    [InlineData("abc", "abcd", false)]
    public void Fuzzy_match(string text, string pattern, bool expected)
    {
        Assert.Equal(expected, Form1.IsFuzzyMatch(text, pattern));
    }

    [Theory]
    [InlineData("1.2.3.4", 443, "1.2.3.4:443")]
    [InlineData("2001:db8::1", 443, "[2001:db8::1]:443")]
    public void Endpoints_are_formatted(string address, int port, string expected)
    {
        Assert.Equal(expected, Form1.FormatEndpoint(address, port));
    }

    [Fact]
    public void Csv_parser_handles_quotes_commas_and_crlf()
    {
        var rows = StartupReader.ParseCsv("\"TaskName\",\"Task To Run\"\r\n\"\\My Task\",\"cmd /c \"\"a,b\"\"\"\r\n");

        Assert.Equal(2, rows.Count);
        Assert.Equal(["\\My Task", "cmd /c \"a,b\""], rows[1]);
    }

    [Fact]
    public void Identity_query_returns_path_and_start_time_for_current_process()
    {
        using var self = Process.GetCurrentProcess();

        Assert.True(NativeProcessMethods.TryQueryProcessIdentity(self.Id, out var startTicks, out var path));
        Assert.Equal(self.MainModule!.FileName, path, ignoreCase: true);
        var expectedTicks = self.StartTime.ToUniversalTime().ToFileTimeUtc();
        Assert.InRange(Math.Abs(startTicks - expectedTicks), 0, TimeSpan.TicksPerSecond);
    }

    [Fact]
    public void Command_line_is_read_for_current_process()
    {
        var commandLine = NativeProcessMethods.TryGetProcessCommandLine(Environment.ProcessId);

        Assert.False(string.IsNullOrWhiteSpace(commandLine));
        Assert.Contains(Path.GetFileNameWithoutExtension(Environment.ProcessPath!), commandLine!, StringComparison.OrdinalIgnoreCase);
    }
}

public class ProcessHistorySortTests
{
    private static ProcessHistoryEntry Entry(string name, int pid, DateTime started, DateTime? closed) =>
        new(pid, pid, null, null, name, name, $@"C:\{name}", name, started, closed, true, closed is null ? "Running" : "Closed");

    [Fact]
    public void SortsByNameIgnoringCase()
    {
        var now = DateTime.Now;
        Assert.True(Form1.CompareHistoryEntries(Entry("alpha.exe", 1, now, null), Entry("Beta.exe", 2, now, null), "HistoryName") < 0);
    }

    [Fact]
    public void RunningProcessesSortAfterClosedOnesByCloseTime()
    {
        var now = DateTime.Now;
        var closed = Entry("a", 1, now, now);
        var running = Entry("b", 2, now, null);
        Assert.True(Form1.CompareHistoryEntries(closed, running, "HistoryClosed") < 0);
    }

    [Fact]
    public void SortsPidNumerically()
    {
        var now = DateTime.Now;
        Assert.True(Form1.CompareHistoryEntries(Entry("a", 9, now, null), Entry("a", 10, now, null), "HistoryPid") < 0);
    }
}

public class ServiceHostMapTests
{
    [Fact]
    public void DescribeShowsFirstNamesAndCount()
    {
        var services = new[] { new HostedService("BFE", "Base Filtering Engine"), new HostedService("mpssvc", "Firewall"), new HostedService("Dnscache", "DNS Client") };
        Assert.Equal("BFE, mpssvc +1", ServiceHostMap.Describe(services));
        Assert.Equal("BFE", ServiceHostMap.Describe(services.Take(1).ToList()));
        Assert.Equal(string.Empty, ServiceHostMap.Describe([]));
    }

    [Fact]
    public void ReadsRunningServicesFromThisMachine()
    {
        var map = new ServiceHostMap();
        map.RefreshIfStale();
        var rpc = System.Diagnostics.Process.GetProcessesByName("svchost")
            .SelectMany(process => map.Get(process.Id))
            .ToList();
        Assert.Contains(rpc, service => service.Name.Equals("RpcSs", StringComparison.OrdinalIgnoreCase));
    }
}

public class SearchAndSortStabilityTests
{
    [Fact]
    public void RateBucketsIgnoreSmallChangesButKeepBigOnes()
    {
        Assert.Equal(0, Form1.RateBucket(0));
        Assert.True(Form1.RateBucket(1) > 0);
        Assert.Equal(Form1.RateBucket(100_000), Form1.RateBucket(105_000));
        Assert.True(Form1.RateBucket(1_000_000) > Form1.RateBucket(100_000));
    }
}
