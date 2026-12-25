using System.Text.Json;
using FluentAssertions;
using WinContainers.Core;
using WinContainers.Core.Compose;
using WinContainers.Runtime;
using WinContainers.Runtime.Compose;

namespace WinContainers.Tests.Unit.Compose;

public sealed class ComposeReviewRegressionTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        AppContext.BaseDirectory,
        "compose-review-regressions",
        Guid.NewGuid().ToString("N"));

    public ComposeReviewRegressionTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        if (!Directory.Exists(_directory))
            return;
        foreach (var file in Directory.EnumerateFiles(_directory, "*", SearchOption.AllDirectories))
        {
            var attributes = File.GetAttributes(file);
            if ((attributes & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
        }
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void ParseFile_DefaultProjectName_DerivesFromParentDirectoryUnlessExplicit()
    {
        var one = Path.Combine(_directory, "app-one");
        var two = Path.Combine(_directory, "app-two");
        Directory.CreateDirectory(one);
        Directory.CreateDirectory(two);
        var firstPath = Path.Combine(one, "docker-compose.yml");
        var secondPath = Path.Combine(two, "docker-compose.yml");
        File.WriteAllText(firstPath, "services:\n  web:\n    image: nginx\n");
        File.WriteAllText(secondPath, "services:\n  web:\n    image: nginx\n");

        ComposeFileParser.ParseFile(firstPath).ProjectName.Should().Be("app-one");
        ComposeFileParser.ParseFile(secondPath).ProjectName.Should().Be("app-two");

        File.WriteAllText(firstPath, "name: custom\nservices:\n  web:\n    image: nginx\n");
        ComposeFileParser.ParseFile(firstPath).ProjectName.Should().Be("custom");

        File.WriteAllText(firstPath, "services:\n  web:\n    image: nginx\n");
        ComposeFileParser.ParseFile(firstPath, new ComposeParseOptions { DefaultProjectName = "requested" })
            .ProjectName.Should().Be("requested");
        ComposeFileParser.Parse("services:\n  web:\n    image: nginx\n")
            .ProjectName.Should().Be("compose-project");
    }

    [Fact]
    public void ComposeProjectStore_ShouldRefuseOverwriteWhenExistingStoreIsUnreadable()
    {
        var path = new ComposeProjectStore(_directory, new TestProtector("scheme-a"));
        var project = Project("demo");
        path.Save(project);
        var storePath = path.GetFilePath();
        var original = File.ReadAllText(storePath);

        File.WriteAllText(storePath, "{not valid json");
        var corrupt = () => new ComposeProjectStore(_directory, new TestProtector("scheme-a")).Save(Project("other"));
        corrupt.Should().Throw<InvalidOperationException>();
        File.ReadAllText(storePath).Should().Be("{not valid json");

        File.WriteAllText(storePath, original);
        var incompatible = () => new ComposeProjectStore(_directory, new TestProtector("scheme-b")).Save(Project("other"));
        incompatible.Should().Throw<InvalidOperationException>();
        File.ReadAllText(storePath).Should().Be(original);

        var mutable = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(original)!;
        mutable["version"] = JsonSerializer.SerializeToElement(999);
        var incompatibleVersionJson = JsonSerializer.Serialize(mutable);
        File.WriteAllText(storePath, incompatibleVersionJson);
        var versionWrite = () => new ComposeProjectStore(_directory, new TestProtector("scheme-a")).Save(Project("other"));
        versionWrite.Should().Throw<InvalidOperationException>();
        File.ReadAllText(storePath).Should().Be(incompatibleVersionJson);

        File.WriteAllText(storePath, original);
        var failingDecrypt = () => new ComposeProjectStore(_directory, new ThrowingProtector("scheme-a")).Save(Project("other"));
        failingDecrypt.Should().Throw<InvalidOperationException>();
        File.ReadAllText(storePath).Should().Be(original);
    }

    [Fact]
    public void ReviewStore_TokensAreBoundToReviewedOperation()
    {
        var clock = new FixedTimeProvider(DateTimeOffset.Parse("2026-12-24T12:00:00+00:00"));
        var store = new ComposeReviewStore(clock);
        ComposeReview Create(ComposeOperation operation) => store.Create(new ComposeReviewCreateRequest(
            "demo",
            "hash-1",
            [new ComposeReviewRow("web", "image", ComposeReviewOutcome.Supported, "ok")],
            [new ComposeServiceSummary("web", "nginx:alpine", null, [], [], 0)],
            Operation: operation));

        var up = Create(ComposeOperation.Up);
        up.Operation.Should().Be(ComposeOperation.Up);
        store.Consume(up.ReviewToken, "demo", "hash-1", operation: ComposeOperation.Stop)
            .Status.Should().Be(ComposeReviewConsumeStatus.OperationMismatch);

        var down = Create(ComposeOperation.Down);
        store.Consume(down.ReviewToken, "demo", "hash-1", operation: ComposeOperation.Down)
            .Status.Should().Be(ComposeReviewConsumeStatus.Consumed);

        var upAgain = Create(ComposeOperation.Up);
        store.Consume(upAgain.ReviewToken, "demo", "hash-1")
            .Status.Should().Be(ComposeReviewConsumeStatus.Consumed);
    }

    [Fact]
    public void Hasher_ServiceFingerprintIncludesResolvedResourceNamesAndDefinitions()
    {
        const string baseYaml = """
            name: demo
            services:
              web:
                image: nginx:alpine
                volumes:
                  - data:/data
                networks:
                  - backend
              other:
                image: busybox
            networks:
              backend:
                external: true
                name: {NETWORK}
            volumes:
              data:
                external: true
                name: {VOLUME}
            """;
        ComposeDesiredConfiguration Parse(string network, string volume) =>
            ComposeFileParser.Parse(baseYaml
                .Replace("{NETWORK}", network, StringComparison.Ordinal)
                .Replace("{VOLUME}", volume, StringComparison.Ordinal));

        var first = Parse("shared_net_a", "shared_vol_a");
        var volumeChanged = Parse("shared_net_a", "shared_vol_b");
        var networkChanged = Parse("shared_net_b", "shared_vol_a");

        ComposeConfigurationHasher.ComputeService(first.Services["web"], volumeChanged)
            .Should().NotBe(ComposeConfigurationHasher.ComputeService(first.Services["web"], first));
        ComposeConfigurationHasher.ComputeService(first.Services["other"], volumeChanged)
            .Should().Be(ComposeConfigurationHasher.ComputeService(first.Services["other"], first));
        ComposeConfigurationHasher.ComputeService(first.Services["web"], networkChanged)
            .Should().NotBe(ComposeConfigurationHasher.ComputeService(first.Services["web"], first));

        const string implicitDefaultTemplate = """
            name: demo
            services:
              web:
                image: nginx:alpine
            networks:
              default:
                external: true
                name: {NETWORK}
            """;
        var defaultA = ComposeFileParser.Parse(implicitDefaultTemplate.Replace("{NETWORK}", "shared_a", StringComparison.Ordinal));
        var defaultB = ComposeFileParser.Parse(implicitDefaultTemplate.Replace("{NETWORK}", "shared_b", StringComparison.Ordinal));
        ComposeConfigurationHasher.ComputeService(defaultA.Services["web"], defaultB)
            .Should().NotBe(ComposeConfigurationHasher.ComputeService(defaultA.Services["web"], defaultA));
    }

    [Theory]
    [InlineData("created", 0, false)]
    [InlineData("running", 0, false)]
    [InlineData("exited", 0, true)]
    [InlineData("completed", 0, true)]
    [InlineData("exited", 1, false)]
    public void ContainerStateParser_RequiresExitedStateForSuccessfulCompletion(string status, int exitCode, bool expected)
    {
        var state = ComposeContainerStateParser.Parse(
            $$$"""{"State":{"Status":"{{{status}}}","ExitCode":{{{exitCode}}}}}""");
        state.CompletedSuccessfully.Should().Be(expected);
    }

    [Fact]
    public void Parse_ResolvesRelativeBindMountsAgainstComposeProjectDirectory()
    {
        var projectDirectory = Path.Combine(_directory, "project");
        Directory.CreateDirectory(projectDirectory);
        var sourcePath = Path.Combine(projectDirectory, "docker-compose.yml");
        const string yaml = """
            services:
              web:
                image: nginx:alpine
                volumes:
                  - ./data:/data
                  - ../shared:/shared
                  - named:/named
                  - C:\absolute:/absolute
                  - type: bind
                    source: ./config
                    target: /config
                  - type: volume
                    source: named2
                    target: /named2
            """;

        var desired = ComposeFileParser.Parse(yaml, new ComposeParseOptions { SourcePath = sourcePath });
        var volumes = desired.Services["web"].Volumes;

        volumes[0].Source.Should().Be(Path.GetFullPath(Path.Combine(projectDirectory, "data")));
        volumes[0].IsNamedVolume.Should().BeFalse();
        volumes[1].Source.Should().Be(Path.GetFullPath(Path.Combine(projectDirectory, "..", "shared")));
        volumes[2].Source.Should().Be("named");
        volumes[2].IsNamedVolume.Should().BeTrue();
        volumes[3].Source.Should().Be("C:\\absolute");
        volumes[4].Source.Should().Be(Path.GetFullPath(Path.Combine(projectDirectory, "config")));
        volumes[4].IsNamedVolume.Should().BeFalse();
        volumes[5].Source.Should().Be("named2");
        volumes[5].IsNamedVolume.Should().BeTrue();
    }

    [Fact]
    public void Parse_EnvironmentNullInheritsOrRemovesAndPreservesExplicitEmpty()
    {
        var projectDirectory = Path.Combine(_directory, "env-null");
        Directory.CreateDirectory(projectDirectory);
        File.WriteAllText(Path.Combine(projectDirectory, ".env"), "FROM_DOTENV=dotenv-value\nUNRESOLVED=from-dotenv\n");
        File.WriteAllText(Path.Combine(projectDirectory, "app.env"), "UNRESOLVED=from-envfile\nFILE_ONLY=from-file\n");
        File.WriteAllText(Path.Combine(projectDirectory, "docker-compose.yml"), """
            services:
              mapping:
                image: nginx:alpine
                env_file: app.env
                environment:
                  FROM_DOTENV:
                  FROM_SHELL:
                  UNRESOLVED:
                  EXPLICIT_EMPTY: ""
              listing:
                image: nginx:alpine
                env_file: app.env
                environment:
                  - FROM_DOTENV
                  - FROM_SHELL
                  - UNRESOLVED
                  - EXPLICIT_EMPTY=
            """);

        var desired = ComposeFileParser.ParseFile(
            Path.Combine(projectDirectory, "docker-compose.yml"),
            new ComposeParseOptions
            {
                Environment = new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    ["FROM_SHELL"] = "shell-value",
                    ["UNRESOLVED"] = null
                }
            });

        var mapping = desired.Services["mapping"].Environment;
        mapping["FROM_DOTENV"].Should().Be("dotenv-value");
        mapping["FROM_SHELL"].Should().Be("shell-value");
        mapping.Should().NotContainKey("UNRESOLVED");
        mapping["EXPLICIT_EMPTY"].Should().BeEmpty();
        mapping["FILE_ONLY"].Should().Be("from-file");

        var listing = desired.Services["listing"].Environment;
        listing["FROM_DOTENV"].Should().Be("dotenv-value");
        listing["FROM_SHELL"].Should().Be("shell-value");
        listing.Should().NotContainKey("UNRESOLVED");
        listing["EXPLICIT_EMPTY"].Should().BeEmpty();
        listing["FILE_ONLY"].Should().Be("from-file");
    }

    [Fact]
    public void ComposeYamlLoader_PreservesNullSeparatelyFromQuotedEmptyString()
    {
        var loaded = ComposeYamlLoader.LoadDictionary("omitted:\nempty: \"\"\n", _ => null);
        loaded["omitted"].Should().BeNull();
        loaded["empty"].Should().Be(string.Empty);
    }

    [Fact]
    public void ParseFile_InterpolatesDotEnvValuesRecursivelyAndPreservesSingleQuotes()
    {
        var projectDirectory = Path.Combine(_directory, "dotenv-interp");
        Directory.CreateDirectory(projectDirectory);
        File.WriteAllText(Path.Combine(projectDirectory, ".env"), """
            BASE=/srv
            DATA=${BASE}/data
            TAG=1.27
            IMAGE=nginx:${TAG}
            SINGLE='literal-${TAG}'
            DOUBLE="${TAG}/double"
            """);
        File.WriteAllText(Path.Combine(projectDirectory, "docker-compose.yml"), """
            services:
              web:
                image: ${IMAGE}
                environment:
                  DATA: ${DATA}
                  SINGLE: ${SINGLE}
                  DOUBLE: ${DOUBLE}
                volumes:
                  - ${DATA}:/data
            """);

        var desired = ComposeFileParser.ParseFile(
            Path.Combine(projectDirectory, "docker-compose.yml"),
            new ComposeParseOptions { Environment = new Dictionary<string, string?>(StringComparer.Ordinal) });

        var web = desired.Services["web"];
        web.Image.Should().Be("nginx:1.27");
        web.Environment["DATA"].Should().Be("/srv/data");
        web.Environment["SINGLE"].Should().Be("literal-${TAG}");
        web.Environment["DOUBLE"].Should().Be("1.27/double");
        web.Volumes.Single().Source.Should().Be("/srv/data");
    }

    [Fact]
    public void ParseFile_RawEnvFileRetainsLiteralQuotesAndBackslashes()
    {
        var projectDirectory = Path.Combine(_directory, "raw-env-file");
        Directory.CreateDirectory(projectDirectory);
        File.WriteAllText(Path.Combine(projectDirectory, "raw.env"), "KEY=\"literal\"\nBACKSLASH=one\\two\n");
        File.WriteAllText(Path.Combine(projectDirectory, "docker-compose.yml"), """
            services:
              web:
                image: nginx:alpine
                env_file:
                  - path: raw.env
                    format: raw
            """);

        var desired = ComposeFileParser.ParseFile(
            Path.Combine(projectDirectory, "docker-compose.yml"),
            new ComposeParseOptions { Environment = new Dictionary<string, string?>(StringComparer.Ordinal) });

        var environment = desired.Services["web"].Environment;
        environment["KEY"].Should().Be("\"literal\"");
        environment["BACKSLASH"].Should().Be("one\\two");
    }

    [Fact]
    public void ParseFiles_MergesEnvFileSequencesAndNormalizesShortDependsOn()
    {
        var basePath = Path.Combine(_directory, "merge-base.yml");
        var overridePath = Path.Combine(_directory, "merge-override.yml");
        File.WriteAllText(Path.Combine(_directory, "base.env"), "BASE_ONLY=base\nSHARED=base\n");
        File.WriteAllText(Path.Combine(_directory, "override.env"), "OVERRIDE_ONLY=override\nSHARED=override\n");
        File.WriteAllText(basePath, """
            services:
              web:
                image: nginx:alpine
                env_file:
                  - base.env
                depends_on: [db]
              db:
                image: postgres:16
              cache:
                image: redis:7
            """);
        File.WriteAllText(overridePath, """
            services:
              web:
                env_file: override.env
                depends_on:
                  cache:
                    condition: service_healthy
            """);

        var desired = ComposeFileParser.ParseFiles([basePath, overridePath]);

        var web = desired.Services["web"];
        web.Environment["BASE_ONLY"].Should().Be("base");
        web.Environment["OVERRIDE_ONLY"].Should().Be("override");
        web.Environment["SHARED"].Should().Be("override");
        web.DependsOn["db"].Should().Be("service_started");
        web.DependsOn["cache"].Should().Be("service_healthy");
    }

    [Fact]
    public void Parse_AcceptsBracketedIpv6AndLongFormIpv6PortBindings()
    {
        const string yaml = """
            services:
              web:
                image: nginx:alpine
                ports:
                  - "[::1]:8080:80"
                  - target: 81
                    published: 8081
                    host_ip: "::1"
            """;

        var desired = ComposeFileParser.Parse(yaml, new ComposeParseOptions { DefaultProjectName = "ipv6" });

        desired.Services["web"].Ports.Should().Equal("[::1]:8080:80", "[::1]:8081:81");
        ComposePortBinding.TryParse("[::1]:8080:80", out var binding, out _).Should().BeTrue();
        binding!.HostIp.Should().Be("::1");
        binding.PublishedStart.Should().Be(8080);
        binding.TargetStart.Should().Be(80);
        ComposePortBinding.TryParse("[::1]:8081:81", out var longBinding, out _).Should().BeTrue();
        longBinding!.HostIp.Should().Be("::1");
    }

    [Fact]
    public void Parse_StopGracePeriod_PreservesZeroAndRejectsMalformedDurations()
    {
        var zero = ComposeFileParser.Parse("""
            services:
              web:
                image: nginx:alpine
                stop_grace_period: 0s
            """, new ComposeParseOptions { DefaultProjectName = "duration" });
        zero.Services["web"].StopGracePeriod.Should().Be("0s");

        var positive = ComposeFileParser.Parse("""
            services:
              web:
                image: nginx:alpine
                stop_grace_period: 2m30s
            """, new ComposeParseOptions { DefaultProjectName = "duration" });
        positive.Services["web"].StopGracePeriod.Should().Be("2m30s");

        var malformed = () => ComposeFileParser.Parse("""
            services:
              web:
                image: nginx:alpine
                stop_grace_period: soon
            """, new ComposeParseOptions { DefaultProjectName = "duration" });
        malformed.Should().Throw<ComposeParseException>().WithMessage("*stop_grace_period*");
    }

    [Fact]
    public void CapabilityProbe_RequiresBothRunAndStopFlagsForStopCapabilities()
    {
        static string Help(string command, params string[] flags) =>
            $"Usage: wslc {command} [options]\nOptions:\n" + string.Join("\n", flags.Select(flag => $"      {flag}   option"));
        var minimal = "Usage: wslc run [options]\nOptions:\n      --name  name";

        bool Supports(string run, string stop, string capability)
        {
            var caps = WslcCapabilityProbe.Parse(
                "wslc 3.0.5.0",
                run,
                null,
                null,
                null,
                stop,
                null);
            return caps.Supports(capability);
        }

        Supports(
            Help("run", "--stop-signal", "--stop-timeout"),
            Help("container stop", "--signal", "--time"),
            WslcCapabilityNames.StopSignal).Should().BeTrue();
        Supports(
            Help("run", "--stop-signal", "--stop-timeout"),
            Help("container stop", "--signal", "--time"),
            WslcCapabilityNames.StopTimeout).Should().BeTrue();
        Supports(
            Help("run", "--stop-signal", "--stop-timeout"),
            Help("container stop"),
            WslcCapabilityNames.StopSignal).Should().BeFalse();
        Supports(
            minimal,
            Help("container stop", "--signal", "--time"),
            WslcCapabilityNames.StopSignal).Should().BeFalse();
        Supports(
            minimal,
            Help("container stop", "--signal", "--time"),
            WslcCapabilityNames.StopTimeout).Should().BeFalse();
    }

    [Fact]
    public void WslcDriver_StopProcessTimeout_CoversRequestedGracePeriodAndBoundsOverflow()
    {
        WslcDriver.ComputeStopProcessTimeoutMs(null).Should().Be(30000);
        WslcDriver.ComputeStopProcessTimeoutMs(0).Should().Be(30000);
        WslcDriver.ComputeStopProcessTimeoutMs(60).Should().Be(90000);
        WslcDriver.ComputeStopProcessTimeoutMs(120).Should().Be(150000);
        WslcDriver.ComputeStopProcessTimeoutMs(int.MaxValue).Should().Be(int.MaxValue);
    }

    private static ComposeProject Project(string name) => new()
    {
        Desired = new ComposeDesiredConfiguration
        {
            ProjectName = name,
            ConfigHash = "hash",
            Services = new Dictionary<string, ComposeServiceConfig>(StringComparer.Ordinal)
            {
                ["web"] = new()
                {
                    Name = "web",
                    Image = "nginx:alpine",
                    Environment = new Dictionary<string, string>(StringComparer.Ordinal) { ["SECRET"] = "value" }
                }
            }
        },
        CreatedAt = DateTimeOffset.Parse("2026-12-24T12:00:00+00:00"),
        UpdatedAt = DateTimeOffset.Parse("2026-12-24T12:00:00+00:00")
    };

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class TestProtector(string scheme) : IContainerConfigProtector
    {
        public string ProtectionScheme => scheme;
        public string Protect(string plaintext) =>
            "protected:" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(plaintext));
        public string Unprotect(string protectedValue) =>
            System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(protectedValue["protected:".Length..]));
    }

    private sealed class ThrowingProtector(string scheme) : IContainerConfigProtector
    {
        public string ProtectionScheme => scheme;
        public string Protect(string plaintext) => "protected:" + plaintext;
        public string Unprotect(string protectedValue) => throw new FormatException("bad protected value");
    }
}
