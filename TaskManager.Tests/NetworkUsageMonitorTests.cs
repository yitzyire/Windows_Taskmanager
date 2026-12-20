using System.Net;
using Xunit;

namespace TaskManager.Tests;

public class NetworkUsageMonitorTests
{
    private static readonly HashSet<IPAddress> Local = [IPAddress.Parse("192.168.1.20"), IPAddress.Parse("fe80::1234")];

    [Fact]
    public void Remote_is_destination_when_source_is_local()
    {
        var remote = NetworkUsageMonitor.PickRemoteEndpoint(IPAddress.Parse("142.250.1.1"), 443, IPAddress.Parse("192.168.1.20"), 51000, Local);

        Assert.Equal(("142.250.1.1", 443), remote);
    }

    [Fact]
    public void Remote_is_source_when_destination_is_local()
    {
        var remote = NetworkUsageMonitor.PickRemoteEndpoint(IPAddress.Parse("192.168.1.20"), 51000, IPAddress.Parse("142.250.1.1"), 443, Local);

        Assert.Equal(("142.250.1.1", 443), remote);
    }

    [Fact]
    public void Loopback_traffic_uses_destination()
    {
        var remote = NetworkUsageMonitor.PickRemoteEndpoint(IPAddress.Loopback, 8080, IPAddress.Loopback, 50123, Local);

        Assert.Equal(("127.0.0.1", 8080), remote);
    }

    [Fact]
    public void Scoped_link_local_source_counts_as_local()
    {
        var remote = NetworkUsageMonitor.PickRemoteEndpoint(IPAddress.Parse("ff02::fb"), 5353, IPAddress.Parse("fe80::1234%12"), 5353, Local);

        Assert.Equal(("ff02::fb", 5353), remote);
    }

    [Theory]
    [InlineData("::ffff:1.2.3.4", "1.2.3.4")]
    [InlineData("fe80::1%7", "fe80::1")]
    [InlineData("8.8.8.8", "8.8.8.8")]
    [InlineData("not-an-ip", "not-an-ip")]
    public void Addresses_are_normalized(string input, string expected)
    {
        Assert.Equal(expected, NetworkUsageMonitor.NormalizeAddress(input));
    }
}

public class ConnectionTotalsTests
{
    private static EndpointUsage Usage(ulong up, ulong down, long generation) =>
        new(0, 0, up, down, DateTime.UtcNow, "TCP 443", generation);

    private static ConnectionRecord Record(ulong totalUp, ulong totalDown, long generation, ulong markUp, ulong markDown) =>
        new(new ConnectionRecordKey(1, "1.1.1.1"), "x.exe", "x.exe", "dns", "TCP 443", "Established", true,
            0, 0, totalUp, totalDown, DateTime.Now, DateTime.Now, false, generation, markUp, markDown);

    [Fact]
    public void New_row_takes_everything_counted_so_far()
    {
        Assert.Equal((500UL, 9000UL), Form1.ComputeNewBytes(Usage(500, 9000, 1), null));
    }

    [Fact]
    public void Same_counter_adds_only_the_growth()
    {
        var existing = Record(500, 9000, generation: 1, markUp: 500, markDown: 9000);

        Assert.Equal((100UL, 1000UL), Form1.ComputeNewBytes(Usage(600, 10000, 1), existing));
    }

    [Fact]
    public void Recreated_counter_is_added_on_top_not_compared()
    {
        // The row already holds 5 MB; the monitor forgot the endpoint and restarted at 2 KB.
        var existing = Record(1000, 5_000_000, generation: 1, markUp: 1000, markDown: 5_000_000);

        Assert.Equal((10UL, 2048UL), Form1.ComputeNewBytes(Usage(10, 2048, 2), existing));
    }

    [Fact]
    public void No_trace_data_adds_nothing()
    {
        Assert.Equal((0UL, 0UL), Form1.ComputeNewBytes(null, Record(1, 1, 1, 1, 1)));
    }
}
