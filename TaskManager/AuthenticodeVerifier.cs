using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Win32.SafeHandles;

namespace TaskManager;

internal enum SignatureKind
{
    None,
    Embedded,
    Catalog
}

internal sealed record SignatureVerification(
    bool IsTrusted,
    SignatureKind Kind,
    string Status,
    string Subject,
    string Issuer,
    string Thumbprint);

/// <summary>
/// Verifies Authenticode signatures the way Windows does: WinVerifyTrust on the file's embedded
/// signature, and when there is none, a lookup in the system catalog database. Most in-box
/// Windows binaries (conhost.exe, svchost.exe, ...) are catalog-signed and carry no embedded
/// signature, so checking only the embedded certificate reports them as unsigned.
/// </summary>
internal static class AuthenticodeVerifier
{
    private const uint WtdUiNone = 2;
    private const uint WtdRevokeNone = 0;
    private const uint WtdChoiceFile = 1;
    private const uint WtdChoiceCatalog = 2;
    private const uint WtdStateActionVerify = 1;
    private const uint WtdStateActionClose = 2;
    private const uint WtdCacheOnlyUrlRetrieval = 0x00001000;
    private const uint WtdRevocationCheckNone = 0x00000010;

    private const int TrustENoSignature = unchecked((int)0x800B0100);
    private const int TrustESubjectFormUnknown = unchecked((int)0x800B0003);
    private const int TrustEProviderUnknown = unchecked((int)0x800B0001);
    private const int TrustEBadDigest = unchecked((int)0x80096010);
    private const int TrustEExplicitDistrust = unchecked((int)0x800B0111);
    private const int CertEUntrustedRoot = unchecked((int)0x800B0109);
    private const int CertEExpired = unchecked((int)0x800B0101);
    private const int CertERevoked = unchecked((int)0x800B010C);
    private const int CertEChaining = unchecked((int)0x800B010A);
    private const int CryptESecuritySettings = unchecked((int)0x80092026);

    private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    public static SignatureVerification Verify(string path)
    {
        var embedded = VerifyEmbedded(path);
        if (embedded != TrustENoSignature && embedded != TrustESubjectFormUnknown && embedded != TrustEProviderUnknown)
        {
            var (subject, issuer, thumbprint) = ReadSigner(path);
            return new SignatureVerification(
                embedded == 0,
                SignatureKind.Embedded,
                embedded == 0 ? "Valid (embedded signature)" : $"INVALID embedded signature: {DescribeResult(embedded)}",
                subject,
                issuer,
                thumbprint);
        }

        if (TryVerifyCatalog(path, out var catalogResult, out var catalogPath))
        {
            var (subject, issuer, thumbprint) = ReadSigner(catalogPath);
            var catalogName = Path.GetFileName(catalogPath);
            return new SignatureVerification(
                catalogResult == 0,
                SignatureKind.Catalog,
                catalogResult == 0
                    ? $"Valid (catalog: {catalogName})"
                    : $"INVALID catalog signature ({catalogName}): {DescribeResult(catalogResult)}",
                subject,
                issuer,
                thumbprint);
        }

        return new SignatureVerification(false, SignatureKind.None, "Not signed", "-", "-", "-");
    }

    internal static string DescribeResult(int result)
    {
        return result switch
        {
            0 => "Valid",
            TrustENoSignature => "No signature",
            TrustEBadDigest => "File was modified after signing (hash mismatch)",
            TrustEExplicitDistrust => "Certificate explicitly distrusted",
            CertEUntrustedRoot => "Chains to an untrusted root",
            CertEExpired => "Certificate expired",
            CertERevoked => "Certificate revoked",
            CertEChaining => "Certificate chain could not be built",
            CryptESecuritySettings => "Blocked by local security policy",
            _ => $"0x{result:X8}"
        };
    }

    private static int VerifyEmbedded(string path)
    {
        var pathPtr = Marshal.StringToHGlobalUni(path);
        var fileInfo = new WINTRUST_FILE_INFO
        {
            cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
            pcwszFilePath = pathPtr
        };

        var fileInfoPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
        try
        {
            Marshal.StructureToPtr(fileInfo, fileInfoPtr, false);
            return RunWinVerifyTrust(WtdChoiceFile, fileInfoPtr);
        }
        finally
        {
            Marshal.FreeHGlobal(fileInfoPtr);
            Marshal.FreeHGlobal(pathPtr);
        }
    }

    private static bool TryVerifyCatalog(string path, out int result, out string catalogPath)
    {
        result = TrustENoSignature;
        catalogPath = string.Empty;

        // Modern catalogs use SHA-256 member hashes; older ones still use SHA-1.
        foreach (var algorithm in new[] { "SHA256", "SHA1" })
        {
            if (TryVerifyCatalogWithAlgorithm(path, algorithm, out result, out catalogPath))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryVerifyCatalogWithAlgorithm(string path, string algorithm, out int result, out string catalogPath)
    {
        result = TrustENoSignature;
        catalogPath = string.Empty;

        if (!CryptCATAdminAcquireContext2(out var catAdmin, IntPtr.Zero, algorithm, IntPtr.Zero, 0))
        {
            return false;
        }

        try
        {
            using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

            uint hashSize = 0;
            _ = CryptCATAdminCalcHashFromFileHandle2(catAdmin, file, ref hashSize, null, 0);
            if (hashSize == 0 || hashSize > 256)
            {
                return false;
            }

            var hash = new byte[hashSize];
            if (!CryptCATAdminCalcHashFromFileHandle2(catAdmin, file, ref hashSize, hash, 0))
            {
                return false;
            }

            var previous = IntPtr.Zero;
            var catInfo = CryptCATAdminEnumCatalogFromHash(catAdmin, hash, hashSize, 0, ref previous);
            if (catInfo == IntPtr.Zero)
            {
                return false;
            }

            try
            {
                var info = new CATALOG_INFO { cbStruct = (uint)Marshal.SizeOf<CATALOG_INFO>() };
                if (!CryptCATCatalogInfoFromContext(catInfo, ref info, 0))
                {
                    return false;
                }

                catalogPath = info.wszCatalogFile;
                result = VerifyCatalogMember(catAdmin, catalogPath, path, Convert.ToHexString(hash), hash);
                return true;
            }
            finally
            {
                CryptCATAdminReleaseCatalogContext(catAdmin, catInfo, 0);
            }
        }
        catch
        {
            return false;
        }
        finally
        {
            CryptCATAdminReleaseContext(catAdmin, 0);
        }
    }

    private static int VerifyCatalogMember(IntPtr catAdmin, string catalogPath, string memberPath, string memberTag, byte[] hash)
    {
        var catalogPathPtr = Marshal.StringToHGlobalUni(catalogPath);
        var memberTagPtr = Marshal.StringToHGlobalUni(memberTag);
        var memberPathPtr = Marshal.StringToHGlobalUni(memberPath);
        var hashHandle = GCHandle.Alloc(hash, GCHandleType.Pinned);
        var catalogInfoPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_CATALOG_INFO>());

        try
        {
            var catalogInfo = new WINTRUST_CATALOG_INFO
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_CATALOG_INFO>(),
                pcwszCatalogFilePath = catalogPathPtr,
                pcwszMemberTag = memberTagPtr,
                pcwszMemberFilePath = memberPathPtr,
                pbCalculatedFileHash = hashHandle.AddrOfPinnedObject(),
                cbCalculatedFileHash = (uint)hash.Length,
                hCatAdmin = catAdmin
            };

            Marshal.StructureToPtr(catalogInfo, catalogInfoPtr, false);
            return RunWinVerifyTrust(WtdChoiceCatalog, catalogInfoPtr);
        }
        finally
        {
            Marshal.FreeHGlobal(catalogInfoPtr);
            hashHandle.Free();
            Marshal.FreeHGlobal(memberPathPtr);
            Marshal.FreeHGlobal(memberTagPtr);
            Marshal.FreeHGlobal(catalogPathPtr);
        }
    }

    private static int RunWinVerifyTrust(uint unionChoice, IntPtr unionPtr)
    {
        var data = new WINTRUST_DATA
        {
            cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
            dwUIChoice = WtdUiNone,
            fdwRevocationChecks = WtdRevokeNone,
            dwUnionChoice = unionChoice,
            pUnion = unionPtr,
            dwStateAction = WtdStateActionVerify,
            // Never hit the network from a process inspector: no revocation or URL retrieval.
            dwProvFlags = WtdCacheOnlyUrlRetrieval | WtdRevocationCheckNone
        };

        var action = GenericVerifyV2;
        var result = WinVerifyTrust(new IntPtr(-1), ref action, ref data);

        data.dwStateAction = WtdStateActionClose;
        _ = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
        return result;
    }

    private static (string Subject, string Issuer, string Thumbprint) ReadSigner(string path)
    {
        try
        {
#pragma warning disable SYSLIB0057
            using var certificate = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            // "Microsoft Windows" reads better than "CN=Microsoft Windows, O=Microsoft Corporation, L=...".
            var subject = certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: false);
            var issuer = certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: true);
            return (
                string.IsNullOrWhiteSpace(subject) ? certificate.Subject : subject,
                string.IsNullOrWhiteSpace(issuer) ? certificate.Issuer : issuer,
                certificate.Thumbprint ?? "-");
        }
        catch
        {
            return ("Unavailable", "Unavailable", "Unavailable");
        }
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid pgActionId, ref WINTRUST_DATA pWVTData);

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CryptCATAdminAcquireContext2(out IntPtr phCatAdmin, IntPtr pgSubsystem, string pwszHashAlgorithm, IntPtr pStrongHashPolicy, uint dwFlags);

    [DllImport("wintrust.dll", SetLastError = true)]
    private static extern bool CryptCATAdminCalcHashFromFileHandle2(IntPtr hCatAdmin, SafeFileHandle hFile, ref uint pcbHash, byte[]? pbHash, uint dwFlags);

    [DllImport("wintrust.dll", SetLastError = true)]
    private static extern IntPtr CryptCATAdminEnumCatalogFromHash(IntPtr hCatAdmin, byte[] pbHash, uint cbHash, uint dwFlags, ref IntPtr phPrevCatInfo);

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CryptCATCatalogInfoFromContext(IntPtr hCatInfo, ref CATALOG_INFO psCatInfo, uint dwFlags);

    [DllImport("wintrust.dll", SetLastError = true)]
    private static extern bool CryptCATAdminReleaseCatalogContext(IntPtr hCatAdmin, IntPtr hCatInfo, uint dwFlags);

    [DllImport("wintrust.dll", SetLastError = true)]
    private static extern bool CryptCATAdminReleaseContext(IntPtr hCatAdmin, uint dwFlags);

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pUnion;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        public IntPtr pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_CATALOG_INFO
    {
        public uint cbStruct;
        public uint dwCatalogVersion;
        public IntPtr pcwszCatalogFilePath;
        public IntPtr pcwszMemberTag;
        public IntPtr pcwszMemberFilePath;
        public IntPtr hMemberFile;
        public IntPtr pbCalculatedFileHash;
        public uint cbCalculatedFileHash;
        public IntPtr pcCatalogContext;
        public IntPtr hCatAdmin;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CATALOG_INFO
    {
        public uint cbStruct;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string wszCatalogFile;
    }
}
