using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using WinContainers.Core;
using WinContainers.Runtime.Models;

namespace WinContainers.Runtime;

public sealed class WslcDriver : IWslcDriver, IContainerLogStreamer
{
    private const int DefaultTimeoutMs = 30000;
    private const int RuntimeProbeTimeoutMs = 15000;
    private const int SlowTimeoutMs = 120000;
    internal const int ImageBuildTimeoutMs = ImageBuildFailureGuidance.TimeoutMinutes * 60 * 1000;
    private const int OutputCleanupTimeoutMs = 5000;
    private const long MaxImageTarBytes = 512L * 1024 * 1024;
    internal const long MaxImageBase64Chars = ((MaxImageTarBytes + 2) / 3) * 4;
    public async Task<bool> IsAvailableAsync(CancellationToken ct)
    {
        try
        {
            // --version only proves that the CLI is installed. Probe the runtime
            // itself so a broken WSL/WSLC installation is reported as unavailable.
            var result = await RunAsync(WslcCommands.ContainerPs(), RuntimeProbeTimeoutMs, ct);
            return result.ExitCode == 0;
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[WslcDriver] IsAvailableAsync failed: {ex}");
            return false;
        }
    }

    public Task<string> GetVersionAsync(CancellationToken ct) =>
        RunAndCaptureAsync(WslcCommands.Version(), DefaultTimeoutMs, ct);

    public async Task<WslcCapabilities> ProbeCapabilitiesAsync(CancellationToken ct)
    {
        var versionTask = RunAndCaptureAsync(WslcCommands.Version(), DefaultTimeoutMs, ct);
        var runHelpTask = RunAndCaptureAsync(WslcCommands.RunHelp(), RuntimeProbeTimeoutMs, ct);
        var networkCreateHelpTask = RunAndCaptureAsync(WslcCommands.NetworkCreateHelp(), RuntimeProbeTimeoutMs, ct);
        var volumeCreateHelpTask = RunAndCaptureAsync(WslcCommands.VolumeCreateHelp(), RuntimeProbeTimeoutMs, ct);
        var networkConnectHelpTask = RunAndCaptureAsync(WslcCommands.NetworkConnectHelp(), RuntimeProbeTimeoutMs, ct);
        var stopHelpTask = RunAndCaptureAsync(WslcCommands.ContainerStopHelp(), RuntimeProbeTimeoutMs, ct);
        var containerRestartHelpTask = RunAndCaptureAsync(WslcCommands.ContainerRestartHelp(), RuntimeProbeTimeoutMs, ct);
        var imageBuildHelpTask = RunAndCaptureAsync(WslcCommands.ImageBuildHelp(), RuntimeProbeTimeoutMs, ct);

        await Task.WhenAll(
            versionTask,
            runHelpTask,
            networkCreateHelpTask,
            volumeCreateHelpTask,
            networkConnectHelpTask,
            stopHelpTask,
            containerRestartHelpTask,
            imageBuildHelpTask);

        return WslcCapabilityProbe.Parse(
            await versionTask,
            await runHelpTask,
            await networkCreateHelpTask,
            await volumeCreateHelpTask,
            await networkConnectHelpTask,
            await stopHelpTask,
            await imageBuildHelpTask,
            await containerRestartHelpTask);
    }

    public Task<string> GetContainersAsync(CancellationToken ct) =>
        RunAndCaptureAsync(WslcCommands.ContainerPs(), SlowTimeoutMs, ct);

    public Task<string> StartContainerAsync(string id, CancellationToken ct) =>
        RunAndCaptureCommandAsync(() => WslcCommands.ContainerStart(id), DefaultTimeoutMs, ct);

    public Task<string> StopContainerAsync(string id, CancellationToken ct) =>
        RunAndCaptureCommandAsync(() => WslcCommands.ContainerStop(id), DefaultTimeoutMs, ct);

    public Task<string> StopContainerAsync(string id, string? signal, int? timeoutSeconds, CancellationToken ct) =>
        RunAndCaptureCommandAsync(
            () => WslcCommands.ContainerStop(id, signal, timeoutSeconds),
            ComputeStopProcessTimeoutMs(timeoutSeconds),
            ct);

    internal static int ComputeStopProcessTimeoutMs(int? requestedTimeoutSeconds)
    {
        if (requestedTimeoutSeconds is null or <= 0)
            return DefaultTimeoutMs;

        var requestedMs = Math.Max(0L, requestedTimeoutSeconds.Value) * 1000L;
        var total = requestedMs + DefaultTimeoutMs;
        return total >= int.MaxValue ? int.MaxValue : (int)total;
    }

    public Task<string> RestartContainerAsync(string id, CancellationToken ct) =>
        RunAndCaptureCommandAsync(() => WslcCommands.ContainerRestart(id), DefaultTimeoutMs, ct);

    public Task<string> RenameContainerAsync(string id, string name, CancellationToken ct) =>
        Task.FromResult("Container rename is not supported by WSLC.");

    public Task<string> RemoveContainerAsync(string id, bool force = false, CancellationToken ct = default) =>
        RunAndCaptureCommandAsync(() => WslcCommands.ContainerRemove(id, force), DefaultTimeoutMs, ct);

    public Task<string> InspectContainerAsync(string id, CancellationToken ct) =>
        RunAndCaptureCommandAsync(() => WslcCommands.ContainerInspect(id), DefaultTimeoutMs, ct);

    public Task<string> GetContainerLogsAsync(string id, int tail, CancellationToken ct) =>
        RunAndCaptureCommandAsync(() => WslcCommands.ContainerLogs(id, tail), SlowTimeoutMs, ct);

    public Task<string> GetImagesAsync(CancellationToken ct) =>
        RunAndCaptureAsync(WslcCommands.ImageLs(), SlowTimeoutMs, ct);

    public Task<string> PullImageAsync(string image, CancellationToken ct) =>
        RunAndCaptureCommandAsync(() => WslcCommands.ImagePull(image), 1800000, ct);

    public async Task<string> LoadImageAsync(string? tarPath, string? tarData, CancellationToken ct)
    {
        var hasTarPath = !string.IsNullOrWhiteSpace(tarPath);
        var hasTarData = !string.IsNullOrWhiteSpace(tarData);

        if (hasTarPath == hasTarData)
        {
            return "Validation error: provide exactly one of tarPath or tarData.";
        }

        if (hasTarPath)
        {
            if (!IsValidTarPath(tarPath!))
            {
                return "Validation error: tarPath must point to an existing .tar file.";
            }

            return await RunAndCaptureCommandAsync(() => WslcCommands.ImageLoad(tarPath!), 1800000, ct);
        }

        var base64 = tarData!;
        if (ExceedsEncodedBase64Limit(base64, MaxImageTarBytes))
        {
            return "Validation error: tarData exceeds 512 MB after decoding.";
        }

        byte[] decodedBytes;
        try
        {
            decodedBytes = Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            return "Validation error: tarData is not valid base64.";
        }

        if (decodedBytes.LongLength > MaxImageTarBytes)
        {
            return "Validation error: tarData exceeds 512 MB after decoding.";
        }

        var tempPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.tar");
        try
        {
            await File.WriteAllBytesAsync(tempPath, decodedBytes, ct);
            return await RunAndCaptureCommandAsync(() => WslcCommands.ImageLoad(tempPath), 1800000, ct);
        }
        finally
        {
            TryDeleteFile(tempPath);
        }
    }

    public Task<string> RemoveImageAsync(string id, CancellationToken ct) =>
        RunAndCaptureCommandAsync(() => WslcCommands.ImageRemove(id), DefaultTimeoutMs, ct);

    public Task<string> InspectImageAsync(string id, CancellationToken ct) =>
        RunAndCaptureCommandAsync(() => WslcCommands.ImageInspect(id), DefaultTimeoutMs, ct);

    public async Task<ImageIdentityEvidence> GetImageIdentityAsync(string image, CancellationToken ct)
    {
        var result = await RunAndCaptureCommandAsync(() => WslcCommands.ImageInspect(image), DefaultTimeoutMs, ct);
        return WslcImageIdentityParser.Parse(image, result);
    }

    public Task<ImageBuildExecutionResult> BuildImageAsync(ImageBuildRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        IReadOnlyList<string> command;
        try
        {
            command = WslcCommands.ImageBuild(request);
        }
        catch (ArgumentException ex)
        {
            return Task.FromResult(new ImageBuildExecutionResult(-1, string.Empty, $"Validation error: {ex.Message}", TimedOut: false));
        }
        return RunRawAsync(command, ImageBuildTimeoutMs, ct);
    }

    public Task<string> GetVolumesAsync(CancellationToken ct) =>
        RunAndCaptureAsync(WslcCommands.VolumeLs(), DefaultTimeoutMs, ct);

    public Task<string> CreateVolumeAsync(string name, CancellationToken ct) =>
        RunAndCaptureCommandAsync(() => WslcCommands.VolumeCreate(name), DefaultTimeoutMs, ct);

    public Task<string> CreateVolumeAsync(string name, IReadOnlyDictionary<string, string> labels, CancellationToken ct) =>
        RunAndCaptureCommandAsync(() => WslcCommands.VolumeCreate(name, labels), DefaultTimeoutMs, ct);

    public Task<string> RemoveVolumeAsync(string name, CancellationToken ct) =>
        RunAndCaptureCommandAsync(() => WslcCommands.VolumeRemove(name), DefaultTimeoutMs, ct);

    public Task<string> InspectVolumeAsync(string name, CancellationToken ct) =>
        RunAndCaptureCommandAsync(() => WslcCommands.VolumeInspect(name), DefaultTimeoutMs, ct);

    public Task<string> GetNetworksAsync(CancellationToken ct) =>
        RunAndCaptureAsync(WslcCommands.NetworkLs(), DefaultTimeoutMs, ct);

    public Task<string> InspectNetworkAsync(string name, CancellationToken ct) =>
        RunAndCaptureCommandAsync(() => WslcCommands.NetworkInspect(name), DefaultTimeoutMs, ct);

    public Task<string> CreateNetworkAsync(string name, CancellationToken ct) =>
        RunAndCaptureCommandAsync(() => WslcCommands.NetworkCreate(name), DefaultTimeoutMs, ct);

    public Task<string> CreateNetworkAsync(string name, IReadOnlyDictionary<string, string> labels, CancellationToken ct) =>
        RunAndCaptureCommandAsync(() => WslcCommands.NetworkCreate(name, labels), DefaultTimeoutMs, ct);

    public Task<string> ConnectNetworkAsync(string network, string container, IReadOnlyList<string>? aliases, CancellationToken ct) =>
        RunAndCaptureCommandAsync(() => WslcCommands.NetworkConnect(network, container, aliases), DefaultTimeoutMs, ct);

    public Task<string> RemoveNetworkAsync(string name, CancellationToken ct) =>
        RunAndCaptureCommandAsync(() => WslcCommands.NetworkRemove(name), DefaultTimeoutMs, ct);

    public Task<string> RunContainerAsync(string image, string? name = null, IEnumerable<string>? ports = null, IEnumerable<string>? volumes = null, IEnumerable<string>? env = null, CancellationToken ct = default, string? network = null, string? entrypoint = null, string? command = null) =>
        RunAndCaptureCommandAsync(() => WslcCommands.Run(image, name, PortBindingConverter.NormalizeDefaultLocalBindings(ports), volumes, env, network, entrypoint, command), DefaultTimeoutMs, ct);

    public Task<string> RunContainerAsync(ContainerRunSpec spec, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var normalized = spec with { Ports = PortBindingConverter.NormalizeDefaultLocalBindings(spec.Ports) };
        return RunAndCaptureCommandAsync(() => WslcCommands.Run(normalized), DefaultTimeoutMs, ct);
    }

    public Task<string> AddHostEntryAsync(string container, string hostname, string ip, CancellationToken ct) =>
        RunAndCaptureCommandAsync(() => WslcCommands.ContainerAddHostEntry(container, hostname, ip), DefaultTimeoutMs, ct);

    public Task<string> ExecCommandAsync(string id, string command, CancellationToken ct = default)
    {
        return RunAndCaptureCommandAsync(() => WslcCommands.ContainerExecCommand(id, command), DefaultTimeoutMs, ct);
    }

    public Task<string> ExecShellAsync(string id, string shellCommand, string? shell = null, CancellationToken ct = default)
    {
        shell ??= "sh";
        return RunAndCaptureCommandAsync(() => WslcCommands.ContainerExecShell(id, shellCommand, shell), DefaultTimeoutMs, ct);
    }

    internal Process StartStreamingProcess(IReadOnlyList<string> arguments)
    {
        var process = new Process
        {
            StartInfo = BuildStartInfo(arguments),
            EnableRaisingEvents = true
        };
        process.Start();
        return process;
    }

    public async Task<IContainerLogStream> StartLogStreamAsync(string id, DateTimeOffset? since, CancellationToken ct)
    {
        // Yield so a start failure is reported through the returned task instead of being
        // thrown synchronously by the caller's invocation.
        await Task.Yield();
        var arguments = WslcCommands.ContainerLogsFollow(id, since);
        var process = StartStreamingProcess(arguments);
        return new WslcContainerLogStream(process, ct);
    }

    private static Task<string> RunAndCaptureCommandAsync(Func<IReadOnlyList<string>> commandFactory, int timeoutMs, CancellationToken ct)
    {
        IReadOnlyList<string> arguments;
        try
        {
            arguments = commandFactory();
        }
        catch (ArgumentException ex)
        {
            return Task.FromResult($"Validation error: {ex.Message}");
        }

        return RunAndCaptureAsync(arguments, timeoutMs, ct);
    }

    private static async Task<string> RunAndCaptureAsync(IReadOnlyList<string> arguments, int timeoutMs, CancellationToken ct)
    {
        RunResult result;
        try
        {
            result = await RunAsync(arguments, timeoutMs, ct);
        }
        catch (FileNotFoundException ex) when (string.Equals(Path.GetFileName(ex.FileName), "wslc.exe", StringComparison.OrdinalIgnoreCase))
        {
            return FormatStartFailure(ex);
        }
        catch (Win32Exception ex)
        {
            return FormatStartFailure(ex);
        }
        catch (InvalidOperationException ex)
        {
            return FormatStartFailure(ex);
        }

        if (result.ExitCode != 0)
        {
            var error = string.IsNullOrWhiteSpace(result.Stderr) ? result.Stdout : result.Stderr;
            return FormatError(result.ExitCode, error);
        }
        return result.Stdout;
    }

    internal static string FormatError(int exitCode, string error)
    {
        var message = $"wslc error ({exitCode}): {error.Trim()}";
        if (error.Contains("HCS_E_SERVICE_NOT_AVAILABLE", StringComparison.OrdinalIgnoreCase)
            || error.Contains("required feature is not installed", StringComparison.OrdinalIgnoreCase)
            || error.Contains("0x80370114", StringComparison.OrdinalIgnoreCase))
        {
            message += " Hint: the Host Compute Service (HCS) is unavailable. Enable or repair the Virtual Machine Platform Windows feature, restart Windows, then try again.";
        }

        return message;
    }

    private static async Task<RunResult> RunAsync(IReadOnlyList<string> arguments, int timeoutMs, CancellationToken ct)
        => await ExecuteProcessAsync(arguments, timeoutMs, ct, preserveOutputOnTimeout: false);

    private static async Task<ImageBuildExecutionResult> RunRawAsync(IReadOnlyList<string> arguments, int timeoutMs, CancellationToken ct)
    {
        try
        {
            var result = await ExecuteProcessAsync(arguments, timeoutMs, ct, preserveOutputOnTimeout: true);
            return new ImageBuildExecutionResult(result.ExitCode, result.Stdout, result.Stderr, result.TimedOut);
        }
        catch (Exception ex) when (ex is FileNotFoundException or Win32Exception or InvalidOperationException)
        {
            return new ImageBuildExecutionResult(-1, string.Empty, FormatStartFailure(ex), TimedOut: false);
        }
    }

    private static async Task<RunResult> ExecuteProcessAsync(
        IReadOnlyList<string> arguments,
        int timeoutMs,
        CancellationToken ct,
        bool preserveOutputOnTimeout)
    {
        using var process = new Process
        {
            StartInfo = BuildStartInfo(arguments),
            EnableRaisingEvents = true
        };

        process.Start();

        using var timeoutCts = new CancellationTokenSource(timeoutMs);
        return await ExecuteStartedProcessAsync(process, timeoutMs, timeoutCts.Token, ct, preserveOutputOnTimeout);
    }

    internal static async Task<RunResult> ExecuteStartedProcessAsync(
        Process process,
        int timeoutMs,
        CancellationToken timeoutToken,
        CancellationToken ct,
        bool preserveOutputOnTimeout)
    {
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutToken);

        try
        {
            await process.WaitForExitAsync(linkedCts.Token);
            return new RunResult(
                process.ExitCode,
                (await stdoutTask).Trim(),
                (await stderrTask).Trim(),
                TimedOut: false);
        }
        catch (OperationCanceledException)
        {
            // Any timeout or caller cancellation must tear down the process tree and
            // drain output, including when both tokens cancel together.
            TryKill(process);
            await DrainOutputAsync(stdoutTask, stderrTask);
            if (ct.IsCancellationRequested)
            {
                throw;
            }

            if (preserveOutputOnTimeout)
            {
                return new RunResult(
                    -1,
                    await TryGetOutputAsync(stdoutTask),
                    await TryGetOutputAsync(stderrTask),
                    TimedOut: true);
            }

            return new RunResult(-1, string.Empty, $"Command timed out after {timeoutMs}ms.", TimedOut: true);
        }
    }

    private static async Task<string> TryGetOutputAsync(Task<string> outputTask)
    {
        if (!outputTask.IsCompletedSuccessfully)
            return string.Empty;

        try
        {
            return (await outputTask).Trim();
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[WslcDriver] Build output could not be read: {ex.Message}");
            return string.Empty;
        }
    }

    private static bool IsValidTarPath(string tarPath) =>
        File.Exists(tarPath) && string.Equals(Path.GetExtension(tarPath), ".tar", StringComparison.OrdinalIgnoreCase);

    internal static bool ExceedsEncodedBase64Limit(string base64, long maxDecodedBytes) =>
        base64.Length > ((maxDecodedBytes + 2) / 3) * 4;

    internal static string FormatStartFailure(Exception ex) =>
        $"wslc error (-1): {ex.Message}";

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[WslcDriver] Temp file cleanup failed: {ex}");
        }
    }

    private static async Task DrainOutputAsync(Task<string> stdoutTask, Task<string> stderrTask)
    {
        var outputTask = Task.WhenAll(stdoutTask, stderrTask);

        try
        {
            await outputTask.WaitAsync(TimeSpan.FromMilliseconds(OutputCleanupTimeoutMs));
        }
        catch (TimeoutException)
        {
            Trace.WriteLine($"[WslcDriver] Output cleanup timed out after {OutputCleanupTimeoutMs}ms.");
            _ = outputTask.ContinueWith(
                task => _ = task.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[WslcDriver] Output cleanup failed: {ex}");
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException ex)
        {
            Trace.WriteLine($"[WslcDriver] Process kill skipped: {ex.Message}");
        }
        catch (Win32Exception ex)
        {
            Trace.WriteLine($"[WslcDriver] Process kill failed: {ex.Message}");
        }
    }

    private static ProcessStartInfo BuildStartInfo(IReadOnlyList<string> arguments)
    {
        var wslcPath = RuntimeTools.ResolveExecutablePath("wslc");
        if (string.IsNullOrEmpty(wslcPath))
        {
            throw new FileNotFoundException(
                "wslc.exe could not be found. Install WSLC from Microsoft and ensure it is on PATH.",
                "wslc.exe");
        }

        return BuildStartInfo(wslcPath, arguments);
    }

    internal static ProcessStartInfo BuildStartInfo(string executablePath, IReadOnlyList<string> arguments)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        ArgumentNullException.ThrowIfNull(arguments);

        // UseArgumentList: each argv token is passed separately to wslc.exe. UseShellExecute
        // stays false so Windows never routes the command through cmd.exe or the shell.
        var startInfo = new ProcessStartInfo(executablePath)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetTempPath()
        };

        foreach (var argument in arguments)
        {
            ArgumentNullException.ThrowIfNull(argument, nameof(arguments));
            if (argument.IndexOf('\0') >= 0)
                throw new ArgumentException("Process arguments cannot contain NUL characters.", nameof(arguments));
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }

    internal readonly record struct RunResult(int ExitCode, string Stdout, string Stderr, bool TimedOut = false);
}

public sealed record WslcProcessStats(
    int ProcessCount,
    TimeSpan TotalCpuTime,
    long WorkingSetBytes,
    long PrivateMemoryBytes,
    double? CpuPercent)
{
    public string CpuDisplay => CpuPercent is { } percent
        ? $"{percent:0.0}%"
        : $"{TotalCpuTime.TotalSeconds:0.0}s CPU time";

    public string WorkingSetDisplay => ContainerStatsFormatter.FormatBytes(WorkingSetBytes);

    public string PrivateMemoryDisplay => ContainerStatsFormatter.FormatBytes(PrivateMemoryBytes);

    public string Summary =>
        $"WSLC runtime-wide (not per container): CPU {CpuDisplay} · working set {WorkingSetDisplay} · private {PrivateMemoryDisplay} · {ProcessCount} wslc process(es) measured";
}

public static class WslcProcessStatsCollector
{
    internal static readonly TimeSpan DefaultCpuSampleWindow = TimeSpan.FromMilliseconds(500);

    public static async Task<WslcProcessStats?> CaptureAsync(TimeSpan? cpuSampleWindow = null, CancellationToken ct = default)
    {
        var first = CaptureSnapshot();
        if (first.ProcessCount == 0)
            return null;

        var window = cpuSampleWindow ?? DefaultCpuSampleWindow;
        if (window > TimeSpan.Zero)
            await Task.Delay(window, ct).ConfigureAwait(false);

        var second = CaptureSnapshot();
        if (second.ProcessCount == 0)
            return null;

        double? cpuPercent = null;
        if (window > TimeSpan.Zero)
        {
            var cpuDelta = second.TotalCpuTime - first.TotalCpuTime;
            if (cpuDelta < TimeSpan.Zero)
                cpuDelta = TimeSpan.Zero;

            var capacityMs = window.TotalMilliseconds * Environment.ProcessorCount;
            if (capacityMs > 0)
                cpuPercent = Math.Round(cpuDelta.TotalMilliseconds / capacityMs * 100, 1);
        }

        return new WslcProcessStats(
            second.ProcessCount,
            second.TotalCpuTime,
            second.WorkingSetBytes,
            second.PrivateMemoryBytes,
            cpuPercent);
    }

    private static WslcProcessSnapshot CaptureSnapshot()
    {
        var count = 0;
        var cpu = TimeSpan.Zero;
        long workingSet = 0;
        long privateMemory = 0;

        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (!process.ProcessName.StartsWith("wslc", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var processCpu = process.TotalProcessorTime;
                    var processWorkingSet = process.WorkingSet64;
                    var processPrivateMemory = process.PrivateMemorySize64;

                    count++;
                    cpu += processCpu;
                    workingSet += processWorkingSet;
                    privateMemory += processPrivateMemory;
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
                {
                    // A process that exited or is protected has no readable metrics.
                    Trace.WriteLine($"[WslcProcessStatsCollector] Skipping process metrics: {ex.Message}");
                }
            }
        }

        return new WslcProcessSnapshot(count, cpu, workingSet, privateMemory);
    }

    private readonly record struct WslcProcessSnapshot(
        int ProcessCount,
        TimeSpan TotalCpuTime,
        long WorkingSetBytes,
        long PrivateMemoryBytes);
}
