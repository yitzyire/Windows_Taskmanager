using Microsoft.Win32;
using TaskManager;
using Xunit;

namespace TaskManager.Tests;

public class StartupToggleTests
{
    private static StartupEntry Entry(string type, string scope, string name = "App", string command = @"C:\x\app.exe") =>
        new(name, scope, type, "loc", command, "Unavailable", "At sign-in");

    [Fact]
    public void MissingFlagMeansEnabled()
    {
        Assert.True(StartupToggle.DecodeState(null));
        Assert.True(StartupToggle.DecodeState([]));
    }

    [Theory]
    [InlineData(0x02, true)]
    [InlineData(0x06, true)]
    [InlineData(0x03, false)]
    [InlineData(0x07, false)]
    public void FirstByteParityDecides(byte first, bool expected)
    {
        var data = new byte[12];
        data[0] = first;
        Assert.Equal(expected, StartupToggle.DecodeState(data));
    }

    [Fact]
    public void EncodeRoundTripsAndStampsDisableTime()
    {
        var when = new DateTime(2026, 12, 22, 10, 0, 0, DateTimeKind.Utc);
        var disabled = StartupToggle.EncodeState(false, when);
        Assert.Equal(12, disabled.Length);
        Assert.False(StartupToggle.DecodeState(disabled));
        Assert.Equal(when.ToFileTimeUtc(), BitConverter.ToInt64(disabled, 4));

        var enabled = StartupToggle.EncodeState(true, when);
        Assert.True(StartupToggle.DecodeState(enabled));
        Assert.All(enabled.Skip(1), b => Assert.Equal(0, b));
    }

    [Fact]
    public void MapsEntriesToTheirStartupApprovedKey()
    {
        var user = StartupToggle.ApprovalLocation(Entry("Registry Run", "Current user"));
        Assert.Equal((RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", "App"), user);

        var x86 = StartupToggle.ApprovalLocation(Entry("Registry Run", "All users x86"));
        Assert.EndsWith(@"\Run32", x86!.Value.SubKey);
        Assert.Equal(RegistryHive.LocalMachine, x86.Value.Hive);

        var folder = StartupToggle.ApprovalLocation(Entry("Startup folder", "Current user", "Notes", @"C:\Startup\Notes.lnk"));
        Assert.Equal("Notes.lnk", folder!.Value.ValueName);
        Assert.EndsWith(@"\StartupFolder", folder.Value.SubKey);
    }

    [Fact]
    public void OnlySupportedKindsCanBeToggled()
    {
        Assert.Null(StartupToggle.ApprovalLocation(Entry("Registry RunOnce", "Current user")));
        Assert.Null(StartupToggle.ApprovalLocation(Entry("Winlogon Shell", "System")));
        Assert.False(StartupToggle.CanToggle(Entry("Winlogon Shell", "System")));
        Assert.True(StartupToggle.CanToggle(Entry("Scheduled Task", "Task Scheduler")));
        Assert.Equal(StartupToggle.AlwaysOn, StartupToggle.ReadState(Entry("Winlogon Userinit", "System")));
    }
}
