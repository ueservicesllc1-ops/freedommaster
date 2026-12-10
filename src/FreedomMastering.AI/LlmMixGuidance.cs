using System.Text.Json;

namespace FreedomMastering.AI;

public sealed record LlmStemGuidance(
    string StemName,
    double GainDeltaDb,
    double PanOffset,
    double PresenceDeltaDb,
    double LowMidCutDeltaDb,
    double ReverbScale,
    string Reason);

public sealed record LlmMasterGuidance(
    double LowShelfDeltaDb,
    double MidMudDeltaDb,
    double HighShelfDeltaDb,
    double SideAirDeltaDb,
    double WidthScale,
    string Reason);

public sealed record LlmMixGuidance(
    int SchemaVersion,
    string Provider,
    string Model,
    string Summary,
    IReadOnlyList<LlmStemGuidance> Stems,
    LlmMasterGuidance Master);

/// <summary>Strictly parses and clamps LLM JSON responses so no runaway gain or malformed output can reach the DSP.</summary>
public static class LlmGuidanceParser
{
    public static LlmMixGuidance ParseAndValidate(string rawText, string provider, string model)
    {
        if (string.IsNullOrWhiteSpace(rawText))
            throw new FormatException("El proveedor IA devolvió una respuesta vacía.");

        var json = ExtractJsonObject(rawText);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new FormatException("La respuesta IA no es un objeto JSON válido.");

        var summary = GetString(root, "summary", "Plan IA validado.");
        var stems = new List<LlmStemGuidance>();
        if (root.TryGetProperty("stems", out var stemsEl) && stemsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in stemsEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var name = GetString(item, "stemName", "");
                if (string.IsNullOrWhiteSpace(name)) continue;
                stems.Add(new LlmStemGuidance(
                    StemName: name,
                    GainDeltaDb: Math.Clamp(GetDouble(item, "gainDeltaDb", 0), -6.0, 6.0),
                    PanOffset: Math.Clamp(GetDouble(item, "panOffset", 0), -0.35, 0.35),
                    PresenceDeltaDb: Math.Clamp(GetDouble(item, "presenceDeltaDb", 0), -3.0, 3.0),
                    LowMidCutDeltaDb: Math.Clamp(GetDouble(item, "lowMidCutDeltaDb", 0), -3.0, 3.0),
                    ReverbScale: Math.Clamp(GetDouble(item, "reverbScale", 1.0), 0.0, 2.0),
                    Reason: GetString(item, "reason", "")));
            }
        }

        var master = new LlmMasterGuidance(0, 0, 0, 0, 1.0, "");
        if (root.TryGetProperty("master", out var mEl) && mEl.ValueKind == JsonValueKind.Object)
        {
            master = new LlmMasterGuidance(
                LowShelfDeltaDb: Math.Clamp(GetDouble(mEl, "lowShelfDeltaDb", 0), -3.0, 3.0),
                MidMudDeltaDb: Math.Clamp(GetDouble(mEl, "midMudDeltaDb", 0), -2.5, 2.5),
                HighShelfDeltaDb: Math.Clamp(GetDouble(mEl, "highShelfDeltaDb", 0), -3.0, 3.0),
                SideAirDeltaDb: Math.Clamp(GetDouble(mEl, "sideAirDeltaDb", 0), -2.5, 2.5),
                WidthScale: Math.Clamp(GetDouble(mEl, "widthScale", 1.0), 0.85, 1.25),
                Reason: GetString(mEl, "reason", ""));
        }

        return new LlmMixGuidance(1, provider, model, summary, stems, master);
    }

    private static string ExtractJsonObject(string text)
    {
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start)
            throw new FormatException("No se encontró un bloque JSON en la respuesta del modelo IA.");
        return text[start..(end + 1)];
    }

    private static string GetString(JsonElement el, string prop, string fallback)
        => el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? fallback : fallback;

    private static double GetDouble(JsonElement el, string prop, double fallback)
        => el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d) ? d : fallback;
}
