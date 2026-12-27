# Wincontainer

The language Wincontainer uses for agent guidance and the boundary between local
repository workflows and workflows distributed to external agents.

## Language

**WinContainers**:
The product-facing name of the application, installer, and WinGet package.
_Avoid_: Wincontainer for the installed product

**Wincontainer**:
The repository and project name used in source paths, contributor documentation, and agent guidance.
_Avoid_: WinContainers for the repository or project

**Operational Skill**:
An Agent Skill that teaches an agent how to deploy, diagnose, or operate Wincontainer.
Only **Operational Skills** are eligible for the **MCP Skill Catalog**.
_Avoid_: developer skill, editor skill

**Repository Skill**:
A skill used by contributors while changing Wincontainer itself. A **Repository
Skill** is not distributed to Wincontainer users unless it is deliberately also an
**Operational Skill**.
_Avoid_: app skill, built-in skill

**MCP Skill Catalog**:
The allowlisted set of **Operational Skills** published by a running Wincontainer
server to compatible external agents.
_Avoid_: tool list, prompt list

**MCP-Served Skill**:
An **Operational Skill** that a compatible external agent discovers from the
**MCP Skill Catalog**, approves through its host, and loads from Wincontainer.
_Avoid_: remote prompt, MCP tool

**In-App Assistant**:
Wincontainer's tool-calling agent for conversational container management inside
the application. It does not activate **MCP-Served Skills** or **Repository Skills**.
_Avoid_: MCP client, skill host

**AI**:
In Wincontainer, "AI" without qualification means the **In-App Assistant** (the UI
calls it the **AI Assistant**). The **MCP server** is an integration surface for
external agents, not the **In-App Assistant**.
_Avoid_: using "AI" for MCP or the MCP Skill Catalog

## Template Catalog terms

**Template Catalog**:
The authoritative collection of **Templates** available to users and MCP clients.
_Avoid_: Template list, template registry

**Template**:
A declarative blueprint for a named container workload, including its image, container configuration, and operator guidance.
_Avoid_: Container definition, installation script

**Template Discovery**:
The read-only search and inspection of the **Template Catalog**. It never creates or changes runtime resources.
_Avoid_: Template lookup and install

**Template Installation**:
The explicitly approved operation that deploys one **Template** into the WSLC runtime and reports the resulting resource state.
_Avoid_: Template application, template loading, use template

**Installable Template**:
A **Template** with a complete, validated installation plan, including typed **Install Parameters** and a bounded **Readiness Check**. A Template that is not installable remains available through **Template Discovery** only.
_Avoid_: Supported template, runnable template

**Install Preview**:
An immutable, non-mutating description of the exact **Template Installation** being proposed, including its resource configuration, conflicts, parameter values, and warnings.
_Avoid_: Dry run result, installation draft

**Install Parameter**:
A bounded input explicitly exposed by an **Installable Template** for configuration during **Template Installation**. Secret parameters are resolved outside the **Template Catalog** and are never part of a public template value.
_Avoid_: Override, raw environment value

**Readiness Check**:
A predefined, non-executable condition that verifies whether a resource produced by a **Template Installation** is ready for its intended use.
_Avoid_: Verification script, health command

**Template Provenance**:
A non-secret record linking an installed workload to the exact **Installable Template**, catalog revision, and applied **Install Parameters** from which it was created.
_Avoid_: Template history, install metadata

## Privilege terms

**Install-Time Elevation**:
The administrator/UAC approvals requested only while installing or onboarding Wincontainer for WSL and WSLC prerequisites, or for a user-initiated, explicitly confirmed WSLC update. Wincontainer never runs with administrator privileges during normal operation.
_Avoid_: admin mode, elevated session, run as administrator

**Elevation-Derived Session**:
The WSLC session store selected from the elevation level of the calling process: an elevated process uses `wslc-cli-admin-<user>`, a non-elevated process uses `wslc-cli-<user>`. Each session is an independent VHD-backed store, so containers created in one are not visible in the other.
_Avoid_: admin session, user session

**Elevated Installer Staging**:
The administrator-owned staging directory under `%ProgramData%` used only by the installer, onboarding prerequisite helper, and consent-gated WSLC update to hand files to an elevated step. It is never used during normal application operation.
_Avoid_: elevated cache, runtime staging

## Logging terms

**Log Source**:
A feed whose logs can be viewed: one container's logs or the application Output feed.
_Avoid_: log target. ("Log stream" names the transport that feeds a session, as in `ILogStreamSource`/`ContainerLogStreamSource`, not the source identity.)

**Log Session**:
The shared buffer and stream for one **Log Source**, reference counted by the views attached to it.
_Avoid_: log window state, log cache

**Log Window**:
A detached top-level window that mirrors one **Log Session**. At most one exists per **Log Source**; closing it detaches its view without discarding the shared buffer, and its source picker retargets the same window instead of opening another.
_Avoid_: pop-out, detached tab

## Image build terms

**Image Build**:
The operation that builds a tagged image from a Dockerfile and a **Build Context** through the typed `wslc image build` path.
_Avoid_: docker build, image creation

**Build Context**:
The local directory sent to an **Image Build** as its Dockerfile build context.
_Avoid_: build folder, context directory

**Build Arguments**:
Key/value inputs supplied to an **Image Build**. Their values are protected and never appear in review, API, MCP, AI, log, or outcome payloads; only argument names are public.
_Avoid_: build args, build-time variables

## Compose terms

**Compose Project**:
A named unit of one or more **Compose Services** defined by a Compose file graph, persisted with its **Desired Configuration** and per-service **Applied Snapshot**, and managed as a whole through reviewed lifecycle operations. The UI page label "Stacks" refers to these projects; "Stack" is not a domain synonym.
_Avoid_: Stack, compose stack, compose app

**Compose Service**:
One service entry inside a **Compose Project**, mapped to at most one WSLC container and normalized into a runtime configuration fingerprint. It may be backed by an image or an **Image Build**.
_Avoid_: Compose container, stack service

**Desired Configuration**:
The normalized configuration a **Compose Project** should currently have, produced by parsing and merging its file graph, resolving interpolation and profiles, and recording warnings and unsupported settings. Secrets within it are stored locally in protected form and never appear in review or outcome payloads.
_Avoid_: Compose source, parsed YAML

**Applied Snapshot**:
The last successfully applied runtime configuration and fingerprint for each **Compose Service** in a **Compose Project**, used to decide keep, start, create, recreate, restart, stop, or remove without blindly recreating unchanged services.
_Avoid_: Runtime state, live config

**Compatibility Review**:
A read-only, value-free description of the supported, approximated, ignored-with-warning, and blocked outcomes for a **Compose Project**, backed by real engine capability and inventory evidence, and bound to a single-use expiring review token that apply revalidates against fresh state.
_Avoid_: Dry run, compatibility check, preview dialog

**Project-Owned Resource**:
A container, network, or volume created by Wincontainer for a **Compose Project** and identified by Wincontainer ownership labels, so teardown and project removal touch only resources the project owns. Volumes and networks declared as external are never project-owned.
_Avoid_: Managed resource, stack resource
