namespace WinContainers.AI;

/// <summary>
/// The kind of model backend the AI assistant connects to.
/// </summary>
public enum AiProviderKind
{
    /// <summary>Any OpenAI-compatible REST endpoint (OpenAI, Azure OpenAI, local gateways).</summary>
    OpenAiCompatible = 0,

    /// <summary>A local Ollama server (its OpenAI-compatible endpoint is used).</summary>
    Ollama = 1,
}

/// <summary>
/// Configuration for connecting the AI assistant to a model backend.
/// </summary>
public sealed class AiProviderConfig
{
    /// <summary>The shipped default endpoint used when no endpoint is configured.</summary>
    public const string DefaultEndpoint = "https://api.openai.com/v1";

    /// <summary>The shipped default model used when no model is configured.</summary>
    public const string DefaultModel = "gpt-4o-mini";

    /// <summary>Which backend kind this configuration represents.</summary>
    public AiProviderKind Kind { get; set; } = AiProviderKind.OpenAiCompatible;

    /// <summary>Base endpoint including the /v1 path, e.g. https://api.openai.com/v1 or http://localhost:11434/v1.</summary>
    public string Endpoint { get; set; } = DefaultEndpoint;

    /// <summary>Model identifier, e.g. gpt-4o-mini or qwen2.5:3b.</summary>
    public string Model { get; set; } = DefaultModel;

    /// <summary>Optional API key. Not needed for local Ollama.</summary>
    public string? ApiKey { get; set; }

    /// <summary>
    /// When true, actions that can materially affect the host or container state
    /// (destructive removals, <c>exec_command</c>, <c>build_image</c>, and
    /// <c>run_container</c> with volumes) require explicit user confirmation.
    /// <c>deploy_compose_stack</c> always uses its own redacted review approval.
    /// </summary>
    public bool ConfirmDestructiveActions { get; set; } = true;
}
