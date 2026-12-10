using System.IO;
using System.Text.Json;
using FreedomMastering.Audio;
using FreedomMastering.Audio.Dsp;
using FreedomMastering.Audio.Plugins;

namespace FreedomMastering.App.Services;

public sealed record SessionStemData(
    string SourcePath,
    string Role,
    string Kind,
    double GainDb,
    double Pan,
    double Width,
    bool IsMuted,
    bool IsSolo,
    bool UseRealtimeStrip = false,
    VintageStripParams? VintageStrip = null);

public sealed record SessionFileData(
    int SchemaVersion,
    DateTimeOffset SavedAt,
    string Direction,
    string Profile,
    double TargetLufs,
    double EngineAmount,
    bool LoudnessMatch,
    string? ReferencePath,
    string EngineNotes,
    IReadOnlyList<SessionStemData> Stems,
    bool HasManualEq = false,
    MasterManualOverrides? MasterOverrides = null,
    MasterToneState? MasterTone = null,
    string CompareMode = "ORIG",
    string? LinkedSessionPath = null);

/// <summary>Versioned JSON persistence for .fmsession files (schema v2: full recall of all Master & channel plugins).</summary>
public static class SessionFile
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public static string AppStateDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FreedomMastering");

    public static string AutosavePath => Path.Combine(AppStateDir, "autosave.fmsession");
    public static string RecentSessionsPath => Path.Combine(AppStateDir, "recent_sessions.json");

    public static void Save(string path, SessionFileData data)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var temp = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(data, JsonOpts));
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            throw;
        }
    }

    public static SessionFileData Load(string path)
    {
        var data = JsonSerializer.Deserialize<SessionFileData>(File.ReadAllText(path))
            ?? throw new InvalidDataException("El archivo de sesión está vacío o corrupto.");
        if (data.SchemaVersion < 1)
            throw new InvalidDataException("Versión de esquema de sesión no válida.");
        return data;
    }

    public static List<string> LoadRecentSessions()
    {
        try
        {
            if (!File.Exists(RecentSessionsPath)) return [];
            var list = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(RecentSessionsPath)) ?? [];
            return list.Where(p => !string.IsNullOrWhiteSpace(p)).Take(10).ToList();
        }
        catch { return []; }
    }

    public static void AddRecentSession(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            var list = LoadRecentSessions();
            list.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            list.Insert(0, path);
            if (list.Count > 10) list.RemoveRange(10, list.Count - 10);
            Directory.CreateDirectory(AppStateDir);
            File.WriteAllText(RecentSessionsPath, JsonSerializer.Serialize(list, JsonOpts));
        }
        catch { }
    }

    public static void ClearRecentSessions()
    {
        try
        {
            Directory.CreateDirectory(AppStateDir);
            File.WriteAllText(RecentSessionsPath, "[]");
        }
        catch { }
    }
}
