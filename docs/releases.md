# WinContainers Releases

## Versioning

Release versions come from SemVer Git tags. Use `v1.2.3` for Stable and
`v1.2.3-beta.1` for Beta. The tag is passed to .NET assembly metadata and
Velopack, so no separate application version should be edited.

Tags must be normalized SemVer: no leading zeros in the major, minor or patch
identifiers. `vpk` rewrites `0.2.00-beta.1a` to `0.2.0-beta.1a` when it names
the update packages, while Velopack's updater derives the expected package name
from the raw tag. The two never match, so the release publishes without an
installable update package. `scripts/publish-release.ps1` rejects such tags.

## Local Release

Run from the repository root in PowerShell:

```powershell
.\scripts\publish-release.ps1 -Tag v1.2.3
```

The command builds the existing Velopack installer, portable ZIP, full and
delta packages. ISO files are intentionally not part of normal builds or
GitHub Releases. It creates a draft
GitHub Release by default. Add `-Publish` only after reviewing the draft.
Use `-Force` to remove a failed local output directory before rebuilding.

Release assets are selected from the `assets.<channel>.json` manifest that
Velopack writes, not from name matching. The script fails the run unless that
manifest declares exactly one full package named
`WinContainers-<version>-<channel>-full.nupkg` and every declared asset exists,
and unless no unlisted package, ZIP or EXE is left in the output directory.

Stable tags create normal GitHub releases and use the Stable update channel.
Beta tags create GitHub prereleases and use the Beta update channel.
`tools/build-release.ps1` derives the channel from the version when `-Channel`
is omitted and rejects a channel that disagrees with the version.

Unsigned releases are supported. Signing is opt-in: pass a local PFX explicitly
to `tools/build-release.ps1` or `scripts/publish-release.ps1` with `-PfxPath`
and `-PfxPassword` (or `WINCONTAINERS_PFX_PASSWORD`); signing credentials must
never be committed. A local `tools/WinContainers-dev.pfx` is never picked up
automatically. Tag builds sign automatically when the optional
`WINCONTAINERS_SIGNING_PFX_BASE64` and `WINCONTAINERS_SIGNING_PFX_PASSWORD`
repository secrets are configured. See [RELEASE.md](RELEASE.md) for the full
checklist, signing details, and release-notes template.

## WinGet

Stable releases are published to the Windows Package Manager community
repository as `japperJ.WinContainers`. The package installs
`WinContainers-stable-Setup.exe` as an `exe` installer with `--silent`, x64,
per-user scope, a Windows 11 minimum, and `RequireExplicitUpgrade: true`. Beta
prereleases are not submitted to WinGet.

The in-app Velopack updater remains the primary update path. Because the
manifest sets `RequireExplicitUpgrade: true`, `winget upgrade --all` skips
WinContainers while an explicit `winget upgrade japperJ.WinContainers` still
works. Each published Stable release must keep `WinContainers-stable-Setup.exe`
immutable so the manifest's `InstallerSha256` keeps matching.

The first package version is submitted manually with `wingetcreate new` and
must complete the Microsoft CLA process. After that package is merged,
`.github/workflows/winget.yml` submits update pull requests for published Stable
releases using the official `wingetcreate` tool and the `WINGET_TOKEN`
repository secret (a classic PAT with `public_repo` scope). The workflow skips
prereleases and can also be run with `workflow_dispatch` for a specific stable
tag. The `winget install --id japperJ.WinContainers --exact` command belongs in
the README only after the package is live.

## CI

Pull requests and pushes to `master` run build and unit-test CI. A `v*.*.*` tag
runs the Windows release build, generates an SPDX SBOM and
`WinContainers-<tag>-checksums.json`, creates GitHub artifact attestations for
build provenance and the SBOM, and uploads the generated artifacts for review;
it does not publish a GitHub Release automatically.

## Update Policy

`update-policy.json` is a public contract consumed by release tooling. It uses
schema version 1 and currently has no mandatory-update floor beyond `0.0.0`.
The app checks the selected channel silently at most once every 24 hours.
Users explicitly confirm downloads and can defer optional updates.
