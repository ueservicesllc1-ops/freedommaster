using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace FreedomMastering.AI;

public sealed record StemMeasurementSummary(
    string StemName,
    string Role,
    double IntegratedLufs,
    double CrestFactorDb,
    double StereoCorrelation,
    IReadOnlyList<(string Band, double Db)> Bands);

public sealed record MixAnalysisPromptContext(
    string Profile,
    double TargetLufs,
    string Direction,
    double RawMixLufs,
    double RawMixCrestDb,
    double RawMixCorrelation,
    IReadOnlyList<StemMeasurementSummary> Stems);

/// <summary>
/// BYO-key LLM mixing & mastering planner. Sends ONLY compact text measurement summaries (never audio),
/// validates strict JSON output, and throws on error/timeout so the UI never silently switches engines.
/// </summary>
public static class LlmAudioPlanner
{
    private const string SystemPrompt =
        """
        You are a senior mixing and mastering engineer. You receive ONLY numeric audio measurements of stems and a raw mix.
        Return ONLY valid JSON (no markdown fences) matching this exact schema:
        {
          "summary": "2-sentence plain-language engineering rationale citing the measured numbers",
          "stems": [
            { "stemName": "exact name", "gainDeltaDb": -6..6, "panOffset": -0.35..0.35, "presenceDeltaDb": -3..3, "lowMidCutDeltaDb": -3..3, "reverbScale": 0..2, "reason": "short reason" }
          ],
          "master": {
            "lowShelfDeltaDb": -3..3, "midMudDeltaDb": -2.5..2.5, "highShelfDeltaDb": -3..3, "sideAirDeltaDb": -2.5..2.5, "widthScale": 0.85..1.25, "reason": "short reason"
          }
        }
        Be conservative and musical. Only recommend moves justified by the measurements and user direction.
        """;

    public static async Task<LlmMixGuidance> RequestGuidanceAsync(
        AiEngineConfig config,
        string apiKey,
        MixAnalysisPromptContext context,
        CancellationToken ct = default)
    {
        if (config.Provider == AiProviderKind.BuiltInOffline)
            throw new InvalidOperationException("El motor está configurado en modo offline.");
        if (config.Provider != AiProviderKind.OpenAICompatible && string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException($"Falta la API key para {config.Provider}. Configúrala en File → AI Engine Settings.");

        var userPrompt = BuildUserPrompt(context);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(Math.Clamp(config.TimeoutSeconds, 5, 120)) };

        var rawText = config.Provider switch
        {
            AiProviderKind.OpenAI => await CallOpenAiCompatibleAsync(http, "https://api.openai.com/v1/chat/completions", config.EffectiveModel, apiKey, userPrompt, ct),
            AiProviderKind.OpenAICompatible => await CallOpenAiCompatibleAsync(http, NormalizeOpenAiUrl(config.BaseUrl), config.EffectiveModel, apiKey, userPrompt, ct),
            AiProviderKind.Anthropic => await CallAnthropicAsync(http, config.EffectiveModel, apiKey, userPrompt, ct),
            AiProviderKind.Gemini => await CallGeminiAsync(http, config.EffectiveModel, apiKey, userPrompt, ct),
            _ => throw new NotSupportedException($"Proveedor no soportado: {config.Provider}"),
        };

        return LlmGuidanceParser.ParseAndValidate(rawText, config.Provider.ToString(), config.EffectiveModel);
    }

    public static async Task<string> TestConnectionAsync(AiEngineConfig config, string apiKey, CancellationToken ct = default)
    {
        var dummy = new MixAnalysisPromptContext(
            "Balanced", -14, "clean and balanced", -19.5, 12.0, 0.75,
            [new StemMeasurementSummary("Drums", "Drums", -18.0, 15.0, 0.90, [("Low", -6), ("Mid", -12), ("High", -15)])]);
        var res = await RequestGuidanceAsync(config, apiKey, dummy, ct);
        return $"Conexión OK ({res.Provider} / {res.Model}): {res.Summary}";
    }

    private static string BuildUserPrompt(MixAnalysisPromptContext c)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Profile: {c.Profile}");
        sb.AppendLine($"Target Loudness: {c.TargetLufs:0.0} LUFS");
        sb.AppendLine($"Creative Direction: {(string.IsNullOrWhiteSpace(c.Direction) ? "(none)" : c.Direction.Trim())}");
        sb.AppendLine($"Raw Mix: {c.RawMixLufs:0.1} LUFS, Crest {c.RawMixCrestDb:0.1} dB, Stereo Corr {c.RawMixCorrelation:0.00}");
        sb.AppendLine("Stems:");
        foreach (var s in c.Stems)
        {
            var bands = string.Join(", ", s.Bands.Select(b => $"{b.Band}:{b.Db:0}"));
            sb.AppendLine($"- {s.StemName} [{s.Role}]: {s.IntegratedLufs:0.1} LUFS, Crest {s.CrestFactorDb:0.1} dB, Corr {s.StereoCorrelation:0.00}, Bands(dB)=[{bands}]");
        }
        return sb.ToString();
    }

    private static string NormalizeOpenAiUrl(string baseUrl)
    {
        var u = string.IsNullOrWhiteSpace(baseUrl) ? "http://localhost:11434/v1/chat/completions" : baseUrl.Trim().TrimEnd('/');
        return u.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase) ? u : u + "/v1/chat/completions";
    }

    private static async Task<string> CallOpenAiCompatibleAsync(HttpClient http, string url, string model, string apiKey, string prompt, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        if (!string.IsNullOrWhiteSpace(apiKey))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());

        var payload = new
        {
            model,
            temperature = 0.2,
            messages = new[]
            {
                new { role = "system", content = SystemPrompt },
                new { role = "user", content = prompt },
            },
        };
        req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        using var resp = await http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)resp.StatusCode}: {Truncate(body, 200)}");

        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "";
    }

    private static async Task<string> CallAnthropicAsync(HttpClient http, string model, string apiKey, string prompt, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.anthropic.com/v1/messages");
        req.Headers.Add("x-api-key", apiKey.Trim());
        req.Headers.Add("anthropic-version", "2023-06-01");

        var payload = new
        {
            model,
            max_tokens = 1024,
            temperature = 0.2,
            system = SystemPrompt,
            messages = new[] { new { role = "user", content = prompt } },
        };
        req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        using var resp = await http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)resp.StatusCode}: {Truncate(body, 200)}");

        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("content")[0].GetProperty("text").GetString() ?? "";
    }

    private static async Task<string> CallGeminiAsync(HttpClient http, string model, string apiKey, string prompt, CancellationToken ct)
    {
        var url = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:generateContent?key={Uri.EscapeDataString(apiKey.Trim())}";
        var payload = new
        {
            systemInstruction = new { parts = new[] { new { text = SystemPrompt } } },
            contents = new[] { new { parts = new[] { new { text = prompt } } } },
            generationConfig = new { temperature = 0.2, responseMimeType = "application/json" },
        };
        using var resp = await http.PostAsync(url, new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"), ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)resp.StatusCode}: {Truncate(body, 200)}");

        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts")[0].GetProperty("text").GetString() ?? "";
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}
