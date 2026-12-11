# Serve operational skills through the MCP Skills extension

Wincontainer now treats an operational Agent Skill as part of the MCP service
contract, not as editor-specific repository guidance. We use the official C# MCP
Skills extension to publish an explicit allowlist of skills from a branded, stable
URI namespace (`skill://wincontainer/<name>/SKILL.md`). The canonical skills remain
under `.github/skills`, are copied into the release, and are advertised only
through `skills/list`, `skills/get`, and integrity-checked `resources/read`.
MCP initialization instructions direct clients to load the deployment skill before
deployment and related session, image, redeploy, and volume-limit work.

## Considered options

- Expose every repository skill automatically: rejected because contributor and
  editor workflows could be published unintentionally.
- Wrap skill content in prompt or tool aliases: rejected because that duplicates
  the content and bypasses the Skills extension's manifest and approval model.
- Implement `skills/list`, `skills/get`, and manifests in Wincontainer: rejected
  because the official extension owns the integrity-sensitive protocol behavior.
- Use versioned skill URIs: rejected because manifest changes already invalidate
  client approvals and users should not have to discover a new path each release.

## Consequences

Only MCP clients that support the Skills extension can load these skills as skills.
Skill changes take effect in a built release and after restart. A missing or invalid
packaged catalog fails service startup instead of advertising incomplete capability,
and content remains under the existing MCP authorization and server on/off control.
The experimental .NET SDK diagnostic is suppressed narrowly at this integration
boundary until the package API stabilizes.
