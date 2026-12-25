using System.Text;
using Microsoft.Extensions.AI;
using WinContainers.AI;
using WinContainers.Runtime;
using WinContainers.Runtime.Compose;

namespace WinContainers_App.Services;

/// <summary>
/// Builds the AI agent for the chat page from the persisted settings and
/// provides the Ollama setup flow. The agent talks to the runtime through
/// <see cref="IWslcDriver"/> directly, the same layer the MCP tools use.
/// </summary>
public sealed class AiChatService
{
    /// <summary>Default model pulled on one-click Ollama install.</summary>
    public const string DefaultOllamaModel = "qwen2.5:3b";

    private readonly AppSettingsService _settingsService;
    private readonly IChatClientFactory _clientFactory;
    private readonly IWslcDriver _driver;
    private readonly IComposeProjectService? _composeProjectService;
    private readonly ImageBuildService _imageBuildService;

    public AiChatService(
        AppSettingsService settingsService,
        IChatClientFactory clientFactory,
        IWslcDriver driver,
        ImageBuildService imageBuildService,
        IComposeProjectService? composeProjectService = null)
    {
        _settingsService = settingsService;
        _clientFactory = clientFactory;
        _driver = driver;
        _composeProjectService = composeProjectService;
        _imageBuildService = imageBuildService ?? throw new ArgumentNullException(nameof(imageBuildService));
    }

    /// <summary>Where generated compose files are saved.</summary>
    public string ComposeDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "WinContainers", "compose");

    public AiProviderConfig LoadConfig() => ToProviderConfig(_settingsService.Load());

    /// <summary>
    /// The one mapping from persisted settings to a provider configuration. Startup
    /// migration and the shell's policy decision use it too, so blank values and
    /// provider-kind parsing behave the same everywhere.
    /// </summary>
    public static AiProviderConfig ToProviderConfig(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        return new AiProviderConfig
        {
            Kind = Enum.TryParse<AiProviderKind>(settings.AiProviderKind, ignoreCase: true, out var kind)
                ? kind
                : AiProviderKind.OpenAiCompatible,
            Endpoint = string.IsNullOrWhiteSpace(settings.AiEndpoint)
                ? AiProviderConfig.DefaultEndpoint
                : settings.AiEndpoint,
            Model = string.IsNullOrWhiteSpace(settings.AiModel)
                ? AiProviderConfig.DefaultModel
                : settings.AiModel,
            ApiKey = settings.AiApiKey,
            ConfirmDestructiveActions = settings.AiConfirmDestructiveActions,
        };
    }

    /// <summary>
    /// The one evidence set for the assistant policy: the persisted provider,
    /// whether chat history exists, and whether the panel was left open.
    /// </summary>
    public static AiAssistantEvidence ToEvidence(AppSettings settings, ChatHistoryStore chatHistory)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(chatHistory);

        // History is only evidence when the stored value is absent. An explicit
        // true or false wins, so avoid reading and deserializing a potentially
        // large conversation on every shell settings notification or navigation.
        var hasChatHistory = settings.AiEnabled is null && chatHistory.Load().Count > 0;

        return new AiAssistantEvidence(
            ToProviderConfig(settings),
            hasChatHistory,
            settings.ShowAiPanel);
    }

    public void SaveConfig(AiProviderConfig config)
    {
        var settings = _settingsService.Load();
        settings.AiProviderKind = config.Kind.ToString();
        settings.AiEndpoint = config.Endpoint;
        settings.AiModel = config.Model;
        settings.AiApiKey = config.ApiKey;
        settings.AiConfirmDestructiveActions = config.ConfirmDestructiveActions;
        _settingsService.Save(settings);
    }

    public ContainerAgent CreateAgent(IAgentObserver observer)
    {
        ArgumentNullException.ThrowIfNull(observer);

        var config = LoadConfig();
        var client = _clientFactory.Create(config);
        var compose = new ComposeFileSaver(ComposeDirectory);
        var registry = new AgentToolRegistry(_driver, compose, _composeProjectService, _imageBuildService);
        var snapshotBuilder = new ContainerSnapshotBuilder(_driver);

        return new ContainerAgent(client, registry, observer, snapshotBuilder.BuildAsync, config.ConfirmDestructiveActions);
    }

    public Task<bool> IsOllamaRunningAsync(CancellationToken ct = default) => OllamaProbe.IsRunningAsync(ct);

    /// <summary>
    /// Installs the Ollama container (image pull + detached run with a
    /// persistent volume) and pulls the default model into it.
    /// </summary>
    public async Task<string> InstallOllamaAsync(CancellationToken ct)
    {
        var sb = new StringBuilder();

        sb.AppendLine(await _driver.PullImageAsync("ollama/ollama", ct));
        var portConversion = PortBindingConverter.ConvertLocalOnly(new[] { "11434:11434" });
        sb.AppendLine(await _driver.RunContainerAsync(
            "ollama/ollama",
            name: "ollama",
            ports: portConversion.Bindings,
            volumes: new[] { "ollama-data:/root/.ollama" },
            ct: ct));

        sb.AppendLine(await _driver.ExecCommandAsync("ollama", $"ollama pull {DefaultOllamaModel}", ct));
        return sb.ToString().Trim();
    }
}
