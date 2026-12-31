using System.Text.Json;
using FluentAssertions;
using WinContainers.Core.Templates;
using WinContainers.Runtime;
using WinContainers.Service.Templates;

namespace WinContainers.Tests.Unit;

/// <summary>
/// Exercises the non-mutating <c>preview_template_install</c> MCP tool at the tool seam:
/// a scripted catalog, a process-local preview store with a controllable clock, and a
/// stub WSLC driver so no runtime is involved.
/// </summary>
public class TemplateInstallPreviewToolTests
{
    private const string CatalogIdentity = "wincontainer.first-party.test";
    private const string CatalogRevision = "revision-test-1";

    private const string PinnedPostgresImage =
        "postgres:16@sha256:ce81150802644ddfac1db4da9e63be6f2a3818aa6ee98a7a28838aeea65dc37a";

    private const string PinnedPostgresDigest = "sha256:ce81150802644ddfac1db4da9e63be6f2a3818aa6ee98a7a28838aeea65dc37a";

    [Fact]
    public async Task PreviewTemplateInstall_ForInstallablePostgres_ResolvesTheExactPlanFromDefaults()
    {
        var harness = new Harness();

        var response = await harness.Preview("postgres");

        using var envelope = JsonDocument.Parse(response);
        envelope.RootElement.GetProperty("success").GetBoolean()
            .Should().BeTrue(envelope.RootElement.GetRawText());
        envelope.RootElement.GetProperty("tool").GetString().Should().Be("preview_template_install");

        using var result = JsonDocument.Parse(envelope.RootElement.GetProperty("result").GetString()!);
        var preview = result.RootElement;

        preview.GetProperty("previewId").GetString().Should().NotBeNullOrWhiteSpace();
        preview.GetProperty("templateId").GetString().Should().Be("postgres");
        preview.GetProperty("schemaVersion").GetInt32().Should().Be(1);
        preview.GetProperty("image").GetString().Should().Be(PinnedPostgresImage);
        preview.GetProperty("imageDigest").GetString().Should().Be(PinnedPostgresDigest);
        preview.GetProperty("catalog").GetProperty("identity").GetString().Should().Be(CatalogIdentity);
        preview.GetProperty("catalog").GetProperty("revision").GetString().Should().Be(CatalogRevision);

        var created = preview.GetProperty("createdAt").GetDateTimeOffset();
        var expires = preview.GetProperty("expiresAt").GetDateTimeOffset();
        (expires - created).Should().Be(TimeSpan.FromMinutes(10));
        created.Should().Be(harness.Clock.GetUtcNow());

        var service = preview.GetProperty("service");
        service.GetProperty("name").GetString().Should().Be("db");
        service.GetProperty("containerName").GetString().Should().Be("postgres");

        var port = service.GetProperty("ports").EnumerateArray().Single();
        port.GetProperty("container").GetInt32().Should().Be(5432);
        port.GetProperty("protocol").GetString().Should().Be("tcp");
        port.GetProperty("hostPort").GetInt32().Should().Be(5432);

        var volume = service.GetProperty("volumes").EnumerateArray().Single();
        volume.GetProperty("name").GetString().Should().Be("postgres-data");
        volume.GetProperty("containerPath").GetString().Should().Be("/var/lib/postgresql/data");

        var parameters = preview.GetProperty("parameters").EnumerateArray().ToArray();
        parameters.Select(p => p.GetProperty("name").GetString())
            .Should().Equal("container_name", "port", "volume");
        parameters.Select(p => p.GetProperty("value").GetString())
            .Should().Equal("postgres", "5432", "postgres-data");

        preview.GetProperty("secrets").EnumerateArray()
            .Select(s => s.GetProperty("name").GetString())
            .Should().Equal("POSTGRES_PASSWORD");

        preview.GetProperty("readiness").GetProperty("kind").GetString().Should().Be("tcp");
        preview.GetProperty("readiness").GetProperty("port").GetInt32().Should().Be(5432);
    }

    [Fact]
    public async Task PreviewTemplateInstall_RejectsAnUndeclaredParameterName()
    {
        var harness = new Harness();

        var response = await harness.Preview(
            "postgres",
            Harness.Parameters("""{"memory_limit":"1g"}"""));

        using var envelope = JsonDocument.Parse(response);
        envelope.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
        envelope.RootElement.GetProperty("result").ValueKind.Should().Be(JsonValueKind.Null);
        var failure = envelope.RootElement.GetProperty("failure");
        failure.GetProperty("reason").GetString().Should().Be("invalid_parameters");

        var reported = failure.GetProperty("parameters").EnumerateArray().Single();
        reported.GetProperty("parameter").GetString().Should().Be("memory_limit");
        reported.GetProperty("reason").GetString().Should().Be("unknown_parameter");
        reported.GetProperty("message").GetString().Should().Contain("memory_limit");
    }

    [Fact]
    public async Task PreviewTemplateInstall_RejectsAParameterValueThatIsNotAString()
    {
        var harness = new Harness();

        var response = await harness.Preview(
            "postgres",
            Harness.Parameters("""{"port": 5433}"""));

        using var envelope = JsonDocument.Parse(response);
        envelope.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
        var failure = envelope.RootElement.GetProperty("failure");
        failure.GetProperty("reason").GetString().Should().Be("invalid_parameters");

        var reported = failure.GetProperty("parameters").EnumerateArray().Single();
        reported.GetProperty("parameter").GetString().Should().Be("port");
        reported.GetProperty("reason").GetString().Should().Be("type_mismatch");
        reported.GetProperty("message").GetString().Should().Contain("port");
        reported.GetProperty("message").GetString().Should().Contain("string");
    }

    [Fact]
    public async Task PreviewTemplateInstall_RejectsOutOfBoundsValuesNamingEveryViolatedBound()
    {
        var harness = new Harness();

        var response = await harness.Preview(
            "postgres",
            Harness.Parameters("""{"container_name":"Postgres DB!","port":"70000","volume":"pg data"}"""));

        using var envelope = JsonDocument.Parse(response);
        envelope.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
        envelope.RootElement.GetProperty("result").ValueKind.Should().Be(JsonValueKind.Null);
        var failure = envelope.RootElement.GetProperty("failure");
        failure.GetProperty("reason").GetString().Should().Be("invalid_parameters");

        var reported = failure.GetProperty("parameters").EnumerateArray().ToArray();
        reported.Select(f => f.GetProperty("parameter").GetString())
            .Should().Equal("container_name", "port", "volume");

        reported[0].GetProperty("reason").GetString().Should().Be("pattern_mismatch");
        reported[0].GetProperty("message").GetString()
            .Should().Contain("container_name").And.Contain("^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,62}$");

        reported[1].GetProperty("reason").GetString().Should().Be("out_of_range");
        reported[1].GetProperty("message").GetString()
            .Should().Contain("port").And.Contain("1").And.Contain("65535");

        reported[2].GetProperty("reason").GetString().Should().Be("invalid_value");
        reported[2].GetProperty("message").GetString()
            .Should().Contain("volume").And.Contain("255");
    }

    [Fact]
    public async Task PreviewTemplateInstall_ReportsAnUnknownTemplateIdAsTemplateNotFound()
    {
        var harness = new Harness();

        var response = await harness.Preview("does-not-exist");

        using var envelope = JsonDocument.Parse(response);
        envelope.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
        envelope.RootElement.GetProperty("tool").GetString().Should().Be("preview_template_install");
        envelope.RootElement.GetProperty("result").ValueKind.Should().Be(JsonValueKind.Null);
        var failure = envelope.RootElement.GetProperty("failure");
        failure.GetProperty("reason").GetString().Should().Be("template_not_found");
        failure.GetProperty("templateId").GetString().Should().Be("does-not-exist");
        envelope.RootElement.GetProperty("guidance").GetString().Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task PreviewTemplateInstall_ReportsNotInstallableWithTheValidatorReason()
    {
        var harness = new Harness(NonInstallableEntry());

        var response = await harness.Preview("home-assistant");

        using var envelope = JsonDocument.Parse(response);
        envelope.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
        envelope.RootElement.GetProperty("result").ValueKind.Should().Be(JsonValueKind.Null);
        var failure = envelope.RootElement.GetProperty("failure");
        failure.GetProperty("reason").GetString().Should().Be("not_installable");
        failure.GetProperty("templateId").GetString().Should().Be("home-assistant");
        failure.GetProperty("status").GetString().Should().Be("not_installable");
        failure.GetProperty("installReason").GetString().Should().Contain("does not publish a versioned installable definition");
        failure.GetProperty("field").GetString().Should().Be("install");
    }

    [Fact]
    public async Task PreviewTemplateInstall_PerformsNoRuntimeMutation()
    {
        var harness = new Harness();

        var response = await harness.Preview(
            "postgres",
            Harness.Parameters("""{"container_name":"pg-main","port":"5433"}"""));

        using var envelope = JsonDocument.Parse(response);
        envelope.RootElement.GetProperty("success").GetBoolean()
            .Should().BeTrue(envelope.RootElement.GetRawText());
        harness.Driver.Calls.Should().Equal("GetContainersAsync", "GetVolumesAsync");
    }

    [Fact]
    public void PreviewTemplateInstall_IsNotClassifiedAsADestructiveTool()
    {
        var method = typeof(WinContainers.Service.Mcp.WincontainerTools)
            .GetMethod("PreviewTemplateInstall")!;

        var description = method
            .GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), inherit: false)
            .Cast<System.ComponentModel.DescriptionAttribute>()
            .Single()
            .Description;

        description.Should().NotContain("DESTRUCTIVE");
        method.GetParameters().Should().NotContain(parameter =>
            parameter.ParameterType.Name.Contains("McpServer", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PreviewTemplateInstall_RejectsASecretNamePassedAsAParameterWithoutEchoingItsValue()
    {
        var harness = new Harness();
        const string SecretValue = "hunter2-is-not-a-parameter";

        var response = await harness.Preview(
            "postgres",
            Harness.Parameters($$"""{"POSTGRES_PASSWORD":"{{SecretValue}}"}"""));

        response.Should().NotContain(SecretValue);

        using var envelope = JsonDocument.Parse(response);
        envelope.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
        envelope.RootElement.GetProperty("result").ValueKind.Should().Be(JsonValueKind.Null);
        var failure = envelope.RootElement.GetProperty("failure");
        failure.GetProperty("reason").GetString().Should().Be("invalid_parameters");

        var reported = failure.GetProperty("parameters").EnumerateArray().Single();
        reported.GetProperty("parameter").GetString().Should().Be("POSTGRES_PASSWORD");
        reported.GetProperty("reason").GetString().Should().Be("unknown_parameter");
    }

    [Fact]
    public async Task PreviewTemplateInstall_ReportsEveryRuntimeConflictAtOnce()
    {
        var harness = new Harness();
        harness.Driver.Containers =
            """
            [{"ID":"c1","Names":"pg-main","Image":"postgres:16","Status":"Up 2 hours","Ports":"0.0.0.0:5433->5432/tcp"}]
            """;
        harness.Driver.Volumes =
            """
            [{"Name":"pg-main-data","Driver":"local","Scope":"local","Mountpoint":"/var/lib/volumes/pg-main-data"}]
            """;

        var response = await harness.Preview(
            "postgres",
            Harness.Parameters("""{"container_name":"pg-main","port":"5433","volume":"pg-main-data"}"""));

        using var envelope = JsonDocument.Parse(response);
        envelope.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
        envelope.RootElement.GetProperty("result").ValueKind.Should().Be(JsonValueKind.Null);
        var failure = envelope.RootElement.GetProperty("failure");
        failure.GetProperty("reason").GetString().Should().Be("install_conflict");

        var conflicts = failure.GetProperty("conflicts").EnumerateArray().ToArray();
        conflicts.Select(c => c.GetProperty("kind").GetString())
            .Should().Equal("container_name", "host_port", "volume_name");
        conflicts.Select(c => c.GetProperty("resource").GetString())
            .Should().Equal("pg-main", "5433/tcp", "pg-main-data");
        conflicts.Select(c => c.GetProperty("parameter").GetString())
            .Should().Equal("container_name", "port", "volume");
        conflicts[0].GetProperty("message").GetString().Should().Contain("pg-main");
        conflicts[1].GetProperty("message").GetString().Should().Contain("5433");
        conflicts[2].GetProperty("message").GetString().Should().Contain("pg-main-data");
    }

    [Fact]
    public async Task PreviewTemplateInstall_ReportsANetworkConflictWhenTheRequestedNetworkAlreadyExists()
    {
        var harness = new Harness(InstallablePostgresEntry(network: "app-net"));
        harness.Driver.Networks =
            """[{"ID":"n1","Name":"app-net","Driver":"bridge","Scope":"local"}]""";

        var response = await harness.Preview("postgres");

        using var envelope = JsonDocument.Parse(response);
        envelope.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
        var failure = envelope.RootElement.GetProperty("failure");
        failure.GetProperty("reason").GetString().Should().Be("install_conflict");

        var conflict = failure.GetProperty("conflicts").EnumerateArray().Single();
        conflict.GetProperty("kind").GetString().Should().Be("network_name");
        conflict.GetProperty("resource").GetString().Should().Be("app-net");
        conflict.GetProperty("message").GetString().Should().Contain("does not create networks");
    }

    [Fact]
    public async Task PreviewTemplateInstall_ReportsTheRequestedNetworkInThePreview()
    {
        var harness = new Harness(InstallablePostgresEntry(network: "app-net"));

        var response = await harness.Preview("postgres");

        using var envelope = JsonDocument.Parse(response);
        envelope.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
        var result = envelope.RootElement.GetProperty("result");
        using var preview = JsonDocument.Parse(result.GetString()!);
        preview.RootElement.GetProperty("service").GetProperty("network").GetString().Should().Be("app-net");
        harness.Driver.Calls.Should().Contain("GetNetworksAsync");
    }

    [Fact]
    public async Task PreviewTemplateInstall_DoesNotQueryNetworksWhenTheTemplateRequestsNone()
    {
        var harness = new Harness();

        var response = await harness.Preview("postgres");

        using var envelope = JsonDocument.Parse(response);
        envelope.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
        harness.Driver.Calls.Should().NotContain("GetNetworksAsync");
    }

    [Fact]
    public async Task PreviewTemplateInstall_FailsClosedWhenTheNetworkListingCannotBeRead()
    {
        var harness = new Harness(InstallablePostgresEntry(network: "app-net"));
        harness.Driver.Networks = "wslc error (exit 1): cannot list networks";

        var response = await harness.Preview("postgres");

        using var envelope = JsonDocument.Parse(response);
        envelope.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
        envelope.RootElement.GetProperty("result").ValueKind.Should().Be(JsonValueKind.Null);
        var failure = envelope.RootElement.GetProperty("failure");
        failure.GetProperty("reason").GetString().Should().Be("runtime_unavailable");
    }

    [Fact]
    public async Task PreviewTemplateInstall_FailsClosedWhenTheContainerListingCannotBeRead()
    {
        var harness = new Harness();
        harness.Driver.ContainersFailure = "wslc error (exit 1): cannot connect to the runtime";

        var response = await harness.Preview("postgres");

        using var envelope = JsonDocument.Parse(response);
        envelope.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
        envelope.RootElement.GetProperty("result").ValueKind.Should().Be(JsonValueKind.Null);
        var failure = envelope.RootElement.GetProperty("failure");
        failure.GetProperty("reason").GetString().Should().Be("runtime_unavailable");
        failure.GetProperty("message").GetString().Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task PreviewTemplateInstall_FailsClosedWhenTheVolumeListingCannotBeRead()
    {
        var harness = new Harness();
        harness.Driver.Volumes = "DRIVER    VOLUME NAME";

        var response = await harness.Preview("postgres");

        using var envelope = JsonDocument.Parse(response);
        envelope.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
        var failure = envelope.RootElement.GetProperty("failure");
        failure.GetProperty("reason").GetString().Should().Be("runtime_unavailable");
    }

    [Fact]
    public async Task PreviewTemplateInstall_TreatsAnEmptyVolumeListingAsNoVolumes()
    {
        var harness = new Harness();
        harness.Driver.Volumes = string.Empty;

        var response = await harness.Preview("postgres");

        using var envelope = JsonDocument.Parse(response);
        envelope.RootElement.GetProperty("success").GetBoolean()
            .Should().BeTrue(envelope.RootElement.GetRawText());
        envelope.RootElement.GetProperty("tool").GetString().Should().Be("preview_template_install");

        using var result = JsonDocument.Parse(envelope.RootElement.GetProperty("result").GetString()!);
        result.RootElement.GetProperty("service").GetProperty("volumes").EnumerateArray()
            .Select(volume => volume.GetProperty("name").GetString())
            .Should().Equal("postgres-data");
    }

    [Fact]
    public async Task PreviewTemplateInstall_FailsClosedWhenTheRuntimeQueryThrows()
    {
        var harness = new Harness();
        harness.Driver.ThrowOnListings = new InvalidOperationException("wslc executable not found");

        var response = await harness.Preview("postgres");

        using var envelope = JsonDocument.Parse(response);
        envelope.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
        var failure = envelope.RootElement.GetProperty("failure");
        failure.GetProperty("reason").GetString().Should().Be("runtime_unavailable");
        failure.GetProperty("message").GetString().Should().NotContain("not found");
    }

    [Fact]
    public async Task PreviewTemplateInstall_AppliesParameterOverridesToTheResolvedPreview()
    {
        var harness = new Harness();

        var response = await harness.Preview(
            "postgres",
            Harness.Parameters("""{"container_name":"pg-main","port":"5433","volume":"pg-main-data"}"""));

        using var envelope = JsonDocument.Parse(response);
        envelope.RootElement.GetProperty("success").GetBoolean()
            .Should().BeTrue(envelope.RootElement.GetRawText());

        using var result = JsonDocument.Parse(envelope.RootElement.GetProperty("result").GetString()!);
        var preview = result.RootElement;
        var service = preview.GetProperty("service");
        service.GetProperty("containerName").GetString().Should().Be("pg-main");

        var port = service.GetProperty("ports").EnumerateArray().Single();
        port.GetProperty("container").GetInt32().Should().Be(5432);
        port.GetProperty("hostPort").GetInt32().Should().Be(5433);

        var volume = service.GetProperty("volumes").EnumerateArray().Single();
        volume.GetProperty("name").GetString().Should().Be("pg-main-data");
        volume.GetProperty("containerPath").GetString().Should().Be("/var/lib/postgresql/data");

        preview.GetProperty("parameters").EnumerateArray()
            .Select(p => p.GetProperty("value").GetString())
            .Should().Equal("pg-main", "5433", "pg-main-data");
        preview.GetProperty("secrets").EnumerateArray()
            .Select(s => s.GetProperty("name").GetString())
            .Should().Equal("POSTGRES_PASSWORD");
    }

    [Fact]
    public async Task PreviewTemplateInstall_ForAHostPortBelow1024_ShouldNotEmitThePrivilegedHostPortWarning()
    {
        var harness = new Harness();

        var response = await harness.Preview(
            "postgres",
            Harness.Parameters("""{"port":"80"}"""));

        using var envelope = JsonDocument.Parse(response);
        envelope.RootElement.GetProperty("success").GetBoolean()
            .Should().BeTrue(envelope.RootElement.GetRawText());

        using var result = JsonDocument.Parse(envelope.RootElement.GetProperty("result").GetString()!);
        var preview = result.RootElement;

        var port = preview.GetProperty("service").GetProperty("ports").EnumerateArray().Single();
        port.GetProperty("hostPort").GetInt32().Should().Be(80);
        response.Should().NotContain("privileged_host_port");
        preview.GetProperty("warnings").EnumerateArray().Should().BeEmpty();
    }

    [Fact]
    public void TemplateInstallPreviewFactory_ShouldPassCallerSuppliedWarningsThroughUnchanged()
    {
        var entry = InstallablePostgresEntry();
        var snapshot = new TemplateCatalogSnapshot(CatalogIdentity, CatalogRevision, [entry]);
        var evaluation = TemplateInstallValidator.Evaluate(snapshot, entry);
        evaluation.IsInstallable.Should().BeTrue(evaluation.Reason);

        var resolution = TemplateInstallParameterResolver.Resolve(
            evaluation.Plan!,
            Harness.Parameters("""{"port":"80"}"""));
        resolution.IsSuccess.Should().BeTrue();

        var callerWarnings = new[]
        {
            new TemplateInstallPreviewWarning("caller_warning_one", "First caller-supplied warning."),
            new TemplateInstallPreviewWarning("caller_warning_two", "Second caller-supplied warning."),
        };

        var draft = TemplateInstallPreviewFactory.Create(
            evaluation.Plan!,
            resolution.Values,
            new TemplateInstallPreviewCatalog(CatalogIdentity, CatalogRevision),
            callerWarnings);

        draft.Warnings.Should().Equal(callerWarnings);
    }

    [Fact]
    public void TemplateInstallPreviewFactory_ShouldNotContainThePrivilegedHostPortWarning()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.Service/Templates/TemplateInstallPreviewFactory.cs"));
        var source = File.ReadAllText(path);

        source.Should().NotContain("privileged_host_port");
        source.Should().NotContain("PrivilegedPortWarnings");
        source.Should().NotContain("may require elevation");
    }

    [Fact]
    public void Resolve_ReportsEveryMissingRequiredParameterInsteadOfDefaultingIt()
    {
        var plan = RequiredParametersPlan();

        var resolution = TemplateInstallParameterResolver.Resolve(plan);

        resolution.IsSuccess.Should().BeFalse();
        resolution.Failures.Select(failure => (failure.Parameter, failure.Reason))
            .Should().Equal(("container_name", "missing"), ("volume", "missing"));
        resolution.Values.Should().NotContainKey("container_name");
        resolution.Values.Should().NotContainKey("volume");
        resolution.Failures[0].Message.Should().Contain("container_name");
        resolution.Failures[1].Message.Should().Contain("volume");
    }

    [Fact]
    public void Resolve_RejectsAnIntegerOutsideItsDeclaredMinimumAndMaximum()
    {
        var plan = IntegerParameterPlan();

        var resolution = TemplateInstallParameterResolver.Resolve(
            plan,
            new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["max_connections"] = JsonSerializer.SerializeToElement("5000"),
            });

        resolution.IsSuccess.Should().BeFalse();
        var failure = resolution.Failures.Should().ContainSingle().Subject;
        failure.Parameter.Should().Be("max_connections");
        failure.Reason.Should().Be("out_of_range");
        failure.Message.Should().Contain("max_connections").And.Contain("1").And.Contain("1000");
    }

    [Fact]
    public async Task PreviewTemplateInstall_ReportsANetworkConflictForANetworkNamedByAParameter()
    {
        var entry = InstallablePostgresEntry();
        entry.Install!.Parameters.Add(new TemplateInstallParameter
        {
            Name = "network",
            Label = "Network",
            Type = "string",
            Target = "network_name",
            Required = false,
            DefaultValue = "postgres-net",
            MaxLength = 63,
        });
        var harness = new Harness(entry);
        harness.Driver.Networks = """[{"ID":"n1","Name":"shared-net","Driver":"bridge","Scope":"local"}]""";

        var response = await harness.Preview("postgres", Harness.Parameters("""{"network":"shared-net"}"""));

        using var envelope = JsonDocument.Parse(response);
        envelope.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
        var failure = envelope.RootElement.GetProperty("failure");
        failure.GetProperty("reason").GetString().Should().Be("install_conflict");

        var conflict = failure.GetProperty("conflicts").EnumerateArray().Single();
        conflict.GetProperty("kind").GetString().Should().Be("network_name");
        conflict.GetProperty("resource").GetString().Should().Be("shared-net");
        conflict.GetProperty("parameter").GetString().Should().Be("network");
    }

    [Fact]
    public async Task PreviewTemplateInstall_ChecksAHostPortConflictOnEveryProtocolThePortPublishes()
    {
        var harness = new Harness(InstallableDnsEntry());
        harness.Driver.Containers = """
            [
              {"ID":"c1","Names":"existing-tcp","Image":"coredns","Status":"Up","Ports":"0.0.0.0:5353->53/tcp"},
              {"ID":"c2","Names":"existing-udp","Image":"coredns","Status":"Up","Ports":"0.0.0.0:5353->53/udp"}
            ]
            """;

        var response = await harness.Preview("dns", Harness.Parameters("{}"));

        using var envelope = JsonDocument.Parse(response);
        envelope.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
        var failure = envelope.RootElement.GetProperty("failure");
        failure.GetProperty("reason").GetString().Should().Be("install_conflict");

        failure.GetProperty("conflicts").EnumerateArray()
            .Select(conflict => conflict.GetProperty("resource").GetString())
            .Should().Equal("5353/tcp", "5353/udp");
    }

    [Fact]
    public void Resolve_AppliesABuiltInNameSyntaxToAResourceNameWithNoDeclaredPattern()
    {
        var resolution = TemplateInstallParameterResolver.Resolve(
            RequiredParametersPlan(),
            new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["container_name"] = JsonSerializer.SerializeToElement("Postgres DB!"),
                ["volume"] = JsonSerializer.SerializeToElement("required-data"),
            });

        resolution.IsSuccess.Should().BeFalse();
        var failure = resolution.Failures.Should().ContainSingle().Subject;
        failure.Parameter.Should().Be("container_name");
        failure.Reason.Should().Be("invalid_value");
        failure.Message.Should().Contain("container_name").And.Contain("255");
    }

    [Fact]
    public void Resolve_PrefersATemplatesDeclaredPatternOverTheBuiltInResourceNameSyntax()
    {
        var plan = RequiredParametersPlan();
        var plan2 = plan with
        {
            Parameters = [plan.Parameters[0] with { Pattern = "^[a-z]{3}$" }, plan.Parameters[1]],
        };

        var resolution = TemplateInstallParameterResolver.Resolve(
            plan2,
            new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["container_name"] = JsonSerializer.SerializeToElement("abc"),
                ["volume"] = JsonSerializer.SerializeToElement("required-data"),
            });

        resolution.IsSuccess.Should().BeTrue();
        resolution.Values["container_name"].Should().Be("abc");
    }

    [Fact]
    public void Resolve_RejectsAVolumeNameThatCannotBeBoundToExactlyOneDeclaredVolume()
    {
        var resolution = TemplateInstallParameterResolver.Resolve(
            TwoVolumePlan(),
            new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["volume"] = JsonSerializer.SerializeToElement("extra-data"),
            });

        resolution.IsSuccess.Should().BeFalse();
        var failure = resolution.Failures.Should().ContainSingle().Subject;
        failure.Parameter.Should().Be("volume");
        failure.Reason.Should().Be("ambiguous_binding");
        failure.Message.Should().Contain("2 volumes");
    }

    private static TemplateInstallPlan TwoVolumePlan() => new(
        TemplateId: "two-volume",
        CatalogRevision: CatalogRevision,
        SchemaVersion: 1,
        Image: PinnedPostgresImage,
        Service: new TemplateInstallServicePlan(
            "db",
            "two-volume",
            null,
            [new TemplateInstallPortPlan(5432, "tcp")],
            [
                new TemplateInstallVolumePlan("data", "/var/lib/data"),
                new TemplateInstallVolumePlan("logs", "/var/log/data"),
            ]),
        Parameters:
        [
            new TemplateInstallParameterPlan(
                Name: "volume",
                Label: "Data volume",
                Type: "volume_name",
                Target: "volume_name",
                Required: true,
                DefaultValue: string.Empty,
                MinLength: null,
                MaxLength: null,
                Pattern: null,
                Minimum: null,
                Maximum: null,
                ServicePort: null),
        ],
        Secrets: [],
        Readiness: new TemplateInstallReadinessPlan("tcp", 5432, null, null));

    private static TemplateInstallPlan RequiredParametersPlan() => new(
        TemplateId: "required",
        CatalogRevision: CatalogRevision,
        SchemaVersion: 1,
        Image: PinnedPostgresImage,
        Service: new TemplateInstallServicePlan(
            "db",
            "required",
            null,
            [new TemplateInstallPortPlan(5432, "tcp")],
            [new TemplateInstallVolumePlan("required-data", "/var/lib/required")]),
        Parameters:
        [
            new TemplateInstallParameterPlan(
                Name: "container_name",
                Label: "Container name",
                Type: "string",
                Target: "container_name",
                Required: true,
                DefaultValue: string.Empty,
                MinLength: null,
                MaxLength: 63,
                Pattern: null,
                Minimum: null,
                Maximum: null,
                ServicePort: null),
            new TemplateInstallParameterPlan(
                Name: "volume",
                Label: "Data volume",
                Type: "volume_name",
                Target: "volume_name",
                Required: true,
                DefaultValue: string.Empty,
                MinLength: null,
                MaxLength: null,
                Pattern: null,
                Minimum: null,
                Maximum: null,
                ServicePort: null),
        ],
        Secrets: [],
        Readiness: new TemplateInstallReadinessPlan("tcp", 5432, null, null));

    private static TemplateInstallPlan IntegerParameterPlan() => new(
        TemplateId: "bounded",
        CatalogRevision: CatalogRevision,
        SchemaVersion: 1,
        Image: PinnedPostgresImage,
        Service: new TemplateInstallServicePlan(
            "db",
            "bounded",
            null,
            [new TemplateInstallPortPlan(5432, "tcp")],
            []),
        Parameters:
        [
            new TemplateInstallParameterPlan(
                Name: "max_connections",
                Label: "Max connections",
                Type: "integer",
                Target: "container_name",
                Required: false,
                DefaultValue: "100",
                MinLength: null,
                MaxLength: null,
                Pattern: null,
                Minimum: 1,
                Maximum: 1000,
                ServicePort: null),
        ],
        Secrets: [],
        Readiness: new TemplateInstallReadinessPlan("tcp", 5432, null, null));

    private static TemplateCatalogEntry InstallableDnsEntry() => new()
    {
        Name = "DNS",
        Description = "Recursive resolver",
        Category = "Networking",
        Image = PinnedPostgresImage,
        ContainerName = "dns",
        Website = "https://example.org",
        Install = new TemplateInstallDefinition
        {
            SchemaVersion = 1,
            TemplateId = "dns",
            Image = PinnedPostgresImage,
            Services =
            [
                new TemplateInstallService
                {
                    Name = "resolver",
                    ContainerName = "dns",
                    Network = "",
                    Ports =
                    [
                        new TemplateInstallPort { Container = 53, Protocol = "tcp" },
                        new TemplateInstallPort { Container = 53, Protocol = "udp" },
                    ],
                    Volumes = [],
                },
            ],
            Parameters =
            [
                new TemplateInstallParameter
                {
                    Name = "port",
                    Label = "Host port",
                    Type = "port",
                    Target = "host_port",
                    Required = false,
                    DefaultValue = "5353",
                    ServicePort = 53,
                },
            ],
            Secrets = [],
            Readiness = new TemplateReadinessCheck { Kind = "tcp", Port = 53 },
        },
    };

    private static TemplateCatalogEntry InstallablePostgresEntry(string? network = null) => new()
    {
        Name = "Postgres",
        Description = "Relational database",
        Category = "Databases",
        Image = PinnedPostgresImage,
        ContainerName = "postgres",
        Website = "https://postgresql.org",
        Install = new TemplateInstallDefinition
        {
            SchemaVersion = 1,
            TemplateId = "postgres",
            Image = PinnedPostgresImage,
            Services =
            [
                new TemplateInstallService
                {
                    Name = "db",
                    ContainerName = "postgres",
                    Network = network ?? "",
                    Ports = [new TemplateInstallPort { Container = 5432, Protocol = "tcp" }],
                    Volumes =
                    [
                        new TemplateInstallVolume
                        {
                            Name = "postgres-data",
                            ContainerPath = "/var/lib/postgresql/data",
                        },
                    ],
                },
            ],
            Parameters =
            [
                new TemplateInstallParameter
                {
                    Name = "container_name",
                    Label = "Container name",
                    Type = "string",
                    Target = "container_name",
                    Required = false,
                    DefaultValue = "postgres",
                    Pattern = "^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,62}$",
                    MaxLength = 63,
                },
                new TemplateInstallParameter
                {
                    Name = "port",
                    Label = "Host port",
                    Type = "port",
                    Target = "host_port",
                    Required = false,
                    DefaultValue = "5432",
                    ServicePort = 5432,
                },
                new TemplateInstallParameter
                {
                    Name = "volume",
                    Label = "Data volume",
                    Type = "volume_name",
                    Target = "volume_name",
                    Required = false,
                    DefaultValue = "postgres-data",
                },
            ],
            Secrets = [new TemplateSecretRequirement { Name = "POSTGRES_PASSWORD", Label = "PostgreSQL superuser password" }],
            Readiness = new TemplateReadinessCheck { Kind = "tcp", Port = 5432 },
        },
    };

    private static TemplateCatalogEntry NonInstallableEntry() => new()
    {
        Name = "Home Assistant",
        Description = "Home automation",
        Category = "Home",
        Image = "ghcr.io/home-assistant/home-assistant:stable",
    };

    private sealed class Harness
    {
        public Harness(params TemplateCatalogEntry[] entries)
        {
            Catalog = new FakeTemplateCatalog(entries.Length == 0 ? [InstallablePostgresEntry()] : entries);
            Clock = new ControllableTimeProvider(DateTimeOffset.Parse("2026-12-11T12:00:00+00:00"));
            Store = new TemplateInstallPreviewStore(Clock);
            Driver = new StubWslcDriver();
            Probe = new TemplateInstallConflictProbe(Driver);
        }

        public FakeTemplateCatalog Catalog { get; }

        public ControllableTimeProvider Clock { get; }

        public TemplateInstallPreviewStore Store { get; }

        public StubWslcDriver Driver { get; }

        public TemplateInstallConflictProbe Probe { get; }

        public Task<string> Preview(string templateId, Dictionary<string, JsonElement>? parameters = null)
            => WinContainers.Service.Mcp.WincontainerTools.PreviewTemplateInstall(
                Catalog, Store, Probe, templateId, CancellationToken.None, parameters);

        public static Dictionary<string, JsonElement> Parameters(string json)
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.EnumerateObject().ToDictionary(
                property => property.Name,
                property => property.Value.Clone(),
                StringComparer.Ordinal);
        }
    }

    private sealed class FakeTemplateCatalog(IReadOnlyList<TemplateCatalogEntry> entries) : ITemplateCatalog
    {
        public string CatalogIdentity => TemplateInstallPreviewToolTests.CatalogIdentity;

        public TemplateCatalogSnapshot? CurrentSnapshot { get; private set; }

        public Task<TemplateCatalogSnapshot> GetCatalogAsync(CancellationToken cancellationToken = default)
        {
            CurrentSnapshot ??= new TemplateCatalogSnapshot(CatalogIdentity, CatalogRevision, entries);
            return Task.FromResult(CurrentSnapshot);
        }

        public Task<TemplateCatalogSnapshot> RefreshAsync(CancellationToken cancellationToken = default)
            => GetCatalogAsync(cancellationToken);

        public Task<IReadOnlyDictionary<string, TemplateMetadataEntry>> GetMetadataAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyDictionary<string, TemplateMetadataEntry>>(
                new Dictionary<string, TemplateMetadataEntry>(StringComparer.Ordinal));

        public Task<IReadOnlyDictionary<string, TemplateMetadataEntry>> RefreshMetadataAsync(CancellationToken cancellationToken = default)
            => GetMetadataAsync(cancellationToken);
    }

    private sealed class ControllableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta) => _now += delta;
    }

    private sealed class StubWslcDriver : IWslcDriver
    {
        public Task<WinContainers.Core.ImageBuildExecutionResult> BuildImageAsync(WinContainers.Core.ImageBuildRequest request, CancellationToken ct) =>
            Task.FromResult(new WinContainers.Core.ImageBuildExecutionResult(0, "build output", string.Empty, false));

        public List<string> Calls { get; } = [];

        public string Containers { get; set; } = "[]";

        public string Volumes { get; set; } = "[]";

        public string Networks { get; set; } = "[]";

        public string? ContainersFailure { get; set; }

        public string? VolumesFailure { get; set; }

        public Exception? ThrowOnListings { get; set; }

        public Task<string> GetContainersAsync(CancellationToken ct)
        {
            Calls.Add(nameof(GetContainersAsync));
            return ThrowOnListings is { } failure
                ? Task.FromException<string>(failure)
                : Task.FromResult(ContainersFailure ?? Containers);
        }

        public Task<string> GetVolumesAsync(CancellationToken ct)
        {
            Calls.Add(nameof(GetVolumesAsync));
            return ThrowOnListings is { } failure
                ? Task.FromException<string>(failure)
                : Task.FromResult(VolumesFailure ?? Volumes);
        }

        public Task<string> GetNetworksAsync(CancellationToken ct)
        {
            Calls.Add(nameof(GetNetworksAsync));
            return Task.FromResult(Networks);
        }

        public Task<bool> IsAvailableAsync(CancellationToken ct) => throw new NotSupportedException();

        public Task<string> GetVersionAsync(CancellationToken ct) => throw new NotSupportedException();

        public Task<WinContainers.Core.WslcCapabilities> ProbeCapabilitiesAsync(CancellationToken ct) => Task.FromResult(WinContainers.Core.WslcCapabilities.AllSupported());

        public Task<string> StartContainerAsync(string id, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> StopContainerAsync(string id, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> RestartContainerAsync(string id, CancellationToken ct) => throw new NotSupportedException();

        public Task<WinContainers.Core.ImageIdentityEvidence> GetImageIdentityAsync(string image, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> RenameContainerAsync(string id, string name, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> RemoveContainerAsync(string id, bool force = false, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<string> InspectContainerAsync(string id, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> GetContainerLogsAsync(string id, int tail, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> GetImagesAsync(CancellationToken ct) => throw new NotSupportedException();

        public Task<string> PullImageAsync(string image, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> LoadImageAsync(string? tarPath, string? tarData, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> RemoveImageAsync(string id, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> InspectImageAsync(string id, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> CreateVolumeAsync(string name, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> CreateVolumeAsync(string name, IReadOnlyDictionary<string, string> labels, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> RemoveVolumeAsync(string name, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> InspectVolumeAsync(string name, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> InspectNetworkAsync(string name, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> CreateNetworkAsync(string name, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> CreateNetworkAsync(string name, IReadOnlyDictionary<string, string> labels, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> RemoveNetworkAsync(string name, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> StopContainerAsync(string id, string? signal, int? timeoutSeconds, CancellationToken ct) => StopContainerAsync(id, ct);


        public Task<string> ConnectNetworkAsync(string network, string container, IReadOnlyList<string>? aliases, CancellationToken ct) =>

            Task.FromResult(string.Empty);


        public Task<string> AddHostEntryAsync(string container, string hostname, string ip, CancellationToken ct) =>

            Task.FromResult(string.Empty);


        public Task<string> RunContainerAsync(
            string image,
            string? name = null,
            IEnumerable<string>? ports = null,
            IEnumerable<string>? volumes = null,
            IEnumerable<string>? env = null,
            CancellationToken ct = default,
            string? network = null,
            string? entrypoint = null,
            string? command = null)
            => throw new NotSupportedException();

        public Task<string> RunContainerAsync(WinContainers.Core.ContainerRunSpec spec, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> ExecCommandAsync(string id, string command, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<string> ExecShellAsync(string id, string shellCommand, string? shell = null, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
