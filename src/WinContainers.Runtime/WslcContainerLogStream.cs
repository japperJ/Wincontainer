using System.ComponentModel;
using System.Diagnostics;

namespace WinContainers.Runtime;

/// <summary>
/// Adapts a started <c>wslc logs --follow</c> process to <see cref="IContainerLogStream"/>.
/// Cancelling the consumer token (a client disconnect) or disposing the stream kills the
/// process tree, so no orphaned <c>wslc</c> process outlives its reader.
/// </summary>
internal sealed class WslcContainerLogStream : IContainerLogStream
{
    private const int CleanupTimeoutMs = 5000;

    private readonly Process _process;
    private readonly CancellationTokenSource _lifetime;
    private readonly Task<string> _stderrTask;
    private readonly SemaphoreSlim _shutdownGate = new(1, 1);
    private readonly object _stateGate = new();
    private int? _exitCode;
    private string? _errorText;
    private int _disposed;

    public WslcContainerLogStream(Process process, CancellationToken ct)
    {
        _process = process;
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _stderrTask = process.StandardError.ReadToEndAsync();
    }

    public int? ExitCode
    {
        get
        {
            lock (_stateGate)
            {
                return _exitCode;
            }
        }
    }

    public string? ErrorText
    {
        get
        {
            lock (_stateGate)
            {
                return _errorText;
            }
        }
    }

    public IAsyncEnumerable<string> Lines => ReadLinesAsync();

    public async Task WaitForExitAsync(CancellationToken ct)
    {
        await _process.WaitForExitAsync(ct).ConfigureAwait(false);
        await ShutdownAsync().ConfigureAwait(false);
    }

    private async IAsyncEnumerable<string> ReadLinesAsync()
    {
        try
        {
            while (true)
            {
                var line = await _process.StandardOutput
                    .ReadLineAsync(_lifetime.Token)
                    .ConfigureAwait(false);

                if (line is null)
                {
                    yield break;
                }

                yield return line;
            }
        }
        finally
        {
            await ShutdownAsync().ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await ShutdownAsync().ConfigureAwait(false);
        _lifetime.Dispose();
        _process.Dispose();
    }

    private async Task ShutdownAsync()
    {
        await _shutdownGate.WaitAsync().ConfigureAwait(false);
        try
        {
            try
            {
                _lifetime.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // DisposeAsync already released the lifetime token source.
            }

            TryKillProcess();

            try
            {
                await _process.WaitForExitAsync(CancellationToken.None)
                    .WaitAsync(TimeSpan.FromMilliseconds(CleanupTimeoutMs))
                    .ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                Trace.WriteLine($"[WslcDriver] Log stream process did not exit within {CleanupTimeoutMs}ms.");
            }
            catch (InvalidOperationException)
            {
                // The process was never started or has already been disposed.
            }

            await CaptureExitAsync().ConfigureAwait(false);
        }
        finally
        {
            _shutdownGate.Release();
        }
    }

    private void TryKillProcess()
    {
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException ex)
        {
            Trace.WriteLine($"[WslcDriver] Log stream process kill skipped: {ex.Message}");
        }
        catch (Win32Exception ex)
        {
            Trace.WriteLine($"[WslcDriver] Log stream process kill failed: {ex.Message}");
        }
    }

    private async Task CaptureExitAsync()
    {
        var exitCode = TryGetExitCode();
        string? stderr = null;
        try
        {
            var text = await _stderrTask
                .WaitAsync(TimeSpan.FromMilliseconds(CleanupTimeoutMs))
                .ConfigureAwait(false);
            stderr = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        }
        catch (TimeoutException)
        {
            Trace.WriteLine("[WslcDriver] Log stream stderr cleanup timed out.");
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[WslcDriver] Log stream stderr cleanup failed: {ex.Message}");
        }

        lock (_stateGate)
        {
            _exitCode = exitCode;
            _errorText = stderr;
        }
    }

    private int? TryGetExitCode()
    {
        try
        {
            return _process.HasExited ? _process.ExitCode : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }
}
