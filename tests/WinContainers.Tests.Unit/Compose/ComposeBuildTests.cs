using FluentAssertions;
using WinContainers.Core;
using WinContainers.Core.Compose;
using WinContainers.Runtime;
using WinContainers.Runtime.Compose;

namespace WinContainers.Tests.Unit.Compose;

public sealed class ComposeBuildTests
{
    [Fact]
    public void ParseBuildMapping_ResolvesPathsFromSourceDirectoryAndDerivesSanitizedImageTag()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("Dockerfile", "FROM scratch\n");
        var composePath = temp.WriteFile("compose.yml", """
            name: demo
            services:
              Web.Api:
                build:
                  context: .
                  dockerfile: Dockerfile
                  args:
                    TOKEN: build-secret
                    EXPLICIT: value
                    INHERITED:
                    MISSING:
                  target: runtime
                  labels:
                    - org.example.build=yes
                  pull: true
                  no_cache: true
            """);

        var desired = ComposeFileParser.ParseFile(composePath, new ComposeParseOptions
        {
            Environment = new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["INHERITED"] = "from-import"
            }
        });

        var service = desired.Services["Web.Api"];
        service.HasBuild.Should().BeTrue();
        service.Image.Should().Be("demo-web.api");
        service.Build.Should().NotBeNull();
        service.Build!.Context.Should().Be(Path.GetFullPath(temp.Path));
        service.Build.Dockerfile.Should().Be(Path.GetFullPath(Path.Combine(temp.Path, "Dockerfile")));
        service.Build.Args.Should().ContainKey("TOKEN").WhoseValue.Should().Be("build-secret");
        service.Build.Args["EXPLICIT"].Should().Be("value");
        service.Build.Args["INHERITED"].Should().Be("from-import");
        service.Build.Args.Should().NotContainKey("MISSING");
        service.Build.Target.Should().Be("runtime");
        service.Build.Labels.Should().ContainKey("org.example.build").WhoseValue.Should().Be("yes");
        service.Build.Pull.Should().BeTrue();
        service.Build.NoCache.Should().BeTrue();
        var review = ComposeReviewPlanner.Build(
            desired,
            WslcCapabilities.AllSupported(),
            ComposeReviewPlanner.EmptySnapshot());
        review.Rows.Should().ContainSingle(row =>
            row.Service == "Web.Api" && row.Setting == "build").Which.Outcome
            .Should().Be(ComposeReviewOutcome.Supported);
        var buildRow = review.Rows.Single(row => row.Service == "Web.Api" && row.Setting == "build");
        buildRow.Message.Should().Contain("Build Arguments configured: EXPLICIT, INHERITED, TOKEN");
        buildRow.Message.Should().Contain("Image Build will produce image 'demo-web.api'");
    }

    [Fact]
    public void ParseShortFormBuild_ResolvesRelativeContextAndKeepsDeclaredImage()
    {
        using var temp = new TempDirectory();
        Directory.CreateDirectory(Path.Combine(temp.Path, "app"));
        var composePath = temp.WriteFile("compose.yml", """
            name: demo
            services:
              web:
                image: custom:tag
                build: ./app
            """);

        var desired = ComposeFileParser.ParseFile(composePath);

        var service = desired.Services["web"];
        service.HasBuild.Should().BeTrue();
        service.Image.Should().Be("custom:tag");
        service.Build!.Context.Should().Be(Path.GetFullPath(Path.Combine(temp.Path, "app")));
        service.Build.Dockerfile.Should().BeNull();
        service.Build.Args.Should().BeEmpty();
        service.Build.Target.Should().BeNull();
        service.Build.Labels.Should().BeEmpty();
        service.Build.Pull.Should().BeFalse();
        service.Build.NoCache.Should().BeFalse();
    }

    [Fact]
    public void ParseBuildMapping_UnsupportedKeysBecomeBlockedRowsInsteadOfFailingImport()
    {
        using var temp = new TempDirectory();
        var unsupportedKeys = new[]
        {
            "secrets", "ssh", "cache_from", "cache_to", "platforms", "network",
            "additional_contexts", "dockerfile_inline", "extra_hosts", "shm_size", "ulimits"
        };

        foreach (var key in unsupportedKeys)
        {
            var yaml = $"""
                name: demo
                services:
                  web:
                    build:
                      context: .
                      {key}: unsupported-value
                """;

            var desired = ComposeFileParser.Parse(yaml, new ComposeParseOptions
            {
                ProjectDirectory = temp.Path
            });

            desired.Services["web"].Build.Should().NotBeNull();
            desired.ReviewRows.Should().Contain(
                row => row.Service == "web"
                    && row.Setting == $"build.{key}"
                    && row.Outcome == ComposeReviewOutcome.Blocked,
                $"build key '{key}' must be an explicit blocker");
        }
    }

    [Fact]
    public void ParseBuild_UnresolvableRelativeContext_ProducesBlockedRowsWithoutThrowing()
    {
        const string yaml = """
            name: demo
            services:
              web:
                build: .
            """;

        var desired = ComposeFileParser.Parse(yaml, new ComposeParseOptions { DefaultProjectName = "demo" });

        desired.Services["web"].HasBuild.Should().BeTrue();
        desired.Services["web"].Image.Should().Be("demo-web");
        var review = ComposeReviewPlanner.Build(
            desired,
            WslcCapabilities.AllSupported(),
            ComposeReviewPlanner.EmptySnapshot());
        review.Rows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "build" && row.Outcome == ComposeReviewOutcome.Blocked);
        review.Rows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "build.context" && row.Outcome == ComposeReviewOutcome.Blocked);
    }

    [Fact]
    public void ParseBuild_StdinDockerfile_RemainsBlockedAsStdinAtImportAndReviewEvenWhenLiteralDashFileExists()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("-", "FROM scratch\n");
        temp.WriteFile("Dockerfile", "FROM scratch\n");
        var composePath = temp.WriteFile("compose.yml", """
            name: demo
            services:
              web:
                build:
                  context: .
                  dockerfile: "-"
            """);

        var desired = ComposeFileParser.ParseFile(composePath);

        desired.Services["web"].Build!.Dockerfile.Should().Be("-");
        var review = ComposeReviewPlanner.Build(
            desired,
            WslcCapabilities.AllSupported(),
            ComposeReviewPlanner.EmptySnapshot());
        review.Rows.Should().Contain(row =>
            row.Service == "web"
            && row.Setting == "build.dockerfile"
            && row.Outcome == ComposeReviewOutcome.Blocked
            && row.Message.Contains("stdin", StringComparison.OrdinalIgnoreCase));
        review.Rows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "build" && row.Outcome == ComposeReviewOutcome.Blocked);
    }

    [Fact]
    public void ParseBuild_UnresolvedRelativeContext_KeepsRelativeDockerfileUnresolvedAndBlocksReview()
    {
        const string yaml = """
            name: demo
            services:
              web:
                build:
                  context: ./app
                  dockerfile: docker/Dockerfile
            """;

        var desired = ComposeFileParser.Parse(yaml, new ComposeParseOptions { DefaultProjectName = "demo" });

        var build = desired.Services["web"].Build!;
        build.Context.Should().Be("./app");
        build.Dockerfile.Should().Be("docker/Dockerfile");
        Path.IsPathFullyQualified(build.Dockerfile!).Should().BeFalse();

        var review = ComposeReviewPlanner.Build(
            desired,
            WslcCapabilities.AllSupported(),
            ComposeReviewPlanner.EmptySnapshot());
        review.Rows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "build.context" && row.Outcome == ComposeReviewOutcome.Blocked);
        review.Rows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "build" && row.Outcome == ComposeReviewOutcome.Blocked);
        review.Rows.Should().NotContain(row =>
            row.Service == "web" && row.Setting == "build.dockerfile" && row.Outcome == ComposeReviewOutcome.Blocked);
    }

    [Fact]
    public void ParseBuild_InvalidContextAndMissingDockerfile_ProduceBlockedRows()
    {
        using var temp = new TempDirectory();
        var missingContext = Path.Combine(temp.Path, "missing-context");
        var yaml = $"""
            name: demo
            services:
              web:
                build:
                  context: "{missingContext.Replace("\\", "\\\\", StringComparison.Ordinal)}"
            """;

        var invalidContext = ComposeFileParser.Parse(yaml, new ComposeParseOptions { ProjectDirectory = temp.Path });
        var invalidContextReview = ComposeReviewPlanner.Build(
            invalidContext, WslcCapabilities.AllSupported(), ComposeReviewPlanner.EmptySnapshot());
        invalidContextReview.Rows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "build.context" && row.Outcome == ComposeReviewOutcome.Blocked);
        invalidContext.ReviewRows.Should().NotContain(row =>
            row.Setting == "build.context" || row.Setting == "build.dockerfile" || row.Setting == "build");

        var fileContext = temp.WriteFile("not-a-directory", "content");
        var fileContextYaml = $"""
            name: demo
            services:
              web:
                build: "{fileContext.Replace("\\", "\\\\", StringComparison.Ordinal)}"
            """;
        var invalidContextFile = ComposeFileParser.Parse(fileContextYaml, new ComposeParseOptions
        {
            ProjectDirectory = temp.Path
        });
        var invalidContextFileReview = ComposeReviewPlanner.Build(
            invalidContextFile, WslcCapabilities.AllSupported(), ComposeReviewPlanner.EmptySnapshot());
        invalidContextFileReview.Rows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "build.context" && row.Outcome == ComposeReviewOutcome.Blocked);

        var missingDockerfileYaml = """
            name: demo
            services:
              web:
                build:
                  context: .
                  dockerfile: DoesNotExist.Dockerfile
            """;
        var invalidDockerfile = ComposeFileParser.Parse(missingDockerfileYaml, new ComposeParseOptions
        {
            ProjectDirectory = temp.Path
        });
        var invalidDockerfileReview = ComposeReviewPlanner.Build(
            invalidDockerfile, WslcCapabilities.AllSupported(), ComposeReviewPlanner.EmptySnapshot());
        invalidDockerfileReview.Rows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "build.dockerfile" && row.Outcome == ComposeReviewOutcome.Blocked);
    }

    [Fact]
    public void ParseBuild_InvalidContextAndArgumentsErrorsUseGlossaryTerms()
    {
        using var temp = new TempDirectory();
        var options = new ComposeParseOptions { ProjectDirectory = temp.Path };

        Action parseContextList = () => ComposeFileParser.Parse("""
            name: demo
            services:
              web:
                build:
                  context: [nested]
            """, options);
        parseContextList.Should().Throw<ComposeParseException>()
            .WithMessage("Service 'web' Build Context must be a scalar value.");

        Action parseArgsNotMappingOrList = () => ComposeFileParser.Parse("""
            name: demo
            services:
              web:
                build:
                  context: .
                  args: not-a-mapping
            """, options);
        parseArgsNotMappingOrList.Should().Throw<ComposeParseException>()
            .WithMessage("Service 'web' Build Arguments must be a mapping or list.");

        Action parseInvalidArgsName = () => ComposeFileParser.Parse("""
            name: demo
            services:
              web:
                build:
                  context: .
                  args:
                    BAD=KEY: value
            """, options);
        parseInvalidArgsName.Should().Throw<ComposeParseException>()
            .WithMessage("Service 'web' has an invalid Build Arguments name.");

        Action parseNestedArgsValue = () => ComposeFileParser.Parse("""
            name: demo
            services:
              web:
                build:
                  context: .
                  args:
                    TOKEN: [nested]
            """, options);
        parseNestedArgsValue.Should().Throw<ComposeParseException>()
            .WithMessage("Service 'web' Build Arguments must be a scalar value.");

        Action parseInvalidArgsEntry = () => ComposeFileParser.Parse("""
            name: demo
            services:
              web:
                build:
                  context: .
                  args:
                    - "=value"
            """, options);
        parseInvalidArgsEntry.Should().Throw<ComposeParseException>()
            .WithMessage("Service 'web' has an invalid Build Arguments entry.");

        Action parseNonScalarArgsEntry = () => ComposeFileParser.Parse("""
            name: demo
            services:
              web:
                build:
                  context: .
                  args:
                    - TOKEN: nested
            """, options);
        parseNonScalarArgsEntry.Should().Throw<ComposeParseException>()
            .WithMessage("Service 'web' Build Arguments must be a scalar value.");
    }

    [Fact]
    public void ParseBuild_ArgsList_ResolvesBareKeysAndSupportsLabelMappings()
    {
        using var temp = new TempDirectory();
        var yaml = """
            name: demo
            services:
              web:
                build:
                  context: .
                  args:
                    - TOKEN=list-secret
                    - INHERITED
                    - MISSING
                    - EMPTY=
                  labels:
                    org.example.target: runtime
            """;

        var desired = ComposeFileParser.Parse(yaml, new ComposeParseOptions
        {
            ProjectDirectory = temp.Path,
            Environment = new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["INHERITED"] = "from-import"
            }
        });

        var build = desired.Services["web"].Build!;
        build.Args.Should().ContainKey("TOKEN").WhoseValue.Should().Be("list-secret");
        build.Args["INHERITED"].Should().Be("from-import");
        build.Args.Should().NotContainKey("MISSING");
        build.Args["EMPTY"].Should().BeEmpty();
        build.Labels.Should().ContainKey("org.example.target").WhoseValue.Should().Be("runtime");
    }

    [Fact]
    public void BuildConfiguration_ParticipatesInDesiredAndServiceFingerprints()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("Dockerfile", "FROM scratch\n");
        const string template = """
            name: demo
            services:
              web:
                build:
                  context: .
                  dockerfile: Dockerfile
                  args:
                    TOKEN: "{0}"
                  target: runtime
            """;

        var first = ComposeFileParser.Parse(string.Format(template, "first-secret"), new ComposeParseOptions
        {
            ProjectDirectory = temp.Path
        });
        var second = ComposeFileParser.Parse(string.Format(template, "second-secret"), new ComposeParseOptions
        {
            ProjectDirectory = temp.Path
        });

        first.ConfigHash.Should().NotBe(second.ConfigHash);
        var firstService = first.Services["web"];
        var secondService = second.Services["web"];
        ComposeConfigurationHasher.ComputeService(firstService, first)
            .Should().NotBe(ComposeConfigurationHasher.ComputeService(secondService, second));
        ComposeConfigurationHasher.ComputeService(firstService)
            .Should().NotBe(ComposeConfigurationHasher.ComputeService(secondService));
    }

    [Fact]
    public void Redaction_ReplacesBuildArgumentValues()
    {
        using var temp = new TempDirectory();
        const string secret = "compose-build-redaction-secret";
        var yaml = $"""
            name: demo
            services:
              web:
                build:
                  context: .
                  args:
                    TOKEN: "{secret}"
            """;
        var desired = ComposeFileParser.Parse(yaml, new ComposeParseOptions { ProjectDirectory = temp.Path });

        var redacted = ComposeRedaction.Redact($"engine output TOKEN={secret} and literal {secret}", desired);

        redacted.Should().NotContain(secret);
        redacted.Should().Contain("***");
    }

    [Fact]
    public void ProjectStore_ProtectsBuildArgumentsAndRoundTripsTypedBuildConfiguration()
    {
        using var temp = new TempDirectory();
        const string secret = "stored-build-arg-secret";
        var yaml = $"""
            name: demo
            services:
              web:
                build:
                  context: .
                  dockerfile: Dockerfile
                  args:
                    TOKEN: "{secret}"
                  target: runtime
                  labels:
                    org.example.build: "yes"
                  pull: true
                  no_cache: true
            """;
        temp.WriteFile("Dockerfile", "FROM scratch\n");
        var desired = ComposeFileParser.Parse(yaml, new ComposeParseOptions { ProjectDirectory = temp.Path });
        var storeDirectory = Path.Combine(temp.Path, "store");
        var store = new ComposeProjectStore(storeDirectory, new Base64Protector());
        var now = DateTimeOffset.Parse("2026-12-25T12:00:00+00:00");
        store.Save(new ComposeProject
        {
            Desired = desired,
            CreatedAt = now,
            UpdatedAt = now
        });

        var storedText = File.ReadAllText(store.GetFilePath());
        storedText.Should().NotContain(secret);

        var loaded = store.Get("demo");
        loaded.Should().NotBeNull();
        var service = loaded!.Desired.Services["web"];
        service.HasBuild.Should().BeTrue();
        service.Image.Should().Be("demo-web");
        var build = service.Build!;
        build.Context.Should().Be(Path.GetFullPath(temp.Path));
        build.Dockerfile.Should().Be(Path.GetFullPath(Path.Combine(temp.Path, "Dockerfile")));
        build.Args["TOKEN"].Should().Be(secret);
        build.Target.Should().Be("runtime");
        build.Labels["org.example.build"].Should().Be("yes");
        build.Pull.Should().BeTrue();
        build.NoCache.Should().BeTrue();

        var request = build.ToImageBuildRequest(service.Image);
        request.Tag.Should().Be("demo-web");
        request.ContextPath.Should().Be(build.Context);
        request.Dockerfile.Should().Be(build.Dockerfile);
        request.BuildArgs!["TOKEN"].Should().Be(secret);
        request.Target.Should().Be("runtime");
        request.NoCache.Should().BeTrue();
        request.Pull.Should().BeTrue();
    }

    private sealed class Base64Protector : IContainerConfigProtector
    {
        public string ProtectionScheme => "test-protector";

        public string Protect(string plaintext) =>
            "protected:" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(plaintext));

        public string Unprotect(string protectedValue) =>
            System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(protectedValue["protected:".Length..]));
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                AppContext.BaseDirectory,
                "compose-build-tests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public string WriteFile(string relativePath, string content)
        {
            var fullPath = System.IO.Path.Combine(Path, relativePath);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(fullPath)!);
            File.WriteAllText(fullPath, content);
            return fullPath;
        }

        public void Dispose()
        {
            if (Directory.Exists(Path))
                Directory.Delete(Path, recursive: true);
        }
    }
}
