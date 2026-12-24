using System.Text.Json;
using FluentAssertions;
using WinContainers.Core.Compose;
using WinContainers.Runtime.Compose;

namespace WinContainers.Tests.Unit.Compose;

public sealed class ComposeSecretConfigTests : IDisposable
{
    private const string InlineSecretSentinel = "inline-secret-content-sentinel-237";
    private const string BothContentSentinel = "both-config-content-sentinel-237";
    private const string MissingFileSentinel = "missing-config-file-sentinel-237";
    private const string ServiceTargetSentinel = "service-target-sentinel-237";

    private readonly string _directory = Path.Combine(
        AppContext.BaseDirectory,
        "compose-secret-config-tests",
        Guid.NewGuid().ToString("N"));

    public ComposeSecretConfigTests() => Directory.CreateDirectory(_directory);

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
    public void Parse_UnsupportedSecretAndConfigForms_AreBlockedWithValueFreeDiagnostics()
    {
        const string yaml = """
            name: unsupported
            secrets:
              inline_secret:
                content: inline-secret-content-sentinel-237
              env_secret:
                environment: SECRET_ENV_NAME
              external_secret:
                external: true
              unknown_secret:
                driver: local
              empty_secret: {}
            configs:
              env_config:
                environment: CONFIG_ENV_NAME
              missing_config:
                file: ./missing-config-file-sentinel-237.txt
              both_config:
                file: ./missing-other.txt
                content: both-config-content-sentinel-237
            services:
              web:
                image: nginx:alpine
                secrets:
                  - source: inline_secret
                    target: /run/secrets/service-target-sentinel-237
                  - source: undefined_secret
                configs:
                  - source: env_config
                    mode: 0400
                  - source: undefined_config
            """;

        var desired = ComposeFileParser.Parse(yaml, new ComposeParseOptions
        {
            ProjectDirectory = _directory,
            SourcePath = Path.Combine(_directory, "docker-compose.yml")
        });
        var rowsJson = JsonSerializer.Serialize(desired.ReviewRows);

        desired.Secrets.Should().BeEmpty();
        desired.Configs.Should().BeEmpty();
        desired.Services["web"].Secrets.Should().BeEmpty();
        desired.Services["web"].Configs.Should().BeEmpty();

        desired.ReviewRows.Should().Contain(row =>
            row.Service == string.Empty
            && row.Setting == "secrets.inline_secret.content"
            && row.Outcome == ComposeReviewOutcome.Blocked
            && row.Message.Contains("Inline content", StringComparison.Ordinal));
        desired.ReviewRows.Should().Contain(row =>
            row.Service == string.Empty
            && row.Setting == "secrets.env_secret.environment"
            && row.Outcome == ComposeReviewOutcome.Blocked
            && row.Message.Contains("Environment-backed", StringComparison.Ordinal));
        desired.ReviewRows.Should().Contain(row =>
            row.Service == string.Empty
            && row.Setting == "secrets.external_secret.external"
            && row.Outcome == ComposeReviewOutcome.Blocked
            && row.Message.Contains("External", StringComparison.Ordinal));
        desired.ReviewRows.Should().Contain(row =>
            row.Service == string.Empty
            && row.Setting == "secrets.unknown_secret.driver"
            && row.Outcome == ComposeReviewOutcome.Blocked
            && row.Message.Contains("driver", StringComparison.Ordinal));
        desired.ReviewRows.Should().Contain(row =>
            row.Service == string.Empty
            && row.Setting == "secrets.empty_secret"
            && row.Outcome == ComposeReviewOutcome.Blocked);
        desired.ReviewRows.Should().Contain(row =>
            row.Service == string.Empty
            && row.Setting == "configs.env_config.environment"
            && row.Outcome == ComposeReviewOutcome.Blocked);
        desired.ReviewRows.Should().Contain(row =>
            row.Service == string.Empty
            && row.Setting == "configs.missing_config.file"
            && row.Outcome == ComposeReviewOutcome.Blocked
            && row.Message.Contains("could not be read", StringComparison.Ordinal));
        desired.ReviewRows.Should().Contain(row =>
            row.Service == string.Empty
            && row.Setting == "configs.both_config"
            && row.Outcome == ComposeReviewOutcome.Blocked
            && row.Message.Contains("both file and content", StringComparison.Ordinal));
        desired.ReviewRows.Should().Contain(row =>
            row.Service == string.Empty
            && row.Setting == "secrets"
            && row.Outcome == ComposeReviewOutcome.Blocked);
        desired.ReviewRows.Should().Contain(row =>
            row.Service == string.Empty
            && row.Setting == "configs"
            && row.Outcome == ComposeReviewOutcome.Blocked);
        desired.ReviewRows.Should().Contain(row =>
            row.Service == "web"
            && row.Setting == "secrets"
            && row.Outcome == ComposeReviewOutcome.Blocked
            && row.Message.Contains("undefined", StringComparison.Ordinal));
        desired.ReviewRows.Should().Contain(row =>
            row.Service == "web"
            && row.Setting == "configs"
            && row.Outcome == ComposeReviewOutcome.Blocked
            && row.Message.Contains("not supported", StringComparison.Ordinal));

        foreach (var sentinel in new[]
                 {
                     InlineSecretSentinel,
                     BothContentSentinel,
                     MissingFileSentinel,
                     ServiceTargetSentinel
                 })
        {
            rowsJson.Should().NotContain(sentinel);
        }
        rowsJson.Should().Contain("inline_secret");
        rowsJson.Should().Contain("env_secret");
        rowsJson.Should().Contain("missing_config");
    }

    [Fact]
    public void Parse_FileBackedSecretAndInlineAndFileConfigs_LoadsNamesOnlyIntoReviewRows()
    {
        const string secretSentinel = "parse-file-secret-sentinel-237";
        const string fileConfigSentinel = "parse-file-config-sentinel-237";
        const string inlineConfigSentinel = "parse-inline-config-sentinel-237";
        File.WriteAllText(Path.Combine(_directory, "secret.txt"), secretSentinel);
        File.WriteAllText(Path.Combine(_directory, "config.txt"), fileConfigSentinel);
        var sourcePath = Path.Combine(_directory, "docker-compose.yml");
        const string yaml = """
            name: validvalues
            secrets:
              api_key:
                file: ./secret.txt
            configs:
              from_file:
                file: ./config.txt
              inline:
                content: parse-inline-config-sentinel-237
            services:
              web:
                image: nginx:alpine
                secrets: [api_key]
                configs:
                  - source: from_file
                    target: /etc/from-file.txt
                  - source: inline
                    target: /etc/inline.txt
            """;

        var desired = ComposeFileParser.Parse(yaml, new ComposeParseOptions
        {
            ProjectDirectory = _directory,
            SourcePath = sourcePath
        });

        desired.Secrets["api_key"].Value.Should().Be(secretSentinel);
        desired.Configs["from_file"].Content.Should().Be(fileConfigSentinel);
        desired.Configs["inline"].Content.Should().Be(inlineConfigSentinel);
        var web = desired.Services["web"];
        web.Secrets.Should().ContainSingle().Which.Target.Should().Be("/run/secrets/api_key");
        web.Configs.Select(config => config.Target).Should().Equal("/etc/from-file.txt", "/etc/inline.txt");
        desired.ReviewRows.Should().NotContain(row => row.Outcome == ComposeReviewOutcome.Blocked);

        var rowsJson = JsonSerializer.Serialize(desired.ReviewRows);
        rowsJson.Should().NotContain(secretSentinel);
        rowsJson.Should().NotContain(fileConfigSentinel);
        rowsJson.Should().NotContain(inlineConfigSentinel);
        rowsJson.Should().Contain("api_key");
        rowsJson.Should().Contain("from_file");
        rowsJson.Should().Contain("inline");
    }

    [Fact]
    public void Stager_VerifiesFilesAndCleanupRemovesReadOnlyFiles()
    {
        var stager = new ComposeSecretConfigStager(Path.Combine(_directory, "staging"));
        var desired = new ComposeDesiredConfiguration
        {
            ProjectName = "stagerdemo",
            ConfigHash = "hash-1",
            Services = new Dictionary<string, ComposeServiceConfig>(StringComparer.Ordinal)
            {
                ["web"] = new()
                {
                    Name = "web",
                    Image = "nginx:alpine",
                    Secrets =
                    [
                        new ComposeSecretMount { Source = "api_key", Target = "/run/secrets/api_key" }
                    ],
                    Configs =
                    [
                        new ComposeConfigMount { Source = "inline", Target = "/etc/inline.txt" }
                    ]
                },
                ["worker"] = new()
                {
                    Name = "worker",
                    Image = "busybox:latest",
                    Secrets =
                    [
                        new ComposeSecretMount { Source = "api_key", Target = "/run/secrets/api_key" }
                    ]
                }
            },
            Secrets = new Dictionary<string, ComposeSecretConfig>(StringComparer.Ordinal)
            {
                ["api_key"] = new() { Name = "api_key", Value = "stager-secret-value" }
            },
            Configs = new Dictionary<string, ComposeConfigConfig>(StringComparer.Ordinal)
            {
                ["inline"] = new() { Name = "inline", Content = "stager-config-value" }
            }
        };

        var first = stager.Stage(desired);
        first.Files.Should().HaveCount(2);
        var secret = first.Files[ComposeSecretConfigStager.FileKey("secret", "api_key")];
        var config = first.Files[ComposeSecretConfigStager.FileKey("config", "inline")];
        File.ReadAllText(secret.Path).Should().Be("stager-secret-value");
        File.ReadAllText(config.Path).Should().Be("stager-config-value");
        (File.GetAttributes(secret.Path) & FileAttributes.ReadOnly).Should().NotBe(0);
        (File.GetAttributes(config.Path) & FileAttributes.ReadOnly).Should().NotBe(0);
        Directory.Exists(Path.Combine(stager.RootDirectory, "stagerdemo")).Should().BeTrue();

        // Staging the same session again must overwrite read-only files cleanly.
        var restaged = stager.Stage(desired);
        restaged.Files.Should().HaveCount(2);
        File.ReadAllText(secret.Path).Should().Be("stager-secret-value");

        stager.Cleanup("stagerdemo").Should().BeEmpty();
        Directory.Exists(Path.Combine(stager.RootDirectory, "stagerdemo")).Should().BeFalse();
        stager.Cleanup("stagerdemo").Should().BeEmpty();
    }
}
