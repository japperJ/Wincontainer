using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using WinContainers.Core;
using WinContainers.Core.Logging;
using WinContainers.Core.Models;
using WinContainers.Runtime;
using WinContainers.Core.Compose;

namespace WinContainers_App.Services;

public sealed class WslcServiceClient : IWslcServiceClient
{
    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly IOutputService _output;

    public WslcServiceClient(HttpClient httpClient, string baseUrl, IOutputService output)
    {
        _http = httpClient;
        _baseUrl = baseUrl.TrimEnd('/');
        _output = output;
    }

    public string BaseUrl => _baseUrl;

    private void ApplyAuth(HttpRequestMessage request)
    {
        var token = ServiceEndpointResolver.ResolveToken();
        if (string.IsNullOrWhiteSpace(token))
        {
            return;
        }

        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
            "Bearer",
            token);
    }

    public async Task<bool> IsHealthyAsync()
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{_baseUrl}/api/health");
            ApplyAuth(request);
            var (_, isSuccessStatusCode, _) = await SendAndReadBodyAsync(request);
            return isSuccessStatusCode;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[WslcServiceClient] IsHealthyAsync failed: {ex}");
            return false;
        }
    }

    public async Task<string> GetVersionAsync()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{_baseUrl}/api/runtime/version");
        ApplyAuth(request);
        var (json, _, _) = await SendAndReadBodyAsync(request);
        return ExtractField(json, "version") ?? "(unknown)";
    }

    public async Task<string> GetContainersAsync()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{_baseUrl}/api/containers");
        ApplyAuth(request);
        var (json, _, _) = await SendAndReadBodyAsync(request);
        return ExtractField(json, "output") ?? json;
    }

    public async Task<string> StartContainerAsync(string id)
        => await PostCommandAsync($"/api/containers/{id}/start");

    public async Task<string> StopContainerAsync(string id)
        => await PostCommandAsync($"/api/containers/{id}/stop");

    public async Task<string> RenameContainerAsync(string id, string name)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/api/containers/{id}/rename");
        ApplyAuth(request);
        request.Content = JsonContent.Create(new { name });
        var (json, _, _) = await SendAndReadBodyAsync(request);
        return ExtractField(json, "output") ?? json;
    }

    public async Task<string> InspectContainerAsync(string id)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{_baseUrl}/api/containers/{id}/inspect");
        ApplyAuth(request);
        var (json, _, _) = await SendAndReadBodyAsync(request);
        return ExtractField(json, "output") ?? json;
    }

    public async Task<string> RemoveContainerAsync(string id)
        => await DeleteCommandAsync($"/api/containers/{id}");

    public async Task<string> GetContainerLogsAsync(string id, int tail = 500)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{_baseUrl}/api/containers/{id}/logs?tail={tail}");
        ApplyAuth(request);
        var (json, isSuccessStatusCode, statusCode) = await SendAndReadBodyAsync(request);
        if (!isSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"Container logs request failed with HTTP {(int)statusCode}.",
                null,
                statusCode);
        }

        return ExtractField(json, "output") ?? json;
    }

    public async IAsyncEnumerable<string> GetContainerLogStreamAsync(
        string id,
        DateTimeOffset? since = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        var sinceQuery = since is { } value
            ? $"?since={Uri.EscapeDataString(WslcCommands.FormatLogTimestamp(value))}"
            : string.Empty;
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"{_baseUrl}/api/containers/{Uri.EscapeDataString(id)}/logs/stream{sinceQuery}");
        ApplyAuth(request);
        request.Headers.Accept.Add(
            new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("text/event-stream"));

        if (ShouldLogRequest(request.RequestUri))
        {
            _output.Write($"[API][Request] {request.Method} {request.RequestUri}", LogLevel.Debug);
        }

        // ResponseHeadersRead completes as soon as the SSE headers arrive, so HttpClient.Timeout
        // stops bounding the request and the caller's token owns the stream's lifetime.
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);
        var parser = new LogEventStreamParser();
        while (true)
        {
            var line = await reader.ReadLineAsync(ct);
            if (line is null)
            {
                break;
            }

            if (parser.TryAccept(line, out var logLine))
            {
                yield return logLine;
            }
        }

        if (LogSourceAvailability.IsMissingContainerMessage(parser.ExitError))
        {
            throw new LogSourceUnavailableException($"Container '{id}' no longer exists.");
        }

        if (parser.ExitCode is { } exitCode && exitCode != 0)
        {
            throw new IOException(parser.ExitError ?? $"Container log stream exited with code {exitCode}.");
        }
    }

    public async Task<string> GetImagesAsync()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{_baseUrl}/api/images");
        ApplyAuth(request);
        var (json, _, _) = await SendAndReadBodyAsync(request);
        return ExtractField(json, "output") ?? json;
    }

    public async Task<string> PullImageAsync(string image)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/api/images/pull");
        ApplyAuth(request);
        request.Content = JsonContent.Create(new { image });
        var (json, _, _) = await SendAndReadBodyAsync(request);
        return ExtractField(json, "output") ?? json;
    }

    public async Task<ImageBuildResult> BuildImageAsync(ImageBuildRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        using var httpRequest = CreateRequest(HttpMethod.Post, "/api/images/build");
        httpRequest.Content = JsonContent.Create(new
        {
            tag = request.Tag,
            contextPath = request.ContextPath,
            dockerfile = request.Dockerfile,
            buildArgs = request.BuildArgs,
            target = request.Target,
            labels = request.Labels,
            noCache = request.NoCache,
            pull = request.Pull
        });

        // The build response body contains redacted-but-raw build output and can be up to 256 KiB.
        // Keep it out of the Output Pane; the Images view model writes its own value-free summary.
        var (json, success, status) = await SendAndReadBodyAsync(httpRequest, includeResponseBodyPreview: false, ct: ct);
        if (!success)
        {
            var failureKind = ExtractField(json, "failureKind");
            var error = ExtractField(json, "error")
                ?? ExtractField(json, "message")
                ?? "The image build request failed.";
            throw new ImageBuildApiException(error, status, failureKind);
        }

        return Deserialize<ImageBuildResult>(json, "The image build response was invalid.")
            ?? throw new HttpRequestException("The image build response was empty.");
    }

    public async Task<string> RunContainerAsync(string image, string? name = null, IEnumerable<string>? ports = null, IEnumerable<string>? volumes = null, IEnumerable<string>? env = null, string? network = null, string? entrypoint = null, string? command = null, bool allowLocalNetworkAccess = false)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/api/containers/run");
        ApplyAuth(request);
        request.Content = JsonContent.Create(new { image, name, ports, volumes, env, network, entrypoint, command, allowLocalNetworkAccess });
        var (json, _, _) = await SendAndReadBodyAsync(request);
        return ExtractField(json, "output") ?? json;
    }

    public async Task<ContainerAccessResult> SetContainerAccessAsync(
        string containerId,
        bool allowLocalNetworkAccess,
        string? containerName = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/api/containers/{Uri.EscapeDataString(containerId)}/access");
        ApplyAuth(request);
        request.Content = JsonContent.Create(new
        {
            containerId,
            containerName,
            allowLocalNetworkAccess
        });

        var (json, isSuccessStatusCode, _) = await SendAndReadBodyAsync(request);
        try
        {
            var result = JsonSerializer.Deserialize<ContainerAccessResult>(
                json,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (result is not null)
                return result;
        }
        catch (JsonException ex)
        {
            System.Diagnostics.Debug.WriteLine($"[WslcServiceClient] Access response parse failed: {ex.Message}");
        }

        return ContainerAccessResult.Failure(
            isSuccessStatusCode ? "The service returned an invalid access response." : ExtractField(json, "error") ?? json);
    }

    public async Task<string> InspectImageAsync(string id)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{_baseUrl}/api/images/{id}/inspect");
        ApplyAuth(request);
        var (json, _, _) = await SendAndReadBodyAsync(request);
        return ExtractField(json, "output") ?? json;
    }

    public async Task<string> RemoveImageAsync(string id)
        => await DeleteCommandAsync($"/api/images/{id}");

    public async Task<string> GetVolumesAsync()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{_baseUrl}/api/volumes");
        ApplyAuth(request);
        var (json, _, _) = await SendAndReadBodyAsync(request);
        return ExtractField(json, "output") ?? json;
    }

    public async Task<string> CreateVolumeAsync(string name)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/api/volumes");
        ApplyAuth(request);
        request.Content = JsonContent.Create(new { name });
        var (json, _, _) = await SendAndReadBodyAsync(request);
        return ExtractField(json, "output") ?? json;
    }

    public async Task<string> RemoveVolumeAsync(string name)
        => await DeleteCommandAsync($"/api/volumes/{name}");

    public async Task<string> GetNetworksAsync()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{_baseUrl}/api/networks");
        ApplyAuth(request);
        var (json, _, _) = await SendAndReadBodyAsync(request);
        return ExtractField(json, "output") ?? json;
    }

    public async Task<string> CreateNetworkAsync(string name)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/api/networks");
        ApplyAuth(request);
        request.Content = JsonContent.Create(new { name });
        var (json, _, _) = await SendAndReadBodyAsync(request);
        return ExtractField(json, "output") ?? json;
    }

    public async Task<string> RemoveNetworkAsync(string name)
        => await DeleteCommandAsync($"/api/networks/{name}");

    public async Task<string> ExecContainerAsync(string id, string command, bool useShell = false, string? shell = null)
    {
        var payload = JsonSerializer.Serialize(new { command, useShell, shell });
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/api/containers/{id}/exec")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        ApplyAuth(request);
        var (json, _, _) = await SendAndReadBodyAsync(request);
        return ExtractField(json, "output") ?? json;
    }

    public async Task<IReadOnlyList<ComposeProjectStatus>> ListComposeProjectsAsync()
    {
        using var request = CreateRequest(HttpMethod.Get, "/api/compose/projects");
        var (json, success, status) = await SendAndReadBodyAsync(request);
        if (!success)
            throw CreateApiException(json, status, "Unable to list Compose Projects.");

        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("projects", out var projects))
                return [];
            return JsonSerializer.Deserialize<List<ComposeProjectStatus>>(projects.GetRawText(), JsonOptions) ?? [];
        }
        catch (JsonException ex)
        {
            throw new HttpRequestException("The Compose Project list response was invalid.", ex);
        }
    }

    public async Task<ComposeReview?> ReviewComposeProjectAsync(
        string projectName,
        IReadOnlyList<string>? profiles = null,
        ComposeOperation operation = ComposeOperation.Up)
    {
        using var request = CreateRequest(HttpMethod.Post, $"/api/compose/projects/{Escape(projectName)}/review");
        request.Content = JsonContent.Create(new { profiles = profiles ?? [], operation = operation.ToString() });
        var (json, success, status) = await SendAndReadBodyAsync(request);
        if (!success)
        {
            if (status == HttpStatusCode.NotFound)
                return null;
            throw CreateApiException(json, status, "Unable to review the Compose Project.");
        }
        return Deserialize<ComposeReview>(json, "The Compose Project review response was invalid.");
    }

    public async Task<ComposeImportResult> ImportComposeProjectAsync(string yaml, string? projectName = null, string? sourcePath = null)
    {
        using var request = CreateRequest(HttpMethod.Post, "/api/compose/projects");
        request.Content = JsonContent.Create(new { yaml, name = projectName, sourcePath });
        var (json, success, status) = await SendAndReadBodyAsync(request);
        if (!success)
            throw CreateApiException(json, status, "Unable to import the Compose Project.");
        return Deserialize<ComposeImportResult>(json, "The Compose import response was invalid.")
            ?? throw new HttpRequestException("The Compose import response was empty.");
    }

    public async Task<ComposeImportResult> UpdateComposeProjectAsync(string projectName, string yaml, string? sourcePath = null)
    {
        using var request = CreateRequest(HttpMethod.Put, $"/api/compose/projects/{Escape(projectName)}");
        request.Content = JsonContent.Create(new { yaml, name = projectName, sourcePath });
        var (json, success, status) = await SendAndReadBodyAsync(request);
        if (!success)
            throw CreateApiException(json, status, "Unable to update the Compose Project.");
        return Deserialize<ComposeImportResult>(json, "The Compose update response was invalid.")
            ?? throw new HttpRequestException("The Compose update response was empty.");
    }

    public async Task<ComposeApplyOutcome> ApplyComposeOperationAsync(
        string projectName,
        ComposeOperation operation,
        string reviewToken,
        IReadOnlyList<string>? profiles = null)
    {
        var route = operation switch
        {
            ComposeOperation.Up => "up",
            ComposeOperation.Down => "down",
            ComposeOperation.Restart => "restart",
            ComposeOperation.Stop => "stop",
            ComposeOperation.Remove => "remove",
            _ => throw new ArgumentException("Only reviewed lifecycle operations can be applied here.", nameof(operation))
        };
        using var request = CreateRequest(HttpMethod.Post, $"/api/compose/projects/{Escape(projectName)}/{route}");
        request.Content = JsonContent.Create(new { reviewToken, profiles = profiles ?? [] });
        var (json, success, status) = await SendAndReadBodyAsync(request);
        return ReadComposeOutcome(json, success, status, "Unable to apply the reviewed Compose Project operation.");
    }

    public async Task<ComposeApplyOutcome> StopComposeProjectAsync(string projectName)
    {
        using var request = CreateRequest(HttpMethod.Post, $"/api/compose/projects/{Escape(projectName)}/stop");
        var (json, success, status) = await SendAndReadBodyAsync(request);
        return ReadComposeOutcome(json, success, status, "Unable to stop the Compose Project.");
    }

    public async Task<ComposeApplyOutcome> RemoveComposeProjectAsync(string projectName)
    {
        using var request = CreateRequest(HttpMethod.Post, $"/api/compose/projects/{Escape(projectName)}/remove");
        var (json, success, status) = await SendAndReadBodyAsync(request);
        return ReadComposeOutcome(json, success, status, "Unable to remove the Compose Project.");
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, $"{_baseUrl}{path}");
        ApplyAuth(request);
        return request;
    }

    private static string Escape(string value) => Uri.EscapeDataString(value);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    private static T? Deserialize<T>(string json, string message)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new HttpRequestException(message, ex);
        }
    }

    private static ComposeApplyOutcome ReadComposeOutcome(
        string json,
        bool success,
        HttpStatusCode status,
        string message)
    {
        if (!success)
        {
            try
            {
                var refused = JsonSerializer.Deserialize<ComposeApplyOutcome>(json, JsonOptions);
                if (refused is not null)
                    return refused;
            }
            catch (JsonException)
            {
                // Fall through to the shared API error message for non-outcome responses.
            }

            throw CreateApiException(json, status, message);
        }

        return Deserialize<ComposeApplyOutcome>(json, "The Compose operation response was invalid.")
            ?? throw new HttpRequestException(message);
    }

    private static HttpRequestException CreateApiException(string json, HttpStatusCode status, string fallback)
    {
        var error = ExtractField(json, "error") ?? ExtractField(json, "message") ?? fallback;
        return new HttpRequestException($"{error} (HTTP {(int)status}).", null, status);
    }

    private async Task<(string Body, bool IsSuccessStatusCode, HttpStatusCode StatusCode)> SendAndReadBodyAsync(
        HttpRequestMessage request,
        bool includeResponseBodyPreview = true,
        CancellationToken ct = default)
    {
        var shouldLog = ShouldLogRequest(request.RequestUri);
        if (shouldLog)
        {
            _output.Write($"[API][Request] {request.Method} {request.RequestUri}", LogLevel.Debug);
        }

        using var response = await _http.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);

        if (shouldLog)
        {
            if (includeResponseBodyPreview)
            {
                var preview = body.Length > 1000 ? $"{body[..1000]}..." : body;
                _output.Write($"[API][Response] {(int)response.StatusCode} {response.ReasonPhrase}: {preview}", LogLevel.Debug);
            }
            else
            {
                _output.Write($"[API][Response] {(int)response.StatusCode} {response.ReasonPhrase}", LogLevel.Debug);
            }
        }

        return (body, response.IsSuccessStatusCode, response.StatusCode);
    }

    private bool ShouldLogRequest(Uri? requestUri)
    {
        if (!_output.ApiLoggingEnabled)
        {
            return false;
        }

        if (!_output.RemoteApiLoggingEnabled)
        {
            return true;
        }

        return requestUri is not null && !requestUri.IsLoopback;
    }

    private async Task<string> PostCommandAsync(string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}{path}");
        ApplyAuth(request);
        var (json, _, _) = await SendAndReadBodyAsync(request);
        return ExtractField(json, "output") ?? json;
    }

    private async Task<string> DeleteCommandAsync(string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, $"{_baseUrl}{path}");
        ApplyAuth(request);
        var (json, _, _) = await SendAndReadBodyAsync(request);
        return ExtractField(json, "output") ?? json;
    }

    private static string? ExtractField(string json, string field)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty(field, out var el) &&
                el.ValueKind == JsonValueKind.String)
                return el.GetString();
        }
        catch (JsonException ex)
        {
            System.Diagnostics.Debug.WriteLine($"[WslcServiceClient] ExtractField('{field}') parse failed: {ex.Message}");
        }
        return null;
    }
}
