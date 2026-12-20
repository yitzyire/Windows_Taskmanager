using Xunit;

namespace TaskManager.Tests;

public class AuthenticodeVerifierTests
{
    [Fact]
    public void Catalog_signed_windows_binary_is_trusted()
    {
        // conhost.exe ships without an embedded signature; it is signed through a system catalog.
        var path = Path.Combine(Environment.SystemDirectory, "conhost.exe");

        var result = AuthenticodeVerifier.Verify(path);

        Assert.True(result.IsTrusted, result.Status);
        Assert.Contains("Microsoft", result.Subject);
    }

    [Fact]
    public void Embedded_signed_binary_is_trusted()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Microsoft.Diagnostics.Tracing.TraceEvent.dll");

        var result = AuthenticodeVerifier.Verify(path);

        Assert.True(result.IsTrusted, result.Status);
        Assert.Equal(SignatureKind.Embedded, result.Kind);
    }

    [Fact]
    public void Unsigned_file_is_reported_as_not_signed()
    {
        var path = Path.Combine(Path.GetTempPath(), $"tm-unsigned-{Guid.NewGuid():N}.exe");
        File.WriteAllBytes(path, [0x4D, 0x5A, 0x00, 0x01, 0x02]);
        try
        {
            var result = AuthenticodeVerifier.Verify(path);

            Assert.False(result.IsTrusted);
            Assert.Equal(SignatureKind.None, result.Kind);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Tampered_signed_binary_is_reported_invalid()
    {
        var source = Path.Combine(AppContext.BaseDirectory, "Microsoft.Diagnostics.Tracing.TraceEvent.dll");
        var path = Path.Combine(Path.GetTempPath(), $"tm-tampered-{Guid.NewGuid():N}.dll");
        var bytes = File.ReadAllBytes(source);
        bytes[bytes.Length / 2] ^= 0xFF; // flip a byte in the signed region
        File.WriteAllBytes(path, bytes);
        try
        {
            var result = AuthenticodeVerifier.Verify(path);

            Assert.False(result.IsTrusted);
            Assert.Equal(SignatureKind.Embedded, result.Kind);
            Assert.StartsWith("INVALID", result.Status);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
