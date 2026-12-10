using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FreedomMastering.Web;

public sealed record SignedLicensePayload(
    string LicenseKey,
    string MachineId,
    string Email,
    string Plan,
    int MaxDevices,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset ValidUntilUtc);

public sealed record SignedLicenseToken(
    string PayloadBase64,
    string SignatureBase64);

public static class LicenseCrypto
{
    private const string KeyAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    public static (string PrivateKeyBase64, string PublicKeyBase64) GenerateKeyPair()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (
            Convert.ToBase64String(ecdsa.ExportPkcs8PrivateKey()),
            Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo())
        );
    }

    public static string GenerateLicenseKey()
    {
        Span<byte> bytes = stackalloc byte[16];
        RandomNumberGenerator.Fill(bytes);
        var chars = new char[16];
        for (int i = 0; i < 16; i++)
            chars[i] = KeyAlphabet[bytes[i] % KeyAlphabet.Length];
        return $"FM-{new string(chars, 0, 4)}-{new string(chars, 4, 4)}-{new string(chars, 8, 4)}-{new string(chars, 12, 4)}";
    }

    public static SignedLicenseToken Sign(SignedLicensePayload payload, string privateKeyBase64)
    {
        var json = JsonSerializer.Serialize(payload);
        var payloadBytes = Encoding.UTF8.GetBytes(json);
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportPkcs8PrivateKey(Convert.FromBase64String(privateKeyBase64), out _);
        var sig = ecdsa.SignData(payloadBytes, HashAlgorithmName.SHA256);
        return new SignedLicenseToken(
            Convert.ToBase64String(payloadBytes),
            Convert.ToBase64String(sig));
    }

    public static bool Verify(SignedLicenseToken token, string publicKeyBase64, out SignedLicensePayload? payload)
    {
        payload = null;
        try
        {
            var payloadBytes = Convert.FromBase64String(token.PayloadBase64);
            var sigBytes = Convert.FromBase64String(token.SignatureBase64);
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKeyBase64), out _);
            if (!ecdsa.VerifyData(payloadBytes, sigBytes, HashAlgorithmName.SHA256))
                return false;
            payload = JsonSerializer.Deserialize<SignedLicensePayload>(payloadBytes);
            return payload is not null;
        }
        catch
        {
            return false;
        }
    }
}
