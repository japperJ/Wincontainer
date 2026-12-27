# WinContainers Release Checklist

This checklist keeps Stable and Beta releases separate and makes sure every
published release has verifiable assets, checksums, an SBOM, and provenance
attestations.

## Channels and tags

| Channel | Tag shape | GitHub release | Velopack channel | Assets |
| --- | --- | --- | --- | --- |
| Stable | `vMAJOR.MINOR.PATCH` (for example `v0.5.0`) | Non-prerelease | `stable` | `WinContainers-stable-Setup.exe`, `WinContainers-stable-Portable.zip`, `WinContainers-<version>-stable-full.nupkg` |
| Beta | `vMAJOR.MINOR.PATCH-beta.N` (for example `v0.5.0-beta.1`) | Prerelease | `beta` | `WinContainers-beta-Setup.exe`, `WinContainers-beta-Portable.zip`, `WinContainers-<version>-beta-full.nupkg` |

Tags must be normalized SemVer with no leading zeros. A tag containing `-` is
always Beta; a tag without `-` is always Stable. `tools/build-release.ps1`
derives the channel from the version when `-Channel` is omitted and rejects an
explicit channel that disagrees with the version.

The app's **Stable** update channel asks Velopack for non-prerelease releases
only. The **Beta** update channel includes prereleases. `update-policy.json`
applies to both channels; bump `updatedAt` whenever its message or
`minimumSupportedVersion` changes.

## Before tagging

- [ ] `master` is green in CI (build, unit tests, integration tests).
- [ ] The version is chosen and matches the channel (`vX.Y.Z` for Stable,
      `vX.Y.Z-beta.N` for Beta).
- [ ] `README.md` and `docs/` describe the current features and documented
      boundaries accurately.
- [ ] `update-policy.json` is reviewed and its `updatedAt` is current if it
      changed.
- [ ] Release notes are drafted using the template below.
- [ ] Optional signing secrets are configured if the release should be
      Authenticode-signed (see [Signing](#signing)).
- [ ] For Stable releases after the first WinGet package is merged, the
      `WINGET_TOKEN` repository secret is configured (classic PAT with
      `public_repo` scope; see [WinGet](#winget)).

## Build and verify

Pushing a `v*.*.*` tag runs `.github/workflows/release.yml`. The workflow:

1. Builds the solution in Release and runs unit and integration tests.
2. Builds the Velopack installer, portable ZIP, full/delta packages, and
   `update-policy.json` with `tools/build-release.ps1`.
3. Optionally signs the app payload and installer bootstrapper when
   `WINCONTAINERS_SIGNING_PFX_BASE64` and
   `WINCONTAINERS_SIGNING_PFX_PASSWORD` repository secrets are present.
4. Generates an SPDX JSON SBOM for the published app payload.
5. Generates `WinContainers-<tag>-checksums.json` with SHA-256 hashes for every
   release asset and validates it with `tools/test-release-contracts.ps1`.
6. Creates GitHub artifact attestations for build provenance and for the SBOM.
7. Uploads the complete `release/` directory as a workflow artifact.

After the workflow succeeds, verify the uploaded artifacts before publishing a
GitHub Release:

```powershell
pwsh tools/test-release-contracts.ps1 `
  -PolicyPath release/update-policy.json `
  -ChecksumPath release/WinContainers-vX.Y.Z-checksums.json
```

Check the checksum manifest lists the installer, portable ZIP, full update
package, metadata files, `update-policy.json`, and the SBOM, and that no
checksum entry points at the checksum manifest itself.

If the workflow produced attestations, verify them with the GitHub CLI:

```powershell
gh attestation verify release/WinContainers-stable-Setup.exe -R japperJ/Wincontainer
gh attestation verify release/WinContainers-stable-Portable.zip -R japperJ/Wincontainer
```

## Publish

Use the local release script from a clean checkout of the tagged commit:

```powershell
.\scripts\publish-release.ps1 -Tag vX.Y.Z
```

The script builds the release, generates and validates the checksum manifest,
creates a draft GitHub Release, and attaches every asset in the checksum
manifest plus the checksum manifest itself. Review the draft, then publish it
with `-Publish` (or publish the draft in the GitHub UI). Stable tags create a
normal release; Beta tags pass `--prerelease` and remain available through the
Beta update channel.

If the release was built by the tag workflow instead, download the workflow
artifact and attach all files from `release/` to the GitHub Release, including
`WinContainers-<tag>-checksums.json` and the SBOM. Do not mark a Stable tag as a
prerelease.

## Signing

Signing is optional so local and fork builds still succeed without
credentials. Signing credentials must never be committed; `*.pfx` is ignored.

### GitHub Actions (optional)

Add these repository secrets to sign tag builds:

- `WINCONTAINERS_SIGNING_PFX_BASE64` - base64-encoded Authenticode `.pfx`.
- `WINCONTAINERS_SIGNING_PFX_PASSWORD` - password for the `.pfx`.

When the secrets are absent, the workflow logs that it is building unsigned
artifacts and continues. When they are present, the workflow writes the PFX to
a temporary runner path, signs the Velopack payload and the final installer
bootstrapper with SHA-256 and a timestamp, and removes the temporary PFX.

### Local or manual signing

For a local PFX, pass it to the build script (or set
`WINCONTAINERS_PFX_PASSWORD` instead of `-PfxPassword`):

```powershell
pwsh tools/build-release.ps1 -Version 0.5.0 -Channel Stable `
  -PfxPath C:\secure\WinContainers-signing.pfx `
  -PfxPassword '<password>'
```

`scripts/publish-release.ps1` accepts the same `-PfxPath` and `-PfxPassword`
parameters. Signing is opt-in: a local `tools/WinContainers-dev.pfx` is never
picked up automatically. A self-signed certificate generated by
`tools/generate-cert.ps1` is for local testing only; public Stable releases
should use a trusted Authenticode certificate. If artifacts were built
unsigned, sign the installer and app binaries manually with `signtool.exe`
before publishing, then regenerate the checksum manifest with
`tools/write-release-checksums.ps1` so the published hashes match the signed
files.

## WinGet

Stable releases are submitted to WinGet as `japperJ.WinContainers`. The package
uses the versioned `WinContainers-stable-Setup.exe` asset as an `exe` installer
with `--silent`, x64, per-user scope, Windows 11 minimum, and
`RequireExplicitUpgrade: true`; the in-app Velopack updater stays primary. Beta
prereleases are excluded. Never replace an already-published release asset:
the WinGet manifest pins its SHA-256.

The first version is submitted manually with `wingetcreate new` and requires
the Microsoft CLA. After the package exists in `microsoft/winget-pkgs`,
`.github/workflows/winget.yml` submits update PRs for published Stable releases
using pinned official `wingetcreate` and the `WINGET_TOKEN` repository secret
(classic PAT, `public_repo` scope). See [releases.md](releases.md#winget) for
the update policy and manual workflow-dispatch fallback.

## Release notes template

```markdown
## Highlights

- ...

## Features

- ...

## Documented boundaries

- ...

## Upgrade notes

- Minimum supported version: ...
- Update policy changes: ...
- Signing / verification notes: ...

## Known issues

- ...

## Verification

- SHA-256 checksums: `WinContainers-<tag>-checksums.json`
- SBOM: `WinContainers-<tag>-sbom.spdx.json`
- Attestations: `gh attestation verify <asset> -R japperJ/Wincontainer`
```

## After publishing

- [ ] The GitHub Release is non-prerelease for Stable and prerelease for Beta.
- [ ] The release contains the installer, portable ZIP, full update package,
      checksum manifest, SBOM, and `update-policy.json`.
- [ ] `gh attestation verify` succeeds for the published assets when the
      workflow created attestations.
- [ ] The app's Stable channel sees the new non-prerelease release; the Beta
      channel still sees prereleases.
- [ ] For a Stable release, the WinGet update PR was opened by
      `.github/workflows/winget.yml` or submitted manually with
      `wingetcreate update`; the first package version used `wingetcreate new`.
- [ ] Release notes cover features, documented boundaries, upgrade notes, and
      known issues.
