namespace WinContainers.AI;

/// <summary>
/// Plain evidence about prior use of the In-App Assistant. The app gathers it
/// from persisted settings, chat history, and shell state.
/// </summary>
public sealed record AiAssistantEvidence(AiProviderConfig Provider, bool HasChatHistory, bool PanelWasOpen);

/// <summary>
/// The single policy answer the app uses for every AI surface: whether the
/// In-App Assistant is enabled, whether its entry point is available, whether
/// the panel should restore, and whether provider setup is required.
/// </summary>
public sealed record AiAssistantDecision(
    bool Enabled,
    bool EntryPointAvailable,
    bool ShouldRestorePanel,
    bool ProviderSetupRequired);

/// <summary>
/// Pure policy for the In-App Assistant. It takes plain values only and owns the
/// off-by-default decision, the one-time upgrade evidence check, and whether the
/// shipped provider defaults count as configured.
/// </summary>
public static class AiAssistantPolicy
{
    /// <summary>Alias of the canonical provider default, kept for policy callers and tests.</summary>
    public const string DefaultEndpoint = AiProviderConfig.DefaultEndpoint;

    /// <summary>Alias of the canonical provider default, kept for policy callers and tests.</summary>
    public const string DefaultModel = AiProviderConfig.DefaultModel;

    /// <summary>
    /// True when the user has evidence of prior use: a configured provider,
    /// non-empty chat history, or a panel left open from a previous session.
    /// </summary>
    public static bool HasPriorUse(AiAssistantEvidence evidence)
    {
        ArgumentNullException.ThrowIfNull(evidence);

        return IsProviderConfigured(evidence.Provider)
            || evidence.HasChatHistory
            || evidence.PanelWasOpen;
    }

    /// <summary>
    /// Resolves the effective enabled state. An explicit stored value always wins;
    /// an absent value falls back to evidence of prior use, and therefore to off.
    /// </summary>
    public static bool ResolveEnabled(bool? storedValue, AiAssistantEvidence evidence) =>
        storedValue ?? HasPriorUse(evidence);

    /// <summary>
    /// Resolves every shell-facing decision from one stored value and one evidence set.
    /// </summary>
    public static AiAssistantDecision Decide(bool? storedValue, AiAssistantEvidence evidence)
    {
        var enabled = ResolveEnabled(storedValue, evidence);

        return new AiAssistantDecision(
            Enabled: enabled,
            EntryPointAvailable: enabled,
            ShouldRestorePanel: enabled && evidence.PanelWasOpen,
            ProviderSetupRequired: enabled && !IsProviderConfigured(evidence.Provider));
    }

    /// <summary>
    /// The shipped default endpoint and model with no API key are not a configured
    /// provider. A key, a non-default endpoint or model, or the Ollama kind is.
    /// </summary>
    public static bool IsProviderConfigured(AiProviderConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        if (config.Kind == AiProviderKind.Ollama)
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(config.ApiKey))
        {
            return true;
        }

        return !EndpointMatchesDefault(config.Endpoint)
            || !ModelMatchesDefault(config.Model);
    }

    private static bool EndpointMatchesDefault(string? endpoint)
    {
        // Empty means the shipped default. Ignore one trailing slash so that
        // "https://api.openai.com/v1/" is the same endpoint as the default.
        var normalized = string.IsNullOrWhiteSpace(endpoint) ? DefaultEndpoint : endpoint.Trim();
        if (normalized.EndsWith('/'))
        {
            normalized = normalized[..^1];
        }

        return string.Equals(normalized, DefaultEndpoint, StringComparison.Ordinal);
    }

    private static bool ModelMatchesDefault(string? model)
    {
        var normalized = string.IsNullOrWhiteSpace(model) ? DefaultModel : model.Trim();
        return string.Equals(normalized, DefaultModel, StringComparison.Ordinal);
    }
}
