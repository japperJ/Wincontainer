# Security Scanning Decisions

WinContainers runs CodeQL on pushes, pull requests, and a weekly schedule, and runs OpenSSF Scorecard on `master` and weekly. Scan alerts and follow-up work are tracked in GitHub Issues. This page records project decisions for Scorecard findings so the rationale is kept with the source tree. It is a maintainer decision log, not a live view of GitHub alert status.

## Summary

| Rule | Issue | Decision | Rationale |
| --- | --- | --- | --- |
| `cs/command-line-injection` | #307 | Fixed | `WslcDriver` launches `wslc.exe` with structured `ProcessStartInfo.ArgumentList` argv tokens plus identifier validation; no request value is concatenated into a command line. |
| `PinnedDependenciesID` | #308 | Fixed | All GitHub Actions references are pinned to full commit SHAs with version comments; Dependabot keeps them updated. |
| `BinaryArtifactsID` | #309 | Fixed | Removed generated XAML compiler satellite assemblies from HEAD and ignored `en-DK/` build output. |
| `CodeReviewID` | #310 | Accepted with solo-maintainer bypass | Branch protection requires one approving review and dismisses stale reviews; admin bypass remains for single-maintainer merges. |
| `SASTID` | #311 | Accepted (historical gap) | CodeQL runs on pushes to `master`, pull requests, and weekly; the alert counts older changesets that predate the CodeQL workflow and clears as the rolling window advances. |
| `FuzzingID` | #312 | Not pursued now | Parsers are local, bounded, fail-closed, and covered by focused tests; a fuzz harness is not justified for the current desktop POC scope. |
| `CIIBestPracticesID` | #312 | Not pursued now | External badge registration and ongoing criteria maintenance are disproportionate to the project's current pre-1.0, single-maintainer scope. |

## Command-line construction (`cs/command-line-injection`, issue #307)

`WslcCommands` builds every `wslc.exe` invocation as a structured argv token list, and `WslcDriver` passes those tokens through `ProcessStartInfo.ArgumentList` with `UseShellExecute = false`. Request-derived values (container references, image references, resource names, hostnames, options) are validated before use; paths, labels, environment entries, build arguments, and shell scripts are passed as literal tokens with NUL rejection. `wslc.exe` launches from the driver, onboarding, and desktop app never route through `cmd.exe` or a host shell. Other diagnostic tools (such as PowerShell probes in onboarding) are launched directly with `UseShellExecute = false`, not through a shell. The intentionally raw `container exec` pass-through still accepts caller-supplied container command syntax, but it is tokenized using Windows `CommandLineToArgvW` rules and passed as separate argv entries, so arbitrary command syntax is confined to the container workload and cannot alter the host process invocation. `WslcCommands.FormatCommandLine` is used only for display previews and command-line-length checks.

## Pinned GitHub Actions (`PinnedDependenciesID`, issue #308)

Every `uses:` reference in `.github/workflows/` is pinned to a 40-character commit SHA with a version comment (for example `uses: actions/checkout@<sha> # v7.0.1`). Dependabot's `github-actions` ecosystem configuration updates pinned SHAs through grouped pull requests, so the pins remain current without dropping back to mutable tags.

## Binary artifacts (`BinaryArtifactsID`, issue #309)

The four `en-DK/*.resources.dll` files were generated XAML compiler satellite assemblies, not runtime dependencies. They are identical copies of the `en` resource assembly produced by the `FixCulture` MSBuild task in [`src/BuildTasks/FixCulture.cs`](../src/BuildTasks/FixCulture.cs) during XAML compilation. They were removed from HEAD with `git rm`, and `en-DK/` is ignored so local build output stays untracked. Git history was not rewritten; removing them from HEAD is sufficient for the alert. A clean solution build still generates the satellite assemblies in the NuGet package tool directory, not in the repository.

## Code review and branch protection (`CodeReviewID`, issue #310)

`master` is protected with a required `build-and-test` status check and a required approving review (`required_approving_review_count: 1`, stale reviews dismissed on new pushes). Because WinContainers is currently a single-maintainer project, administrators retain bypass so the maintainer can merge their own pull requests when no second reviewer is available. The Scorecard `Code-Review` finding also counts historical changesets merged before the policy existed and cannot be satisfied by self-approval; it is accepted as a solo-maintainer limitation rather than bypassed by weakening the review requirement.

## Static analysis (`SASTID`, issue #311)

CodeQL analyzes C# on every push to `master`, every pull request, and a weekly schedule, using a manual `dotnet build` of `WinContainers.slnx`. Scorecard's `SAST` check looks at the last ~30 merged pull requests and requires a successful SAST result on each head SHA. The workflow was added on 2026-12-26, so the current warning reflects pre-CodeQL history in that rolling window, not a gap in current coverage. All commits merged since the workflow landed have CodeQL analysis; the finding clears naturally as older pull requests age out of the window.

## Fuzzing (`FuzzingID`, issue #312)

**Decision:** do not add a continuous fuzzing harness or dedicated fuzz target at this stage.

WinContainers is a local, pre-1.0 Windows desktop app and single-maintainer POC. Its inputs are primarily local user-supplied Compose files, the local Template Catalog, local `wslc.exe` output, and an optional user-configured AI provider. There is no network-facing parser service. The current .NET and Windows CI setup has no fuzz-target infrastructure, so adding one would mean introducing a fuzzing toolchain, corpus storage, and a new CI job to maintain without a concrete crash, denial-of-service, or exploit report motivating it.

### Candidate surface assessment

| Candidate | Input and controls | Current coverage | Assessment |
| --- | --- | --- | --- |
| Compose YAML, interpolation, and merge (`ComposeYamlLoader`, `ComposeFileParser`, `ComposeInterpolation`) | User-pasted or local Compose files. Loaded through YamlDotNet's node representation model with no object deserialization; local and unknown tags are rejected, nesting is capped at 100, cyclic anchors are rejected, duplicate keys are rejected, and parse errors are value-free and fail closed. | `ComposeYamlSafetyTests`, `ComposeInterpolationTests`, `ComposeFixturesTests`, and the wider Compose test suite. | Best future fuzz target if a harness is added, but currently bounded and well covered by deterministic tests. |
| Template Catalog YAML/JSON (`TemplateCatalog`) | First-party or configured catalog files. Remote content is SHA-256 checked before parsing; parse failures fall back to cache or bundled seeds. JSON is parsed with `JsonDocument`/typed serializers and malformed content is handled as a parse failure. | `TemplateCatalogTests`, `TemplateInstallValidatorTests`, `TemplateInstallationServiceTests`. | Curated content with integrity checks and fail-closed fallback; low marginal value from fuzzing now. |
| WSLC output and stream parsers (`WslcContainerParser`, `WslcResourceParser`, `WslcLabelParser`, `WslcImageIdentityParser`, `WslcFileParser`, `LogEventStreamParser`) | Output from local `wslc.exe` and the local service SSE stream. Uses defensive `System.Text.Json` reads with malformed input handled as missing/ignored fields or stream errors rather than crashes. | `WslcResourceParserTests`, `LogEventStreamParserTests`, `WslcDriverErrorHandlingTests`, `SseLogEventTests`. | Local-runtime boundary; malformed output handling is already tested per parser. |
| AI text and tool-call cleanup (`AgentTextCleaner`) | Optional assistant model output. Invalid JSON/tool calls are caught and dropped; the assistant is off by default and the provider endpoint is user-configured. | `AgentTextCleanerTests`, `ContainerAgentTests`. | Not a default or privileged input path; fuzzing is low priority. |
| Command builders and raw exec tokenizer (`WslcCommands`, `IWslcDriver` implementations) | Typed command construction with validation, plus an intentionally raw `container exec` command string tokenized with Windows `CommandLineToArgvW` rules before being passed as argv tokens. No alternate runtime. | `RuntimeContractTests`, `ComposeDriverCommandTests`, `ImageBuildCommandTests`. | Arguments are structured tokens; the raw exec path is a small deterministic tokenizer covered by contract tests. Deterministic tests are the better fit now; revisit if the tokenizer grows or accepts untrusted network input. |

### Revisit triggers

Revisit fuzzing if any of the following happens:

- a parser is replaced with a custom parser or with object deserialization/type activation, Compose/template content is accepted from an unpinned remote source, or the raw `ContainerExecCommand` tokenizer is expanded beyond its current deterministic scope;
- the app starts exposing a network-facing service beyond the documented loopback/explicit-token boundaries or processes untrusted binary formats;
- a security report, release blocker, or external security audit identifies parser crashes, algorithmic complexity, or denial-of-service risk;
- the project moves past the single-maintainer POC stage or an ecosystem requirement (for example, adopting the OpenSSF Best Practices badge) makes fuzzing maintenance worthwhile.

If revisited, start with `ComposeFileParser.Parse` (YAML/interpolation/merge) and `LogEventStreamParser.TryAccept` as the first harness targets, with corpus fixtures from the existing Compose and logging tests.

## OpenSSF Best Practices badge (`CIIBestPracticesID`, issue #312)

**Decision:** do not register for the OpenSSF Best Practices badge at this time.

The badge requires creating and maintaining a project entry on the external OpenSSF Best Practices service, mapping project practices to its criteria, and keeping that entry current as the project changes. That registration and process overhead is not justified for this pre-1.0, single-maintainer desktop POC. The security practices that matter for the current scope are already documented and enforced in the repository: private vulnerability reporting and response expectations in [`SECURITY.md`](../SECURITY.md), the security model and architecture decisions in [`docs/adr/`](adr/), build and test gates in CI, CodeQL and OpenSSF Scorecard scanning, Dependabot dependency updates, and SBOM/checksum/provenance steps in the release workflow.

Revisit badge registration when the project approaches a supported 1.0 release, gains additional maintainers, or is asked to demonstrate best-practices compliance by downstream users or an ecosystem such as WinGet. At that point the existing security docs and release artifacts are a starting point for the badge self-assessment.
