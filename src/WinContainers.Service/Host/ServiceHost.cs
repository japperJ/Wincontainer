using System.ComponentModel;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.HostFiltering;
using ModelContextProtocol.Extensions.Skills;
using WinContainers.Core;
using WinContainers.Core.Compose;
using WinContainers.Core.Models;
using WinContainers.Core.Templates;
using WinContainers.Runtime;
using WinContainers.Runtime.Compose;
using WinContainers.Service.Templates;

namespace WinContainers.Service.Host;

public static class ServiceHost
{
    private const long MaxImageLoadRequestBodyBytes = 768L * 1024 * 1024;

    public static WebApplication Build(
        string[] args,
        IApiRequestLogger? requestLogger = null,
        IWslcDriver? driverOverride = null,
        TemplateCatalogOptions? templateCatalogOptions = null,
        ContainerConfigFileStore? containerConfigStore = null,
        IContainerLogStreamer? logStreamerOverride = null,
        ComposeProjectStore? composeProjectStore = null,
        TimeProvider? timeProvider = null,
        IComposeReviewStore? composeReviewStore = null,
        IComposeProjectService? composeProjectService = null,
        IOutputLog? outputLog = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        var skillsDirectory = WinContainers.Service.Mcp.WincontainerSkillCatalog.ValidateAndResolve(
            AppContext.BaseDirectory);

        var port = int.Parse(ServiceEndpointResolver.ResolveServicePort());
        var listenHost = ServiceEndpointResolver.ResolveServiceHost();
        var isLoopbackListener = BearerTokenValidator.IsLoopbackListenHost(listenHost);
        X509Certificate2? serviceCertificate = null;

        if (!isLoopbackListener)
        {
            if (string.IsNullOrWhiteSpace(ServiceEndpointResolver.ResolveToken()))
            {
                throw new InvalidOperationException(
                    "Remote service listeners require WINCONTAINERS_SERVICE_TOKEN and WINCONTAINERS_SERVICE_CERT_PATH. Plaintext remote HTTP is not supported.");
            }

            var certificatePath = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_CERT_PATH");
            if (string.IsNullOrWhiteSpace(certificatePath))
            {
                throw new InvalidOperationException(
                    "Remote service listeners require WINCONTAINERS_SERVICE_CERT_PATH. Plaintext remote HTTP is not supported.");
            }

            var certificatePassword = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_CERT_PASSWORD");
            try
            {
                serviceCertificate = X509CertificateLoader.LoadPkcs12FromFile(certificatePath, certificatePassword);
            }
            catch (Exception ex) when (ex is CryptographicException or IOException)
            {
                throw new InvalidOperationException(
                    $"Unable to load WINCONTAINERS_SERVICE_CERT_PATH '{certificatePath}'. Configure a readable PKCS#12 certificate.", ex);
            }
        }

        builder.WebHost.UseKestrel(options =>
        {
            void ConfigureListen(Microsoft.AspNetCore.Server.Kestrel.Core.ListenOptions listenOptions)
            {
                if (serviceCertificate is not null)
                {
                    listenOptions.UseHttps(serviceCertificate);
                }
            }

            if (string.IsNullOrWhiteSpace(listenHost))
            {
                options.ListenLocalhost(port, ConfigureListen);
            }
            else if (string.Equals(listenHost, "0.0.0.0", StringComparison.OrdinalIgnoreCase)
                || string.Equals(listenHost, "::", StringComparison.OrdinalIgnoreCase)
                || string.Equals(listenHost, "[::]", StringComparison.OrdinalIgnoreCase))
            {
                options.ListenAnyIP(port, ConfigureListen);
            }
            else if (string.Equals(listenHost, "localhost", StringComparison.OrdinalIgnoreCase)
                || string.Equals(listenHost, "loopback", StringComparison.OrdinalIgnoreCase))
            {
                options.ListenLocalhost(port, ConfigureListen);
            }
            else if (IPAddress.TryParse(listenHost, out var address))
            {
                options.Listen(address, port, ConfigureListen);
            }
            else
            {
                throw new InvalidOperationException($"Unsupported WINCONTAINERS_SERVICE_HOST '{listenHost}'. Use a valid IP address, 'localhost', or leave it unset.");
            }

            options.Limits.MaxRequestBodySize = MaxImageLoadRequestBodyBytes;
        });
        // Custom middleware validates Host/Origin for API and MCP; keep the generic
        // host filter permissive so explicitly configured remote listeners can work.
        builder.Services.PostConfigure<HostFilteringOptions>(options => options.AllowedHosts = ["*"]);

        var configuredDriver = driverOverride ?? new WslcDriver();
        builder.Services.AddSingleton<IWslcDriver>(configuredDriver);
        builder.Services.AddSingleton<IContainerLogStreamer>(_ =>
            logStreamerOverride
            ?? (configuredDriver as IContainerLogStreamer)
            ?? throw new InvalidOperationException(
                "The configured IWslcDriver does not support log streaming. Supply an IContainerLogStreamer override."));
        builder.Services.AddSingleton<ContainerAccessService>();
        builder.Services.AddSingleton<ImageUploadStore>();
        builder.Services.AddSingleton<ImageBuildService>();
        builder.Services.AddWincontainerTemplateCatalog(templateCatalogOptions);
        builder.Services.AddSingleton(timeProvider ?? TimeProvider.System);
        builder.Services.AddSingleton<ITemplateInstallPreviewStore, TemplateInstallPreviewStore>();
        builder.Services.AddSingleton<ITemplateInstallConflictProbe, TemplateInstallConflictProbe>();
        builder.Services.AddSingleton<ITemplateReadinessProbe>(provider => new TemplateReadinessProbe(
            provider.GetRequiredService<IWslcDriver>(),
            new LoopbackReadinessTransport(),
            new TaskDelayReadinessScheduler(provider.GetRequiredService<TimeProvider>()),
            provider.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(containerConfigStore ?? new ContainerConfigFileStore(
            ContainerConfigStore.StorageDir,
            new DpapiContainerConfigProtector()));
        builder.Services.AddSingleton<ITemplateInstallProvenanceStore>(provider => new TemplateInstallProvenanceStore(
            provider.GetRequiredService<ContainerConfigFileStore>().StorageDirectory));
        builder.Services.AddSingleton<TemplateInstallationService>();
        builder.Services.AddSingleton(composeProjectStore ?? new ComposeProjectStore(
            ComposeProjectStore.DefaultStorageDirectory,
            new DpapiContainerConfigProtector()));
        if (composeReviewStore is not null)
            builder.Services.AddSingleton(composeReviewStore);
        else
            builder.Services.AddSingleton<IComposeReviewStore>(provider =>
                new ComposeReviewStore(provider.GetRequiredService<TimeProvider>()));
        if (composeProjectService is not null)
            builder.Services.AddSingleton(composeProjectService);
        else
            builder.Services.AddSingleton<IComposeProjectService, ComposeProjectService>();

        builder.Services.Configure<FormOptions>(o =>
        {
            o.MultipartBodyLengthLimit = 524288000;
        });

        // Configure JSON options with non-nullable reference types for clean MCP schema generation
        var jsonOptions = new System.Text.Json.JsonSerializerOptions
        {
            PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
        };
        jsonOptions.MakeReadOnly(populateMissingResolver: true);

        builder.Services.AddMcpServer(options =>
            options.ServerInstructions =
                WinContainers.Service.Mcp.WincontainerSkillCatalog.ServerInstructions)
            .WithHttpTransport(options =>
            {
                // Elicitation sends a server request over the originating stream,
                // so the transport must retain the MCP session.
                options.Stateless = false;
            })
           .WithTools<global::WinContainers.Service.Mcp.WincontainerTools>(jsonOptions)
           .WithPrompts<global::WinContainers.Service.Mcp.WincontainerPrompts>()
           .WithSkillsFromSubdirectories(
               skillsDirectory,
               new McpServerSkillPackageDiscoveryOptions
               {
                   UriPrefix = WinContainers.Service.Mcp.WincontainerSkillCatalog.UriPrefix
               })
           .WithListResourcesHandler(global::WinContainers.Service.Mcp.WincontainerResources.ListResourcesAsync)
           .WithReadResourceHandler(global::WinContainers.Service.Mcp.WincontainerResources.ReadResourceAsync)
           .WithListResourceTemplatesHandler(global::WinContainers.Service.Mcp.WincontainerResources.ListResourceTemplatesAsync);

        var app = builder.Build();

        var driver = app.Services.GetRequiredService<IWslcDriver>();
        var effectiveOutputLog = outputLog ?? requestLogger as IOutputLog;

        // Validate the request authority before logging, remote-access, or bearer gates.
        app.Use(async (context, next) =>
        {
            if (!IsApiOrMcp(context.Request.Path)
                || ValidateRequestAuthority(context, isLoopbackListener))
            {
                await next();
                return;
            }

            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new { error = "Invalid Host or Origin" });
        });

        app.Use(async (context, next) =>
        {
            if (!context.Request.Path.StartsWithSegments("/api"))
            {
                await next();
                return;
            }

            var remoteIp = context.Connection.RemoteIpAddress;
            var remoteIpText = remoteIp?.ToString() ?? "unknown";
            var isRemote = remoteIp is null || (!IPAddress.IsLoopback(remoteIp) && !IsLocalHostAddress(remoteIpText));

            if (!context.Request.Path.Equals("/api/output", StringComparison.OrdinalIgnoreCase))
            {
                requestLogger?.LogRequest(context.Request.Method, context.Request.Path.ToString(), remoteIpText, isRemote);
            }

            await next();
        });

        // Remote API/MCP access gate — blocks non-loopback calls when AllowRemoteApiAccess is off.
        app.Use(async (context, next) =>
        {
            if (IsApiOrMcp(context.Request.Path) && requestLogger is { AllowRemoteApiAccess: false })
            {
                var remoteIp = context.Connection.RemoteIpAddress;
                var isRemote = remoteIp is null || (!IPAddress.IsLoopback(remoteIp) && !IsLocalHostAddress(remoteIp?.ToString() ?? string.Empty));
                if (isRemote)
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await context.Response.WriteAsJsonAsync(new { error = "Remote API access is disabled" });
                    return;
                }
            }

            await next();
        });

        app.Use(async (context, next) =>
        {
            if (!context.Request.Path.StartsWithSegments("/api"))
            {
                await next();
                return;
            }

            var expectedToken = ServiceEndpointResolver.ResolveToken();
            var remoteIp = context.Connection.RemoteIpAddress;
            var isRemote = remoteIp is null || (!IPAddress.IsLoopback(remoteIp) && !IsLocalHostAddress(remoteIp?.ToString() ?? string.Empty));

            if (BearerTokenValidator.RequiresAuthorization(isRemote, expectedToken)
                && !BearerTokenValidator.IsAuthorized(context.Request.Headers.Authorization.ToString(), expectedToken))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { error = "Unauthorized" });
                return;
            }

            await next();
        });

        app.MapGet("/api/health", async (CancellationToken ct) =>
        {
            string version;
            try
            {
                version = await driver.GetVersionAsync(ct);
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                version = "unavailable";
            }

            var runtimeAvailable = await driver.IsAvailableAsync(ct);
            return Results.Ok(new
            {
                ok = true,
                wslcAvailable = runtimeAvailable,
                wslcVersion = version,
                appVersion = "WinContainers WSLC",
                mcpEnabled = requestLogger?.McpEnabled ?? true,
                apiRemoteAccessEnabled = requestLogger?.AllowRemoteApiAccess ?? true
            });
        });

        app.MapGet("/api/output", () =>
            Results.Ok(new
            {
                entries = effectiveOutputLog?.Entries.Select(entry => new
                {
                    level = entry.Level.ToString(),
                    entry.Message
                }) ?? []
            }));

        app.MapDelete("/api/output", () =>
        {
            effectiveOutputLog?.Clear();
            return Results.Ok(new { ok = true });
        });

        app.MapGet("/api/info", (HttpContext context) =>
        {
            var resolvedPort = context.Connection.LocalPort.ToString();
            var tokenConfigured = !string.IsNullOrWhiteSpace(ServiceEndpointResolver.ResolveToken());
            return Results.Ok(new ServiceInfo(resolvedPort, tokenConfigured ? "configured" : string.Empty));
        });

        app.MapGet("/api/containers", async (CancellationToken ct) =>
            Results.Ok(new { output = await driver.GetContainersAsync(ct) }));

        app.MapPost("/api/containers/run", async (RunContainerRequest request, CancellationToken ct) =>
        {
            var conversion = PortBindingConverter.ConvertOrDefault(request.Ports, request.AllowLocalNetworkAccess);
            if (!conversion.Success)
            {
                return Results.BadRequest(new { error = conversion.Error });
            }

            return Results.Ok(new
            {
                output = await driver.RunContainerAsync(
                    request.Image,
                    request.Name,
                    conversion.Bindings,
                    request.Volumes,
                    request.Env,
                    ct,
                    request.Network,
                    request.Entrypoint,
                    request.Command)
            });
        });

        app.MapPost("/api/containers/{id}/access", async (
            string id,
            ContainerAccessRequest request,
            ContainerAccessService accessService,
            CancellationToken ct) =>
        {
            if (!string.Equals(id, request.ContainerId, StringComparison.Ordinal))
                return Results.BadRequest(new { error = "ContainerId must match the route container ID." });

            var result = await accessService.SetAccessAsync(
                request.ContainerId,
                request.AllowLocalNetworkAccess,
                request.ContainerName,
                ct);

            return result.Success
                ? Results.Ok(result)
                : Results.BadRequest(result);
        });

        app.MapPost("/api/containers/{id}/start", async (string id, CancellationToken ct) =>
            Results.Ok(new { output = await driver.StartContainerAsync(id, ct) }));

        app.MapPost("/api/containers/{id}/stop", async (string id, CancellationToken ct) =>
            Results.Ok(new { output = await driver.StopContainerAsync(id, ct) }));

        app.MapPost("/api/containers/{id}/rename", (string id) =>
            Results.Json(
                new { error = "Container rename is not supported by WSLC." },
                statusCode: StatusCodes.Status501NotImplemented));

        app.MapDelete("/api/containers/{id}", async (string id, CancellationToken ct) =>
            Results.Ok(new { output = await driver.RemoveContainerAsync(id, ct: ct) }));

        app.MapGet("/api/containers/{id}/inspect", async (string id, CancellationToken ct) =>
            Results.Ok(new { output = await driver.InspectContainerAsync(id, ct) }));

        app.MapPost("/api/containers/{id}/exec", async (string id, ExecCommandRequest request, CancellationToken ct) =>
        {
            var output = request.UseShell
                ? await driver.ExecShellAsync(id, request.Command, request.Shell, ct)
                : await driver.ExecCommandAsync(id, request.Command, ct);
            return Results.Ok(new { output });
        });

        app.MapGet("/api/containers/{id}/logs", async (string id, int? tail, CancellationToken ct) =>
            Results.Ok(new { output = await driver.GetContainerLogsAsync(id, tail ?? 500, ct) }));

        // Chunked SSE log stream. The poll endpoint above stays the fallback and the MCP surface.
        // Disposing the stream (client disconnect) kills the underlying wslc process tree.
        app.MapGet("/api/containers/{id}/logs/stream", async (string id, DateTimeOffset? since, HttpContext context, CancellationToken ct) =>
        {
            var response = context.Response;
            response.ContentType = "text/event-stream";
            response.Headers.CacheControl = "no-cache";
            response.Headers["X-Accel-Buffering"] = "no";

            IContainerLogStream stream;
            try
            {
                var logStreamer = context.RequestServices.GetRequiredService<IContainerLogStreamer>();
                stream = await logStreamer.StartLogStreamAsync(id, since, ct);
            }
            catch (Exception ex) when (ex is ArgumentException or FileNotFoundException or Win32Exception or InvalidOperationException)
            {
                response.StatusCode = ex is ArgumentException
                    ? StatusCodes.Status400BadRequest
                    : StatusCodes.Status500InternalServerError;
                response.ContentType = "application/json";
                await response.WriteAsJsonAsync(new { error = ex.Message }, ct);
                return;
            }

            int? exitCode;
            string? errorText;
            await using (stream)
            {
                try
                {
                    // Announce the connection before the first log line so a client attaching to
                    // a quiet container still sees the stream open (and gets the headers).
                    await WriteSseEventAsync(response, ": connected\n\n", ct);

                    await foreach (var line in stream.Lines.WithCancellation(ct))
                    {
                        await WriteSseEventAsync(response, SseLogEvent.FormatLog(line), ct);
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    // The client disconnected; disposing the stream stops the wslc process.
                }
                catch (IOException)
                {
                    // The client disconnected while an event was being written.
                }

                // Read the outcome while the stream still owns its process state.
                exitCode = stream.ExitCode;
                errorText = stream.ErrorText;
            }

            // Tell a still-connected client why the stream ended: container stopped, removed, or
            // the runtime exited with an error.
            await TryWriteSseEventAsync(response, SseLogEvent.FormatExit(exitCode, errorText), ct);
        });

        app.MapGet("/api/images", async (CancellationToken ct) =>
            Results.Ok(new { output = await driver.GetImagesAsync(ct) }));

        app.MapPost("/api/images/pull", async (PullImageRequest request, CancellationToken ct) =>
            Results.Ok(new { output = await driver.PullImageAsync(request.Image, ct) }));

        app.MapPost("/api/images/build", async (
            HttpRequest httpRequest,
            ImageBuildService buildService,
            CancellationToken ct) =>
        {
            if (!httpRequest.HasJsonContentType())
                return Results.BadRequest(new { error = "The image build request body must be JSON." });

            ImageBuildRequest? request;
            try
            {
                request = await httpRequest.ReadFromJsonAsync<ImageBuildRequest>(ct);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
            {
                return Results.BadRequest(new { error = "The image build request body is invalid." });
            }

            if (request is null)
                return Results.BadRequest(new { error = "The image build request body is required." });

            try
            {
                var result = await buildService.BuildAsync(request, ct);
                if (string.Equals(result.FailureKind, ImageBuildFailureKinds.PolicyBlocked, StringComparison.Ordinal))
                {
                    return Results.Json(
                        new { error = result.Output, failureKind = result.FailureKind },
                        statusCode: StatusCodes.Status403Forbidden);
                }

                return Results.Ok(result);
            }
            catch (ImageBuildValidationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapDelete("/api/images/{id}", async (string id, CancellationToken ct) =>
            Results.Ok(new { output = await driver.RemoveImageAsync(id, ct) }));

        app.MapGet("/api/images/{id}/inspect", async (string id, CancellationToken ct) =>
            Results.Ok(new { output = await driver.InspectImageAsync(id, ct) }));

        app.MapGet("/api/volumes", async (CancellationToken ct) =>
            Results.Ok(new { output = await driver.GetVolumesAsync(ct) }));

        app.MapPost("/api/volumes", async (CreateVolumeRequest request, CancellationToken ct) =>
            Results.Ok(new { output = await driver.CreateVolumeAsync(request.Name, ct) }));

        app.MapDelete("/api/volumes/{name}", async (string name, CancellationToken ct) =>
            Results.Ok(new { output = await driver.RemoveVolumeAsync(name, ct) }));

        app.MapGet("/api/volumes/{name}/inspect", async (string name, CancellationToken ct) =>
            Results.Ok(new { output = await driver.InspectVolumeAsync(name, ct) }));

        app.MapGet("/api/networks", async (CancellationToken ct) =>
            Results.Ok(new { output = await driver.GetNetworksAsync(ct) }));

        app.MapPost("/api/networks", async (CreateNetworkRequest request, CancellationToken ct) =>
            Results.Ok(new { output = await driver.CreateNetworkAsync(request.Name, ct) }));

        app.MapDelete("/api/networks/{name}", async (string name, CancellationToken ct) =>
            Results.Ok(new { output = await driver.RemoveNetworkAsync(name, ct) }));

        app.MapPost("/api/compose/projects", async (
            ComposeImportRequestDto request,
            IComposeProjectService compose,
            CancellationToken ct) =>
        {
            var files = request.Files ?? [];
            if (string.IsNullOrWhiteSpace(request.Yaml)
                && string.IsNullOrWhiteSpace(request.SourcePath)
                && files.Count == 0)
            {
                return Results.BadRequest(new { error = "The Compose YAML is required." });
            }

            try
            {
                var result = await compose.ImportAsync(
                    new ComposeImportRequest(
                        request.Yaml ?? string.Empty,
                        request.Name,
                        request.SourcePath)
                    {
                        Files = files,
                        MergeFiles = request.MergeFiles ?? [],
                        Environment = request.Environment
                    },
                    ct);
                return Results.Ok(result);
            }
            catch (ComposeParseException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPut("/api/compose/projects/{name}", async (
            string name,
            ComposeImportRequestDto request,
            IComposeProjectService compose,
            CancellationToken ct) =>
        {
            var files = request.Files ?? [];
            if (string.IsNullOrWhiteSpace(request.Yaml)
                && string.IsNullOrWhiteSpace(request.SourcePath)
                && files.Count == 0)
            {
                return Results.BadRequest(new { error = "The Compose YAML is required." });
            }

            try
            {
                var result = await compose.ImportAsync(
                    new ComposeImportRequest(request.Yaml ?? string.Empty, name, request.SourcePath)
                    {
                        Files = files,
                        MergeFiles = request.MergeFiles ?? [],
                        Environment = request.Environment,
                        ExpectedProjectName = name
                    },
                    ct);
                return Results.Ok(result);
            }
            catch (ComposeParseException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapGet("/api/compose/projects", async (
            IComposeProjectService compose,
            CancellationToken ct) =>
        {
            var projects = await compose.ListStatusAsync(ct);
            return Results.Ok(new { projects });
        });

        app.MapGet("/api/compose/projects/{name}", GetComposeProjectStatusAsync);

        app.MapGet("/api/compose/projects/{name}/status", GetComposeProjectStatusAsync);

        app.MapPost("/api/compose/projects/{name}/review", async (
            string name,
            HttpRequest httpRequest,
            IComposeProjectService compose,
            CancellationToken ct) =>
        {
            IReadOnlyList<string>? bodyProfiles = null;
            string? bodyOperation = null;
            if (httpRequest.HasJsonContentType())
            {
                try
                {
                    var body = await httpRequest.ReadFromJsonAsync<ComposeProfilesRequest>(ct);
                    bodyProfiles = body?.Profiles;
                    bodyOperation = body?.Operation;
                }
                catch (JsonException)
                {
                    return Results.BadRequest(new { error = "The Compose review request body is invalid." });
                }
            }

            var operation = ComposeOperation.Up;
            var requestedOperation = httpRequest.Query["operation"].FirstOrDefault();
            if (string.IsNullOrWhiteSpace(requestedOperation))
                requestedOperation = bodyOperation;
            if (!string.IsNullOrWhiteSpace(requestedOperation)
                && (!Enum.TryParse<ComposeOperation>(requestedOperation, ignoreCase: true, out operation)
                    || !Enum.IsDefined(operation)))
            {
                return Results.BadRequest(new { error = "The requested Compose lifecycle operation is not valid." });
            }

            var profiles = ReadComposeProfiles(httpRequest, bodyProfiles);
            var review = await compose.ReviewAsync(name, operation, profiles, ct);
            return review is null
                ? Results.NotFound(new { error = "Compose Project was not found." })
                : Results.Ok(review);
        });

        app.MapPost("/api/compose/projects/{name}/up", async (
            string name,
            HttpRequest httpRequest,
            ComposeApplyRequest request,
            IComposeProjectService compose,
            CancellationToken ct) =>
        {
            var profiles = ReadComposeProfiles(httpRequest, request.Profiles);
            var outcome = await compose.ApplyAsync(name, ComposeOperation.Up, request.ReviewToken, profiles, ct);
            return ComposeOutcomeResult(outcome);
        });

        app.MapPost("/api/compose/projects/{name}/down", async (
            string name,
            HttpRequest httpRequest,
            ComposeApplyRequest request,
            IComposeProjectService compose,
            CancellationToken ct) =>
        {
            var profiles = ReadComposeProfiles(httpRequest, request.Profiles);
            var outcome = await compose.ApplyAsync(name, ComposeOperation.Down, request.ReviewToken, profiles, ct);
            return ComposeOutcomeResult(outcome);
        });

        app.MapPost("/api/compose/projects/{name}/stop", async (
            string name,
            HttpRequest httpRequest,
            IComposeProjectService compose,
            CancellationToken ct) =>
        {
            var (body, parseError) = await ReadOptionalComposeApplyAsync(httpRequest, ct);
            if (parseError is not null)
                return parseError;
            var profiles = ReadComposeProfiles(httpRequest, body?.Profiles);
            var outcome = string.IsNullOrWhiteSpace(body?.ReviewToken)
                ? await compose.StopAsync(name, ct)
                : await compose.ApplyAsync(name, ComposeOperation.Stop, body.ReviewToken, profiles, ct);
            return ComposeOutcomeResult(outcome);
        });

        app.MapPost("/api/compose/projects/{name}/remove", RemoveComposeProjectAsync);

        app.MapDelete("/api/compose/projects/{name}", RemoveComposeProjectAsync);

        app.MapPost("/api/compose/projects/{name}/restart", async (
            string name,
            HttpRequest httpRequest,
            ComposeApplyRequest request,
            IComposeProjectService compose,
            CancellationToken ct) =>
        {
            var profiles = ReadComposeProfiles(httpRequest, request.Profiles);
            var outcome = await compose.ApplyAsync(name, ComposeOperation.Restart, request.ReviewToken, profiles, ct);
            return ComposeOutcomeResult(outcome);
        });

        app.MapGet("/api/compose/projects/{name}/plan", async (
            string name,
            string? operation,
            IComposeProjectService compose,
            CancellationToken ct) =>
        {
            var requested = string.IsNullOrWhiteSpace(operation) ? nameof(ComposeOperation.Up) : operation;
            if (!Enum.TryParse<ComposeOperation>(requested, ignoreCase: true, out var parsed)
                || !Enum.IsDefined(parsed))
            {
                return Results.BadRequest(new { error = "The requested Compose lifecycle operation is not valid." });
            }

            var plan = await compose.PlanAsync(name, parsed, ct);
            return plan is null
                ? Results.NotFound(new { error = "Compose Project was not found." })
                : Results.Ok(plan);
        });

        app.MapGet("/api/compose/projects/{name}/plan/{operation}", async (
            string name,
            string operation,
            IComposeProjectService compose,
            CancellationToken ct) =>
        {
            if (!Enum.TryParse<ComposeOperation>(operation, ignoreCase: true, out var parsed)
                || !Enum.IsDefined(parsed))
            {
                return Results.BadRequest(new { error = "The requested Compose lifecycle operation is not valid." });
            }

            var plan = await compose.PlanAsync(name, parsed, ct);
            return plan is null
                ? Results.NotFound(new { error = "Compose Project was not found." })
                : Results.Ok(plan);
        });

        app.MapGet("/api/runtime/version", async (CancellationToken ct) =>
            Results.Ok(new { version = await driver.GetVersionAsync(ct) }));

        // MCP enable gate — rejects all /mcp traffic when the MCP server is disabled.
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/mcp") && requestLogger is { McpEnabled: false })
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                await context.Response.WriteAsJsonAsync(new { error = "MCP server is disabled" });
                return;
            }

            await next();
        });

        // MCP authorization middleware — enforce the same bearer token rules as /api
        app.Use(async (context, next) =>
        {
            if (!context.Request.Path.StartsWithSegments("/mcp"))
            {
                await next();
                return;
            }

            var expectedToken = ServiceEndpointResolver.ResolveToken();
            var remoteIp = context.Connection.RemoteIpAddress;
            var isRemote = remoteIp is null || (!IPAddress.IsLoopback(remoteIp) && !IsLocalHostAddress(remoteIp?.ToString() ?? string.Empty));

            if (BearerTokenValidator.RequiresAuthorization(isRemote, expectedToken)
                && !BearerTokenValidator.IsAuthorized(context.Request.Headers.Authorization.ToString(), expectedToken))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { error = "Unauthorized" });
                return;
            }

            await next();
        });

        // MCP request logging middleware — logs every MCP method to the output window
        // when McpLoggingEnabled is on, with result status and error summary for tool calls.
        app.Use(async (context, next) =>
        {
            if (!context.Request.Path.StartsWithSegments("/mcp") || !HttpMethods.IsPost(context.Request.Method))
            {
                await next();
                return;
            }

            var shouldLog = requestLogger is { McpLoggingEnabled: true };

            string methodInfo;
            string? containerId = null;
            if (!shouldLog)
            {
                methodInfo = "mcp";
            }
            else
            {
                context.Request.EnableBuffering();

                var contentLength = context.Request.ContentLength;
                if (contentLength is null || contentLength > 64 * 1024)
                {
                    methodInfo = "mcp (body too large)";
                }
                else
                {
                    try
                    {
                        using var reader = new StreamReader(context.Request.Body, leaveOpen: true);
                        var body = await reader.ReadToEndAsync();
                        context.Request.Body.Position = 0;

                        using var doc = JsonDocument.Parse(body);
                        var method = doc.RootElement.GetProperty("method").GetString() ?? "unknown";

                        if (method == "tools/call"
                            && doc.RootElement.TryGetProperty("params", out var paramsEl)
                            && paramsEl.TryGetProperty("name", out var nameEl))
                        {
                            var toolName = nameEl.GetString();
                            methodInfo = $"{method} {toolName}";

                            if (paramsEl.TryGetProperty("arguments", out var argumentsEl)
                                && argumentsEl.ValueKind == JsonValueKind.Object
                                && argumentsEl.TryGetProperty("id", out var idEl)
                                && idEl.ValueKind == JsonValueKind.String)
                            {
                                var idValue = idEl.GetString();
                                if (!string.IsNullOrWhiteSpace(idValue))
                                {
                                    containerId = idValue;
                                }
                            }
                        }
                        else
                        {
                            methodInfo = method;
                        }
                    }
                    catch
                    {
                        methodInfo = "mcp (parse error)";
                    }
                }
            }

            var containerName = containerId is null
                ? null
                : await TryResolveContainerNameAsync(driver, containerId, context.RequestAborted);

            string? outcome = null;
            ResponseCaptureStream? capture = null;
            var originalBody = context.Response.Body;
            if (shouldLog)
            {
                capture = new ResponseCaptureStream(originalBody);
                context.Response.Body = capture;
            }

            try
            {
                await next();
            }
            finally
            {
                context.Response.Body = originalBody;
            }

            if (shouldLog && requestLogger is { } logger)
            {
                outcome = capture is null
                    ? (context.Response.StatusCode >= 400 ? $"http {context.Response.StatusCode}" : null)
                    : SummarizeMcpOutcome(capture, context.Response.StatusCode);

                var remoteIp = context.Connection.RemoteIpAddress;
                var remoteIpText = remoteIp?.ToString() ?? "unknown";
                var isRemote = remoteIp is null || (!IPAddress.IsLoopback(remoteIp) && !IsLocalHostAddress(remoteIpText));
                var remoteDisplay = string.IsNullOrWhiteSpace(containerName)
                    ? remoteIpText
                    : $"{remoteIpText} ({containerName})";
                logger.LogMcpRequest($"/mcp [{methodInfo}]", remoteDisplay, isRemote, outcome);
            }
        });

        app.MapMcp("/mcp");

        return app;
    }

    private static async Task<IResult> GetComposeProjectStatusAsync(
        string name,
        IComposeProjectService compose,
        CancellationToken ct)
    {
        var status = await compose.GetStatusAsync(name, ct);
        return status is null
            ? Results.NotFound(new { error = "Compose Project was not found." })
            : Results.Ok(status);
    }

    private static async Task<IResult> RemoveComposeProjectAsync(
        string name,
        HttpRequest httpRequest,
        IComposeProjectService compose,
        CancellationToken ct)
    {
        var (body, parseError) = await ReadOptionalComposeApplyAsync(httpRequest, ct);
        if (parseError is not null)
            return parseError;
        var profiles = ReadComposeProfiles(httpRequest, body?.Profiles);
        var outcome = string.IsNullOrWhiteSpace(body?.ReviewToken)
            ? await compose.RemoveAsync(name, ct)
            : await compose.ApplyAsync(name, ComposeOperation.Remove, body.ReviewToken, profiles, ct);
        return ComposeOutcomeResult(outcome);
    }

    private static async Task<(ComposeApplyRequest? Body, IResult? Error)> ReadOptionalComposeApplyAsync(
        HttpRequest request,
        CancellationToken ct)
    {
        if (!request.HasJsonContentType())
            return (null, null);
        try
        {
            var body = await request.ReadFromJsonAsync<ComposeApplyRequest>(ct);
            return (body, null);
        }
        catch (JsonException)
        {
            return (null, Results.BadRequest(new { error = "The Compose apply request body is invalid." }));
        }
    }

    private static IReadOnlyList<string> ReadComposeProfiles(
        HttpRequest request,
        IReadOnlyList<string>? bodyProfiles)
    {
        var profiles = new List<string>();
        if (bodyProfiles is not null)
            profiles.AddRange(bodyProfiles);
        if (request.Query.TryGetValue("profiles", out var queryValues))
        {
            foreach (var value in queryValues)
            {
                if (string.IsNullOrWhiteSpace(value))
                    continue;
                profiles.AddRange(value.Split(
                    ',',
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            }
        }

        return ComposeProfiles.NormalizeSelection(profiles);
    }

    private static IResult ComposeOutcomeResult(ComposeApplyOutcome outcome)
    {
        if (outcome.Success)
            return Results.Ok(outcome);
        if (string.Equals(outcome.FailureReason, "project_not_found", StringComparison.Ordinal))
            return Results.NotFound(outcome);
        if (outcome.FailureReason is "invalid_token"
            or "token_expired"
            or "token_project_mismatch"
            or "config_drift"
            or "inventory_drift"
            or "image_drift"
            or "blocked_configuration"
            or "container_name_conflict"
            or ComposeReconciliationPlanner.PortConflictCode
            or "preflight_failed"
            or ComposeReconciliationPlanner.InstanceLimitExceededCode
            or "not_applied")
        {
            return Results.Json(outcome, statusCode: StatusCodes.Status409Conflict);
        }

        return Results.Json(outcome, statusCode: StatusCodes.Status500InternalServerError);
    }

    private static bool IsLocalHostAddress(string address)
    {
        return string.Equals(address, "127.0.0.1", StringComparison.Ordinal)
            || string.Equals(address, "::1", StringComparison.Ordinal)
            || string.Equals(address, "localhost", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<string?> TryResolveContainerNameAsync(
        IWslcDriver driver,
        string id,
        CancellationToken ct)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));

            var containers = WslcContainerParser.ParseContainers(
                await driver.GetContainersAsync(timeoutCts.Token));

            var exact = containers.FirstOrDefault(container =>
                string.Equals(container.Id, id, StringComparison.OrdinalIgnoreCase)
                || string.Equals(container.Name, id, StringComparison.OrdinalIgnoreCase));
            if (exact is not null)
            {
                return NormalizeContainerName(exact.Name);
            }

            var candidates = containers
                .Where(container => !string.IsNullOrWhiteSpace(container.Id)
                    && (container.Id.StartsWith(id, StringComparison.OrdinalIgnoreCase)
                        || id.StartsWith(container.Id, StringComparison.OrdinalIgnoreCase)))
                .Take(2)
                .ToList();

            return candidates.Count == 1 ? NormalizeContainerName(candidates[0].Name) : null;
        }
        catch
        {
            return null;
        }
    }

    private static string? NormalizeContainerName(string name)
    {
        var normalized = name.TrimStart('/');
        return string.IsNullOrWhiteSpace(normalized) ? null : normalized;
    }

    private static bool IsApiOrMcp(PathString path) =>
        path.StartsWithSegments("/api") || path.StartsWithSegments("/mcp");

    private static bool ValidateRequestAuthority(HttpContext context, bool isLoopbackListener)
    {
        var requestHost = NormalizeHost(context.Request.Host.Host);
        if (string.IsNullOrWhiteSpace(requestHost)
            || Uri.CheckHostName(requestHost) == UriHostNameType.Unknown)
        {
            return false;
        }

        if (isLoopbackListener && !IsAllowedLoopbackHost(requestHost))
        {
            return false;
        }

        if (!context.Request.Headers.TryGetValue("Origin", out var originValues))
        {
            return true;
        }

        var origin = originValues.ToString();
        if (string.Equals(origin, "null", StringComparison.OrdinalIgnoreCase)
            || !Uri.TryCreate(origin, UriKind.Absolute, out var originUri)
            || (originUri.Scheme != Uri.UriSchemeHttp && originUri.Scheme != Uri.UriSchemeHttps)
            || string.IsNullOrWhiteSpace(originUri.Host))
        {
            return false;
        }

        return IsSameOrigin(originUri, context.Request);
    }

    private static bool IsSameOrigin(Uri origin, HttpRequest request)
    {
        if (!string.Equals(origin.Scheme, request.Scheme, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var requestHost = NormalizeHost(request.Host.Host);
        if (!string.Equals(NormalizeHost(origin.Host), requestHost, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var requestPort = request.Host.Port
            ?? (string.Equals(request.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ? 443 : 80);
        return origin.Port == requestPort;
    }

    private static bool IsAllowedLoopbackHost(string host) =>
        string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, "127.0.0.1", StringComparison.Ordinal)
        || string.Equals(host, "::1", StringComparison.Ordinal);

    private static string NormalizeHost(string host)
    {
        var normalized = host.Trim();
        return normalized.Length >= 2 && normalized[0] == '[' && normalized[^1] == ']'
            ? normalized[1..^1]
            : normalized;
    }

    /// <summary>Writes through to the real response body while keeping a bounded capture for diagnostics.</summary>
    private sealed class ResponseCaptureStream : Stream
    {
        private const int MaxCaptureBytes = 1 * 1024 * 1024;
        private readonly Stream _inner;
        private readonly MemoryStream _capture = new();

        public ResponseCaptureStream(Stream inner) => _inner = inner;

        public string CapturedText => Encoding.UTF8.GetString(_capture.ToArray());

        public override bool CanRead => _inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => _inner.CanWrite;
        public override long Length => _inner.Length;
        public override long Position { get => _inner.Position; set => _inner.Position = value; }

        public override void Flush() => _inner.Flush();

        public override Task FlushAsync(CancellationToken cancellationToken) => _inner.FlushAsync(cancellationToken);

        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);

        public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);

        public override void SetLength(long value) => _inner.SetLength(value);

        public override void Write(byte[] buffer, int offset, int count)
        {
            _inner.Write(buffer, offset, count);
            Capture(buffer, offset, count);
        }

        public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            await _inner.WriteAsync(buffer, offset, count, cancellationToken);
            Capture(buffer, offset, count);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var innerTask = _inner.WriteAsync(buffer, cancellationToken);
            Capture(buffer.Span);
            return innerTask;
        }

        private void Capture(byte[] buffer, int offset, int count)
        {
            var remaining = MaxCaptureBytes - checked((int)_capture.Length);
            if (remaining <= 0)
            {
                return;
            }

            var take = Math.Min(count, remaining);
            _capture.Write(buffer, offset, take);
        }

        private void Capture(ReadOnlySpan<byte> span)
        {
            var remaining = MaxCaptureBytes - checked((int)_capture.Length);
            if (remaining <= 0)
            {
                return;
            }

            var take = Math.Min(span.Length, remaining);
            _capture.Write(span[..take]);
        }
    }

    /// <summary>Builds a one-line outcome summary from the captured MCP response body (SSE or JSON).</summary>
    private static string? SummarizeMcpOutcome(ResponseCaptureStream capture, int statusCode)
    {
        if (statusCode >= 400)
        {
            return $"http {statusCode}";
        }

        var text = capture.CapturedText;
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        try
        {
            // MCP over HTTP responds with SSE: one or more "data: {...}" lines.
            var dataLine = text
                .Split('\n')
                .Select(line => line.Trim())
                .FirstOrDefault(line => line.StartsWith("data:", StringComparison.OrdinalIgnoreCase));

            if (dataLine is null)
            {
                return null;
            }

            using var doc = JsonDocument.Parse(dataLine["data:".Length..].Trim());

            if (doc.RootElement.TryGetProperty("error", out var errorEl))
            {
                var message = errorEl.TryGetProperty("message", out var msgEl)
                    ? msgEl.GetString()
                    : null;
                return string.IsNullOrWhiteSpace(message) ? "error" : $"error: {message}";
            }

            if (doc.RootElement.TryGetProperty("result", out var resultEl))
            {
                var isError = resultEl.TryGetProperty("isError", out var flagEl) && flagEl.GetBoolean();
                if (isError)
                {
                    var content = resultEl.TryGetProperty("content", out var contentEl)
                        ? ExtractTextContent(contentEl)
                        : null;
                    return string.IsNullOrWhiteSpace(content) ? "failed" : $"failed: {Truncate(content, 120)}";
                }

                return "ok";
            }

            return "ok";
        }
        catch
        {
            return null;
        }
    }

    private static string? ExtractTextContent(JsonElement contentEl)
    {
        if (contentEl.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var item in contentEl.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object
                && item.TryGetProperty("text", out var textEl)
                && textEl.ValueKind == JsonValueKind.String)
            {
                var text = textEl.GetString();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    return text;
                }
            }
        }

        return null;
    }

    private static async Task WriteSseEventAsync(HttpResponse response, string payload, CancellationToken ct)
    {
        await response.WriteAsync(payload, ct);
        await response.Body.FlushAsync(ct);
    }

    private static async Task TryWriteSseEventAsync(HttpResponse response, string payload, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            return;
        }

        try
        {
            await WriteSseEventAsync(response, payload, ct);
        }
        catch (OperationCanceledException)
        {
            // The client disconnected as the stream ended.
        }
        catch (IOException)
        {
            // The client disconnected as the stream ended.
        }
    }

    private static string Truncate(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength] + "…";
}

public sealed record PullImageRequest(string Image);
public sealed record RunContainerRequest(string Image, string? Name, List<string>? Ports, List<string>? Volumes, List<string>? Env, string? Network = null, string? Entrypoint = null, string? Command = null, bool AllowLocalNetworkAccess = false);
public sealed record ContainerAccessRequest(string ContainerId, bool AllowLocalNetworkAccess, string? ContainerName = null);
public sealed record CreateVolumeRequest(string Name);
public sealed record CreateNetworkRequest(string Name);
public sealed record ExecCommandRequest(string Command, bool UseShell = false, string? Shell = null);
public sealed record ComposeImportRequestDto(
    string? Yaml,
    string? Name = null,
    string? SourcePath = null,
    IReadOnlyList<string>? Files = null,
    IReadOnlyList<string>? MergeFiles = null,
    IReadOnlyDictionary<string, string?>? Environment = null);
public sealed record ComposeApplyRequest(
    string? ReviewToken,
    IReadOnlyList<string>? Profiles = null);
public sealed record ComposeProfilesRequest(IReadOnlyList<string>? Profiles = null, string? Operation = null);
