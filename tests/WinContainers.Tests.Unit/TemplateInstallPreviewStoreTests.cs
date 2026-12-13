using FluentAssertions;
using WinContainers.Service.Templates;

namespace WinContainers.Tests.Unit;

/// <summary>
/// Exercises the Install Preview store directly: identity, lifetime, revision binding and
/// single-use consumption. Ticket #169 consumes previews through <c>Consume</c>.
/// </summary>
public class TemplateInstallPreviewStoreTests
{
    private const string CatalogIdentity = "wincontainer.first-party.test";
    private const string CatalogRevision = "revision-test-1";
    private const string PinnedPostgresImage =
        "postgres:16@sha256:ce81150802644ddfac1db4da9e63be6f2a3818aa6ee98a7a28838aeea65dc37a";

    [Fact]
    public void Consume_ReturnsThePreviewOnceAndThenRefusesReuse()
    {
        var store = new TemplateInstallPreviewStore(new ManualTimeProvider(DateTimeOffset.Parse("2026-12-11T12:00:00+00:00")));
        var preview = store.Create(Draft());

        var first = store.Consume(preview.PreviewId, CatalogRevision);

        first.Status.Should().Be(TemplateInstallPreviewConsumeStatus.Consumed);
        first.Preview.Should().NotBeNull();
        first.Preview!.PreviewId.Should().Be(preview.PreviewId);

        var second = store.Consume(preview.PreviewId, CatalogRevision);
        second.Status.Should().Be(TemplateInstallPreviewConsumeStatus.NotFound);
        second.Preview.Should().BeNull();
    }

    [Fact]
    public void Consume_RefusesAnExpiredPreviewAndForgetsIt()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-12-11T12:00:00+00:00"));
        var store = new TemplateInstallPreviewStore(clock);
        var preview = store.Create(Draft());

        clock.Advance(TimeSpan.FromMinutes(10));

        store.Consume(preview.PreviewId, CatalogRevision).Status
            .Should().Be(TemplateInstallPreviewConsumeStatus.Expired);
        store.Consume(preview.PreviewId, CatalogRevision).Status
            .Should().Be(TemplateInstallPreviewConsumeStatus.NotFound);
    }

    [Fact]
    public void Consume_AcceptsAPreviewJustBeforeItsLifetimeEnds()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-12-11T12:00:00+00:00"));
        var store = new TemplateInstallPreviewStore(clock);
        var preview = store.Create(Draft());

        clock.Advance(TemplateInstallPreviewStore.PreviewLifetime - TimeSpan.FromSeconds(1));

        store.Consume(preview.PreviewId, CatalogRevision).Status
            .Should().Be(TemplateInstallPreviewConsumeStatus.Consumed);
    }

    [Fact]
    public void Consume_InvalidatesThePreviewWhenTheCatalogRevisionDrifts()
    {
        var store = new TemplateInstallPreviewStore(new ManualTimeProvider(DateTimeOffset.Parse("2026-12-11T12:00:00+00:00")));
        var preview = store.Create(Draft());

        store.Consume(preview.PreviewId, "revision-test-2").Status
            .Should().Be(TemplateInstallPreviewConsumeStatus.CatalogRevisionChanged);
        store.Consume(preview.PreviewId, CatalogRevision).Status
            .Should().Be(TemplateInstallPreviewConsumeStatus.NotFound);
    }

    [Fact]
    public void Create_ForgetsPreviewsThatExpiredWithoutEverBeingConsumed()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-12-11T12:00:00+00:00"));
        var store = new TemplateInstallPreviewStore(clock);
        var abandoned = store.Create(Draft());

        clock.Advance(TemplateInstallPreviewStore.PreviewLifetime + TimeSpan.FromMinutes(1));
        var live = store.Create(Draft());

        // Consume reports Expired for an abandoned preview it still holds, so NotFound is the
        // signal that the store had already swept it.
        store.Consume(abandoned.PreviewId, CatalogRevision).Status
            .Should().Be(TemplateInstallPreviewConsumeStatus.NotFound);
        store.Consume(live.PreviewId, CatalogRevision).Status
            .Should().Be(TemplateInstallPreviewConsumeStatus.Consumed);
    }

    [Fact]
    public void Consume_ReportsAnUnknownIdAsNotFound()
    {
        var store = new TemplateInstallPreviewStore(new ManualTimeProvider(DateTimeOffset.Parse("2026-12-11T12:00:00+00:00")));

        store.Consume("not-a-preview", CatalogRevision).Status
            .Should().Be(TemplateInstallPreviewConsumeStatus.NotFound);
    }

    [Fact]
    public void Create_IssuesAnUnguessableDistinctIdForEveryPreview()
    {
        var store = new TemplateInstallPreviewStore(new ManualTimeProvider(DateTimeOffset.Parse("2026-12-11T12:00:00+00:00")));

        var first = store.Create(Draft());
        var second = store.Create(Draft());

        first.PreviewId.Should().NotBe(second.PreviewId);
        first.PreviewId.Length.Should().BeGreaterThanOrEqualTo(43);
        first.PreviewId.Should().MatchRegex("^[A-Za-z0-9_-]+$");
    }

    private static TemplateInstallPreviewRequest Draft() => new(
        TemplateId: "postgres",
        Catalog: new TemplateInstallPreviewCatalog(CatalogIdentity, CatalogRevision),
        SchemaVersion: 1,
        Image: PinnedPostgresImage,
        Service: new TemplateInstallPreviewService(
            "db",
            "postgres",
            [new TemplateInstallPreviewPort(5432, "tcp", 5432)],
            [new TemplateInstallPreviewVolume("postgres-data", "/var/lib/postgresql/data")]),
        Parameters: [new TemplateInstallPreviewParameter("container_name", "Container name", "string", "container_name", "postgres")],
        Secrets: [new TemplateInstallPreviewSecret("POSTGRES_PASSWORD", "PostgreSQL superuser password")],
        Readiness: new TemplateInstallPreviewReadiness("tcp", 5432, null, null),
        Warnings: []);

    private sealed class ManualTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta) => _now += delta;
    }
}
