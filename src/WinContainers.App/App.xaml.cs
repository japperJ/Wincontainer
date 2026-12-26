using Microsoft.Extensions.DependencyInjection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using WinContainers_App.Pages;
using WinContainers_App.Services;
using WinContainers_App.ViewModels;
using WinContainers.Core;
using WinContainers.Core.Logging;
using WinContainers.Core.Models;
using WinContainers.Core.Templates;
using WinContainers.Runtime;
using WinContainers.Runtime.Compose;
using WinContainers.Service.Host;
using WinContainers.AI;

namespace WinContainers_App;

public partial class App : Application
{
    public static IServiceProvider Services { get; private set; } = null!;
    public static DispatcherQueue? DispatcherQueue { get; private set; }

    private Window? _window;

    public App()
    {
        InitializeComponent();

        UnhandledException += OnUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            WriteDiagnosticLog($"AppDomain.UnhandledException: {args.ExceptionObject}");
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            WriteDiagnosticLog("ProcessExit (application exiting)");
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            WriteDiagnosticLog($"UnobservedTaskException: {args.Exception}");
            args.SetObserved();
        };

        var services = new ServiceCollection();

        services.AddLogging(builder =>
        {
            builder.AddDebug();
            builder.SetMinimumLevel(Microsoft.Extensions.Logging.LogLevel.Debug);
        });

        services.AddSingleton<IOutputService>(_ => OutputService.Instance);
        services.AddSingleton<AppSettingsService>();
        services.AddSingleton<UpgradeStateService>();
        services.AddSingleton<StorageUsageService>();
        services.AddSingleton<INavigationService, NavigationService>();
        services.AddSingleton<IDialogService>(sp =>
            new DialogService(() => (_window as MainWindow)?.Content?.XamlRoot));

        services.AddHttpClient("WslcApi", (sp, client) =>
        {
            client.Timeout = HttpClientTimeouts.ServiceTimeout;
        }).ConfigurePrimaryHttpMessageHandler(CreateServiceHttpHandler);

        services.AddHttpClient("WslcUpdate", (sp, client) =>
        {
            client.Timeout = HttpClientTimeouts.UpdateTimeout;
        });

        services.AddSingleton<IWslcServiceClient>(sp =>
        {
            var factory = sp.GetRequiredService<IHttpClientFactory>();
            var httpClient = factory.CreateClient("WslcApi");
            return new WslcServiceClient(httpClient, ServiceEndpointResolver.Resolve(), sp.GetRequiredService<IOutputService>());
        });

        // One Log Session per Log Source, shared by the in-app Logs tab and detached windows.
        services.AddSingleton<LogSourceDisplayNames>();
        services.AddSingleton<ContainerLogStreamSource>();
        services.AddSingleton<LogSessionRegistry>(sp =>
            new LogSessionRegistry(sp.GetRequiredService<ContainerLogStreamSource>()));
        services.AddSingleton<LogWindowTracker>();
        services.AddSingleton<LogWindowManager>();
        services.AddSingleton<TemplateCatalogService>(sp =>
        {
            var output = sp.GetRequiredService<IOutputService>();
            var settings = sp.GetRequiredService<AppSettingsService>().Load();
            return new TemplateCatalogService(new TemplateCatalog(CreateTemplateCatalogOptions(settings, output)));
        });
        services.AddSingleton<WslcUpdateService>(sp =>
        {
            var factory = sp.GetRequiredService<IHttpClientFactory>();
            var httpClient = factory.CreateClient("WslcUpdate");
            return new WslcUpdateService(httpClient);
        });

        // AI assistant: the agent drives wslc.exe in-process through the same
        // IWslcDriver interface the MCP tools wrap.
        services.AddSingleton<IWslcDriver>(_ => new WslcDriver());
        services.AddSingleton<ImageBuildService>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ComposeProjectStore>(_ => new ComposeProjectStore(
            ComposeProjectStore.DefaultStorageDirectory,
            new DpapiContainerConfigProtector()));
        services.AddSingleton<IComposeReviewStore>(sp =>
            new ComposeReviewStore(sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IComposeProjectService, ComposeProjectService>();
        services.AddSingleton<IChatClientFactory, OpenAiCompatibleChatClientFactory>();
        services.AddSingleton<ChatHistoryStore>();
        services.AddSingleton<AiChatService>();

        services.AddTransient<ShellViewModel>();
        services.AddTransient<DashboardViewModel>();
        services.AddSingleton<ContainersViewModel>();
        services.AddTransient<ContainerDetailViewModel>();
        services.AddTransient<ImagesViewModel>();
        services.AddTransient<SettingsViewModel>();
        services.AddTransient<TerminalViewModel>();
        services.AddSingleton<AiViewModel>();
        services.AddSingleton<QuickActionsViewModel>();
        services.AddSingleton<StacksViewModel>();
        services.AddTransient<OverviewViewModel>();
        services.AddTransient<OnboardingViewModel>();

        Services = services.BuildServiceProvider();
    }

    private static HttpClientHandler CreateServiceHttpHandler()
    {
        var handler = new HttpClientHandler();
        var certificatePath = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_CERT_PATH");
        if (string.IsNullOrWhiteSpace(certificatePath) || !File.Exists(certificatePath))
        {
            return handler;
        }

        try
        {
            var certificatePassword = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_CERT_PASSWORD");
            using var expected = X509CertificateLoader.LoadPkcs12FromFile(certificatePath, certificatePassword);
            var expectedHash = SHA256.HashData(expected.RawData);
            handler.ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                certificate is not null
                && CryptographicOperations.FixedTimeEquals(SHA256.HashData(certificate.RawData), expectedHash);
        }
        catch (Exception)
        {
            // Invalid certificate configuration is reported by ServiceHost; leave default validation.
        }

        return handler;
    }

    public Window? GetMainWindow() => _window;

    private static TemplateCatalogOptions CreateTemplateCatalogOptions(AppSettings settings, IOutputService output) =>
        new()
        {
            ExtraSources = settings.TemplateCatalogSources.Select(source => source.ToCatalogSource()).ToList(),
            Log = (message, level) => output.Write(message, level switch
            {
                TemplateCatalogLogLevel.Warning => WinContainers_App.Services.LogLevel.Warning,
                TemplateCatalogLogLevel.Error => WinContainers_App.Services.LogLevel.Error,
                _ => WinContainers_App.Services.LogLevel.Info,
            }),
        };

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        DispatcherQueue = DispatcherQueue.GetForCurrentThread();

        // Apply the persisted API port before the service host or service client
        // resolve their endpoint, without overriding an explicit environment value.
        var settingsService = Services.GetRequiredService<AppSettingsService>();
        var startupSettings = settingsService.Load();
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT"))
            && !string.IsNullOrWhiteSpace(startupSettings.ApiPort))
        {
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", startupSettings.ApiPort);
        }

        // Resolve the off-by-default In-App Assistant setting before MainWindow loads
        // settings and before any background save can race the migration write.
        MigrateAiEnabledSetting(settingsService, Services.GetRequiredService<ChatHistoryStore>());

        _ = Task.Run(async () =>
        {
            try
            {
                var settings = settingsService.Load();
                if (settings.LastUpdateCheckUtc is null ||
                    DateTimeOffset.UtcNow - settings.LastUpdateCheckUtc.Value >= TimeSpan.FromHours(24))
                {
                    await UpdateService.CheckForUpdatesAsync(settings.UpdateChannel);

                    // Re-read before saving so this background task cannot write
                    // back the snapshot it loaded before awaiting the network.
                    var latest = settingsService.Load();
                    latest.LastUpdateCheckUtc = DateTimeOffset.UtcNow;
                    settingsService.Save(latest);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Automatic update check failed: {ex.Message}");
            }
        });

        _ = Task.Run(() =>
        {
            try
            {
                var settings = settingsService.Load();

                OutputService.Instance.ApiLoggingEnabled = settings.ApiLoggingEnabled;
                OutputService.Instance.RemoteApiLoggingEnabled = settings.RemoteApiLoggingEnabled;
                OutputService.Instance.McpEnabled = settings.McpEnabled;
                OutputService.Instance.McpLoggingEnabled = settings.McpLoggingEnabled;
                OutputService.Instance.AllowRemoteApiAccess = settings.AllowRemoteApiAccess;
                WinContainers.Service.Mcp.McpDestructiveConfirmationPolicy.SetEnabled(settings.McpDestructiveConfirmationEnabled);

                // Env-var overrides for test/automation deployments. Applied at startup only;
                // the Settings toggles remain the live source of truth.
                if (EnvironmentBooleanParser.TryParse(
                        Environment.GetEnvironmentVariable("WINCONTAINERS_MCP_ENABLED"), out var mcpEnabled))
                {
                    OutputService.Instance.McpEnabled = mcpEnabled;
                }

                if (EnvironmentBooleanParser.TryParse(
                        Environment.GetEnvironmentVariable("WINCONTAINERS_ALLOW_REMOTE_API"), out var allowRemoteApi))
                {
                    OutputService.Instance.AllowRemoteApiAccess = allowRemoteApi;
                }

                if (EnvironmentBooleanParser.TryParse(
                        Environment.GetEnvironmentVariable("WINCONTAINERS_MCP_DESTRUCTIVE_CONFIRMATION_ENABLED"), out var mcpDestructiveConfirmation))
                {
                    WinContainers.Service.Mcp.McpDestructiveConfirmationPolicy.SetEnabled(mcpDestructiveConfirmation);
                }

                if (!string.IsNullOrWhiteSpace(settings.ApiToken))
                {
                    ServiceEndpointResolver.SetToken(settings.ApiToken);
                }

                ServiceHost.Build(
                    [],
                    OutputService.Instance,
                    driverOverride: Services.GetRequiredService<IWslcDriver>(),
                    templateCatalogOptions: CreateTemplateCatalogOptions(settings, OutputService.Instance),
                    composeProjectStore: Services.GetRequiredService<ComposeProjectStore>(),
                    timeProvider: Services.GetRequiredService<TimeProvider>(),
                    composeReviewStore: Services.GetRequiredService<IComposeReviewStore>(),
                    composeProjectService: Services.GetRequiredService<IComposeProjectService>()).Run();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"ServiceHost failed: {ex}");
            }
        });

        if (OnboardingViewModel.IsFirstRun())
        {
            _window = new MainWindow();
            _window.Activate();
            if (_window is MainWindow mainWnd)
            {
                mainWnd.NavigateToPage(typeof(OnboardingPage));
            }
        }
        else
        {
            _window = new MainWindow();
            _window.Activate();
        }

    }

    /// <summary>
    /// One-time upgrade migration for the In-App Assistant. An absent AiEnabled is
    /// resolved from evidence of prior use; an explicit true or false is never changed.
    /// The resolved value is written immediately, and a disabled assistant also clears
    /// a stale panel-open flag so it cannot spring back when enabled later.
    /// </summary>
    private static void MigrateAiEnabledSetting(
        AppSettingsService settingsService,
        ChatHistoryStore chatHistory)
    {
        var settings = settingsService.Load();
        if (settings.AiEnabled is not null)
        {
            return;
        }

        var evidence = AiChatService.ToEvidence(settings, chatHistory);

        var enabled = AiAssistantPolicy.ResolveEnabled(null, evidence);
        settings.AiEnabled = enabled;
        if (!enabled)
        {
            settings.ShowAiPanel = false;
        }

        settingsService.Save(settings);
    }

    private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        try
        {
            System.Diagnostics.Debug.WriteLine($"UnhandledException: {e.Exception}");
            WriteDiagnosticLog($"UnhandledException: {e.Exception}");
            OutputService.Instance?.Write($"UnhandledException: {e.Exception}", WinContainers_App.Services.LogLevel.Error);
        }
        catch (Exception logEx)
        {
            System.Diagnostics.Debug.WriteLine($"UnhandledException logging failed: {logEx}");
        }
        e.Handled = true;
    }

    internal static void WriteDiagnosticLog(string message)
    {
        try
        {
            var directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WinContainers");
            Directory.CreateDirectory(directory);
            File.AppendAllText(
                Path.Combine(directory, "crash.log"),
                $"[{DateTimeOffset.Now:O}] {message}{Environment.NewLine}");
        }
        catch (Exception logEx)
        {
            System.Diagnostics.Debug.WriteLine($"Crash log write failed: {logEx}");
        }
    }
}
