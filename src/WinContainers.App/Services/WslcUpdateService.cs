using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using WinContainers.Core;
using WinContainers.Core.Models;

namespace WinContainers_App.Services;

public sealed record WslcUpdateInfo(string Version, string FileName, string DownloadUrl, string Sha256);

public sealed class WslcUpdateService
{
    // Paged deep enough that a run of preview-ring releases cannot push the newest
    // generally available build off the first page.
    private const string ReleasesUrl = "https://api.github.com/repos/microsoft/WSL/releases?per_page=50";
    private readonly HttpClient _http;

    public WslcUpdateService(HttpClient httpClient)
    {
        _http = httpClient;
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("WinContainers", "1.0"));
    }

    /// <summary>
    /// Resolves the newest generally available WSLC release, ignoring what is installed.
    /// Onboarding needs an installer even on machines where wslc is not present at all.
    /// </summary>
    public Task<WslcUpdateInfo?> GetLatestReleaseAsync(CancellationToken cancellationToken = default) =>
        FindReleaseAsync(minimumVersion: null, cancellationToken);

    public async Task<WslcUpdateInfo?> CheckForUpdateAsync(string installedVersion, CancellationToken cancellationToken = default)
    {
        var installed = ParseVersion(installedVersion);
        if (installed is null)
        {
            return null;
        }

        return await FindReleaseAsync(installed, cancellationToken);
    }

    private async Task<WslcUpdateInfo?> FindReleaseAsync(Version? minimumVersion, CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(ReleasesUrl, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

        WslcUpdateInfo? newest = null;
        foreach (var release in document.RootElement.EnumerateArray())
        {
            // Preview-ring builds are not offered to users; only generally available releases qualify.
            if (release.TryGetProperty("prerelease", out var prerelease) &&
                prerelease.ValueKind is JsonValueKind.True)
            {
                continue;
            }

            if (!release.TryGetProperty("tag_name", out var tagElement))
            {
                continue;
            }

            var version = ParseVersion(tagElement.GetString());
            if (version is null || (minimumVersion is not null && version <= minimumVersion))
            {
                continue;
            }

            foreach (var asset in release.GetProperty("assets").EnumerateArray())
            {
                var name = asset.GetProperty("name").GetString() ?? string.Empty;
                if (!IsX64MsiAsset(name, version))
                {
                    continue;
                }

                var digest = asset.GetProperty("digest").GetString() ?? string.Empty;
                if (!digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var update = new WslcUpdateInfo(
                    version.ToString(),
                    name,
                    asset.GetProperty("browser_download_url").GetString() ?? string.Empty,
                    digest["sha256:".Length..]);

                if (newest is null || ParseVersion(newest.Version) < version)
                {
                    newest = update;
                }
            }
        }

        return newest;
    }

    /// <summary>
    /// Matches assets named <c>wsl.{version}.{build}.x64.msi</c>. The match is anchored on the build
    /// number so version 3.0.1 cannot pick up a 3.0.10 asset, which a prefix comparison would allow.
    /// </summary>
    private static bool IsX64MsiAsset(string assetName, Version version)
    {
        var prefix = $"wsl.{version}.";
        const string suffix = ".x64.msi";
        if (assetName.Length <= prefix.Length + suffix.Length ||
            !assetName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            !assetName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        foreach (var c in assetName[prefix.Length..^suffix.Length])
        {
            if (!char.IsAsciiDigit(c))
            {
                return false;
            }
        }

        return true;
    }

    public async Task InstallAsync(WslcUpdateInfo update, CancellationToken cancellationToken = default)
    {
        // Download, verify, and install in one elevated process inside an admin-only staging
        // directory so the unprivileged process never stages an installer that is later elevated.
        var script =
            "$ErrorActionPreference = 'Stop'; " +
            "$stageDir = Join-Path $env:ProgramData ('WinContainers\\wslc-' + [guid]::NewGuid().ToString('N')); " +
            "$path = Join-Path $stageDir 'wslc.msi'; " +
            "New-Item -ItemType Directory -Path $stageDir -Force | Out-Null; " +
            "icacls.exe $stageDir /inheritance:r /grant:r '*S-1-5-32-544:(OI)(CI)(F)' '*S-1-5-18:(OI)(CI)(F)' | Out-Null; " +
            "try { " +
            $"$expected = '{EscapePowerShellString(update.Sha256.ToUpperInvariant())}'; " +
            $"Invoke-WebRequest -UseBasicParsing -Uri '{EscapePowerShellString(update.DownloadUrl)}' -OutFile $path; " +
            "$file = [System.IO.File]::Open($path,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read); " +
            "try { $hashAlgorithm = [System.Security.Cryptography.SHA256]::Create(); " +
            "try { $hash = [BitConverter]::ToString($hashAlgorithm.ComputeHash($file)).Replace('-', '') } finally { $hashAlgorithm.Dispose() }; " +
            "if ($hash -ne $expected) { throw 'WSLC installer hash verification failed.' }; " +
            "$installer = Start-Process msiexec.exe -ArgumentList '/i', $path, '/qn', '/norestart' -Wait -PassThru; " +
            "if ($installer.ExitCode -notin @(0, 3010)) { throw ('WSLC installation failed with exit code ' + $installer.ExitCode + '.') } " +
            "} finally { $file.Dispose() } " +
            "} finally { if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue }; if (Test-Path -LiteralPath $stageDir) { Remove-Item -LiteralPath $stageDir -Recurse -Force -ErrorAction SilentlyContinue } }";
        var encodedCommand = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

        using var installer = Process.Start(new ProcessStartInfo
        {
            FileName = "powershell.exe",
            UseShellExecute = true,
            Verb = "runas",
            Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encodedCommand}"
        }) ?? throw new InvalidOperationException("Could not start the WSLC installer.");

        await installer.WaitForExitAsync(cancellationToken);
        if (installer.ExitCode is not (0 or 3010))
        {
            throw new InvalidOperationException($"WSLC installation failed with exit code {installer.ExitCode}.");
        }
    }

    private static string EscapePowerShellString(string value) =>
        value.Replace("'", "''", StringComparison.Ordinal);

    private static Version? ParseVersion(string? value)
    {
        var formatted = value is null ? string.Empty : WslcVersionFormatter.Format(value);
        return Version.TryParse(formatted, out var version) ? version : null;
    }
}
