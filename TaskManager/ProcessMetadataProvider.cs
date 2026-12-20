using System.Runtime.InteropServices;

namespace TaskManager;

internal interface IProcessMetadataProvider
{
    string TryGetCommandLine(int processId);
}

internal static class ProcessMetadataProvider
{
    public static IProcessMetadataProvider Current { get; } =
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? new WindowsProcessMetadataProvider()
            : new UnsupportedProcessMetadataProvider();
}

internal sealed class WindowsProcessMetadataProvider : IProcessMetadataProvider
{
    public string TryGetCommandLine(int processId)
    {
        return NativeProcessMethods.TryGetProcessCommandLine(processId)
            ?? (Form1.IsElevated ? "Unavailable (protected process)" : "Unavailable (access denied; run as administrator)");
    }
}

internal sealed class UnsupportedProcessMetadataProvider : IProcessMetadataProvider
{
    public string TryGetCommandLine(int processId)
    {
        return "Unavailable on this platform";
    }
}
