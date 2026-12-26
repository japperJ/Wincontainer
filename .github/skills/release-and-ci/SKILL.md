---
name: release-and-ci
description: Use when changing CI or release pipelines, preparing a release build, publishing the app, or merging a branch that will be validated by CI, especially when editing .github/workflows/ci.yml or release.yml, running a publish, or a locked WinContainers.App.exe blocks a rebuild.
---

# Release and CI Workflow

## Overview

A repeatable loop for changing CI, building a release, and publishing the app in this
repository. Every step ends in verifiable output; do not report success without it.

## 1. Inspect repository status and branch relationships

```powershell
git status --short
git branch --show-current
git log --oneline -10
```

Check where the branch sits relative to its base before merging or tagging:

```powershell
git fetch origin
git log --oneline origin/master..HEAD
git diff --stat origin/master...HEAD
```

- Confirm the working tree is clean before touching shared build outputs, or note which
  changes are yours.
- Do not overwrite unrelated working-tree changes.

## 2. Validate CI workflow changes

Workflows are `.github/workflows/ci.yml` (push to master, pull requests) and
`.github/workflows/release.yml` (tags `v*.*.*`). When editing either:

- Keep each command in its own step. pwsh reports only the last command's exit code, so
  grouping commands lets earlier failures pass.
- Confirm every referenced project path still exists. Removing a test project from
  `WinContainers.slnx` means removing its step from both workflows.
- Keep `actions/checkout@v5`, `actions/setup-dotnet@v5` with `10.0.x`, and
  `actions/upload-artifact@v4` unless the change is explicit.
- `WinContainers.slnx` is XML (`<Solution><Folder><Project Path=.../></Folder></Solution>`),
  not the old `.sln` format. Edit it as XML.
- Re-read the edited YAML and check indentation of `steps`, `run`, and `name` keys by
  hand. There is no YAML linter pinned in this repository, so say the file was reviewed
  rather than claiming it was linted.

## 3. Run focused tests

Target one project at a time; never run the whole solution while other agents share the
checkout.

```powershell
dotnet test tests/WinContainers.Tests.Unit/WinContainers.Tests.Unit.csproj -c Debug --nologo -v q
dotnet test tests/WinContainers.Tests.Integration/WinContainers.Tests.Integration.csproj -c Debug --nologo -v q
```

UI tests need WinAppDriver on port 4723 and are excluded from CI runners.

## 4. Build or publish

```powershell
dotnet build WinContainers.slnx -c Debug --nologo -v q
```

If a clean app build cannot find `WinContainers.Build.FixCulture`, build the custom task
first:

```powershell
dotnet build src/BuildTasks/BuildTasks.csproj
```

Publish before launching the UI:

```powershell
dotnet publish src/WinContainers.App/WinContainers.App.csproj -c Debug -r win-x64 --self-contained -p:PublishTrimmed=false -o publish/WinContainers --nologo -v q
```

Release packaging (requires `vpk`):

```powershell
pwsh tools/build-release.ps1 -Version <version> -Channel Stable
```

Stable versions have no prerelease suffix; Beta versions use
`-<prerelease>` and the Beta channel. The script derives the channel when
omitted and rejects a mismatch. Generate a local signing certificate only when
needed; `*.pfx` is ignored. Tag builds sign when the optional
`WINCONTAINERS_SIGNING_PFX_BASE64` and `WINCONTAINERS_SIGNING_PFX_PASSWORD`
secrets exist, generate an SBOM and SHA-256 checksums with
`tools/write-release-checksums.ps1`, and create GitHub artifact attestations.
See `docs/RELEASE.md` for the release checklist.

## 5. Check for locked processes before rebuilding

A running `publish/WinContainers/WinContainers.App.exe` locks the publish output and
makes the publish fail with a file-in-use error.

```powershell
Get-Process WinContainers.App -ErrorAction SilentlyContinue |
  Select-Object Id, ProcessName, Path
```

Stop it before rebuilding:

```powershell
Get-Process WinContainers.App -ErrorAction SilentlyContinue | Stop-Process -Force
```

Then relaunch with:

```powershell
Start-Process -FilePath publish/WinContainers/WinContainers.App.exe
```

## 6. Summarize what changed and what was verified

Report, in order:

- Files changed, each with a one-line summary.
- Commands actually run and their result (test counts, build result, publish path).
- Anything not verified, and why (for example UI tests needing WinAppDriver).
- Branch state: current branch, base, and whether it is ready to merge or tag.

Do not claim a build or test passed unless its output was observed.
