# Build images through the typed `wslc image build` path

Wincontainer builds images from Dockerfiles through one shared `ImageBuildService`
in `WinContainers.Runtime`, backed by `WslcCommands.ImageBuild` and a typed
`IWslcDriver.BuildImageAsync` method. The REST endpoint
(`POST /api/images/build`), MCP `build_image`, the In-App Assistant `build_image`
tool, the Images page **Build from Dockerfile** action, and Compose `build:`
Services all use that single path, so validation, redaction, output bounding, and
policy handling cannot drift between surfaces. The typed `wslc image build`
command runs in the existing non-elevated `wslc-cli-<user>` session (ADR-0004). This
completes the Compose `build:` path that ADR-0005 held blocked until image builds
landed.

The typed build options are deliberately limited to **Build Context** path, optional
Dockerfile path, required tag, **Build Arguments**, optional target, labels,
no-cache, and pull, with `--progress plain` fixed internally. Standard input (`-`) is
refused for both **Build Context** and Dockerfile, and `--secret`, `--output`,
`--verbose`, and `--iidfile` are omitted from the typed contract rather than
half-supported. A **Build Context** must be a fully qualified existing directory;
relative, missing, non-directory, device-namespace, and control-character paths are
rejected before the engine is invoked. Relative Dockerfile paths resolve against
the **Build Context** and must name an existing file; parent and absolute Dockerfile
paths are allowed when the file exists.

Compose accepts short-form `build` Build Context values and the mapping keys `context`,
`dockerfile`, `args`, `target`, `labels`, `pull`, and `no_cache`. `args` accepts a
map or list, with a bare `KEY` resolved from the import environment when present and
otherwise left unset; `labels` accepts a map or list of `KEY=VALUE` entries. Every
other build key (including `secrets`, `ssh`, `cache_from`, `cache_to`, `platforms`,
`network`, `additional_contexts`, and `dockerfile_inline`) becomes a Blocked review
row that prevents `Up`. Relative Build Context paths resolve against the Compose project
directory (the source file directory when known) and relative Dockerfiles resolve
against that Build Context; a pasted file with a relative Build Context and no project
directory, or invalid paths, produces Blocked review rows rather than failing
import. Build configuration and **Build Arguments** values participate in the
**Desired Configuration** and per-service fingerprints as hashes, never in public
payloads. A build-backed Compose Service tags its image with declared `image:` when
present, otherwise `${project}-${service}` lowercased and sanitized; container
naming stays unchanged. The `ImageBuild` capability is only reported when
`image build --help` advertises every flag Wincontainer emits (`--file`, `--tag`,
`--build-arg`, `--target`, `--label`, `--no-cache`, `--pull`), so Compatibility
Review blocks build-backed Services on older engines instead of invoking an
unsupported option.

`Up` builds every active build-backed Compose Service during preflight in
dependency/plan order before staging, image pulls, networks, volumes, or containers.
On success it resolves the built image identity and compares it with the **Applied
Snapshot**; the service is recreated only when that identity or the **Desired
Configuration** changed, otherwise its container is kept. Rebuilding on every `Up`
relies on the engine's build cache rather than hashing the entire **Build Context**,
so edits are picked up without blindly recreating unchanged containers. A preflight
build failure aborts `Up` with no container mutation and no rollback: the failed
service reports a redacted `build` failure, remaining services are marked
`not_created`, and the outcome carries the underlying `failureKind`
(`policy_blocked`, `timeout`, or `build_failed`). Retry reconciles.

**Build Arguments** are treated as protected values on every surface. Only argument
names may appear in UI previews, Compose reviews, REST/MCP/AI results, logs, or
outcomes; Compose stores their values in protected local form, and the UI input is
masked and cleared after submission. Captured build output has every argument value
redacted by exact match (longest values first, placeholder `***`) before it leaves
Runtime, is capped to the last 256 KiB with a `truncated` flag, and is returned
synchronously rather than through a streaming endpoint. Builds use a 30-minute
timeout matching the other long-running image operations; timeout or caller
cancellation kills the process tree, and a timeout returns `failureKind: "timeout"`.
Registry policy denials are classified from the engine's own output
(`WSLC_E_REGISTRY_BLOCKED_BY_POLICY`, `denied by policy`, `blocked by policy`,
`could not resolve image due to policy`) as `failureKind: "policy_blocked"` with
guidance to add the base-image registry to `WSLContainerRegistryAllowlist` or use an
allowlisted base image, because the engine is the authoritative enforcer; no HKLM
policy preflight is attempted.

REST accepts camelCase `{ tag, contextPath, dockerfile?, buildArgs?, target?, labels?, noCache?, pull? }`.
Validation failures return HTTP 400 `{ error }`; registry policy denials return
HTTP 403 `{ error, failureKind: "policy_blocked" }`; executed builds return HTTP
200 `{ success, tag, output, truncated, exitCode, failureKind? }` with
`success: false` on Dockerfile failure. MCP `build_image`
accepts the same parameters, adds no human elicitation (matching other
non-destructive image operations), and returns the same redacted structured result
JSON. The In-App Assistant `build_image` tool requires confirmation like
`exec_command` and is not classified as a destructive removal. That confirmation is
gated by the assistant's **Require confirmation for destructive actions** setting
(`ConfirmDestructiveActions`, default on), exactly like `exec_command`: with the
setting on, the agent prompts before running the build, and with it off `build_image`
runs without a prompt. Unlike `deploy_compose_stack`, which always uses its own
explicit approval on the redacted Compatibility Review, `build_image` has no
always-on approval path. Its preview shows only the tag, Build Context path, optional
target, and Build Arguments names, and it returns the same redacted structured result.

## Considered options

- Stream build output over SSE: deferred; the existing image API is synchronous
  request/response and a bounded redacted tail gives actionable failures without
  a new stream contract.
- Expose `--secret` and `--output`: rejected for now; they need their own
  secret-staging and export contracts.
- Make `build_image` confirmation always-on like `deploy_compose_stack`: rejected
  because the agreed behavior is `exec_command` parity, where the user's confirmation
  setting governs prompting; the default setting still prompts before builds.
- Pre-read the WSL registry allow-list policy from HKLM: rejected because the
  engine already enforces it across CLI/SDK versions and error-text
  classification is testable without registry privileges.
- Redact only Build Arguments values explicitly marked secret: rejected because no reliable marking
  exists and an unmarked value would leak; treating all values as protected is
  simpler and matches ADR-0005.
- Build Compose Services only when the image is missing: rejected because
  Dockerfile, Build Context, or Build Arguments edits would be silently ignored until a
  manual rebuild; building on `Up` with cached builds and identity comparison
  keeps behavior predictable without blindly recreating containers.

## Consequences

- `GLOSSARY.md` records **Image Build**, **Build Context**, and **Build
  Arguments**; ADR-0005's blocked-until-build clause now points here.
- The `ImageBuild` capability is only reported when `image build --help`
  advertises every flag Wincontainer emits; Compatibility Review blocks
  build-backed Services when it is missing.
- Build failures, policy denials, and timeouts are distinguishable structured
  outcomes across REST, MCP, AI, and Compose.
