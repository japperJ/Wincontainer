# Distribute WinContainers through WinGet with GitHub Releases

WinContainers publishes Stable releases to the Windows Package Manager community
repository as `japperJ.WinContainers`, using the versioned GitHub Release asset
`WinContainers-stable-Setup.exe` as an `exe` installer with `--silent`, x64,
per-user scope, and a Windows 11 minimum. `WinContainers` is the product-facing
name, while `Wincontainer` remains the repository and project name; the
installer writes `WinContainers` as its display name and `japperJ` as its
publisher so Apps & Features correlates with the manifest.

The in-app Velopack updater remains the primary update path, so the manifest
sets `RequireExplicitUpgrade: true`: `winget upgrade --all` skips WinContainers
while explicit `winget upgrade japperJ.WinContainers` still installs the
published manifest version. Beta prereleases are not submitted to WinGet
because a prerelease version would sort above the current Stable version in the
same package. Releases are submitted unsigned initially because WinGet does not
require Authenticode for non-MSIX `.exe` installers and a self-signed
certificate would not remove SmartScreen warnings; a trusted certificate can be
added later without changing the package identity. The local development PFX is
therefore never picked up automatically. The first manifest is submitted
manually with `wingetcreate new` because the community repository needs an
existing package for updates and requires the contributor to complete the
Microsoft CLA.

## Considered options

- Let WinGet own updates and disable the in-app updater: rejected because
  portable builds and the existing Stable/Beta channel UI depend on Velopack,
  and users already confirm in-app downloads.
- Publish Beta prereleases through the same WinGet identifier: rejected because
  WinGet would offer a newer Beta to Stable users.
- Use the community `winget-releaser` action: rejected because it is a
  third-party action requiring a fork and a broad classic PAT; pinned official
  `wingetcreate` in a workflow covers the post-bootstrap update path.
- Block WinGet submission until Authenticode signing is available: rejected
  because signing is not a WinGet requirement for an `.exe` and would delay
  distribution without eliminating SmartScreen reputation risk.

## Consequences

- Every published Stable release must keep its installer asset immutable; the
  manifest pins `InstallerSha256`. Cut a new version instead of replacing an
  existing asset.
- After the first manifest is merged, `.github/workflows/winget.yml` submits
  update PRs on published Stable releases using the `WINGET_TOKEN` secret
  (classic PAT with `public_repo` scope).
- The README advertises `winget install --id japperJ.WinContainers --exact`
  only after the package is live.
