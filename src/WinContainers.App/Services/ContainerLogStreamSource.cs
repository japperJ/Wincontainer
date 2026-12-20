using System.Net;
using System.Runtime.CompilerServices;
using WinContainers.Core.Logging;

namespace WinContainers_App.Services;

/// <summary>
/// <see cref="ILogStreamSource"/> for container logs: live lines come from the Service's SSE
/// endpoint and the tail (seed and polling fallback) from the existing poll endpoint.
/// </summary>
public sealed class ContainerLogStreamSource(IWslcServiceClient client) : ILogStreamSource
{
    private readonly IWslcServiceClient _client = client;

    public async IAsyncEnumerable<string> StreamAsync(
        LogSource source,
        DateTimeOffset? since,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var id = RequireContainerId(source);

        await using var lines = _client
            .GetContainerLogStreamAsync(id, since, ct)
            .GetAsyncEnumerator(ct);

        while (true)
        {
            bool moved;
            try
            {
                moved = await lines.MoveNextAsync();
            }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
            {
                throw new LogSourceUnavailableException($"Container '{id}' no longer exists.");
            }

            if (!moved)
            {
                yield break;
            }

            yield return lines.Current;
        }
    }

    public async Task<string> PollAsync(LogSource source, int tail, CancellationToken ct)
    {
        var id = RequireContainerId(source);
        ct.ThrowIfCancellationRequested();

        try
        {
            var output = await _client.GetContainerLogsAsync(id, tail);
            if (LogSourceAvailability.IsMissingContainerMessage(output))
            {
                throw new LogSourceUnavailableException($"Container '{id}' no longer exists.");
            }

            return output;
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            throw new LogSourceUnavailableException($"Container '{id}' no longer exists.");
        }
    }

    private static string RequireContainerId(LogSource source) =>
        source.Kind == LogSourceKind.Container
            ? source.Id
            : throw new LogSourceUnavailableException(
                $"'{source.Key}' is not a container log source.");
}
