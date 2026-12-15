using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using NexLink.Core.Protocol;
using QRCoder;

namespace NexLink.Core.Security;

public sealed class LocalDeviceIdentity
{
    public required string DeviceId { get; init; }
    public required string DeviceName { get; init; }
    public required X509Certificate2 Certificate { get; init; }
    public required string CertificateFingerprint { get; init; }
}

public static class CryptographicIdentityService
{
    public static LocalDeviceIdentity CreateEphemeralOrPersistedIdentity(
        string storageDirectory,
        string? customDeviceName = null,
        bool useDpapi = true)
    {
        Directory.CreateDirectory(storageDirectory);
        string metaPath = Path.Combine(storageDirectory, "identity.meta.json");
        string certPath = Path.Combine(storageDirectory, "identity.pfx.bin");

        string deviceName = string.IsNullOrWhiteSpace(customDeviceName)
            ? Environment.MachineName
            : customDeviceName.Trim();

        if (File.Exists(metaPath) && File.Exists(certPath))
        {
            var meta = NexLinkJson.Deserialize<PersistedIdentityMeta>(File.ReadAllText(metaPath));
            if (meta is not null)
            {
                byte[] encryptedBytes = File.ReadAllBytes(certPath);
                byte[] pfxBytes = useDpapi && OperatingSystem.IsWindows()
                    ? ProtectedData.Unprotect(encryptedBytes, Encoding.UTF8.GetBytes(meta.DeviceId), DataProtectionScope.CurrentUser)
                    : encryptedBytes;

                var loadedCert = X509CertificateLoader.LoadPkcs12(
                    pfxBytes,
                    password: null,
                    X509KeyStorageFlags.Exportable | X509KeyStorageFlags.UserKeySet);

                return new LocalDeviceIdentity
                {
                    DeviceId = meta.DeviceId,
                    DeviceName = meta.DeviceName,
                    Certificate = loadedCert,
                    CertificateFingerprint = ComputeCertificateFingerprint(loadedCert)
                };
            }
        }

        string newDeviceId = Guid.NewGuid().ToString("D");
        using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest(
            $"CN={newDeviceId}, O=NEXLINK Device Mesh",
            ecdsa,
            HashAlgorithmName.SHA256);

        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyAgreement,
            critical: true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection
            {
                new("1.3.6.1.5.5.7.3.1"), // Server Authentication
                new("1.3.6.1.5.5.7.3.2")  // Client Authentication
            },
            critical: false));

        var sanBuilder = new SubjectAlternativeNameBuilder();
        sanBuilder.AddDnsName("nexlink.local");
        sanBuilder.AddUri(new Uri($"urn:nexlink:device:{newDeviceId}"));
        req.CertificateExtensions.Add(sanBuilder.Build());

        using X509Certificate2 ephemeral = req.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddMinutes(-5),
            DateTimeOffset.UtcNow.AddYears(10));

        byte[] exportedPfx = ephemeral.Export(X509ContentType.Pfx);
        byte[] bytesToStore = useDpapi && OperatingSystem.IsWindows()
            ? ProtectedData.Protect(exportedPfx, Encoding.UTF8.GetBytes(newDeviceId), DataProtectionScope.CurrentUser)
            : exportedPfx;

        File.WriteAllBytes(certPath, bytesToStore);
        File.WriteAllText(metaPath, NexLinkJson.Serialize(new PersistedIdentityMeta(newDeviceId, deviceName)));

        // Reload via PKCS#12 so Windows SChannel SslStream can access the private key handle reliably
        var usableCert = X509CertificateLoader.LoadPkcs12(
            exportedPfx,
            password: null,
            X509KeyStorageFlags.Exportable | X509KeyStorageFlags.UserKeySet);

        CryptographicOperations.ZeroMemory(exportedPfx);

        return new LocalDeviceIdentity
        {
            DeviceId = newDeviceId,
            DeviceName = deviceName,
            Certificate = usableCert,
            CertificateFingerprint = ComputeCertificateFingerprint(usableCert)
        };
    }

    public static string ComputeCertificateFingerprint(X509Certificate certificate)
    {
        byte[] hash = SHA256.HashData(certificate.GetRawCertData());
        return Convert.ToHexString(hash);
    }

    public static string GenerateSecureNonce(int byteCount = 24)
    {
        byte[] bytes = RandomNumberGenerator.GetBytes(byteCount);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static string ComputeSixDigitSas(
        string certFingerprintA,
        string certFingerprintB,
        string clientNonce,
        string serverNonce)
    {
        string first = string.CompareOrdinal(certFingerprintA.ToUpperInvariant(), certFingerprintB.ToUpperInvariant()) <= 0
            ? certFingerprintA.ToUpperInvariant()
            : certFingerprintB.ToUpperInvariant();
        string second = ReferenceEquals(first, certFingerprintA.ToUpperInvariant()) || first == certFingerprintA.ToUpperInvariant()
            ? certFingerprintB.ToUpperInvariant()
            : certFingerprintA.ToUpperInvariant();

        string canonical = $"NEXLINK-SAS-V1|{first}|{second}|{clientNonce}|{serverNonce}";
        byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        uint value = BitConverter.ToUInt32(digest, 0) % 1_000_000u;
        return value.ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }

    public static string ComputeQrTokenProof(string base64UrlToken, string clientCertFp, string serverCertFp)
    {
        byte[] key = Encoding.UTF8.GetBytes(base64UrlToken);
        byte[] data = Encoding.UTF8.GetBytes($"{clientCertFp.ToUpperInvariant()}|{serverCertFp.ToUpperInvariant()}");
        byte[] mac = HMACSHA256.HashData(key, data);
        return Convert.ToHexString(mac);
    }

    public static bool VerifyQrTokenProof(string expectedBase64UrlToken, string clientCertFp, string serverCertFp, string? providedProofHex)
    {
        if (string.IsNullOrWhiteSpace(providedProofHex))
            return false;

        string expectedHex = ComputeQrTokenProof(expectedBase64UrlToken, clientCertFp, serverCertFp);
        byte[] expectedBytes = Convert.FromHexString(expectedHex);
        byte[] actualBytes;
        try
        {
            actualBytes = Convert.FromHexString(providedProofHex);
        }
        catch (FormatException)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);
    }

    public static string ConvertAsciiDigitsToScript(string asciiDigits, char scriptZeroDigit)
    {
        if (scriptZeroDigit == '0') return asciiDigits;
        char[] chars = asciiDigits.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (chars[i] is >= '0' and <= '9')
                chars[i] = (char)(scriptZeroDigit + (chars[i] - '0'));
        }
        return new string(chars);
    }

    public static IReadOnlyList<string> GetLocalizedSasVariants(string asciiSixDigitSas) =>
    [
        asciiSixDigitSas,                                      // Standard ASCII: 0123456789
        ConvertAsciiDigitsToScript(asciiSixDigitSas, '\u0660'), // Eastern Arabic-Indic: ٠١٢٣٤٥٦٧٨٩ (ar-EG, ar-SA)
        ConvertAsciiDigitsToScript(asciiSixDigitSas, '\u06F0'), // Extended Arabic-Indic: ۰۱۲۳۴۵۶۷۸۹ (fa, ur)
        ConvertAsciiDigitsToScript(asciiSixDigitSas, '\u0966')  // Devanagari: ०१२३४५६७८९ (hi)
    ];

    public static string ComputeSasConfirmationHmac(string sixDigitSas, string signerCertFp, string peerCertFp)
    {
        byte[] key = Encoding.UTF8.GetBytes(sixDigitSas);
        byte[] message = Encoding.UTF8.GetBytes($"CONFIRM|{signerCertFp.ToUpperInvariant()}|{peerCertFp.ToUpperInvariant()}");
        return Convert.ToHexString(HMACSHA256.HashData(key, message));
    }

    public static byte[] RenderQrCodePng(QrPairingPayload payload, int pixelsPerModule = 10)
    {
        string json = NexLinkJson.Serialize(payload);
        using var generator = new QRCodeGenerator();
        using QRCodeData qrData = generator.CreateQrCode(json, QRCodeGenerator.ECCLevel.M);
        using var pngQr = new PngByteQRCode(qrData);
        return pngQr.GetGraphic(
            pixelsPerModule,
            darkColorRgba: [15, 23, 42, 255],
            lightColorRgba: [255, 255, 255, 255]);
    }

    private sealed record PersistedIdentityMeta(string DeviceId, string DeviceName);
}

public static class SafeFileValidator
{
    private static readonly HashSet<string> ReservedWindowsNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    public static string SanitizeFileName(string untrustedName)
    {
        if (string.IsNullOrWhiteSpace(untrustedName))
            throw new ArgumentException("File name cannot be empty.", nameof(untrustedName));

        // Normalize both Windows and POSIX separators so "../secret" from Android/Linux cannot slip through
        string normalized = untrustedName.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        string baseName = Path.GetFileName(normalized).Trim().TrimEnd('.');

        if (string.IsNullOrWhiteSpace(baseName) || baseName is "." or "..")
            throw new SecurityException("Unsafe or traversal file name rejected.");

        // Reject NTFS Alternate Data Streams
        if (baseName.Contains(':'))
            throw new SecurityException("NTFS Alternate Data Stream syntax rejected.");

        char[] invalidChars = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(baseName.Length);
        foreach (char c in baseName)
        {
            sb.Append(invalidChars.Contains(c) || char.IsControl(c) ? '_' : c);
        }

        string cleaned = sb.ToString().Trim();
        string stem = Path.GetFileNameWithoutExtension(cleaned);
        if (ReservedWindowsNames.Contains(stem))
        {
            cleaned = $"_{cleaned}";
        }

        return cleaned;
    }

    public static string ResolveSafeDestinationPath(string destinationDirectory, string untrustedFileName, out bool duplicateExists)
    {
        Directory.CreateDirectory(destinationDirectory);
        string fullRoot = Path.GetFullPath(destinationDirectory);
        if (!fullRoot.EndsWith(Path.DirectorySeparatorChar))
            fullRoot += Path.DirectorySeparatorChar;

        string safeName = SanitizeFileName(untrustedFileName);
        string candidatePath = Path.GetFullPath(Path.Combine(fullRoot, safeName));

        if (!candidatePath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            throw new SecurityException("Resolved destination path escapes target directory.");

        duplicateExists = File.Exists(candidatePath);
        return candidatePath;
    }

    public static async Task<string> ComputeFileSha256Async(string filePath, CancellationToken ct = default)
    {
        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(stream, ct);
        return Convert.ToHexString(hash);
    }
}

public sealed class SecurityException(string message) : Exception(message);
