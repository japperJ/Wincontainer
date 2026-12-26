# Security Policy

WinContainers is a local Windows desktop app (WinUI 3 with an in-process Kestrel service) that manages WSL Containers through `wslc.exe`. Security reports are welcome and handled privately.

## Supported versions

WinContainers is pre-1.0. Security fixes are developed on `master` and shipped in the latest published release on each active channel.

| Version | Supported |
| --- | --- |
| Latest Stable release, when published | Yes |
| Latest Beta prerelease | Yes |
| Older releases and untagged builds | No |

Only releases published on [GitHub Releases](https://github.com/japperJ/Wincontainer/releases) are supported. Please reproduce reports on the latest release or `master` before reporting. The app's update floor lives in [update-policy.json](update-policy.json).

## Reporting a vulnerability

**Do not open a public GitHub issue for a suspected vulnerability.**

Use GitHub's private vulnerability reporting: [Report a vulnerability privately](https://github.com/japperJ/Wincontainer/security/advisories/new).

Please include:

- affected version and channel (or commit SHA), plus Windows, WSL, and WSLC versions;
- reproduction steps or a proof of concept;
- the impact and the security boundary you believe is crossed;
- relevant logs, screenshots, or crash details with secrets and personal data removed.

Do not attach real API keys, bearer tokens, DPAPI blobs, or secrets from your machine.

### Response expectations

This is a single-maintainer, pre-1.0 project, so support is best-effort. I aim to acknowledge reports within 7 days and provide an initial assessment or next steps within 14 days. For a valid report, I will coordinate a fix and disclosure date with you, normally within 90 days or once a fixed release is available, and may publish a GitHub Security Advisory. Please do not disclose the issue publicly before that coordination. I will keep you updated on progress and credit you in the advisory unless you prefer otherwise.

## Security model

The user-facing summary is in the [README security and trust model](README.md#security-and-trust-model); architecture decisions are recorded in [docs/adr/](docs/adr/). The key boundaries to evaluate a report against:

- **Typed WSLC runtime only.** Every container, image, and Compose operation goes through `IWslcDriver`/`WslcCommands` and `wslc.exe` with typed commands, validation, and capability probes. There is no raw-argument pass-through, no alternate runtime, and no Docker Desktop dependency ([ADR-0003](docs/adr/0003-wslc-cli-over-container-sdk.md), [ADR-0005](docs/adr/0005-compose-desktop-as-daemon.md), [ADR-0006](docs/adr/0006-image-build-through-typed-wslc.md)). WSL 2.9.3 or higher is required.
- **Non-elevated by default.** The app, in-process service, MCP server, and AI tools run with the standard user's `asInvoker` token in WSLC's default `wslc-cli-<user>` session. Elevation is limited to installing WSL/WSLC prerequisites during onboarding and user-confirmed WSLC updates. The old elevated `wslc-cli-admin-<user>` session is never enumerated, merged, or migrated ([ADR-0004](docs/adr/0004-limit-elevation-to-install-time.md)).
- **Local-only service and MCP by default.** The in-process Kestrel service binds to loopback by default. MCP is served at `/mcp` and can be switched off in Settings (or started disabled with `WINCONTAINERS_MCP_ENABLED`). Remote API access requires explicit enablement, a bearer token, and an HTTPS certificate; plaintext remote HTTP is refused. Destructive MCP tools require in-request human Allow/Deny elicitation and fail closed when the client cannot elicit, cancels, or returns a malformed response; disabling confirmation is an explicit automation bypass ([README MCP server](README.md#mcp-server)).
- **Protected values at rest and in output.** Stored settings, container configuration, and secrets use Windows DPAPI (`DataProtectionScope.CurrentUser`). Compose secrets/configs are staged as read-only files. Environment values, secrets, and Build Arguments are redacted from reviews, outcomes, REST/MCP/AI responses, and logs; Build Arguments values are never returned or logged ([ADR-0005](docs/adr/0005-compose-desktop-as-daemon.md), [ADR-0006](docs/adr/0006-image-build-through-typed-wslc.md)).
- **Process-argument caveat (known limitation).** `wslc.exe` has no `--env-file` option, so template secrets passed as `--env NAME=value` are briefly visible to local process listings (Task Manager, `Get-CimInstance Win32_Process`, Procmon) while the container is created. The app emits the `secret_visible_in_process_arguments` warning, never returns or logs the composed command line, and never records secret values in Template Provenance. Treat a secret as exposed to anything that can already list processes on the machine and rotate it if that boundary matters ([README](README.md#secret-exposure-in-process-arguments)).
- **Fail-closed review and approval flows.** Compose Projects, image builds, templates, and MCP/AI mutations use value-free, single-use, expiring previews/reviews bound to current catalog and runtime state. Blocked, drifted, expired, or stale reviews refuse mutation, and partial failures report retained resources honestly without claiming automatic rollback ([ADR-0005](docs/adr/0005-compose-desktop-as-daemon.md), [ADR-0006](docs/adr/0006-image-build-through-typed-wslc.md)).
- **Optional AI and skills boundaries.** The In-App Assistant is off by default and has no UI surface outside Settings; MCP has an independent switch. API keys are DPAPI-protected and sent only to the provider endpoint the user configures. MCP publishes only an explicit allowlist of integrity-checked operational skills from `.github/skills`, subject to the same MCP switch and authorization ([ADR-0001](docs/adr/0001-serve-operational-skills-through-mcp.md), [ADR-0002](docs/adr/0002-ai-assistant-opt-in.md)).
- **Registry policy is engine-enforced.** Image builds classify engine registry-policy denials as `policy_blocked` with guidance; WinContainers does not pre-read or try to bypass Intune/GPO policy ([ADR-0006](docs/adr/0006-image-build-through-typed-wslc.md)).

### Out of scope and upstream

- Vulnerabilities in WSL, `wslc.exe`, Windows, or WinUI/Windows App SDK should be reported to Microsoft (MSRC) rather than this tracker.
- Vulnerabilities or malicious content in a catalog template belong in the [`wincontainer-templates`](https://github.com/japperJ/wincontainer-templates) repository.
- Attacks that require an attacker to already have code execution or the ability to list processes on the same user account are outside the intended boundary; the process-argument caveat above is a documented runtime limitation, not a vulnerability by itself.
