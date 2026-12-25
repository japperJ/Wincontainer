using System.ComponentModel;
using System.Diagnostics;
using FluentAssertions;
using WinContainers.Runtime;

namespace WinContainers.Tests.Unit;

public sealed class WslcDriverCancellationTests
{
    private const int TimeoutMs = 4000;

    [Fact]
    public async Task ExecuteStartedProcessAsync_WhenTimeoutCancels_ShouldKillProcessAndReturnTimeoutResult()
    {
        using var process = StartSleeper();
        using var timeoutCts = new CancellationTokenSource();
        timeoutCts.Cancel();

        try
        {
            var result = await WslcDriver.ExecuteStartedProcessAsync(
                process,
                TimeoutMs,
                timeoutCts.Token,
                CancellationToken.None,
                preserveOutputOnTimeout: false);

            result.TimedOut.Should().BeTrue();
            result.ExitCode.Should().Be(-1);
            result.Stdout.Should().BeEmpty();
            result.Stderr.Should().Be($"Command timed out after {TimeoutMs}ms.");
            process.WaitForExit(3000).Should().BeTrue("the timed-out process tree should be killed");
        }
        finally
        {
            KillIfRunning(process);
        }
    }

    [Fact]
    public async Task ExecuteStartedProcessAsync_WhenTimeoutPreservesOutput_ShouldReturnTimedOutResult()
    {
        using var process = StartSleeper();
        using var timeoutCts = new CancellationTokenSource();
        timeoutCts.Cancel();

        try
        {
            var result = await WslcDriver.ExecuteStartedProcessAsync(
                process,
                TimeoutMs,
                timeoutCts.Token,
                CancellationToken.None,
                preserveOutputOnTimeout: true);

            result.TimedOut.Should().BeTrue();
            result.ExitCode.Should().Be(-1);
            process.WaitForExit(3000).Should().BeTrue("the timed-out process tree should be killed");
        }
        finally
        {
            KillIfRunning(process);
        }
    }

    [Fact]
    public async Task ExecuteStartedProcessAsync_WhenCallerCancels_ShouldKillProcessAndPropagateCancellation()
    {
        using var process = StartSleeper();
        using var timeoutCts = new CancellationTokenSource();
        using var callerCts = new CancellationTokenSource();
        callerCts.Cancel();

        try
        {
            var act = () => WslcDriver.ExecuteStartedProcessAsync(
                process,
                TimeoutMs,
                timeoutCts.Token,
                callerCts.Token,
                preserveOutputOnTimeout: true);

            await act.Should().ThrowAsync<OperationCanceledException>();
            process.WaitForExit(3000).Should().BeTrue("the canceled process tree should be killed");
        }
        finally
        {
            KillIfRunning(process);
        }
    }

    [Fact]
    public async Task ExecuteStartedProcessAsync_WhenTimeoutAndCallerCancelTogether_ShouldKillProcessAndPropagateCancellation()
    {
        using var process = StartSleeper();
        using var timeoutCts = new CancellationTokenSource();
        using var callerCts = new CancellationTokenSource();
        timeoutCts.Cancel();
        callerCts.Cancel();

        try
        {
            var act = () => WslcDriver.ExecuteStartedProcessAsync(
                process,
                TimeoutMs,
                timeoutCts.Token,
                callerCts.Token,
                preserveOutputOnTimeout: true);

            await act.Should().ThrowAsync<OperationCanceledException>();
            process.WaitForExit(3000).Should().BeTrue("cancellation racing with timeout should still kill the process tree");
        }
        finally
        {
            KillIfRunning(process);
        }
    }

    private static Process StartSleeper()
    {
        var process = new Process
        {
            StartInfo = new ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory, "ping.exe"),
                "-n 30 127.0.0.1")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            },
            EnableRaisingEvents = true
        };
        process.Start();
        return process;
    }

    private static void KillIfRunning(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
        }
        catch (Win32Exception)
        {
        }
    }
}
