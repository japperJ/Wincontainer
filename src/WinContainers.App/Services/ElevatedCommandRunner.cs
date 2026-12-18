using System.Diagnostics;
using System.Text;

namespace WinContainers_App.Services;

internal static class ElevatedCommandRunner
{
    private const int TimeoutExitCode = 124;

    public static async Task<(int ExitCode, string Output)> RunAsync(
        string command,
        int timeoutSeconds,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var scriptDir = Path.Combine(Path.GetTempPath(), "WinContainers");
        var runId = Guid.NewGuid().ToString("N");
        var invocationDir = Path.Combine(scriptDir, $"elevated-{runId}");
        Directory.CreateDirectory(invocationDir);
        var logPath = Path.Combine(invocationDir, "output.log");
        var cancelFlagPath = Path.Combine(invocationDir, "cancel.flag");

        try
        {
            var escapedLogPath = EscapePowerShellString(logPath);
            var escapedCancelFlagPath = EscapePowerShellString(cancelFlagPath);
            var encodedScript = Convert.ToBase64String(Encoding.Unicode.GetBytes(command));

            // The child redirects its own streams to the log so the elevated supervisor never
            // blocks on stdout/stderr pipe EOF when a descendant inherits those handles. Timeout
            // and cancellation are enforced inside the elevated launcher because the non-elevated
            // caller cannot terminate elevated descendants. The child is started directly from
            // the elevated launcher: nesting one more base64 indirection here would triple the
            // UTF-16 encoding and push the outer powershell command line past Windows'
            // 32,767-character CreateProcess limit.
            var childCommand =
                "try { & ([ScriptBlock]::Create([System.Text.Encoding]::Unicode.GetString([System.Convert]::FromBase64String('" + encodedScript + "')))) *> '" + escapedLogPath + "' } " +
                "catch { $_ | Out-File -FilePath '" + escapedLogPath + "' -Append; exit 1 }";
            var escapedChildCommand = childCommand
                .Replace("`", "``", StringComparison.Ordinal)
                .Replace("\"", "`\"", StringComparison.Ordinal)
                .Replace("$", "`$", StringComparison.Ordinal);
            var launcher =
                "$ErrorActionPreference = 'Stop'; " +
                $"$deadline = [DateTime]::UtcNow.AddSeconds({timeoutSeconds}); " +
                "try { " +
                "$psi = New-Object System.Diagnostics.ProcessStartInfo; " +
                "$psi.FileName = 'powershell.exe'; " +
                "$psi.Arguments = \"-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command `\"" + escapedChildCommand + "`\"\"; " +
                "$psi.UseShellExecute = $false; " +
                "$psi.CreateNoWindow = $true; " +
                "$child = [System.Diagnostics.Process]::Start($psi); " +
                "while (-not $child.HasExited) { " +
                $"if (Test-Path -LiteralPath '{escapedCancelFlagPath}') {{ " +
                "& taskkill.exe /PID $child.Id /T /F | Out-Null; " +
                "$child.WaitForExit(10000) | Out-Null; exit 122 } " +
                "if ([DateTime]::UtcNow -ge $deadline) { " +
                "& taskkill.exe /PID $child.Id /T /F | Out-Null; " +
                "$child.WaitForExit(10000) | Out-Null; exit 124 } " +
                "Start-Sleep -Milliseconds 100 }; " +
                "exit $child.ExitCode " +
                "} catch { " +
                $"$_ | Out-File -FilePath '{escapedLogPath}' -Append; exit 1 " +
                "}";
            var encodedLauncher = Convert.ToBase64String(Encoding.Unicode.GetBytes(launcher));

            var elevatedCommand =
                $"$launcher = '{encodedLauncher}'; " +
                "$psi = New-Object System.Diagnostics.ProcessStartInfo; " +
                "$psi.FileName = 'powershell.exe'; " +
                "$psi.Arguments = \"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand $launcher\"; " +
                "$psi.UseShellExecute = $true; " +
                "$psi.Verb = 'runas'; " +
                "try { " +
                "$p = [System.Diagnostics.Process]::Start($psi); " +
                "if ($null -eq $p) { throw 'Elevated process did not start.' }; " +
                "$p.WaitForExit(); exit $p.ExitCode " +
                "} catch { " +
                "$code = 0; $exception = $_.Exception; " +
                "while ($null -ne $exception) { " +
                "if ($exception -is [System.ComponentModel.Win32Exception]) { $code = $exception.NativeErrorCode; break }; " +
                "$exception = $exception.InnerException }; " +
                $"$_ | Out-File -FilePath '{escapedLogPath}' -Append; " +
                "if ($code -eq 1223) { exit 1223 }; exit 1 " +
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
            using var cancelRegistration = cancellationToken.Register(() =>
            {
                try
                {
                    File.WriteAllText(cancelFlagPath, "cancel");
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            });

            process.Start();

            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();

            await process.WaitForExitAsync();
            await Task.WhenAll(stdoutTask, stderrTask);

            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            var logOutput = File.Exists(logPath) ? await File.ReadAllTextAsync(logPath) : "";
            var combined = string.IsNullOrWhiteSpace(logOutput)
                ? (string.IsNullOrEmpty(stderr) ? stdout : $"{stdout}\n{stderr}")
                : logOutput;

            if (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            if (process.ExitCode == TimeoutExitCode)
            {
                return (-1, $"Command timed out after {timeoutSeconds} seconds.");
            }

            return (process.ExitCode, combined.Trim());
        }
        finally
        {
            TryDeleteTempDirectory(invocationDir);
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
