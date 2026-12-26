# Contributing to WinContainers

Thanks for helping improve WinContainers. This guide covers local setup, architecture rules, tests, and pull request expectations.

For security vulnerabilities, follow [SECURITY.md](SECURITY.md) and report privately through GitHub Security Advisories. Do not open a public issue for a vulnerability.

## Before you start

- Search existing issues and pull requests before opening a new one.
- Open an issue to discuss larger features or behavior changes before investing in a large patch.
- Catalog template requests and changes belong in [`japperJ/wincontainer-templates`](https://github.com/japperJ/wincontainer-templates); see its `CONTRIBUTING.md`.
- Keep changes focused. Avoid unrelated formatting, refactoring, or generated-file churn.
- By contributing, you agree that your contributions are licensed under the repository's [MIT License](LICENSE).

## Requirements

- Windows 11.
- .NET 10 SDK (`net10.0`).
- WSL 2.9.3 or higher with virtualization enabled (`wsl --update`) and WSLC (`wslc.exe`) for runtime work.
- `pwsh` for release/packaging scripts; `vpk` only when packaging releases.

## Build and test

Run commands from the repository root:

```powershell
dotnet build WinContainers.slnx -c Debug --nologo -v q
dotnet test tests/WinContainers.Tests.Unit/WinContainers.Tests.Unit.csproj -c Debug --nologo -v q
dotnet test tests/WinContainers.Tests.Integration/WinContainers.Tests.Integration.csproj -c Debug --nologo -v q
```

- Nullable reference types and warnings-as-errors are enabled in `Directory.Build.props`; keep the build warning-free.
- Target a test project rather than the whole solution while iterating, and use `--filter` for focused runs. Run the relevant unit and integration tests before opening a PR.
- The UI and Playwright tests need WinAppDriver/environment setup and are not run on hosted CI; describe any manual UI verification in the PR.
- If a clean app build cannot find `WinContainers.Build.FixCulture`, build the custom MSBuild task first:
  `dotnet build src/BuildTasks/BuildTasks.csproj -c Debug --nologo -v q`
- After changing code, publish before launching the UI:
  `dotnet publish src/WinContainers.App/WinContainers.App.csproj -c Debug -r win-x64 --self-contained -p:PublishTrimmed=false -o publish/WinContainers --nologo -v q`
- A running `publish/WinContainers/WinContainers.App.exe` locks the publish output; kill that process before rebuilding.
- Release packaging is `pwsh tools/build-release.ps1 -Version <version>` and requires `vpk`; ISO files are not generated or published. Run `pwsh tools/generate-cert.ps1` only when a local signing certificate is needed. Do not commit `*.pfx`, `bin/`, `obj/`, `publish/`, or `release/` outputs.
- If you change the README's elevation or session wording, run the README contract test:
  `dotnet test tests/WinContainers.Tests.Unit/WinContainers.Tests.Unit.csproj -c Debug --filter "FullyQualifiedName~Readme_ShouldDescribeInstallTimeOnlyElevationAndNonElevatedDefaultSession"`

## Architecture and layering rules

Read [AGENTS.md](AGENTS.md), [GLOSSARY.md](GLOSSARY.md), and the [ADRs](docs/adr/) before changing architecture or security-sensitive behavior.

- **Single executable:** `src/WinContainers.App` is the only executable. It starts `WinContainers.Service.Host.ServiceHost` in-process and hosts the WinUI UI and Kestrel REST/MCP API in the same process.
- **Layer ownership:** `WinContainers.Core` owns shared commands/models and the Template Catalog; `WinContainers.Runtime` owns WSLC execution, parsing, planning, persistence, and runtime models; `WinContainers.Service` owns REST and MCP endpoint definitions; `WinContainers.AI` routes assistant tools through the same reviewed and approved paths.
- **Template Catalog:** keep the single `ITemplateCatalog`/`TemplateCatalog` implementation in `src/WinContainers.Core/Templates`. The desktop app and MCP Service share it via `AddWincontainerTemplateCatalog()`; the App's `TemplateCatalogService` is only an adapter.
- **WSLC-only runtime:** all container, image, network, volume, and Compose operations go through `WinContainers.Runtime.WslcDriver` and typed `IWslcDriver` methods. Do not add PowerShell, nerdctl, LXC, Docker Desktop, a container SDK runtime, or a raw-argument pass-through. Preserve `WslcDriver`'s temp working directory, WSL keep-alive, and process cleanup behavior.
- **Security invariants:** preserve fail-closed reviews, value-free previews, single-use expiring tokens, DPAPI protection for stored configuration/secrets, redaction across REST/MCP/AI/logs, fail-closed human approval for destructive MCP/AI tools, and the documented process-argument secret caveat. Follow ADR-0001 through ADR-0006.
- **WinUI conventions:** commands inside `DataTemplate`s use code-behind `Click` handlers that read the button's `DataContext` and call the ViewModel; property-only template bindings use `x:Bind` with `x:DataType`; update `ContainersViewModel.ContainerItems` with `Clear()`/`Add()` rather than replacing the collection; keep `ContainerCardData` notifications; change 10-second container polling only with an explicit product reason.

## Tests and documentation

- Add or update tests for behavior changes. Security-sensitive changes (auth, remote API, DPAPI, secrets/redaction, review tokens, MCP elicitation, elevation/session handling) require focused tests and a security note in the PR.
- Update user-facing documentation when behavior changes. Keep README claims, requirements, security model, boundaries, and MCP tool tables accurate to the code; do not document capabilities that are not implemented.
- Record architectural decisions in `docs/adr/` using the next sequential number, and update [GLOSSARY.md](GLOSSARY.md) when introducing or changing domain terms.
- Release history follows the convention in [CHANGELOG.md](CHANGELOG.md); [GitHub Releases](https://github.com/japperJ/Wincontainer/releases) is the canonical changelog, and packaging/versioning is documented in [docs/releases.md](docs/releases.md).

## Pull request expectations

- Fill in the pull request template and explain the why, what changed, testing performed, and risks or follow-ups.
- Keep the diff focused, do not overwrite unrelated working-tree changes, and do not include secrets, tokens, private keys, personal data, or generated outputs.
- CI must pass the solution build, unit tests, and integration tests. The CodeQL and OpenSSF Scorecard workflows provide additional checks; fix new alerts or explain false positives.
- Reference the related issue in the PR description when one exists, and use clear commit messages.
- Dependency updates are managed through Dependabot for NuGet and GitHub Actions; keep package versions centralized in `Directory.Packages.props` and explain major upgrades.
- Respond to review feedback and keep the PR current with `master`. Maintainers may ask for changes, split a PR, or close a stale PR.

## Issues, labels, and good first issues

- Use the issue forms for bug reports, feature requests, and documentation issues. Report vulnerabilities through [SECURITY.md](SECURITY.md), never in a public issue.
- Maintainer triage labels are documented in [docs/agents/triage-labels.md](docs/agents/triage-labels.md): `needs-triage`, `needs-info`, `ready-for-agent`, `ready-for-human`, and `wontfix`.
- Standard labels include `bug`, `enhancement`, `documentation`, `security`, `question`, `duplicate`, `invalid`, `dependencies`, `.NET`, `good first issue`, and `help wanted`.
- **`good first issue`:** a small, well-scoped task with clear acceptance criteria, relevant files, and verification steps. Avoid tasks requiring deep architectural knowledge, privileged runtime access, or security-sensitive changes. Contributors can comment on the issue to claim it and ask questions.
- **`help wanted`:** useful work that maintainers cannot prioritize or that needs specific expertise; include context, acceptance criteria, and verification expectations. These are not necessarily beginner-friendly.
- Maintainers assign `good first issue` and `help wanted`; contributors should not add maintainer labels unilaterally. Use `ready-for-agent`/`ready-for-human` for agent-vs-human implementation triage.
