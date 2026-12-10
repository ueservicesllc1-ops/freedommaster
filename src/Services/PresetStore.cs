using System.IO;
using System.Text.Json;
using FreedomMastering.Audio;
using FreedomMastering.Audio.Dsp;

namespace FreedomMastering.App.Services;

public sealed record MasterPresetData(
    int SchemaVersion,
    string Name,
    string Profile,
    double TargetLufs,
    MasterManualOverrides MasterOverrides,
    MasterToneState MasterTone);

public static class PresetStore
{
    public static readonly string PresetsDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FreedomMastering", "presets");

    private static readonly JsonSerializerOptions Opts = new() { WriteIndented = true };

    public static void Save(string path, MasterPresetData preset)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? PresetsDir);
        File.WriteAllText(path, JsonSerializer.Serialize(preset, Opts));
    }

    public static MasterPresetData Load(string path)
        => JsonSerializer.Deserialize<MasterPresetData>(File.ReadAllText(path))
           ?? throw new InvalidDataException("El preset está vacío o corrupto.");
}
