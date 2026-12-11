using FluentAssertions;
using WinContainers.Core.Templates;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace WinContainers.Tests.Unit.Templates;

/// <summary>
/// Exercises the versioned install schema at the catalog seam: the bundled PostgreSQL
/// Installable Template must validate, and every rejected shape must name its field.
/// </summary>
public class TemplateInstallValidatorTests
{
    private const string PostgresPinnedImage =
        "postgres:16@sha256:ce81150802644ddfac1db4da9e63be6f2a3818aa6ee98a7a28838aeea65dc37a";

    private const string CatalogRevision = "revision-167";

    [Fact]
    public void PostgresSeed_ValidatesAsInstallableTemplate()
    {
        var snapshot = SeedSnapshot();
        var postgres = snapshot.Entries.Single(entry => entry.Name == "Postgres");

        var evaluation = TemplateInstallValidator.Evaluate(snapshot, postgres);

        evaluation.IsInstallable.Should().BeTrue(evaluation.Reason);
        evaluation.Status.Should().Be(TemplateInstallValidator.InstallableStatus);

        var plan = evaluation.Plan!;
        plan.TemplateId.Should().Be("postgres");
        plan.CatalogRevision.Should().Be(CatalogRevision);
        plan.SchemaVersion.Should().Be(1);
        plan.Image.Should().Be(PostgresPinnedImage);
        plan.Service.Name.Should().Be("db");
        plan.Service.ContainerName.Should().Be("postgres");
        plan.Service.Ports.Should().ContainSingle()
            .Which.Should().Be(new TemplateInstallPortPlan(5432, "tcp"));
        plan.Service.Volumes.Should().ContainSingle().Which.Should().Be(
            new TemplateInstallVolumePlan("postgres-data", "/var/lib/postgresql/data"));
        plan.Parameters.Select(parameter => (parameter.Name, parameter.Type))
            .Should().Equal(("container_name", "string"), ("port", "port"), ("volume", "volume_name"));
        plan.Secrets.Should().ContainSingle().Which.Name.Should().Be("POSTGRES_PASSWORD");
        plan.Secrets[0].Label.Should().NotBeNullOrWhiteSpace();
        plan.Readiness.Kind.Should().Be("tcp");
        plan.Readiness.Port.Should().Be(5432);
    }

    [Fact]
    public void PostgresSeed_CarriesNoInsecureDefaultPasswordOrComposeText()
    {
        var postgres = SeedSnapshot().Entries.Single(entry => entry.Name == "Postgres");

        postgres.Compose.Should().BeEmpty();
        postgres.Image.Should().Be(PostgresPinnedImage);
        postgres.Install.Should().NotBeNull();
        postgres.Install!.Image.Should().Be(PostgresPinnedImage);

        var serialized = new SerializerBuilder()
            .WithNamingConvention(UnderscoredNamingConvention.Instance)
            .Build()
            .Serialize(postgres);

        serialized.Should().NotContain("POSTGRES_PASSWORD: postgres");
        serialized.Should().NotContain("password: postgres");
        serialized.Should().NotContain("environment:");
        postgres.Install.Secrets.Select(secret => secret.Name).Should().Equal("POSTGRES_PASSWORD");
    }

    private static TemplateCatalogSnapshot SeedSnapshot()
        => new(TemplateCatalog.FirstPartyCatalogId, CatalogRevision, TemplateCatalogSeed.Entries);
}
