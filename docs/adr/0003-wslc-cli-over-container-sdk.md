# Keep the `wslc` CLI execution model instead of adopting the container SDK

Wincontainers keeps executing the `wslc` CLI through `WslcDriver` rather than
adopting the `Microsoft.WSL.Containers` NuGet API. The C# container API exists and
offers an in-process alternative, but its C++/WinRT projection is still in preview,
and the repository already commits to a WSLC-only runtime contract that runs every
container operation through `wslc.exe` and parses its output. Staying on the CLI keeps
command generation, parsing, validation, and process cleanup explicit and testable in
one place, and matches the existing convention that no second runtime abstraction is
introduced.

Because the CLI path depends on the WSLC runtime shipped with WSL, WSL 2.9.3 or
higher is now documented as an explicit prerequisite, with `wsl --update` as the
update action. Onboarding checks the installed WSL version and gates progression on
2.9.3 or higher before WSLC is considered available.

## Considered options

- Adopt the `Microsoft.WSL.Containers` NuGet API now: rejected because the C++/WinRT
  projection is preview and would replace a stable, tested CLI contract with a
  moving API surface.
- Introduce a second runtime abstraction for the SDK alongside the CLI: rejected
  because the repository is deliberately WSLC-only through `WslcDriver`; two paths
  would duplicate container behavior and tests.
- Keep the CLI without documenting the version floor: rejected because container
  support depends on WSL 2.9.3 or higher, and users on older WSL need an explicit
  prerequisite and update hint instead of a generic WSLC error.

## Consequences

- Container operations remain CLI-based in `WslcDriver`; command building, parsers,
  and process cleanup stay the single runtime surface.
- Wincontainers does not depend on the preview container SDK projection and can
  revisit adoption when that API stabilizes.
- WSL 2.9.3 or higher is a documented and enforced prerequisite; README requirements
  state the minimum and the `wsl --update` hint, and onboarding fails closed when the
  installed WSL version is below 2.9.3 or cannot be determined.
