using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using FreedomMastering.AI;

namespace FreedomMastering.App.Services;

/// <summary>
/// Persists AI engine configuration and encrypts the user's BYO API key at rest using Windows DPAPI
/// (CryptProtectData, scoped to the current Windows user — never stored in plaintext).
/// </summary>
public static class AiSettingsStore
{
    private static readonly string AppDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FreedomMastering");
    private static readonly string ConfigPath = Path.Combine(AppDir, "ai_engine.json");
    private static readonly string KeyPath = Path.Combine(AppDir, "ai_key.dpapi");

    public static AiEngineConfig LoadConfig()
    {
        try
        {
            if (!File.Exists(ConfigPath)) return new AiEngineConfig();
            return JsonSerializer.Deserialize<AiEngineConfig>(File.ReadAllText(ConfigPath)) ?? new AiEngineConfig();
        }
        catch { return new AiEngineConfig(); }
    }

    public static void SaveConfig(AiEngineConfig config)
    {
        Directory.CreateDirectory(AppDir);
        File.WriteAllText(ConfigPath, JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true }));
    }

    public static string LoadApiKey()
    {
        try
        {
            if (!File.Exists(KeyPath)) return "";
            var encrypted = File.ReadAllBytes(KeyPath);
            var plain = Unprotect(encrypted);
            return Encoding.UTF8.GetString(plain);
        }
        catch { return ""; }
    }

    public static void SaveApiKey(string apiKey)
    {
        Directory.CreateDirectory(AppDir);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            if (File.Exists(KeyPath)) File.Delete(KeyPath);
            return;
        }
        var encrypted = Protect(Encoding.UTF8.GetBytes(apiKey.Trim()));
        File.WriteAllBytes(KeyPath, encrypted);
    }

    // ---- Native Windows DPAPI (crypt32.dll) ----
    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob { public int Size; public IntPtr Data; }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref DataBlob dataIn, string? descr, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out DataBlob dataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(ref DataBlob dataIn, IntPtr descr, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out DataBlob dataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private static byte[] Protect(byte[] plain)
    {
        var inBlob = ToBlob(plain);
        try
        {
            if (!CryptProtectData(ref inBlob, "FreedomMastering API Key", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out var outBlob))
                throw new InvalidOperationException($"DPAPI Protect failed ({Marshal.GetLastWin32Error()}).");
            return FromBlobAndFree(outBlob);
        }
        finally { Marshal.FreeHGlobal(inBlob.Data); }
    }

    private static byte[] Unprotect(byte[] encrypted)
    {
        var inBlob = ToBlob(encrypted);
        try
        {
            if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out var outBlob))
                throw new InvalidOperationException($"DPAPI Unprotect failed ({Marshal.GetLastWin32Error()}).");
            return FromBlobAndFree(outBlob);
        }
        finally { Marshal.FreeHGlobal(inBlob.Data); }
    }

    private static DataBlob ToBlob(byte[] bytes)
    {
        var ptr = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, ptr, bytes.Length);
        return new DataBlob { Size = bytes.Length, Data = ptr };
    }

    private static byte[] FromBlobAndFree(DataBlob blob)
    {
        try
        {
            var result = new byte[blob.Size];
            Marshal.Copy(blob.Data, result, 0, blob.Size);
            return result;
        }
        finally { LocalFree(blob.Data); }
    }
}
