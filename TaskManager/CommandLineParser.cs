using System.Reflection;

namespace TaskManager;

/// <summary>
/// Works out which file a startup entry or scheduled task will actually run, so its signature and
/// file details can be inspected. Mirrors how Windows interprets a command line.
/// </summary>
internal static class CommandLineParser
{
    private static readonly string[] ExecutableExtensions = [".exe", ".com", ".bat", ".cmd"];

    public static string? ResolveExecutable(string? command) => ResolveExecutable(command, depth: 0);

    /// <summary>
    /// Splits a command into its executable and arguments. Quoted executables are taken as-is;
    /// unquoted ones are resolved like CreateProcess does: try each prefix ending at a space until one
    /// names an existing file (so "C:\Program Files\App\app.exe -x" works without quotes).
    /// </summary>
    internal static (string? Executable, string Arguments) SplitExecutable(string command)
    {
        command = command.Trim();
        if (command.Length == 0)
        {
            return (null, string.Empty);
        }

        if (command[0] == '"')
        {
            var end = command.IndexOf('"', 1);
            return end < 0
                ? (command.Trim('"'), string.Empty)
                : (command[1..end], command[(end + 1)..].Trim());
        }

        var searchFrom = 0;
        while (true)
        {
            var space = command.IndexOf(' ', searchFrom);
            var candidate = space < 0 ? command : command[..space];
            if (LocateFile(candidate) is not null)
            {
                return (candidate, space < 0 ? string.Empty : command[(space + 1)..].Trim());
            }

            if (space < 0)
            {
                break;
            }

            searchFrom = space + 1;
        }

        var parts = command.Split(' ', 2);
        return (parts[0], parts.Length > 1 ? parts[1].Trim() : string.Empty);
    }

    /// <summary>Finds a file by absolute path, or by name in System32, the Windows folder and PATH.</summary>
    internal static string? LocateFile(string candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate) || candidate.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            return null;
        }

        try
        {
            if (Path.IsPathRooted(candidate))
            {
                return FirstExisting(candidate);
            }

            if (candidate.Contains('\\') || candidate.Contains('/'))
            {
                return null;
            }

            var directories = new List<string> { Environment.SystemDirectory, Environment.GetFolderPath(Environment.SpecialFolder.Windows) };
            directories.AddRange((Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

            foreach (var directory in directories)
            {
                if (FirstExisting(Path.Combine(directory, candidate)) is string found)
                {
                    return found;
                }
            }
        }
        catch
        {
        }

        return null;
    }

    /// <summary>For "rundll32.exe some.dll,Entry" the DLL is the code that really runs.</summary>
    internal static string? ExtractRundllTarget(string arguments)
    {
        arguments = arguments.Trim();
        if (arguments.Length == 0)
        {
            return null;
        }

        string target;
        if (arguments[0] == '"')
        {
            var end = arguments.IndexOf('"', 1);
            target = end < 0 ? arguments.Trim('"') : arguments[1..end];
        }
        else
        {
            var stop = arguments.IndexOfAny([',', ' ']);
            target = stop < 0 ? arguments : arguments[..stop];
        }

        return string.IsNullOrWhiteSpace(target) ? null : target;
    }

    private static string? ResolveExecutable(string? command, int depth)
    {
        if (string.IsNullOrWhiteSpace(command) || depth > 2)
        {
            return null;
        }

        var expanded = Environment.ExpandEnvironmentVariables(command.Trim());
        var (executable, arguments) = SplitExecutable(expanded);
        if (executable is null || LocateFile(executable) is not string fullPath)
        {
            return null;
        }

        if (fullPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            var target = ResolveShortcutTarget(fullPath);
            return string.IsNullOrWhiteSpace(target)
                ? fullPath
                : ResolveExecutable($"\"{target}\"", depth + 1) ?? target;
        }

        if (Path.GetFileName(fullPath).Equals("rundll32.exe", StringComparison.OrdinalIgnoreCase)
            && ExtractRundllTarget(arguments) is string dll
            && LocateFile(dll) is string dllPath)
        {
            return dllPath;
        }

        return fullPath;
    }

    private static string? FirstExisting(string path)
    {
        if (File.Exists(path))
        {
            return Path.GetFullPath(path);
        }

        if (Path.HasExtension(path))
        {
            return null;
        }

        foreach (var extension in ExecutableExtensions)
        {
            if (File.Exists(path + extension))
            {
                return Path.GetFullPath(path + extension);
            }
        }

        return null;
    }

    private static string? ResolveShortcutTarget(string shortcutPath)
    {
        object? shell = null;
        object? shortcut = null;
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null)
            {
                return null;
            }

            shell = Activator.CreateInstance(shellType);
            shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, [shortcutPath]);
            return shortcut?.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, shortcut, null) as string;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (shortcut is not null && System.Runtime.InteropServices.Marshal.IsComObject(shortcut))
            {
                System.Runtime.InteropServices.Marshal.ReleaseComObject(shortcut);
            }

            if (shell is not null && System.Runtime.InteropServices.Marshal.IsComObject(shell))
            {
                System.Runtime.InteropServices.Marshal.ReleaseComObject(shell);
            }
        }
    }
}
