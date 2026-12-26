## Summary

<!-- What does this PR change, and why? Link the related issue, e.g. Fixes #123. -->

## What changed

-

## Testing

<!-- Paste the commands you ran and their results, including targeted tests. -->

- `dotnet build WinContainers.slnx -c Debug --nologo -v q`
- `dotnet test tests/WinContainers.Tests.Unit/WinContainers.Tests.Unit.csproj -c Debug --nologo -v q`
- `dotnet test tests/WinContainers.Tests.Integration/WinContainers.Tests.Integration.csproj -c Debug --nologo -v q`

## Documentation and security checklist

- [ ] User-facing behavior, README claims, and docs are updated (or not needed).
- [ ] Architectural or security decisions are recorded in `docs/adr/` and/or `GLOSSARY.md` when applicable.
- [ ] No secrets, tokens, private keys, personal data, or generated `bin/`/`obj/`/`publish/`/`release/` outputs are included.
- [ ] Security-sensitive changes (elevation/session, MCP/API auth, DPAPI/secrets/redaction, review tokens, AI tools) include tests and notes below.
- [ ] I followed [CONTRIBUTING.md](CONTRIBUTING.md) and understand vulnerability reports go through [SECURITY.md](SECURITY.md), not public issues.

## Notes for reviewers

<!-- Risks, follow-ups, screenshots for UI changes, or "none". -->
