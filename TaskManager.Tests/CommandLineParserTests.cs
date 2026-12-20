using Xunit;

namespace TaskManager.Tests;

public class CommandLineParserTests
{
    private static readonly string System32 = Environment.SystemDirectory;

    [Fact]
    public void Quoted_executable_with_arguments()
    {
        var path = Path.Combine(System32, "notepad.exe");

        Assert.Equal(path, CommandLineParser.ResolveExecutable($"\"{path}\" C:\\file.txt"), ignoreCase: true);
    }

    [Fact]
    public void Bare_name_is_found_on_the_system_path()
    {
        Assert.Equal(Path.Combine(System32, "cmd.exe"), CommandLineParser.ResolveExecutable("cmd /c echo hi"), ignoreCase: true);
    }

    [Fact]
    public void Environment_variables_are_expanded()
    {
        Assert.Equal(Path.Combine(System32, "notepad.exe"), CommandLineParser.ResolveExecutable(@"%SystemRoot%\System32\notepad.exe"), ignoreCase: true);
    }

    [Fact]
    public void Unquoted_path_with_spaces_resolves_like_CreateProcess()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"tm test {Guid.NewGuid():N}", "My App");
        Directory.CreateDirectory(directory);
        var exe = Path.Combine(directory, "run me.exe");
        File.WriteAllBytes(exe, [0x4D, 0x5A]);
        try
        {
            var (executable, arguments) = CommandLineParser.SplitExecutable($"{exe} --minimized --flag");

            Assert.Equal(exe, executable);
            Assert.Equal("--minimized --flag", arguments);
            Assert.Equal(exe, CommandLineParser.ResolveExecutable($"{exe} --minimized"), ignoreCase: true);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(directory)!, recursive: true);
        }
    }

    [Fact]
    public void Rundll32_resolves_to_the_dll_it_loads()
    {
        var resolved = CommandLineParser.ResolveExecutable(@"C:\Windows\System32\rundll32.exe shell32.dll,Control_RunDLL");

        Assert.Equal(Path.Combine(System32, "shell32.dll"), resolved, ignoreCase: true);
    }

    [Theory]
    [InlineData("shell32.dll,Control_RunDLL", "shell32.dll")]
    [InlineData("\"C:\\My Dir\\x.dll\",Entry arg", "C:\\My Dir\\x.dll")]
    [InlineData("C:\\a.dll Entry", "C:\\a.dll")]
    [InlineData("", null)]
    public void Rundll_target_is_extracted(string arguments, string? expected)
    {
        Assert.Equal(expected, CommandLineParser.ExtractRundllTarget(arguments));
    }

    [Fact]
    public void Missing_file_resolves_to_null()
    {
        Assert.Null(CommandLineParser.ResolveExecutable(@"C:\definitely\not\here.exe -x"));
        Assert.Null(CommandLineParser.ResolveExecutable("   "));
    }

    [Theory]
    [InlineData(512, "512 bytes")]
    [InlineData(2048, "2.0 KB")]
    [InlineData(5 * 1024 * 1024, "5.0 MB")]
    public void File_sizes_are_human_readable(long bytes, string expected)
    {
        Assert.Equal(expected, BinarySecurityInspector.FormatFileSize(bytes));
    }

    [Theory]
    [InlineData(0UL, "0 B")]
    [InlineData(900UL, "900 B")]
    [InlineData(512UL * 1024, "512 KB")]
    [InlineData(3UL * 1024 * 1024 + 512 * 1024, "3.5 MB")]
    [InlineData(5UL * 1024 * 1024 * 1024, "5.00 GB")]
    public void Transfer_totals_are_human_readable(ulong bytes, string expected)
    {
        Assert.Equal(expected, Form1.FormatTransferTotal(bytes));
    }

    [Theory]
    [InlineData(5, "5s")]
    [InlineData(125, "2m 5s")]
    [InlineData(3 * 3600 + 120, "3h 2m")]
    [InlineData(2 * 86400 + 3600, "2d 1h")]
    public void Durations_are_compact(int seconds, string expected)
    {
        Assert.Equal(expected, Form1.FormatDuration(TimeSpan.FromSeconds(seconds)));
    }
}
