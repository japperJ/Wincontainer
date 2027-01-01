# WinContainers

![WinContainers](src/WinContainers.App/Assets/Wide310x150Logo.scale-200.png)

[![CI](https://github.com/japperJ/Wincontainer/actions/workflows/ci.yml/badge.svg?branch=master)](https://github.com/japperJ/Wincontainer/actions/workflows/ci.yml)
[![Latest release](https://img.shields.io/github/v/release/japperJ/Wincontainer?label=release)](https://github.com/japperJ/Wincontainer/releases)
[![License: MIT](https://img.shields.io/badge/license-MIT-green.svg)](LICENSE)
[![Windows 11](https://img.shields.io/badge/Windows-11-0078D4?logo=windows)](#requirements)
[![CodeQL](https://github.com/japperJ/Wincontainer/actions/workflows/codeql.yml/badge.svg?branch=master)](https://github.com/japperJ/Wincontainer/actions/workflows/codeql.yml)
[![OpenSSF Scorecard](https://api.scorecard.dev/projects/github.com/japperJ/Wincontainer/badge)](https://scorecard.dev/viewer/?uri=github.com/japperJ/Wincontainer)

**The native Windows desktop manager for Microsoft's WSL Containers runtime (`wslc`).**  
WinContainers is a lightweight WinUI 3 app for containers, Docker Compose Projects (**Stacks**), live logs, a 138-template catalog, MCP, and an optional AI assistant — with **no Docker Desktop required**.

## What It Does

- **Containers** — group containers by Compose Project, start/stop/remove whole groups and rename groups as a UI-only display label, view WSLC runtime-wide stats, and manage individual containers (start/stop/remove, inspect, terminal, LAN access, logs).
- **Images** — pull, build from a Dockerfile, inspect, remove, load a `.tar` image (path or base64), and upload large images in chunks.
- **Volumes & networks** — list, create, inspect, and remove resources.
- **Compose Projects / Stacks** — import a Compose file by paste or file path (with `.env`, overrides, profiles, anchors, and full interpolation), inspect a value-free Compatibility Review, and apply **Up / Restart / Stop / Down / Remove** with ownership-safe cleanup.
- **Live logs & detached Log Windows** — stream container logs over SSE with polling fallback; pop out container Logs or the Output pane into top-level Log Windows with always-on-top, wrap, pause/resume, copy, clear, level filter, and remembered geometry.
- **Template Catalog** — browse and search **138 first-party templates across 16 categories**, load single-container templates into Create Container or multi-service templates into Stacks, and install validated templates through preview, explicit approval, readiness checks, and non-secret provenance.
- **Built-in MCP server** — connect Copilot, Cursor, Claude, and other MCP clients to containers, images, volumes, networks, templates, and saved Compose Projects with human approval for mutations.
- **Optional AI assistant** — manage containers in natural language with OpenAI-compatible endpoints or local Ollama; Compose deployments go through the same reviewed and expressly approved path.
- **Onboarding & updates** — detect WSL2, virtualization, and WSLC prerequisites; install or update WSLC; check Stable or Beta app updates; run portable or install with the Windows setup executable. Active downloads show a title-bar indicator and inline progress in Settings.

## Screenshots

| Containers | Compose Projects (Stacks) |
| --- | --- |
| ![Containers page showing containers and Compose project groups](docs/images/screenshots/containers.png) | ![Stacks page showing saved Compose Projects with lifecycle actions](docs/images/screenshots/stacks.png) |

![Template Catalog showing search, categories, and catalog templates](docs/images/screenshots/template-catalog.png)

## Table of Contents

- [Screenshots](#screenshots)
- [Why WinContainers?](#why-wincontainers)
- [Desktop workspace](#desktop-workspace)
- [Security and trust model](#security-and-trust-model)
- [Current boundaries](#current-boundaries)
- [Requirements](#requirements)
- [Download](#download)
- [Template Catalog](#template-catalog)
- [Compose Projects (Stacks)](#compose-projects-stacks)
- [Logs and detached Log Windows](#logs-and-detached-log-windows)
- [How-to Guides](#how-to-guides)
- [Build From Source](#build-from-source)
- [Runtime architecture](#runtime-architecture)
- [MCP Server](#mcp-server)
- [AI Assistant](#ai-assistant)
- [Runtime](#runtime)
- [Open Source](#open-source)

## Why WinContainers?

WinContainers is intentionally focused rather than a Docker Desktop clone:

- **WSLC-native, no second runtime** — `wslc.exe` is the only container engine. The app runs non-elevated and shares the same `wslc-cli-<user>` session as your shell, scripts, and CI; no Docker Desktop, daemon, or Kubernetes layer is required. MIT licensed.
- **Built-in MCP server with guarded automation** — Streamable HTTP MCP at `/mcp`, a packaged `deploying-to-wincontainer` operational skill, local-only access by default, bearer-token + HTTPS guardrails for remote clients, and fail-closed human Allow/Deny elicitation for destructive tools.
- **One fail-closed review model** — Compose Projects, image builds, templates, and AI/MCP mutations use shared validated contracts rather than separate planners. Compatibility Reviews are value-free, bound to single-use expiring tokens, re-planned against fresh inventory, and backed by real `wslc` capability probes; stale or blocked reviews cannot be applied.
- **Image Build everywhere** — build Dockerfiles from the Images page, REST (`POST /api/images/build`), MCP/AI `build_image`, or Compose `build:`. Build Arguments stay protected and redacted, output is bounded to a 256 KiB tail with a 30-minute timeout, and registry-policy denials are classified as `policy_blocked`.
- **Deep log and access tooling** — SSE log streaming with polling fallback, detached always-on-top Log Windows (per-source geometry, wrap, pause/resume, level filter, copy, clear, Output pop-out), and a confirmation-gated LAN access toggle for published ports.
- **138-template catalog with explicit trust tiers** — browse and search 138 first-party templates across 16 categories from the [`wincontainer-templates`](https://github.com/japperJ/wincontainer-templates) catalog (commit-pinned, SHA-256 verified, with access, credential, volume, setup, and verification metadata). Templates that declare a versioned, validated install definition (digest-pinned image, single service, typed parameters, named secrets, fixed readiness check) can use the guarded preview → approval → install → readiness → provenance flow; multi-service templates open Stacks and single-service templates open Create Container. Raw Compose text is never inferred as an install definition and never executed as one.
- **Protected values by default** — DPAPI-protected configuration, staged read-only Compose secrets/configs, redaction in API/MCP/AI/UI outcomes, and an explicit warning when `wslc` requires secret values on the process command line.

**Best fit:** developers who want a lightweight, non-elevated WSLC desktop manager and safe, approval-gated MCP automation for AI assistants. **Not a fit:** anyone who needs Kubernetes/k3s, multi-session aggregation, or a full Docker Desktop–style image/registry suite — see [Current boundaries](#current-boundaries).

## Desktop workspace

Everything below is available in the WinUI app alongside the REST, MCP, and AI surfaces:

| Area | What you can do |
|---|---|
| **Containers** | Group containers by Compose Project or group, expand/collapse groups, start/stop/remove a whole group, rename a group as a UI-only display label, and act on individual containers. Shows a WSLC runtime-wide stats summary (CPU, working set, private bytes, measured `wslc` processes). |
| **Create Container** | Search Docker Hub images, set a container name, add port mappings and named or bind-mount volumes, and define environment variables. |
| **Container detail** | Manage lifecycle actions (start/stop/remove), inspect details, open a terminal, view live logs, pop out Log Windows, and manage per-container access endpoints and LAN access with confirmation. |
| **Images** | Pull images, build from a Dockerfile with masked Build Arguments, inspect, remove, load `.tar` images from a path or base64, and upload large images in chunks. |
| **Template Catalog** | Browse/search 138 first-party templates across 16 categories. **Use template** opens Create Container for single-container templates or Stacks for multi-service templates; validated installable templates add typed parameters, install preview, secrets only at approval, readiness checks, and provenance. |
| **Stacks (Compose Projects)** | Import from pasted YAML or a file path, edit profiles, inspect the value-free Compatibility Review, and apply **Up / Restart / Stop / Down / Remove** with ownership-safe cleanup. |
| **Volumes and Networks** | List, create, inspect, and remove resources through the same typed runtime path. |
| **Terminal** | Open interactive command execution in a running container and use command templates. |
| **Settings** | Configure API port and bearer token, remote API access, MCP server/logging/confirmation toggles, AI provider, and template sources (HTTP(S) URLs or local folders); view **WSLC Storage** usage/free-space warnings; manage app and WSLC update channels and follow active upgrades with inline progress bars and live status. |
| **Tray and windows** | The tray icon provides **Open WinContainers** and **Exit**. Detached Log Windows have their own taskbar entry; while any Log Window is open, closing the main window hides it instead of exiting. |

### Update download indicator and progress

WinContainers shows update downloads in two places from one shared state:

- **Title-bar indicator** — appears on the right side of the title bar, left of the system caption buttons, only while an upgrade is actively downloading or installing. A WinContainers self-update shows a download glyph, a determinate progress ring, and the percent complete; a WSLC update shows the download glyph with an indeterminate spinning ring and no number. The indicator is collapsed when idle, stays visible on every page, and hides when the upgrade completes, fails, or is cancelled. Hovering shows the same status text as the Settings update card. Clicking or keyboard-activating the indicator selects **Settings** and scrolls the update card into view.
- **Settings inline progress** — the WinContainers Updates card shows a determinate progress bar with live status text, and the WSLC Updates card shows an indeterminate progress bar with the existing downloading status while the elevated download, verification, and install run. Update state lives outside the transient Settings page, so navigating away and returning keeps live progress or the final status.
- **Single active upgrade** — only one upgrade runs at a time. While either upgrade is active, the action buttons in both the WinContainers and WSLC update sections are disabled; unrelated Settings controls remain usable. There is no cancel control, closing the window mid-download behaves as before, and failures remain in Settings and the Output pane. The title-bar indicator has no error or success state, and screen-reader announcements are limited to upgrade start, finish, failure, and cancellation rather than percent ticks.

## Security and trust model

See [SECURITY.md](SECURITY.md) for private vulnerability reporting, supported versions, and response expectations. The short version:

- **One runtime, typed commands** — all container and Compose operations go through `IWslcDriver`/`WslcCommands`; there is no raw-argument pass-through or alternate runtime.
- **Non-elevated by default** — the app, service, MCP, and AI use `wslc-cli-<user>`. Elevation is limited to prerequisite installation and confirmed WSLC updates; the old administrator session is never enumerated, merged, or migrated.
- **Fail-closed reviews** — Compose and image-build reviews are value-free, capability-backed, single-use, expiring, and re-planned on apply. Blocked or stale reviews refuse mutation; partial outcomes list retained resources honestly with no automatic rollback.
- **Protected values** — stored configuration and secrets use DPAPI; Compose secrets/configs are staged as read-only files; environment values, secrets, and Build Arguments are redacted from reviews, outcomes, REST/MCP/AI responses, and logs. Build Arguments are never returned or logged.
- **Honest process-argument caveat** — `wslc` has no `--env-file`, so template secrets passed as `--env NAME=value` are briefly visible to local process listings. The app emits `secret_visible_in_process_arguments`, never returns or logs the command line, and never records secret values in provenance.
- **MCP and API boundaries** — loopback-only by default. Remote API access requires explicit enablement, a bearer token, and an HTTPS certificate; plaintext remote HTTP is refused. Destructive MCP tools require in-request Allow/Deny elicitation and fail closed if the client cannot elicit or returns a malformed response; disabling confirmation is an explicit automation bypass.
- **Registry policy** — the engine enforces `WSLContainerRegistryAllowlist`; image builds classify policy denials as `policy_blocked` with guidance. WinContainers does not pre-read Intune/GPO policies.

## Current boundaries

WinContainers is intentionally narrower than a full Docker Desktop or Kubernetes suite:

- **Single session** — operates in the non-elevated `wslc-cli-<user>` session only; there is no combined multi-session view.
- **No Kubernetes/k3s, Swarm scheduling, scaling, or auto-heal**.
- **Image limits** — no tag/push, registry login/auth, image save/export, prune/disk-usage center, or update-available badges. Image builds do not expose `--secret`, `--output`, `--verbose`, `--iidfile`, multi-platform builds, or stdin contexts/Dockerfiles.
- **Container limits** — no GPU, `--cap-add`/`--cap-drop`, registry selector, `--rm`, live attach/export, events timeline, filesystem diff, notifications, or full live dashboard table. The tray is Open/Exit only; endpoints are per-container rather than a global endpoints page.
- **Compose limits** — `include:` and `extends:` are rejected; only documented keys are applied and unsupported keys become blocked rows. There is no Compose daemon/CLI compatibility, Swarm scheduling, or guaranteed auto-heal; Compose `restart` uses the typed `wslc container restart` command where supported.
- **Template limits** — the catalog carries 138 templates across 16 categories from the first-party [`wincontainer-templates`](https://github.com/japperJ/wincontainer-templates) repository. Validated install definitions are currently explicit single-service definitions; five catalog entries have them today (PostgreSQL, Nginx, Redis, Home Assistant, and n8n), and multi-service Compose-driven install definitions are future work. The other catalog entries are Compose-backed templates (open in Create Container or Stacks, not the guarded install flow). Raw catalog Compose text is never treated as executable.
- **MCP and AI limits** — MCP exposes `restart_container` through the typed `wslc container restart` path, which fails with a structured error when the installed WSLC does not support it. WSLC does not support container rename, so MCP intentionally omits `rename_container`; group/project rename in the desktop app is a UI-only display label. The AI Assistant is alpha.
- **Platform and policy** — Windows 11; WSL 2.9.3+ with virtualization and `wslc`. Intune/GPO policy is not pre-read; engine registry-policy denials are surfaced as `policy_blocked`.

## Requirements

- Windows 11.
- WSL 2.9.3 or higher with virtualization enabled (run `wsl --update` to update WSL).
- WSLC (`wslc.exe`) for container operations.
- Administrator approval is requested only while installing WSL/WSLC prerequisites during onboarding and for a user-confirmed WSLC update.

The onboarding screen checks prerequisites and provides installation actions where possible.

### Sessions and elevation

WSLC stores containers, images, volumes, and networks inside a **session**. By default,
the session a `wslc` call lands in is chosen by the elevation level of the calling
process. Each session has its own VHD-backed store under
`%LOCALAPPDATA%\wslc\sessions\`:

| Calling process | Session directory | Contents |
|---|---|---|
| Non-elevated (default) | `wslc-cli-<user>` | The store WinContainers manages |
| Elevated | `wslc-cli-admin-<user>` | The old administrator store |

The non-elevated session is WSLC's **default** and is an **Elevation-Derived Session**.
WinContainers runs with the standard user's `asInvoker` token, so its UI, in-process
service, and MCP server all use the non-elevated `wslc-cli-<user>` session, which is
shared with normal non-elevated shells, build scripts, and CI. Containers you run from a
normal non-elevated shell appear in the WinContainers UI.

Two things are worth keeping apart: the session used for daily container operations, and
the narrow **install-time** setup that needs elevation:

1. **Session identity** — daily container operations need to run in the same session as
   the rest of your tooling. Because WinContainers is non-elevated, it shares the default
   `wslc-cli-<user>` session with your normal shell.
2. **Privileged setup** — enabling WSL2 and installing or updating the WSLC MSI genuinely
   need administrator rights. Onboarding requests elevation only for those prerequisite
   steps, via `ElevatedCommandRunner.RunAsync`, and updating WSLC from
   Settings asks for your confirmation before requesting administrator approval. Normal
   container operations never elevate.

`wslc --session <name>` exists and validates session names, but it is not a runtime bridge
between elevation levels: targeting the old administrator session store
(`wslc-cli-admin-<user>`) from a non-elevated process fails with
`ERROR_ELEVATION_REQUIRED`. To reach containers in the old administrator store, use an
elevated shell with `wslc --session`, for example:

```powershell
& 'C:\Program Files\WSL\wslc.exe' --session "wslc-cli-admin-$env:USERNAME" container list -a
```

Containers in the old administrator session store are not migrated and remain untouched.
The app shows a one-time informational notice when that session directory exists so you
know where those containers are; nothing is enumerated, moved, or deleted.

Check which sessions exist and which one you are in:

```powershell
& 'C:\Program Files\WSL\wslc.exe' system session list --verbose
Get-ChildItem "$env:LOCALAPPDATA\wslc\sessions"
```

**Known failure mode:** if a session directory contains a `swap.vhdx` but no
`storage.vhdx` — typically after an interrupted first run — `wslc` in that
Elevation-Derived Session fails with
`Cannot use ... as session storage because the directory is not empty`
(`E_INVALIDARG`). Removing the stale directory lets WSLC recreate the session.

When running WinContainers inside a Hyper-V virtual machine, enable nested virtualization on the Hyper-V host:

```powershell
Set-VMProcessor -VMName "yourVM" -ExposeVirtualizationExtensions $true
```

## Download

Download the latest stable installer or portable ZIP from [GitHub Releases](https://github.com/japperJ/Wincontainer/releases). Beta prereleases are available through the Beta update channel. Each release includes `WinContainers-<tag>-checksums.json` with SHA-256 hashes, an SPDX SBOM, and GitHub artifact attestations; see [docs/RELEASE.md](docs/RELEASE.md) for verification and signing details.

The installed application lives under `%LOCALAPPDATA%\WinContainers`. Portable builds can be extracted to any folder.

## Template Catalog

WinContainers ships with a first-party catalog of **138 templates across 16 categories** maintained in [`japperJ/wincontainer-templates`](https://github.com/japperJ/wincontainer-templates). The app loads `templates.yaml` plus its generated `templates.metadata.yaml` enrichment (access URLs and ports, environment and credential notes, volumes, setup notes, documentation links, and verification status) from a commit-pinned raw URL, verifies both files with SHA-256, and caches them locally for 24 hours. Bundled seed templates are the offline fallback. Extra HTTP(S) or local-folder catalog sources can be added in **Settings**; first-party entries win when identities collide.

Catalog entries have two trust tiers:

| Tier | What it means | Current coverage |
|---|---|---|
| **Validated installable template** | Declares a versioned, validated `Install` definition: a digest-pinned image, one service, bounded typed Install Parameters, named required secrets, and a predefined Readiness Check (`stable-running`, `tcp`, or `http`). Available to the guarded preview → human approval → install → readiness → provenance flow in the app and MCP. | Five entries today: PostgreSQL, Nginx, Redis, Home Assistant, and n8n. |
| **Compose-backed catalog template** | Carries a Compose definition and metadata only. **Use template** opens **Create Container** for one service, or stages the unchanged YAML in **Stacks** for multiple services. Staging does not import or deploy: explicitly import, complete Compatibility Review, and apply the reviewed plan. MCP reports it as `not_installable` and it cannot use the guarded install flow. | All other catalog entries, including n8n with PostgreSQL. |

The n8n entries cover its two supported database types: **n8n** uses SQLite in its data volume; **n8n with PostgreSQL** includes PostgreSQL 18 and waits for its health check before starting n8n. The PostgreSQL variant preserves both data volumes and uses the engine-supported `always` restart policy. Its demo database password must be changed before use beyond local testing. A catalog entry or an accepted Compatibility Review is not proof that a deployment has been started or smoke-tested.

Raw Compose text is never inferred into an install definition and never executed as an install step. Each validated installation records non-secret Template Provenance — catalog identity and revision, image digest, parameters, secret names only, and readiness outcome — queryable in the app or via `get_template_provenance`. Failed installs never roll back: resources that were created are kept and reported honestly.

To add or update a template, open an issue or pull request in [`wincontainer-templates`](https://github.com/japperJ/wincontainer-templates) and follow its `CONTRIBUTING.md` (including the manual smoke test). App releases update the catalog snapshot by bumping the pinned commit and SHA-256 constants in `TemplateCatalogOptions`.

## Compose Projects (Stacks)

The **Stacks** page turns a `docker-compose.yml` into a saved **Compose Project** with a reviewed lifecycle:

1. Open **Stacks**.
2. Paste Compose YAML into **Paste Compose YAML** (or choose **Expand editor** for a large editor when pasting longer files), or enter a **Compose file path** on disk.
3. Optionally set a **Project name** (the YAML `name:` or the file's parent directory is used by default).
4. Click **Import YAML** to save the project and inspect the value-free **Compatibility Review**.
5. Set comma-separated **Profiles** on the project card if needed and choose **Up**, **Restart**, **Stop**, **Down**, or **Remove**.
6. Review the plan/blocked rows, then click **Apply reviewed plan** to approve it.

### Supported Compose behavior

- Base + sibling override or explicit merge files, `.env`, `env_file`, and `${VAR}` interpolation (`:-`, `-`, `:?`, `?`, `:+`, `+`, `$$`), YAML anchors/merge keys/block scalars, and profiles.
- Long and short forms of ports, volumes, environment, labels, healthchecks, and `depends_on` conditions (`service_started`, `service_healthy`, `service_completed_successfully`).
- Project-owned resource labeling (`wincontainer.compose.project`, `.service`, `.config-hash`, `.managed`), `<project>_default` / `<project>_<resource>` naming, and `container_name` collision preflight.
- Value-free Compatibility Reviews backed by runtime capability and inventory evidence, single-use 10-minute project/operation-bound review tokens, fresh-state re-planning, and stale-review refusal.
- Optimistic reconciliation: **Up** keeps unchanged running services, starts stopped ones, creates missing ones, and recreates only changed ones; **Restart** uses the Applied Snapshot without applying pending edits.
- **Down** removes project containers and created networks while preserving volumes; **Remove** also deletes project-owned volumes. External resources stay untouched and are never deleted.
- Secrets/configs are staged into verified read-only files and bind-mounted; secret/config/environment values are redacted from reviews, outcomes, API/MCP/AI responses, and logs.
- Dockerfile-backed Compose Services support short-form `build: <context>` and the mapping keys `context`, `dockerfile`, `args`, `target`, `labels`, `pull`, and `no_cache`. Build Arguments are stored protected and redacted; `Up` builds active build-backed services during preflight before touching networks, volumes, or containers, and recreates containers only when the built image identity or Desired Configuration changed.
- Compose actions are written to the **Output** pane, and the last action trail is also recorded in `%LOCALAPPDATA%\WinContainers\crash.log` for diagnostics.

### Current Compose boundaries

- `include:` and `extends:` are explicitly rejected. Unsupported behavior/safety keys appear as blocked rows; cosmetic extensions appear as ignored-with-warning rows.
- Supported `build:` keys are `context`, `dockerfile`, `args`, `target`, `labels`, `pull`, and `no_cache`; unsupported keys (`secrets`, `ssh`, `cache_from`, `cache_to`, `platforms`, `network`, `additional_contexts`, `dockerfile_inline`, and similar) and invalid/unresolvable paths become explicit blocked review rows. Wincontainer never falls back to pulling a stale image for a blocked build.
- No open Log Windows are restored on launch; per-source window geometry and preferences are remembered.

## Logs and detached Log Windows

Container logs are served by the in-process Service at `GET /api/containers/{id}/logs/stream` (SSE backed by `wslc logs --follow`); the existing poll endpoint remains the fallback and MCP surface.

- The **Logs** tab and **Output** pane share one **Log Session** per source, with a bounded buffer, drop marker, reconnect/backoff, polling fallback, and Retry state.
- **Pop out** creates a top-level **Log Window** with its own taskbar entry, source picker, always-on-top toggle, remembered geometry, word wrap, Pause/Resume, auto-scroll pause on manual scroll, Copy, Clear (buffer only), and status line.
- Output-source windows share the Output history and include the same level filter and Clear action.
- While any Log Window is open, closing the main window hides it instead of exiting; closing the last Log Window resumes normal tray/exit behavior.
- A removed container keeps its final lines and shows a **Container removed** banner with pause/reconnect/re-attach disabled.

## How-to Guides

- [Set up WinContainers on a VM](https://youtu.be/r2td0mPynyw)
- [Update WinContainers](https://youtu.be/H5HmRPLBMhA)
- [MCP server demo](https://youtu.be/YuFkDVEwS4M)
- [AI in WinContainers](https://youtu.be/XMDfWeGzbmk)

## Build From Source

```powershell
dotnet build WinContainers.slnx -c Debug --nologo -v q
dotnet test tests/WinContainers.Tests.Unit/WinContainers.Tests.Unit.csproj -c Debug --nologo -v q
dotnet test tests/WinContainers.Tests.Integration/WinContainers.Tests.Integration.csproj -c Debug --nologo -v q
```

Publish a self-contained Windows build:

```powershell
dotnet publish src/WinContainers.App/WinContainers.App.csproj `
  -c Debug -r win-x64 --self-contained `
  -p:PublishTrimmed=false -o publish/WinContainers --nologo -v q
```

## Runtime architecture

WinContainers is built around a **WSLC-only** runtime contract. The WinUI app, in-process Kestrel Service, and Runtime layer stay separate so command generation, capability probing, parsing, validation, orchestration, and persistence remain explicit and testable.

```mermaid
flowchart TB
    subgraph App["WinUI 3 desktop app"]
        UI[Dashboard / Containers / Images<br/>Volumes / Networks / Terminal]
        Stacks[Stacks page]
        Logs[Container Logs tab + Output pane]
        LogWindows[Detached Log Windows]
        Templates[Template Catalog]
        AIUI[AI Assistant]
        Settings[Settings / Onboarding]
    end

    subgraph Service["In-process ServiceHost (Kestrel)"]
        REST[REST API /api/*]
        ComposeAPI[Compose REST /api/compose/*]
        MCP[MCP server /mcp]
    end

    subgraph Runtime["Core + Runtime services"]
        Driver[WslcDriver + typed IWslcDriver]
        Commands[WslcCommands]
        Probe[WslcCapabilityProbe]
        Compose[ComposeProjectService]
        Parser[ComposeFileParser<br/>YAML / merge / env / interpolation]
        Planner[Review + Reconciliation Planner]
        Stores[ComposeProjectStore + ReviewStore<br/>secret/config staging]
        TemplateSvc[TemplateCatalog +<br/>TemplateInstallationService]
        Access[ContainerAccessService +<br/>ContainerConfigStore]
        LogSvc[LogSessionRegistry / LogSession<br/>SSE stream + polling fallback]
    end

    Wslc[wslc.exe]
    WSL[WSL Containers runtime]
    LocalStore[(%LOCALAPPDATA%/WinContainers)]
    Protected[(DPAPI-protected secrets)]

    App --> REST
    Stacks --> ComposeAPI
    AIUI --> Compose
    Templates --> TemplateSvc
    Logs --> LogSvc
    LogWindows --> LogSvc
    UI --> Logs
    Settings --> LocalStore

    REST --> Driver
    REST --> Access
    ComposeAPI --> Compose
    MCP --> Compose
    MCP --> TemplateSvc
    MCP --> Driver
    MCP --> Access

    Compose --> Parser
    Compose --> Planner
    Compose --> Stores
    Compose --> Driver
    TemplateSvc --> Driver
    Access --> Driver
    LogSvc --> Driver

    Driver --> Commands
    Commands --> Wslc
    Driver --> Wslc
    Probe --> Wslc
    Wslc --> WSL

    Stores --> LocalStore
    Stores --> Protected
    Access --> Protected
    TemplateSvc --> LocalStore
```

### Request flow: REST, MCP, UI, and AI share one façade

- The **Stacks** page calls the local REST API (`WslcServiceClient`) for import, review, and lifecycle.
- **MCP tools** (listed below) call the same `IComposeProjectService` façade; mutations always require explicit Allow/Deny approval on the redacted review.
- The **In-App Assistant** resolves the same App-DI Compose service and routes `deploy_compose_stack` through a non-mutating import review, an explicit approval, and the shared apply contract.
- **REST**, **MCP**, and **AI** therefore cannot diverge into a second planner or bypass review tokens.

### Compose Project lifecycle flow

```mermaid
flowchart LR
    A[Import YAML or file path] --> B[ComposeFileParser<br/>merge graph, .env, interpolation, profiles]
    B --> C[Desired Configuration + config hash]
    C --> D[ComposeProjectStore]
    D --> E[Compatibility Review<br/>capability probe + inventory + reconciliation plan]
    E --> F{Blocked?}
    F -- yes --> G[Show blocked / warning rows<br/>no runtime mutation]
    F -- no --> H[Single-use operation-bound review token<br/>10-minute expiry]
    H --> I[Explicit approval<br/>Stacks click / REST / MCP elicitation / AI approval]
    I --> J[Apply: consume token, re-plan against fresh state, preflight]
    J --> K{Operation}
    K -- Up --> L[Keep / start / create / recreate / configure<br/>in dependency order with health gating]
    K -- Restart --> M[Restart Applied Snapshot only]
    K -- Stop --> N[Stop project-owned containers<br/>honor stop signal / grace period]
    K -- Down --> O[Remove containers + project networks<br/>preserve volumes]
    K -- Remove --> P[Remove containers, networks,<br/>and project-owned volumes]
    L --> Q[Persist Applied Snapshot + honest outcome]
    M --> Q
    N --> Q
    O --> Q
    P --> Q
    Q --> R[Per-service outcomes + retained resources<br/>retry Up reconciles; no false rollback]
```

### Repository boundaries

```text
src/
├── BuildTasks/               # MSBuild task used during build
├── WinContainers.AI/         # AI assistant, tool registry, approval flow
├── WinContainers.App/        # WinUI 3 app host, pages, view models, log windows
├── WinContainers.Core/       # shared commands, models, Compose/review contracts
├── WinContainers.Runtime/    # WSLC driver, parsers, capability probe, Compose parser/store/planner/service
├── WinContainers.Service/    # REST API, MCP tools, Template Catalog host, in-process bootstrap
│   ├── Host/                 # ServiceHost and endpoint definitions
│   ├── Mcp/                  # MCP tools, approval/elicitation, skills
│   └── Templates/            # Template discovery, preview, install, provenance, readiness

tests/
├── WinContainers.Tests.Unit/         # parsers, planners, stores, contracts, AI/MCP logic
├── WinContainers.Tests.Integration/  # ServiceHost REST/MCP contract tests
└── WinContainers.Tests.Ui/           # UI automation smoke tests
```

### Why this matters

- `WslcCommands` is the canonical typed command builder; there is no raw-argument pass-through for Compose or container operations.
- `WslcDriver` owns process execution, streaming logs, timeout boundaries, cancellation cleanup, and `wslc.exe` interaction.
- `WslcCapabilityProbe` inspects the installed engine and drives Compatibility Review blockers/approximations so unsupported settings fail before mutation.
- `WslcContainerParser` and `WslcResourceParser` turn raw WSLC payloads into typed container/image/volume/network models, including real string-label formats.
- `ComposeFileParser` fails closed on invalid YAML, unresolved required variables, unsupported `include:`/`extends:`, and dangerous keys.
- `ComposeProjectService` owns per-project serialization, review tokens, reconciliation, ownership-safe cleanup, secret/config staging, and honest partial outcomes.
- `ContainerAccessService` and `ContainerConfigStore` preserve and re-create containers when LAN access policy changes, using DPAPI-protected configuration.
- `LogSessionRegistry` / `LogSession` keep shared, bounded, ref-counted buffers for the in-app Logs tab, Output pane, and detached Log Windows.
- `TemplateCatalog` + `TemplateInstallationService` provide discoverable, previewable, digest-pinned installations with readiness checks and non-secret provenance.

This architecture is intentionally narrow: `wslc` is the only container runtime, and the test suites verify the runtime, review, redaction, orchestration, and adoption contracts the rest of the app depends on.

## MCP Server

WinContainers exposes a built-in [Model Context Protocol (MCP)](https://modelcontextprotocol.io) server so that AI coding assistants (GitHub Copilot, Cursor, Claude, etc.) can manage containers, images, volumes, networks, Template Catalog entries, and saved Compose Projects directly from the editor.

### Endpoint

The MCP server runs on `http://localhost:5123/mcp` (stateful Streamable HTTP transport) as part of the in-process Kestrel service that starts with the app.

The port and token can be overridden with environment variables:

| Variable | Default | Purpose |
|---|---|---|
| `WINCONTAINERS_SERVICE_PORT` | `5123` | Port the service listens on |
| `WINCONTAINERS_SERVICE_TOKEN` | *(none)* | ****** required for remote connections |
| `WINCONTAINERS_MCP_ENABLED` | *(unset)* | Set to `0` or `false` to start with the MCP server disabled |
| `WINCONTAINERS_MCP_DESTRUCTIVE_CONFIRMATION_ENABLED` | *(unset)* | Set to `0` or `false` only for explicit automation bypass of human approval |
| `WINCONTAINERS_ALLOW_REMOTE_API` | *(unset)* | Set to `0` or `false` to start with remote API access blocked |

When no token is set the service only accepts loopback connections. When a token is set it also accepts connections from other hosts and requires `Authorization: ******

### On/Off Controls

The app Settings page provides live toggles (persisted across restarts):

| Setting | Effect |
|---|---|
| **MCP server** | When off, `/mcp` returns `404` for all clients. The in-app AI chat is not affected. |
| **MCP request logging** | When on, MCP activity (methods, tool calls, and their results) is written to the Output window. |
| **Destructive confirmation** | When on, destructive MCP tools request an in-request human Allow/Deny elicitation. Default is `true`. |
| **Allow remote API access** | When off, non-loopback `/api` requests return `403`. Localhost requests always work. |

The Console reads the in-memory Output window history through `GET /api/output` and can clear it with `DELETE /api/output`. These endpoints follow the same remote-access and bearer-token protections as the rest of the `/api` surface.

The environment variables above apply only at startup and are useful for tests or automation; the Settings toggles are the live source of truth. `/api/health` reports the current state in the `mcpEnabled` and `apiRemoteAccessEnabled` fields.

### Destructive tool confirmation

When `McpDestructiveConfirmationEnabled` is on (default), each destructive tool requests an in-request MCP elicitation with `Allow`/`Deny` choices before it executes. The action proceeds only when the client returns `Action: "accept"` and `Content["Allow"] == "allow"`. Clients that do not support elicitation, cancellations, transport errors, and any malformed response fail closed. Approval prompts contain only safe action, target, and session information; environment values, tar data, and full mount details are never shown. Disabling the setting preserves the explicit automation bypass, but DB-special `confirmDestructive` guard rails remain enforced.

### Connecting an AI Client

Add the server to your AI client's MCP configuration. A ready-made `.github/copilot-mcp.json` is included in this repository for GitHub Copilot:

```json
{
  "mcpServers": {
    "wincontainer": {
      "description": "Wincontainer container management, deployment skills, and runtime inspection via wslc. Destructive tools require in-request MCP elicitation with a real human Allow/Deny decision; unsupported clients and failed elicitation fail closed.",
      "url": "http://localhost:5123/mcp",
      "headers": {
        "Authorization": "******"
      }
    }
  }
}
```

Omit the `headers` block when connecting from localhost without a token configured.

### Operational skills

The MCP server publishes approved Wincontainer operational skills through the MCP
Skills extension. Clients that support it can discover `skills/list`, resolve
`skills/get`, and load verified files with `resources/read`. The current catalog
contains:

| Skill | MCP URI |
|---|---|
| `deploying-to-wincontainer` | `skill://wincontainer/deploying-to-wincontainer/SKILL.md` |

The skill covers the non-elevated default session, image build and export, MCP tar loading,
the chunked upload workflow, limits, and verification. It also explains that containers in
the old administrator session store are not migrated and are not visible in WinContainers.
Its canonical source is
[`deploying-to-wincontainer`](.github/skills/deploying-to-wincontainer/SKILL.md);
the approved directory, including supporting files, is copied into each app build.
Clients receive a complete file manifest with SHA-256 digests and byte sizes.

Skills use the same MCP server switch, endpoint authorization, and lifecycle as the
container tools. Repository-only skills for contributors are not part of this
catalog, and clients without MCP Skills support do not receive prompt/tool aliases.
The server's initialization instructions direct compatible clients to load the
deployment skill before deployment, image-import, redeploy, session-visibility, or
volume-limit work. Clients that honor server instructions therefore do not need a
separate "load the skill" prompt for those tasks.
The built-in AI Assistant also remains a direct tool-calling agent; it does not
automatically activate MCP-served skills.

### Available Tools

MCP tool names are `snake_case`. Destructive tools require an in-request human Allow/Deny elicitation.

| Tool | Description |
|---|---|
| `list_containers` | List all containers |
| `inspect_container` | Get detailed container configuration and status |
| `run_container` | Run a new container from an image, optionally attached to a named network, with volumes/env/command overrides |
| `start_container` | Start a stopped container |
| `stop_container` | Stop a running container |
| `restart_container` | Restart a container by ID or name using the typed `wslc container restart` command. Fails with a structured unsupported-capability error when the installed WSLC does not support container restart. |
| `remove_container` | Delete a container — requires in-request human Allow/Deny elicitation (pass `force` to remove a running container) |
| `exec_command` | Execute a command inside a running container |
| `write_container_file` | Write or update a UTF-8 text file inside a running container — requires in-request human Allow/Deny elicitation. Inputs: `id`, absolute `path` (no `..` traversal), `content` (maximum 1 MiB), optional `createDirectories` and `backup`. Resolves the reference to exactly one running container, base64-encodes the content into a script-free write, stages a temporary file in the target directory and moves it into place, returning the container name and ID, path, bytes written and SHA-256. |
| `get_container_logs` | Retrieve recent container logs |
| `pull_image` | Pull an image from a registry |
| `build_image` | Build an image from a Dockerfile and local Build Context. Inputs: `tag` and `contextPath` (required), optional `dockerfile`, `buildArgs` map, `target`, `labels` map, `noCache`, and `pull`. Returns the redacted, bounded structured result (`success`, `tag`, `output`, `truncated`, `exitCode`, and optional `failureKind`: `build_failed`, `policy_blocked`, or `timeout`). Build Arguments values are never returned or logged, stdin Build Contexts/Dockerfiles are rejected, validation errors fail before invoking the engine, and no extra human elicitation is required. |
| `list_images` | List downloaded images |
| `inspect_image` | Get detailed image metadata |
| `remove_image` | Delete an image — requires in-request human Allow/Deny elicitation |
| `load_image` | Load a container image from a .tar file or base64-encoded tar data. Examples: `load_image(tarPath="C:\\images\\app.tar")` or `load_image(tarData="<base64 tar data>")`. Exactly one of `tarPath` or `tarData` is required. Only paths ending with `.tar` are accepted. When using `tarPath`, the path is read by the Wincontainer host (not the MCP client machine). Base64 `tarData` is limited to 512 MB after decoding. |
| `start_image_upload` | Start a chunked image upload and return the upload ID |
| `upload_image_chunk` | Append an ordered chunk to a chunked image upload |
| `finish_image_upload` | Finish a chunked image upload and load it into WSLC |
| `list_volumes` | List storage volumes |
| `create_volume` | Create a volume |
| `inspect_volume` | Get detailed volume information |
| `remove_volume` | Delete a volume — requires in-request human Allow/Deny elicitation |
| `list_networks` | List container networks |
| `create_network` | Create a network |
| `inspect_network` | Get detailed network information |
| `remove_network` | Delete a network — requires in-request human Allow/Deny elicitation |
| `redeploy_web_only` | Redeploy the web container (stops, removes, and re-creates it) — requires in-request human Allow/Deny elicitation |
| `health_check` | Check whether the wslc runtime is available and return its version |
| `get_version` | Get the wslc runtime version |
| `search_templates` | Search the first-party Template Catalog. Optional inputs: `query` (free text matched case-insensitively against name, description, category and image) and `category` (case-insensitive category filter). Read-only; never calls the container runtime. |
| `get_template` | Get one normalized Template Catalog entry by stable ID. Required input: `templateId` (the `id` returned by `search_templates`, for example `home-assistant`). Returns setup notes, documentation URLs and a safe access summary (URLs and published ports) alongside the entry. Unknown IDs return a structured `template_not_found` failure. Read-only; never calls the container runtime. |
| `preview_template_install` | Resolve an Installable Template into an Install Preview. Required input: `templateId`; optional `parameters` map of Install Parameter names to values. Returns the preview ID, resolved parameters, the digest-pinned image, service ports, named volumes, the requested network, required secret names, warnings and the reported Readiness Check, and fails closed on container-name, host-port, named-volume or network conflicts without resolving them. Read-only; never pulls, runs or changes anything. |
| `install_template` | Install an Installable Template from a valid, unconsumed Install Preview — requires in-request human Allow/Deny elicitation and every required secret supplied in that same form. Pulls and runs the exact digest-pinned image from the preview, persists the run configuration in protected local storage, records non-secret Template Provenance, and runs the declared Readiness Check (`stable-running`, `tcp` or `http`) within a bounded timeout, reporting `passed`, `failed` or `unavailable` with a reason. `success` is true only when creation completed, the container was observed stably running, and Readiness did not fail. DESTRUCTIVE: a preview is single-use and is consumed even when installation fails. |
| `get_template_provenance` | Read Template Provenance for an installed container. Optional input: `containerName`; omit it to list every recorded installation. Read-only and non-secret: it never returns secret values. |
| `list_stacks` | List saved Compose Projects with redacted per-service status. Read-only; no approval required. |
| `compose_ps` | Show redacted status for one saved Compose Project. Read-only; no approval required. |
| `compose_up` | Bring up a saved Compose Project through its redacted Compatibility Review. Requires explicit Allow/Deny approval on the review; accepts optional Compose profiles; inline YAML and paths are not accepted. |
| `compose_down` | Tear down containers and created networks for a saved Compose Project while preserving volumes. Requires explicit Allow/Deny approval on the redacted Compatibility Review; inline YAML and paths are not accepted. |
| `compose_restart` | Restart the Applied Snapshot of a saved Compose Project without applying pending file edits. Requires explicit Allow/Deny approval on the redacted Compatibility Review; inline YAML and paths are not accepted. |

> Note: `restart_container` uses the typed `wslc container restart` command and fails honestly with a structured error if the installed engine does not support it. WSLC does not support container rename, so MCP intentionally omits `rename_container`; renaming a group/project in the desktop app is a UI-only display label. Compose `restart` uses the same typed `wslc container restart` command; Compose `build:` services are built during `Up` preflight through the shared image build path.

### Template discovery

`search_templates` and `get_template` expose the same Template Catalog that the desktop
app uses, so both report the catalog identity `wincontainer.first-party` and the same
content-derived `revision`. Responses contain only a normalized public contract: stable
`id`, `name`, `description`, `category`, `verification`, and `installability`. They never
contain raw Compose text, environment maps, credential values, host paths, or template
scripts.

Every catalog entry reports an explicit `installability.status` — `installable` or
`not_installable` — plus a `reason`. An entry is `installable` only when it declares a
versioned install definition that passes validation: stable ID, schema version,
digest-pinned image, exactly one service, bounded typed Install Parameters, named
required secrets, and a predefined Readiness Check kind. The first-party catalog currently
publishes 138 templates across 16 categories from
[`wincontainer-templates`](https://github.com/japperJ/wincontainer-templates); five entries
currently carry validated install definitions (PostgreSQL, Nginx, Redis, Home Assistant,
and n8n), so all other entries remain discoverable but report `not_installable` for the
guarded install flow. A definition is never inferred from Compose text.

`get_template` returns the entry's `setupNotes`, its documentation and access information
(`access.urls` and `access.ports` with service, host and container port, protocol and a
composed URL) and, for an installable entry, the declared `install` metadata a client needs
to preview an install: the pinned `image`, the single `service` (name, container name,
ports, named volumes, requested network), `parameters` (name, label, type, target,
required, default, bounds), the `requiredSecrets` names, and the `readiness` check kind.
It never returns a secret value. `search_templates` matches its `query` against name,
description, category and image, so `postgres` or `postgres:17` both find the entry.

### Template installation

Template Installation runs in four steps:

1. **Discover** — `search_templates` and `get_template` find an entry whose
   `installability.status` is `installable`.
2. **Preview** — `preview_template_install` resolves the entry with your Install
   Parameter values into an Install Preview. The preview pins the image digest, the
   service, ports, named volumes, the requested network, resolved parameters, required
   secret *names* and the reported Readiness Check. Nothing is pulled, run or changed. The
   preview also reports container-name, host-port, named-volume and network conflicts
   without resolving them: a template that requests a network which already exists is a
   conflict, because installing a Template never creates networks. A preview expires
   after ten minutes and lives only in the Wincontainer service process.
3. **Approve** — `install_template` asks the human, in the same request, for an explicit
   Allow/Deny plus a value for every required secret. There is no auto-approval: a denied
   or cancelled prompt, a client that cannot elicit a form, a malformed answer or a
   preview that expired or drifted all end with nothing installed and a structured
   failure. See [Template installation failure and warning codes](#template-installation-failure-and-warning-codes).
4. **Install** — the exact digest from the preview is pulled and run through the same
   container creation path as `run_container`. Secret values reach the container as
   environment variables and are persisted only as DPAPI-protected configuration, so the
   container can be recreated later without reintroducing plaintext secrets. Secrets are
   never returned in a response, written to the log, or recorded in Template Provenance.

The Install Preview is single-use: it is consumed by the attempt, so a failed install
cannot be replayed — create a new preview instead. Installation also refuses rather than
clobbering when a container name, host port, named volume or network from the preview has
since been taken.

#### `success` and retained resources

`success` is true only when all three hold: creation completed, the container was observed
**stably running**, and the Readiness Check outcome is not `failed`. A Readiness Check that
reports `unavailable` after a stable-running observation stays non-fatal, but it is always
returned as `readiness.outcome` and `readiness.reason`, never presented as a complete
success claim. Every response therefore carries the readiness object: `kind`, `port`,
`hostPort`, `path`, `expectedStatus`, `observedStatus`, `outcome`, `ready`, `reason`,
`detail` and `containerStableRunning`.

Nothing is ever rolled back. When a step fails after resources exist, the failure payload
keeps them and reports them under `createdResources` — a list of
`{ kind: "container" | "volume", name }` — together with `lastCompletedStep`, the final
inspect `state`, redacted `logs` and safe guidance. Only a refusal that happens before
anything was created (a denied or unsupported approval, a missing secret, a stale preview,
a validation or conflict refusal, a missing runtime) creates nothing and reports an empty
`createdResources`. Deleting what was created is always a human decision.

### Readiness Check

Once the container is running, `install_template` runs the Readiness Check the template
declared — a predefined, non-executable condition. Nothing catalog-authored is ever
executed as a command or expression. The kind set is closed:

| Kind | What is observed |
| --- | --- |
| `stable-running` | The container is still running after a bounded observation window. |
| `tcp` | The declared container port, reached through its published host port, accepts a connection. |
| `http` | A request to the declared path on the declared host port returns the declared status (2xx–3xx when none is declared). |

Every check is bounded by a timeout and reports one of three outcomes:

- `passed` — the evidence was obtained and the condition held.
- `failed` — the condition did not hold, or the check ran out of time
  (`readiness_timeout`). A single refusal is never terminal: `tcp` and `http` first wait for
  the container to be observed stably running, then retry the connection or request every
  poll interval until the deadline, so a cold-starting service that eventually listens
  passes. Only exhausting the budget reports `failed`, with the last observed reason
  (`connection_refused`, `http_status_mismatch`, `container_exited`, `container_missing` or
  `readiness_timeout`). A refused connection is never a pass.
- `unavailable` — no evidence could be obtained: no published host port for the declared
  container port (`no_port_mapping`), the runtime could not be queried
  (`runtime_unavailable`), the kind is unknown (`unsupported_readiness_kind`), or the
  transport failed for a reason other than a refusal (`unreachable`). `unavailable` is
  never reported as ready. It stays non-fatal only when the container was observed stably
  running; if the stable-running observation itself could not be made, the installation is
  not reported as successful and `failure.reason` is `readiness_failed` with
  `readiness.outcome: "unavailable"`.

The response carries `containerStableRunning`, the stable-running observation that `tcp`
and `http` wait on and that `success` requires. `ready` stays exactly
`outcome == "passed"`.

An unknown `readiness.kind` never reaches installation: the catalog validator rejects it.

A container that started is never rolled back because its Readiness Check said no. When
the outcome is `failed` or `unavailable`, the response keeps the installation and returns
what a human needs: the container `state` as reported by the runtime, recent `logs`, and
the `lastCompletedStep` of the installation. Both `state` and `logs` are redacted — the
container's environment is masked (`KEY=***`), so no secret value ever appears in the
response. The same redaction applies to the success payload.

Recovery: read `readiness.reason` and `readiness.detail` first. `no_port_mapping` means the
Install Parameter that supplies the host port was not applied — create a new preview with
a host port. `connection_refused` or `unreachable` usually means the service inside the
container has not finished starting: check `state` and `logs`, then `start_container` or
remove the container and install again. `container_exited` means the process failed:
`logs` shows why.

`get_template_provenance` returns the Template Provenance record written for each
installation: template ID, catalog identity and revision, schema version, image digest,
the Install Preview ID, service and container name, ports, volumes, resolved parameters,
required secret *names* (never values), when it was recorded, the outcome, the Readiness
Check kind, its outcome and the reason when it was not ready, and the policy version. A
failed attempt never displaces the provenance of an existing container.

### Template installation failure and warning codes

Every refusal returns `success: false` with a `failure.reason` from this closed set and a
`guidance` string. `createdResources` is empty when the attempt refused before creating
anything and lists what was kept when a step failed after resources existed.
`lastCompletedStep` reports how far the attempt got (`preview_consumed`,
`approval_received`, `image_pulled`, `volume_created`, `container_started`,
`protected_config_persisted`, `readiness_checked`).

From `preview_template_install` (nothing is ever created):

| Reason | Meaning |
| --- | --- |
| `template_not_found` | No template has that stable ID in the current catalog. |
| `not_installable` | The template exists but has no validated install definition; `status`, `installReason` and `field` say why. |
| `invalid_parameters` | An Install Parameter name is unknown, a value has the wrong type or is out of bounds, or a required value is missing; `parameters` lists each failure. |
| `install_conflict` | A container name, host port, named volume or network from the preview already exists; `conflicts` lists each one with its kind. Conflicts are reported, never resolved. |
| `runtime_unavailable` | The runtime could not be inspected, so the preview fails closed rather than guessing. |

From `install_template`:

| Reason | Meaning |
| --- | --- |
| `invalid_preview` | The preview ID is missing or malformed. |
| `preview_expired` | The preview is older than ten minutes. |
| `catalog_unavailable` | The catalog could not be read to re-validate the preview. |
| `catalog_revision_changed` | The catalog changed since the preview was created. |
| `repreview_required` | The template's install definition or resolved parameters no longer match the preview, or a secret name or digests drifted. |
| `install_conflict` | A container name, host port, named volume or network from the preview has since been taken. |
| `human_approval_denied` | The human answered Deny, or cancelled the prompt. |
| `elicitation_unsupported` | The client cannot present an Allow/Deny form, so no approval can be obtained. |
| `elicitation_unavailable` | The prompt was made but no usable answer came back (for example a malformed or timed-out form). |
| `missing_secret` | An approved form omitted a value for a required secret, or supplied one that is not declared. |
| `image_not_pinned` | The preview's image is not digest-pinned, so the pull could not be exact. |
| `image_pull_failed` | The pinned image could not be pulled. |
| `invalid_ports` | A resolved host port could not be expressed as a valid port mapping. |
| `volume_create_failed` | A named volume could not be created. |
| `run_failed` | The container could not be created or did not start. |
| `config_persist_failed` | The protected run configuration could not be persisted. |
| `readiness_failed` | Creation completed but the container did not stay stably running, or its Readiness Check failed, so the result is not an installation. Read `readiness.outcome` and `readiness.reason` for the detail. |

From `get_template_provenance` (nothing is ever created):

| Reason | Meaning |
| --- | --- |
| `provenance_not_found` | The named container has no recorded installation. |

Warnings are advisory and never change the outcome:

| Warning | Meaning |
| --- | --- |
| `secret_visible_in_process_arguments` | Secrets were passed to the runtime, so their values were briefly visible in local process listings. |

#### Secret exposure in process arguments

`wslc.exe` has no `--env-file` option, so required secrets reach the container as
`--env NAME=value` arguments on the `wslc run` command line. While the container is being
created, those values are visible to local process listings (Task Manager, `Get-CimInstance
Win32_Process`, `wmic process`, Procmon). This is inherent to the runtime and cannot be
eliminated here; the install result therefore always carries the
`secret_visible_in_process_arguments` warning when secrets were supplied, and the composed
command line is never returned in a response, written to a log, or recorded in Template
Provenance. Treat a secret as exposed to anything that can already list processes on the
machine, and rotate it if that boundary matters.

### Container LAN access

Published ports are local-only by default and bind to `127.0.0.1`. On the container
detail page, use the LAN access toggle to recreate a container with published ports
bound to `0.0.0.0`, so devices on the local network can reach them. The toggle keeps
the image, ports, volumes, environment variables, and network settings. Enabling LAN
access requires confirmation; disabling it does not.

The toggle requires saved container creation configuration. Containers created from
templates, through MCP, or through the AI Assistant save this configuration for later
access changes. MCP saves named-container configuration after WSLC creation and before
the optional HTTP health probe. Some images, such as `nginx:alpine`, do not include
`wget` or `curl`; for these images the MCP result reports `httpHealth: "unavailable"`
while a running container is still treated as successfully created.

Chunked image upload workflow (new):

1. start_image_upload() -> returns JSON metadata containing the `uploadId` property
2. upload_image_chunk(uploadId, sequence, base64Chunk) — pass the `uploadId` from that JSON response; send ordered, zero-based sequence chunks; each chunk MUST decode to at most 3 KB
3. finish_image_upload(uploadId) — pass the same `uploadId` to finalize and assemble the uploaded chunks; the resulting decoded image data is subject to the same 512 MB total limit

Notes:

- Chunk size limit: each decoded chunk must be 3 KB or smaller.
- Total upload limit: the sum of decoded chunks must not exceed 512 MB.
- Empty uploads are rejected before WSLC is called.
- Sequence numbering: sequences are zero-based and must be uploaded in increasing order; the server will assemble chunks by sequence.
- Expiry: an upload that is inactive for more than 15 minutes is expired and its state is discarded.
- Process-local state: upload state is kept only in the service process and is not persisted across restarts; do not rely on uploads surviving a process restart.

MCP tool names are snake_case: `start_image_upload`, `upload_image_chunk`, `finish_image_upload`. Keep upload payloads as base64-encoded chunk strings when calling the MCP tools.

## AI Assistant

WinContainers includes a built-in AI assistant that manages containers, images, volumes, and networks in natural language. It uses the same in-process runtime layer as the MCP tools, so no extra services are needed.

> **Alpha:** The AI Assistant is an early-access feature. Review each proposed action before allowing it, especially actions that remove containers, images, volumes, or networks.

### What It Does

- Answer questions about your containers, images, volumes, and networks.
- Start, stop, and remove containers on request. To restart a container, it stops and starts it.
- Pull, build, and remove images, create and remove volumes and networks.
- Build images from a Dockerfile; when confirmation is on, the prompt shows the tag, Build Context path, optional target, and Build Arguments names only, and Build Arguments values are never returned or shown.
- Run commands inside a running container.
- Generate `docker-compose` files for multi-service setups and save them under `Documents\WinContainers\compose` when asked.
- Review and deploy Compose Projects through `deploy_compose_stack` with an explicit redacted Compatibility Review approval before any mutation.
- Show each tool action as a step card with the exact command it ran.
- When **Require confirmation for destructive actions** is on (the default), ask for confirmation before destructive actions (removing containers, images, volumes, or networks), before running a command in a container, and before building an image. `build_image` follows the same setting as `exec_command`; `deploy_compose_stack` always requires explicit approval on its redacted Compatibility Review.
- Use the same WSLC runtime as the main application and MCP server.

### Providers

- **OpenAI-compatible endpoint** — works with OpenAI, Azure OpenAI, and any compatible gateway. Your API key is protected with DPAPI and stored locally.
- **Local Ollama** — fully offline. The app detects a running Ollama server or installs it as a container (`ollama/ollama`, persistent volume, port `11434`) and pulls a default model (`qwen2.5:3b`) automatically.

### First Run

The assistant is off by default and has no entry point outside Settings. Open **Settings → AI Assistant**, turn on **Enable AI assistant**, then open the **AI Assistant** page from the sidebar. Turning it on adds the sidebar button; it does not open the panel.

The first time you open the enabled assistant without a configured provider, a setup dialog asks you to pick one. Choose OpenAI-compatible to enter an endpoint, model, and API key, or choose Local Ollama to detect or install it with one click. You can change these settings later on the **Settings** page.

Turning the assistant off closes the panel, removes the sidebar button, and keeps your provider settings and chat history so they return when you enable it again.

### Privacy

- Conversations are stored only on your machine under `%LOCALAPPDATA%\WinContainers\chats`.
- Your API key never leaves the machine except when sent to the provider endpoint you configured.
- With Local Ollama, nothing leaves your machine.
- See [PRIVACY.md](PRIVACY.md) for the full policy covering local data, network connections, and the optional AI assistant.

### Demo Script

A ready-to-run demo is in `docs/demo-ai-assistant.md`.

## Runtime

WinContainers uses `wslc.exe` as its container runtime. It does not bundle Docker Desktop or use Docker Desktop binaries. Container commands run through the local WSLC runtime and the app communicates with its in-process local service.

Image builds share one runtime path (`ImageBuildService`) across the Images page **Build from Dockerfile** action, `POST /api/images/build`, MCP `build_image`, the In-App Assistant, and Compose `build:` Services. Builds run `wslc image build` in the non-elevated `wslc-cli-<user>` session, refuse stdin Build Contexts and Dockerfiles, treat all Build Arguments values as protected (never returned or logged), and return a bounded, redacted output tail with a 30-minute timeout. REST returns validation failures as HTTP 400, registry-policy denials as HTTP 403 with `failureKind: "policy_blocked"`, and executed builds as HTTP 200 with the structured result (`success`, `tag`, `output`, `truncated`, `exitCode`, and optional `failureKind`).

## Open Source

WinContainers is free and open source under the [MIT License](LICENSE). It is a focused local desktop utility, not a hosted service or paid SaaS product. See [PRIVACY.md](PRIVACY.md) for the privacy policy, [CONTRIBUTING.md](CONTRIBUTING.md) for build/test commands, architecture rules, and pull request expectations, [CHANGELOG.md](CHANGELOG.md) for the release-notes convention, and [SECURITY.md](SECURITY.md) for reporting vulnerabilities privately.

## Author

Created by [Jan Petersen](https://github.com/japperj).
