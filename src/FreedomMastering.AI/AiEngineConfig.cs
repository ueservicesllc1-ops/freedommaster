namespace FreedomMastering.AI;

public enum AiProviderKind
{
    BuiltInOffline,
    OpenAI,
    Anthropic,
    Gemini,
    OpenAICompatible
}

public sealed record AiEngineConfig(
    AiProviderKind Provider = AiProviderKind.BuiltInOffline,
    string Model = "",
    string BaseUrl = "",
    int TimeoutSeconds = 30)
{
    public string DisplayLabel => Provider switch
    {
        AiProviderKind.BuiltInOffline => "● Offline Engine",
        AiProviderKind.OpenAI => $"● OpenAI ({(string.IsNullOrWhiteSpace(Model) ? "gpt-4o-mini" : Model)})",
        AiProviderKind.Anthropic => $"● Claude ({(string.IsNullOrWhiteSpace(Model) ? "sonnet" : Model)})",
        AiProviderKind.Gemini => $"● Gemini ({(string.IsNullOrWhiteSpace(Model) ? "2.5-flash" : Model)})",
        AiProviderKind.OpenAICompatible => $"● Local LLM",
        _ => "● Offline Engine",
    };

    public string EffectiveModel => string.IsNullOrWhiteSpace(Model)
        ? Provider switch
        {
            AiProviderKind.OpenAI => "gpt-4o-mini",
            AiProviderKind.Anthropic => "claude-3-5-sonnet-latest",
            AiProviderKind.Gemini => "gemini-2.5-flash",
            _ => "llama3.1",
        }
        : Model.Trim();
}
