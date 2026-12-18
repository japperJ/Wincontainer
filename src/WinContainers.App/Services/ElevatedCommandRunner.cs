using System.Diagnostics;
using System.Text;

namespace WinContainers_App.Services;

internal static class ElevatedCommandRunner
{
    public static async Task<(int ExitCode, string Output)> RunAsync(
        string command,
        int timeoutSeconds,
        CancellationToken cancellationToken = default)
    {
        var scriptDir = Path.Combine(Path.GetTempPath(), "WinContainers");
        var runId = Guid.NewGuid().ToString("N");
        var invocationDir = Path.Combine(scriptDir, $"elevated-{runId}");
        Directory.CreateDirectory(invocationDir);
        var logPath = Path.Combine(invocationDir, "output.log");

        try
        {
            var escapedLogPath = EscapePowerShellString(logPath);
            var encodedScript = Convert.ToBase64String(Encoding.Unicode.GetBytes(command));
            var launcher = "$ErrorActionPreference = 'Stop'; " +
                "try {\n" +
                $"    & powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand '{encodedScript}' *> '{escapedLogPath}'\n" +
                "    exit $LASTEXITCODE\n" +
                "} catch {\n" +
                $"    $_ | Out-File -FilePath '{escapedLogPath}' -Append\n" +
                "    exit 1\n" +
                "}\n";
            var encodedLauncher = Convert.ToBase64String(Encoding.Unicode.GetBytes(launcher));

            var elevatedCommand =
                $"$launcher = '{encodedLauncher}'; " +
                "try { " +
                "$p = Start-Process -FilePath 'powershell.exe' " +
                "-ArgumentList @('-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-EncodedCommand',$launcher) " +
                "-Verb RunAs -Wait -PassThru; exit $p.ExitCode " +
                "} catch [System.ComponentModel.Win32Exception] { " +
                "if ($_.Exception.NativeErrorCode -eq 1223) { exit 1223 }; " +
                $"$_ | Out-File -FilePath '{escapedLogPath}' -Append; exit 1 " +
                "} catch { " +
                $"$_ | Out-File -FilePath '{escapedLogPath}' -Append; exit 1 " +
                "}";

            var startInfo = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            startInfo.ArgumentList.Add("-NoProfile");
            startInfo.ArgumentList.Add("-NonInteractive");
            startInfo.ArgumentList.Add("-ExecutionPolicy");
            startInfo.ArgumentList.Add("Bypass");
            startInfo.ArgumentList.Add("-Command");
            startInfo.ArgumentList.Add(elevatedCommand);

            using var process = new Process { StartInfo = startInfo };
            process.Start();

            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);

            try
            {
                await process.WaitForExitAsync(linked.Token);
                await Task.WhenAll(stdoutTask, stderrTask);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                KillProcessTree(process);
                throw;
            }
            catch (OperationCanceledException)
            {
                KillProcessTree(process);
                return (-1, $"Command timed out after {timeoutSeconds} seconds.");
            }

            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            var logOutput = File.Exists(logPath) ? await File.ReadAllTextAsync(logPath) : "";
            var combined = string.IsNullOrWhiteSpace(logOutput)
                ? (string.IsNullOrEmpty(stderr) ? stdout : $"{stdout}\n{stderr}")
                : logOutput;

            return (process.ExitCode, combined.Trim());
        }
        finally
        {
            TryDeleteTempDirectory(invocationDir);
        }
    }

    private static void KillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException ex)
        {
            Debug.WriteLine($"[ElevatedCommandRunner] Timed-out process already exited: {ex.Message}");
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            Debug.WriteLine($"[ElevatedCommandRunner] Failed to kill timed-out process: {ex.Message}");
        }
    }

    private static void TryDeleteTempDirectory(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (IOException ex)
        {
            Debug.WriteLine($"[ElevatedCommandRunner] Failed to delete temp directory '{path}': {ex.Message}");
        }
        catch (UnauthorizedAccessException ex)
        {
            Debug.WriteLine($"[ElevatedCommandRunner] No permission to delete temp directory '{path}': {ex.Message}");
        }
    }

    private static string EscapePowerShellString(string value) =>
        value.Replace("'", "''", StringComparison.Ordinal);
}
