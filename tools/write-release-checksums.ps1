[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$ReleaseDir,
    [Parameter(Mandatory = $true)][string]$Tag,
    [Parameter(Mandatory = $false)][string]$OutputPath
)

$ErrorActionPreference = "Stop"
# Strict SemVer: numeric identifiers must not carry leading zeros, otherwise vpk
# normalizes the version and the packed asset names stop matching the release tag.
$strictNumber = '0|[1-9]\d*'
$semverPattern = "($strictNumber)\.($strictNumber)\.($strictNumber)(?:-[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?"
if ($Tag -notmatch "^v$semverPattern$") {
    throw "Tag must be a normalized SemVer value without leading zeros: $Tag"
}

$version = $Tag.Substring(1)
$channel = if ($version.Contains("-")) { "beta" } else { "stable" }
$releaseRoot = (Resolve-Path -LiteralPath $ReleaseDir).Path
$assetManifestPath = Join-Path $releaseRoot "assets.$channel.json"
if (-not (Test-Path -LiteralPath $assetManifestPath)) {
    throw "Missing Velopack asset manifest: $assetManifestPath"
}

$declared = @(Get-Content -LiteralPath $assetManifestPath -Raw | ConvertFrom-Json)
if ($declared.Count -eq 0) {
    throw "Velopack asset manifest is empty: $assetManifestPath"
}

# vpk writes the exact file names the updater needs into assets.<channel>.json.
# Select from that manifest instead of matching names against the version string:
# vpk normalizes versions, so a name-based filter silently drops the update
# packages and ships a release the in-app updater can never install.
$full = @($declared | Where-Object { $_.Type -eq "Full" })
if ($full.Count -ne 1) {
    throw "Velopack asset manifest must declare exactly one Full package; found $($full.Count)."
}
$expectedFull = "WinContainers-$version-$channel-full.nupkg"
if ($full[0].RelativeFileName -ne $expectedFull) {
    throw "Velopack packed the full update package as '$($full[0].RelativeFileName)' but the tag requires '$expectedFull'. Retag with a normalized SemVer version before publishing."
}

$names = [System.Collections.Generic.List[string]]::new()
foreach ($entry in $declared) {
    if ([string]::IsNullOrWhiteSpace($entry.RelativeFileName)) {
        throw "Velopack asset manifest contains an entry without RelativeFileName."
    }
    $names.Add([string]$entry.RelativeFileName)
}
foreach ($requiredName in @("releases.$channel.json", "RELEASES-$channel", "assets.$channel.json")) {
    $names.Add($requiredName)
}
foreach ($optionalName in @(
    "update-policy.json",
    "WinContainers-$channel-Setup.exe",
    "WinContainers-$channel-Portable.zip"
)) {
    if (Test-Path -LiteralPath (Join-Path $releaseRoot $optionalName)) {
        $names.Add($optionalName)
    }
}

# CI writes the SBOM next to the release assets so it is checksummed and attached
# with the rest of the release. Local builds may do the same.
Get-ChildItem -LiteralPath $releaseRoot -File -Filter "WinContainers-$Tag-sbom.*" -ErrorAction SilentlyContinue |
    ForEach-Object { $names.Add($_.Name) }

$uniqueNames = @($names | Sort-Object -Unique)
$checksumName = "WinContainers-$Tag-checksums.json"
if ($uniqueNames -contains $checksumName) {
    throw "Checksum manifest must not checksum itself."
}

$missing = @($uniqueNames | Where-Object { -not (Test-Path -LiteralPath (Join-Path $releaseRoot $_)) })
if ($missing.Count -gt 0) {
    throw "Missing release asset(s): $($missing -join ', ')"
}

$checksumEntries = foreach ($name in $uniqueNames) {
    $path = Join-Path $releaseRoot $name
    $item = Get-Item -LiteralPath $path
    $hash = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
    [ordered]@{ name = $name; sizeBytes = $item.Length; sha256 = $hash }
}

if (-not $OutputPath) {
    $OutputPath = Join-Path $releaseRoot $checksumName
}
$outputFull = [System.IO.Path]::GetFullPath($OutputPath)
$manifest = [ordered]@{
    schemaVersion = 1
    releaseTag = $Tag
    channel = $channel
    algorithm = "sha256"
    assets = @($checksumEntries)
}
$manifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $outputFull -Encoding utf8NoBOM
Write-Output "Wrote checksum manifest: $outputFull"
