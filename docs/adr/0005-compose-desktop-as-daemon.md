# Orchestrate Compose Projects inside Wincontainer over `wslc`

Wincontainer treats a **Compose Project** as a first-class application-owned unit
rather than a YAML-to-form helper. Because `wslc` has no Compose command, the
desktop app is the orchestration layer: `WinContainers.Runtime` parses the Compose
file graph, persists **Desired Configuration** and per-service **Applied Snapshot**
state, plans reconciliation, and executes lifecycle operations through
`WslcDriver`. `wslc` remains the only runtime (ADR-0003).

All new engine flags the orchestrator needs — labels, restart policy, health
flags, stop signal/timeout, network aliases, multi-network attach, and image
build — are exposed as typed `IWslcDriver` methods, with no raw-arguments escape
hatch. The installed `wslc` is probed for capabilities, so the documented WSL
2.9.3 floor stays in place and settings unsupported by an older engine become
explicit review blockers instead of cryptic failures. Dockerfile `build:` services
reuse the build implementation from the image-build issue and stay blocked in
review until that lands, rather than falling back to an image pull.

A single shared reconciliation planner drives both the read-only **Compatibility
Review** and execution. Reviews are value-free and backed by a separate,
single-use, expiring token store mirroring the template preview pattern; apply
re-plans against fresh inventory and image evidence, and drift makes the review
stale. Invalid YAML or unresolved required variables fail closed, unsupported
settings are reported as blocked or ignored-with-warning rows, and property values
for env, secrets, configs, and build arguments never cross review, API, MCP, or AI
boundaries. Mutations requested through MCP or the In-App Assistant require an
explicit human approval on the redacted review, with existing destructive-tool
elicitation for teardown; the UI click on a reviewed plan is that approval. The
UI Stacks page and the existing paste flow share this path.

Ownership labels scope containers, networks, and volumes to a project
(`<project>_<resource>` prefixes; `external:` resources stay unprefixed), so
`down` removes project containers and created networks while preserving volumes,
and explicit project removal deletes only project-owned volumes. `Up` refuses a
project with blocked services, but `Stop`, `Down`, and `Remove` operate from
ownership labels even when the desired configuration is blocked. Apply has no
automatic rollback: partial failures report per-service results and retained
resources honestly, and a retry reconciles. Startup health gating is bounded and
app-owned health watchdog/auto-heal behavior is out of scope. Delivery is staged:
planner and lifecycle in Runtime/REST first, then review and UI, then MCP/AI, then
Compose `build:` on the shared image-build path.

## Considered options

- Rely on an external Compose CLI or daemon: rejected because `wslc` is the only
  runtime and the application must stay non-elevated and self-contained.
- Keep Compose as a paste-only form that creates services independently: rejected
  because it cannot model dependency order, shared networks, project ownership, or
  selective reconciliation.
- Add a raw `wslc` argument pass-through for Compose: rejected because command
  construction, validation, and capability evidence would leave the single typed
  driver surface.
- Reuse the template install preview store directly: rejected initially to avoid
  destabilizing template installation; the Compose review store mirrors its
  semantics separately.
- Roll back partially applied projects automatically: rejected because the runtime
  offers no snapshot/restore guarantee; honest partial outcomes plus `Down` are
  safer than a false rollback claim.

## Consequences

- `GLOSSARY.md` codifies Compose Project, Compose Service, Desired Configuration,
  Applied Snapshot, Compatibility Review, and Project-Owned Resource; "Stack" is
  only the UI page label.
- `WinContainers.Core` holds shared models and review/outcome contracts;
  `WinContainers.Runtime` owns parser, store, planner, and orchestrator;
  `WinContainers.Service` exposes REST and MCP surfaces; `WinContainers.App` adds
  the Stacks page; `WinContainers.AI` routes `deploy_compose_stack` through the
  same review/apply contract.
- Every Compose capability is visible in review with real engine evidence, and
  partial failures are reported honestly with retained resources listed.
- README capability claims must be reconciled with the probed engine features
  (tracked separately in the documentation issue).
