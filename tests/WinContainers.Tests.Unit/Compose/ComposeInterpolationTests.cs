using FluentAssertions;
using WinContainers.Core.Compose;
using WinContainers.Runtime.Compose;

namespace WinContainers.Tests.Unit.Compose;

public sealed class ComposeInterpolationTests
{
    private static ComposeDesiredConfiguration ParseWithEnvironment(string yaml, Dictionary<string, string?> environment)
        => ComposeFileParser.Parse(yaml, new ComposeParseOptions
        {
            DefaultProjectName = "interp",
            Environment = environment
        });

    [Fact]
    public void Parse_ShouldResolveAllInterpolationOperatorsAndEscapedDollar()
    {
        const string yaml = """
            services:
              web:
                image: nginx:${TAG}
                environment:
                  UNSET_PLAIN: "${UNSET}"
                  DEFAULT_COLON: "${UNSET:-fallback}"
                  DEFAULT_COLON_EMPTY: "${EMPTY:-fallback}"
                  DEFAULT_DASH: "${UNSET-fallback}"
                  DEFAULT_DASH_EMPTY: "${EMPTY-fallback}"
                  ALT_COLON_SET: "${TAG:+alt}"
                  ALT_COLON_EMPTY: "${EMPTY:+alt}"
                  ALT_PLUS_SET: "${TAG+alt}"
                  ALT_PLUS_EMPTY: "${EMPTY+alt}"
                  ESCAPED: "$${TAG}"
                  PLAIN_DOLLAR: "cost $$5"
            """;
        var environment = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["TAG"] = "1.27",
            ["EMPTY"] = ""
        };

        var desired = ParseWithEnvironment(yaml, environment);

        var env = desired.Services["web"].Environment;
        desired.Services["web"].Image.Should().Be("nginx:1.27");
        env["UNSET_PLAIN"].Should().BeEmpty();
        env["DEFAULT_COLON"].Should().Be("fallback");
        env["DEFAULT_COLON_EMPTY"].Should().Be("fallback");
        env["DEFAULT_DASH"].Should().Be("fallback");
        env["DEFAULT_DASH_EMPTY"].Should().BeEmpty();
        env["ALT_COLON_SET"].Should().Be("alt");
        env["ALT_COLON_EMPTY"].Should().BeEmpty();
        env["ALT_PLUS_SET"].Should().Be("alt");
        env["ALT_PLUS_EMPTY"].Should().Be("alt");
        env["ESCAPED"].Should().Be("${TAG}");
        env["PLAIN_DOLLAR"].Should().Be("cost $5");
    }

    [Fact]
    public void Parse_ShouldInterpolateNestedDefaults()
    {
        const string yaml = """
            services:
              web:
                image: nginx:${TAG:-${FALLBACK:-stable}}
            """;

        var desired = ParseWithEnvironment(yaml, new Dictionary<string, string?>(StringComparer.Ordinal));

        desired.Services["web"].Image.Should().Be("nginx:stable");
    }

    [Fact]
    public void Parse_WithRequiredColonQuestionMissing_ShouldFailClosedWithoutLeakingValues()
    {
        const string secret = "required-secret-sentinel";
        const string yaml = """
            services:
              web:
                image: nginx
                environment:
                  SECRET: required-secret-sentinel
                  REQUIRED: "${MISSING_TOKEN:?must be provided}"
            """;

        var act = () => ParseWithEnvironment(yaml, new Dictionary<string, string?>(StringComparer.Ordinal));

        var exception = act.Should().Throw<ComposeParseException>().Which;
        exception.Message.Should().Contain("MISSING_TOKEN");
        exception.Message.Should().NotContain(secret);
        exception.Message.Should().NotContain("must be provided");
    }

    [Fact]
    public void Parse_WithRequiredColonQuestionEmpty_ShouldFailClosed()
    {
        const string yaml = """
            services:
              web:
                image: nginx
                environment:
                  REQUIRED: "${EMPTY:?cannot be empty}"
            """;

        var act = () => ParseWithEnvironment(
            yaml,
            new Dictionary<string, string?>(StringComparer.Ordinal) { ["EMPTY"] = "" });

        act.Should().Throw<ComposeParseException>().WithMessage("*EMPTY*");
    }

    [Fact]
    public void Parse_WithRequiredQuestion_ShouldAllowEmptyButRejectUnset()
    {
        const string yaml = """
            services:
              web:
                image: nginx
                environment:
                  REQUIRED: "${EMPTY?required}"
            """;
        var environment = new Dictionary<string, string?>(StringComparer.Ordinal) { ["EMPTY"] = "" };

        var desired = ParseWithEnvironment(yaml, environment);
        desired.Services["web"].Environment["REQUIRED"].Should().BeEmpty();

        var act = () => ParseWithEnvironment(
            "services:\n  web:\n    image: nginx\n    environment:\n      REQUIRED: \"${UNSET?required}\"",
            new Dictionary<string, string?>(StringComparer.Ordinal));
        act.Should().Throw<ComposeParseException>().WithMessage("*UNSET*");
    }

    [Fact]
    public void Parse_ShouldInterpolateBlockScalars()
    {
        const string yaml = """
            services:
              web:
                image: nginx
                environment:
                  SCRIPT: |
                    echo "${GREETING}"
                    echo "$$HOME"
            """;

        var desired = ParseWithEnvironment(
            yaml,
            new Dictionary<string, string?>(StringComparer.Ordinal) { ["GREETING"] = "hello" });

        desired.Services["web"].Environment["SCRIPT"].Should().Be("echo \"hello\"\necho \"$HOME\"");
    }
}
