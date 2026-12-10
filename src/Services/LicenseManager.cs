using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace FreedomMastering.App.Services;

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

public sealed record StoredLicenseState(
    string ServerUrl,
    SignedLicenseToken Token,
    int ActiveDevices,
    int MaxDevices);

public sealed record LicenseStatus(
    bool IsLicensed,
    string Summary,
    SignedLicensePayload? Payload,
    string ServerUrl,
    int ActiveDevices,
    int MaxDevices);

/// <summary>
/// Commercial software licensing for Freedom Mastering:
/// - Deterministic Windows Hardware ID (SHA-256 of MachineGuid + CPU count).
/// - Online seat-limited activation (1-2 PCs) against your Railway/Stripe License Server.
/// - ECDSA P-256 cryptographic signature verification (embedded PUBLIC key only — cannot forge keys!).
/// - Windows DPAPI encrypted local storage with 30-day offline grace period.
/// </summary>
public static class LicenseManager
{
    // Public key paired with the server's private signing key. Private key NEVER ships in the desktop app.
    public const string EmbeddedPublicKeyBase64 =
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEkWAPHiwYGkiKV4p/jM85zgdwEbR2kP5p0NR0ZT/GzaDmbvk4G+4Dl9kpf6yt/lS/4n67PUHEoo9SYb2+WeiZKw==";

    public const string DefaultServerUrl = "https://freedommaster-production.up.railway.app";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    private static string LicenseFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FreedomMastering", "license.dat");

    public static string GetMachineId()
    {
        string guid = "";
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            guid = key?.GetValue("MachineGuid")?.ToString() ?? "";
        }
        catch { }

        var raw = $"FM-WIN|{guid}|{Environment.MachineName}|{Environment.ProcessorCount}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static bool VerifyToken(SignedLicenseToken token, string expectedMachineId, out SignedLicensePayload? payload)
    {
        payload = null;
        try
        {
            var payloadBytes = Convert.FromBase64String(token.PayloadBase64);
            var sigBytes = Convert.FromBase64String(token.SignatureBase64);
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(EmbeddedPublicKeyBase64), out _);
            if (!ecdsa.VerifyData(payloadBytes, sigBytes, HashAlgorithmName.SHA256))
                return false;

            var parsed = JsonSerializer.Deserialize<SignedLicensePayload>(payloadBytes, JsonOpts);
            if (parsed is null) return false;
            if (!string.Equals(parsed.MachineId, expectedMachineId, StringComparison.OrdinalIgnoreCase))
                return false;
            if (parsed.ValidUntilUtc < DateTimeOffset.UtcNow)
                return false;

            payload = parsed;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static LicenseStatus LoadLocalStatus()
    {
        var mid = GetMachineId();
        var stored = ReadStored();
        if (stored is null)
            return new LicenseStatus(false, "Sin activar (modo evaluación)", null, DefaultServerUrl, 0, 2);

        if (!VerifyToken(stored.Token, mid, out var payload) || payload is null)
            return new LicenseStatus(false, "Licencia expirada o no válida para esta PC", null, stored.ServerUrl, 0, stored.MaxDevices);

        return new LicenseStatus(
            true,
            $"PRO Activada ({payload.Email} · {stored.ActiveDevices}/{stored.MaxDevices} PCs)",
            payload,
            stored.ServerUrl,
            stored.ActiveDevices,
            stored.MaxDevices);
    }

    public static async Task<(bool Ok, string Message, LicenseStatus Status)> ActivateAsync(string serverUrl, string licenseKey)
    {
        var baseUrl = NormalizeUrl(serverUrl);
        var mid = GetMachineId();
        var body = JsonSerializer.Serialize(new
        {
            licenseKey = licenseKey.Trim().ToUpperInvariant(),
            machineId = mid,
            machineName = Environment.MachineName,
        });

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/licenses/activate")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };

        using var res = await Http.SendAsync(req);
        var json = await res.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (!res.IsSuccessStatusCode)
        {
            var err = root.TryGetProperty("error", out var e) ? e.GetString() : $"HTTP {(int)res.StatusCode}";
            return (false, err ?? "No se pudo activar la licencia.", LoadLocalStatus());
        }

        var tokenEl = root.GetProperty("token");
        var token = new SignedLicenseToken(
            tokenEl.GetProperty("payloadBase64").GetString()!,
            tokenEl.GetProperty("signatureBase64").GetString()!);

        if (!VerifyToken(token, mid, out var payload) || payload is null)
            return (false, "Firma criptográfica inválida. Verifica la clave pública del servidor.", LoadLocalStatus());

        var activeDevices = root.TryGetProperty("activeDevices", out var ad) ? ad.GetInt32() : 1;
        var maxDevices = root.TryGetProperty("maxDevices", out var md) ? md.GetInt32() : payload.MaxDevices;
        SaveStored(new StoredLicenseState(baseUrl, token, activeDevices, maxDevices));

        var status = LoadLocalStatus();
        return (true, $"¡Licencia activada en {Environment.MachineName}! ({activeDevices}/{maxDevices} equipos usados)", status);
    }

    public static async Task<LicenseStatus> SilentValidateAsync()
    {
        var stored = ReadStored();
        var current = LoadLocalStatus();
        if (stored is null || !current.IsLicensed || current.Payload is null) return current;

        try
        {
            var mid = GetMachineId();
            var body = JsonSerializer.Serialize(new { licenseKey = current.Payload.LicenseKey, machineId = mid });
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{NormalizeUrl(stored.ServerUrl)}/api/licenses/validate")
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            using var res = await Http.SendAsync(req);
            if (res.StatusCode == HttpStatusCode.Forbidden)
            {
                ClearStored();
                return LoadLocalStatus();
            }
            if (res.IsSuccessStatusCode)
            {
                var json = await res.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                var tokenEl = root.GetProperty("token");
                var token = new SignedLicenseToken(
                    tokenEl.GetProperty("payloadBase64").GetString()!,
                    tokenEl.GetProperty("signatureBase64").GetString()!);
                if (VerifyToken(token, mid, out _))
                {
                    var active = root.TryGetProperty("activeDevices", out var ad) ? ad.GetInt32() : stored.ActiveDevices;
                    var max = root.TryGetProperty("maxDevices", out var md) ? md.GetInt32() : stored.MaxDevices;
                    SaveStored(new StoredLicenseState(stored.ServerUrl, token, active, max));
                }
            }
        }
        catch
        {
            // Offline grace period: keep local verified license if no internet!
        }

        return LoadLocalStatus();
    }

    public static async Task<(bool Ok, string Message)> DeactivateAsync()
    {
        var stored = ReadStored();
        var current = LoadLocalStatus();
        if (stored is not null && current.Payload is not null)
        {
            try
            {
                var body = JsonSerializer.Serialize(new { licenseKey = current.Payload.LicenseKey, machineId = GetMachineId() });
                using var req = new HttpRequestMessage(HttpMethod.Post, $"{NormalizeUrl(stored.ServerUrl)}/api/licenses/deactivate")
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json"),
                };
                await Http.SendAsync(req);
            }
            catch { }
        }
        ClearStored();
        return (true, "Licencia desactivada en esta PC. El cupo quedó libre para otro equipo.");
    }

    private static string NormalizeUrl(string url) =>
        (string.IsNullOrWhiteSpace(url) ? DefaultServerUrl : url.Trim()).TrimEnd('/');

    private static void SaveStored(StoredLicenseState state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(LicenseFilePath)!);
        var plain = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(state));
        File.WriteAllBytes(LicenseFilePath, ProtectDpapi(plain));
    }

    private static StoredLicenseState? ReadStored()
    {
        try
        {
            if (!File.Exists(LicenseFilePath)) return null;
            var plain = UnprotectDpapi(File.ReadAllBytes(LicenseFilePath));
            return JsonSerializer.Deserialize<StoredLicenseState>(plain, JsonOpts);
        }
        catch { return null; }
    }

    private static void ClearStored()
    {
        try { if (File.Exists(LicenseFilePath)) File.Delete(LicenseFilePath); } catch { }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob { public int cbData; public nint pbData; }

    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern bool CryptProtectData(ref DataBlob pDataIn, string? szDataDescr, nint pOptionalEntropy, nint pvReserved, nint pPromptStruct, int dwFlags, out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern bool CryptUnprotectData(ref DataBlob pDataIn, nint ppszDataDescr, nint pOptionalEntropy, nint pvReserved, nint pPromptStruct, int dwFlags, out DataBlob pDataOut);

    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint hMem);

    private static byte[] ProtectDpapi(byte[] data)
    {
        var input = new DataBlob { cbData = data.Length, pbData = Marshal.AllocHGlobal(data.Length) };
        try
        {
            Marshal.Copy(data, 0, input.pbData, data.Length);
            if (!CryptProtectData(ref input, "FreedomMasteringLicense", 0, 0, 0, 0, out var output))
                throw new InvalidOperationException("DPAPI Protect failed.");
            try { var res = new byte[output.cbData]; Marshal.Copy(output.pbData, res, 0, output.cbData); return res; }
            finally { LocalFree(output.pbData); }
        }
        finally { Marshal.FreeHGlobal(input.pbData); }
    }

    private static byte[] UnprotectDpapi(byte[] data)
    {
        var input = new DataBlob { cbData = data.Length, pbData = Marshal.AllocHGlobal(data.Length) };
        try
        {
            Marshal.Copy(data, 0, input.pbData, data.Length);
            if (!CryptUnprotectData(ref input, 0, 0, 0, 0, 0, out var output))
                throw new InvalidOperationException("DPAPI Unprotect failed.");
            try { var res = new byte[output.cbData]; Marshal.Copy(output.pbData, res, 0, output.cbData); return res; }
            finally { LocalFree(output.pbData); }
        }
        finally { Marshal.FreeHGlobal(input.pbData); }
    }
}
