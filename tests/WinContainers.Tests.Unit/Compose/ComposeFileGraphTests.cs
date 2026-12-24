using FluentAssertions;
using WinContainers.Core.Compose;
using WinContainers.Runtime.Compose;

namespace WinContainers.Tests.Unit.Compose;

public sealed class ComposeFileGraphTests : IDisposable
{
    private const string DotEnvSecret = "graph-dotenv-secret-sentinel";
    private const string EnvFileSecret = "graph-envfile-secret-sentinel";

    private readonly string _directory = Path.Combine(
        AppContext.BaseDirectory,
        "compose-graph-tests",
        Guid.NewGuid().ToString("N"));

    public ComposeFileGraphTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void ParseFile_ShouldMergeSiblingOverrideResolveDotEnvAndLoadEnvFile()
    {
        File.WriteAllText(Path.Combine(_directory, ".env"), $"""
            TAG=1.27
            API_TOKEN={DotEnvSecret}
            """);
        File.WriteAllText(Path.Combine(_directory, "app.env"), $"""
            # comment
            FILE_KEY=from-env-file
            SHARED=from-env-file
            FILE_SECRET="{EnvFileSecret}"
            export EXPORTED=exported-value
            """);
        var basePath = Path.Combine(_directory, "docker-compose.yml");
        File.WriteAllText(basePath, """
            name: graphdemo
            services:
              web:
                image: nginx:${TAG}
                env_file:
                  - app.env
                environment:
                  SHARED: from-compose
                  TOKEN: ${API_TOKEN}
                ports:
                  - "8080:80"
                volumes:
                  - data:/data
            """);
        File.WriteAllText(Path.Combine(_directory, "docker-compose.override.yml"), """
            services:
              web:
                image: nginx:${TAG}-override
                environment:
                  EXTRA: yes
                ports:
                  - "8443:443"
                volumes:
                  - other:/etc/other
            """);

        var desired = ComposeFileParser.ParseFile(basePath);

        desired.ProjectName.Should().Be("graphdemo");
        desired.SourcePath.Should().Be(Path.GetFullPath(basePath));
        var web = desired.Services["web"];
        web.Image.Should().Be("nginx:1.27-override");
        web.Environment["FILE_KEY"].Should().Be("from-env-file");
        web.Environment["SHARED"].Should().Be("from-compose");
        web.Environment["TOKEN"].Should().Be(DotEnvSecret);
        web.Environment["FILE_SECRET"].Should().Be(EnvFileSecret);
        web.Environment["EXPORTED"].Should().Be("exported-value");
        web.Environment["EXTRA"].Should().Be("yes");
        web.Ports.Should().Equal("8080:80", "8443:443");
        web.Volumes.Select(volume => volume.Target).Should().Equal("/data", "/etc/other");

        var rowsJson = System.Text.Json.JsonSerializer.Serialize(desired.ReviewRows);
        rowsJson.Should().NotContain(DotEnvSecret);
        rowsJson.Should().NotContain(EnvFileSecret);
        rowsJson.Should().NotContain("exported-value");
    }

    [Fact]
    public void ParseFiles_ShouldApplyExplicitMergeListPrecedence()
    {
        var basePath = Path.Combine(_directory, "base.yml");
        var firstOverride = Path.Combine(_directory, "override-one.yml");
        var secondOverride = Path.Combine(_directory, "override-two.yml");
        File.WriteAllText(basePath, """
            name: mergeorder
            services:
              web:
                image: nginx:1
                environment:
                  A: base
                  B: base
                ports:
                  - "8000:80"
                volumes:
                  - data:/data
                  - logs:/logs
            """);
        File.WriteAllText(firstOverride, """
            services:
              web:
                image: nginx:2
                environment:
                  A: first
                  C: first
                ports:
                  - "8001:80"
                volumes:
                  - other:/data
            """);
        File.WriteAllText(secondOverride, """
            services:
              web:
                image: nginx:3
                environment:
                  B: second
                ports:
                  - "8002:80"
                volumes:
                  - cache:/logs
                  - cache:/cache
            """);

        var desired = ComposeFileParser.ParseFiles([basePath, firstOverride, secondOverride]);

        var web = desired.Services["web"];
        web.Image.Should().Be("nginx:3");
        web.Environment["A"].Should().Be("first");
        web.Environment["B"].Should().Be("second");
        web.Environment["C"].Should().Be("first");
        web.Ports.Should().Equal("8000:80", "8001:80", "8002:80");
        web.Volumes.Select(volume => volume.Target).Should().Equal("/data", "/logs", "/cache");
        web.Volumes.Single(volume => volume.Target == "/data").Source.Should().Be("other");
        web.Volumes.Single(volume => volume.Target == "/logs").Source.Should().Be("cache");
        web.Volumes.Single(volume => volume.Target == "/cache").Source.Should().Be("cache");
    }

    [Fact]
    public void Parse_ShouldMergeExplicitMergeFilesAfterBaseYaml()
    {
        var overridePath = Path.Combine(_directory, "extra.yml");
        File.WriteAllText(overridePath, """
            services:
              web:
                image: nginx:override
                environment:
                  EXTRA: from-override
            """);

        var desired = ComposeFileParser.Parse(
            """
            name: explicitmerge
            services:
              web:
                image: nginx:base
                environment:
                  BASE: from-base
            """,
            new ComposeParseOptions
            {
                SourcePath = Path.Combine(_directory, "docker-compose.yml"),
                MergeFiles = [overridePath]
            });

        desired.Services["web"].Image.Should().Be("nginx:override");
        desired.Services["web"].Environment.Should().ContainKey("BASE").And.ContainKey("EXTRA");
    }

    [Fact]
    public void ParseFile_WithMissingRequiredEnvFile_ShouldFailClosedWithoutLeakingValues()
    {
        var path = Path.Combine(_directory, "missing-env-file.yml");
        File.WriteAllText(path, $"""
            name: envfailure
            services:
              web:
                image: nginx
                environment:
                  SECRET: {DotEnvSecret}
                env_file:
                  - does-not-exist.env
            """);

        var act = () => ComposeFileParser.ParseFile(path);

        var exception = act.Should().Throw<ComposeParseException>().Which;
        exception.Message.Should().NotContain(DotEnvSecret);
        exception.Message.Should().NotContain("does-not-exist.env");
    }

    [Fact]
    public void ParseFile_WithOptionalMissingEnvFile_ShouldContinue()
    {
        var path = Path.Combine(_directory, "optional-env-file.yml");
        File.WriteAllText(path, """
            name: optionalenv
            services:
              web:
                image: nginx
                env_file:
                  - path: missing.env
                    required: false
            """);

        var desired = ComposeFileParser.ParseFile(path);

        desired.Services["web"].Environment.Should().BeEmpty();
    }

    [Fact]
    public void ParseFile_WithShellEnvironment_ShouldOverrideDotEnvDefaults()
    {
        File.WriteAllText(Path.Combine(_directory, ".env"), "TAG=from-dotenv\n");
        var path = Path.Combine(_directory, "precedence.yml");
        File.WriteAllText(path, """
            name: precedence
            services:
              web:
                image: nginx:${TAG}
            """);

        var desired = ComposeFileParser.ParseFile(path, new ComposeParseOptions
        {
            Environment = new Dictionary<string, string?>(StringComparer.Ordinal) { ["TAG"] = "from-shell" }
        });

        desired.Services["web"].Image.Should().Be("nginx:from-shell");
    }

    [Fact]
    public void ParseFile_WithMissingMergeFile_ShouldFailClosed()
    {
        var path = Path.Combine(_directory, "base-missing-merge.yml");
        File.WriteAllText(path, """
            name: missingmerge
            services:
              web:
                image: nginx
            """);

        var act = () => ComposeFileParser.ParseFile(path, new ComposeParseOptions
        {
            MergeFiles = [Path.Combine(_directory, "nope.yml")]
        });

        act.Should().Throw<ComposeParseException>().WithMessage("*nope.yml*");
    }
}
