using FluentAssertions;
using WinContainers.Core;
using WinContainers.Core.Compose;
using WinContainers.Runtime.Compose;
using WinContainers.Runtime.Models;

namespace WinContainers.Tests.Unit.Compose;

/// <summary>
/// Drives the shared reconciliation planner directly through its public plan contract.
/// Expected classifications come from the lifecycle rules, not from planner internals.
/// </summary>
public sealed class ComposeReconciliationPlannerTests
{
    private const string Project = "demo";
    private static readonly DateTimeOffset AppliedAt = DateTimeOffset.Parse("2026-12-24T12:00:00+00:00");

    [Fact]
    public void Build_Up_ClassifiesKeepStartRecreateCreateAndOrphanRemove()
    {
        var web = Service("web");
        var worker = Service("worker");
        var cacheOld = Service("cache", envValue: "old");
        var cacheNew = Service("cache", envValue: "new");
        var api = Service("api");
        var missing = Service("db");
        var orphan = Service("legacy");

        var desired = Desired(web, worker, cacheNew, api, missing);
        var applied = Applied(
            Snapshot(web),
            Snapshot(worker),
            Snapshot(cacheOld),
            Snapshot(api, imageIdentity: "sha256:old"),
            Snapshot(orphan));

        var context = new ComposePlanContext
        {
            Operation = ComposeOperation.Up,
            Desired = desired,
            Applied = applied,
            Containers =
            [
                Container(web, "Up 2 minutes"),
                Container(worker, "Exited (0) 1 minute ago"),
                Container(cacheNew, "Up 2 minutes"),
                Container(api, "Up 2 minutes"),
                Container(orphan, "Up 5 minutes")
            ],
            ImageIdentities = new Dictionary<string, ImageIdentityEvidence>(StringComparer.Ordinal)
            {
                ["web"] = Identity(web, "sha256:web"),
                ["worker"] = Identity(worker, "sha256:worker"),
                ["cache"] = Identity(cacheNew, "sha256:cache"),
                ["api"] = Identity(api, "sha256:api-new")
            }
        };

        var plan = ComposeReconciliationPlanner.Build(context);

        plan.CanApply.Should().BeTrue();
        plan.Entries.Should().HaveCount(6);
        Entry(plan, "web").Action.Should().Be(ComposeServiceAction.Keep);
        Entry(plan, "worker").Action.Should().Be(ComposeServiceAction.Start);
        Entry(plan, "cache").Action.Should().Be(ComposeServiceAction.Recreate);
        Entry(plan, "api").Action.Should().Be(ComposeServiceAction.Recreate);
        Entry(plan, "db").Action.Should().Be(ComposeServiceAction.Create);
        Entry(plan, "legacy").Action.Should().Be(ComposeServiceAction.Remove);
    }

    [Fact]
    public void Build_Up_KeepsRunningServiceWhenRuntimeImageIsUnknown()
    {
        var web = Service("web");
        var applied = Applied(Snapshot(web));
        var existing = new ContainerCardData
        {
            Id = "id-web",
            Name = "demo-web",
            Status = "Up 2 minutes",
            Image = "(unknown)",
            Labels = ComposeLabels.ForContainer(Project, "web", "previous-project-hash")
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal)
        };

        var plan = ComposeReconciliationPlanner.Build(new ComposePlanContext
        {
            Operation = ComposeOperation.Up,
            Desired = Desired(web),
            Applied = applied,
            Containers = [existing]
        });

        Entry(plan, "web").Action.Should().Be(ComposeServiceAction.Keep);
        plan.CanApply.Should().BeTrue();
    }

    [Fact]
    public void Build_Up_RecreatesWhenOnlyImageReferenceChanges()
    {
        var oldService = Service("web", image: "nginx:alpine");
        var newService = Service("web", image: "nginx:1.27");
        var desired = Desired(newService);
        var applied = Applied(Snapshot(oldService));
        var existing = Container(oldService, "Up 2 minutes");

        var plan = ComposeReconciliationPlanner.Build(new ComposePlanContext
        {
            Operation = ComposeOperation.Up,
            Desired = desired,
            Applied = applied,
            Containers = [existing],
            ImageIdentities = new Dictionary<string, ImageIdentityEvidence>(StringComparer.Ordinal)
            {
                ["web"] = Identity(newService, "sha256:web")
            }
        });

        Entry(plan, "web").Action.Should().Be(ComposeServiceAction.Recreate);
        plan.CanApply.Should().BeTrue();
    }

    [Fact]
    public void Build_Up_BlocksServiceWithBlockedReviewRow()
    {
        var web = Service("web");
        var desired = Desired(web) with
        {
            ReviewRows =
            [
                new ComposeReviewRow("web", "build", ComposeReviewOutcome.Blocked, "Dockerfile builds are not supported yet.")
            ]
        };

        var plan = ComposeReconciliationPlanner.Build(new ComposePlanContext
        {
            Operation = ComposeOperation.Up,
            Desired = desired,
            Containers = [Container(web, "Up 2 minutes")]
        });

        Entry(plan, "web").Action.Should().Be(ComposeServiceAction.Blocked);
        plan.CanApply.Should().BeFalse();
        plan.PreflightIssues.Should().Contain(issue => issue.Code == ComposeReconciliationPlanner.BlockedConfigurationCode);
    }

    [Fact]
    public void Build_Up_BlocksContainerNameCollisionWithUnownedContainer()
    {
        var web = Service("web", containerName: "shared-web");
        var desired = Desired(web);
        var unowned = new ContainerCardData
        {
            Id = "foreign-id",
            Name = "shared-web",
            Status = "Up 10 minutes",
            Labels = new Dictionary<string, string>(StringComparer.Ordinal)
        };

        var plan = ComposeReconciliationPlanner.Build(new ComposePlanContext
        {
            Operation = ComposeOperation.Up,
            Desired = desired,
            Containers = [unowned]
        });

        Entry(plan, "web").Action.Should().Be(ComposeServiceAction.Blocked);
        plan.CanApply.Should().BeFalse();
        plan.PreflightIssues.Should().Contain(issue =>
            issue.Code == ComposeReconciliationPlanner.ContainerNameConflictCode && issue.Service == "web");
    }

    [Fact]
    public void Build_Up_RejectsPlanAboveInstanceCapAndAcceptsExactlyCap()
    {
        var overCap = Enumerable.Range(0, ComposeReconciliationPlanner.MaxPlanEntries + 1)
            .Select(index => Service($"svc{index:D4}"))
            .ToArray();
        var rejected = ComposeReconciliationPlanner.Build(new ComposePlanContext
        {
            Operation = ComposeOperation.Up,
            Desired = Desired(overCap)
        });

        rejected.CanApply.Should().BeFalse();
        rejected.Entries.Should().BeEmpty();
        rejected.PreflightIssues.Should().ContainSingle(issue =>
            issue.Code == ComposeReconciliationPlanner.InstanceLimitExceededCode);

        var atCap = Enumerable.Range(0, ComposeReconciliationPlanner.MaxPlanEntries)
            .Select(index => Service($"svc{index:D4}"))
            .ToArray();
        var accepted = ComposeReconciliationPlanner.Build(new ComposePlanContext
        {
            Operation = ComposeOperation.Up,
            Desired = Desired(atCap)
        });

        accepted.CanApply.Should().BeTrue();
        accepted.Entries.Should().HaveCount(ComposeReconciliationPlanner.MaxPlanEntries);
    }

    [Fact]
    public void Build_Restart_UsesAppliedSnapshotAndIgnoresPendingDesiredEditsAndBlockers()
    {
        var appliedService = Service("web", image: "nginx:alpine", envValue: "old");
        var pendingService = Service("web", image: "nginx:1.27", envValue: "new");
        var desired = Desired(pendingService) with
        {
            ReviewRows =
            [
                new ComposeReviewRow("web", "build", ComposeReviewOutcome.Blocked, "Dockerfile builds are not supported yet.")
            ]
        };
        var applied = Applied(Snapshot(appliedService, imageIdentity: "sha256:old"));
        var existing = Container(appliedService, "Up 2 minutes");

        var plan = ComposeReconciliationPlanner.Build(new ComposePlanContext
        {
            Operation = ComposeOperation.Restart,
            Desired = desired,
            Applied = applied,
            Containers = [existing],
            ImageIdentities = new Dictionary<string, ImageIdentityEvidence>(StringComparer.Ordinal)
            {
                ["web"] = Identity(pendingService, "sha256:new")
            }
        });

        plan.CanApply.Should().BeTrue();
        var entry = Entry(plan, "web");
        entry.Action.Should().Be(ComposeServiceAction.Restart);
        entry.ContainerId.Should().Be("id-web");
        entry.Image.Should().Be("nginx:alpine");
    }

    [Fact]
    public void Build_DownAndStop_ClassifyCleanupEvenWhenDesiredConfigurationIsBlocked()
    {
        var web = Service("web");
        var desired = Desired(web) with
        {
            ReviewRows =
            [
                new ComposeReviewRow("web", "build", ComposeReviewOutcome.Blocked, "Dockerfile builds are not supported yet.")
            ]
        };
        var container = Container(web, "Up 2 minutes");

        var down = ComposeReconciliationPlanner.Build(new ComposePlanContext
        {
            Operation = ComposeOperation.Down,
            Desired = desired,
            Containers = [container]
        });
        var stop = ComposeReconciliationPlanner.Build(new ComposePlanContext
        {
            Operation = ComposeOperation.Stop,
            Desired = desired,
            Containers = [container]
        });

        down.CanApply.Should().BeTrue();
        Entry(down, "web").Action.Should().Be(ComposeServiceAction.Remove);
        stop.CanApply.Should().BeTrue();
        Entry(stop, "web").Action.Should().Be(ComposeServiceAction.Stop);
    }

    [Fact]
    public void Build_Stop_KeepsAlreadyStoppedContainer()
    {
        var web = Service("web");
        var plan = ComposeReconciliationPlanner.Build(new ComposePlanContext
        {
            Operation = ComposeOperation.Stop,
            Desired = Desired(web),
            Containers = [Container(web, "Exited (0) 1 minute ago")]
        });

        plan.CanApply.Should().BeTrue();
        Entry(plan, "web").Action.Should().Be(ComposeServiceAction.Keep);
    }

    private static ComposePlanEntry Entry(ComposeReconciliationPlan plan, string service) =>
        plan.Entries.Single(entry => entry.Service == service);

    private static ComposeServiceConfig Service(
        string name,
        string image = "nginx:alpine",
        string? containerName = null,
        string envValue = "hello") => new()
        {
            Name = name,
            Image = image,
            ContainerName = containerName ?? $"demo-{name}",
            Environment = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["GREETING"] = envValue
            }
        };

    private static ComposeDesiredConfiguration Desired(params ComposeServiceConfig[] services)
    {
        var desired = new ComposeDesiredConfiguration
        {
            ProjectName = Project,
            Services = services.ToDictionary(service => service.Name, StringComparer.Ordinal),
            ConfigHash = string.Empty
        };
        return desired with { ConfigHash = ComposeConfigurationHasher.Compute(desired) };
    }

    private static ComposeAppliedSnapshot Applied(params ComposeAppliedServiceSnapshot[] services) => new()
    {
        ConfigHash = "previous-project-hash",
        Services = services.ToDictionary(service => service.Service, StringComparer.Ordinal),
        AppliedAt = AppliedAt
    };

    private static ComposeAppliedServiceSnapshot Snapshot(
        ComposeServiceConfig service,
        string? imageIdentity = null,
        string? fingerprint = null) => new(
            service.Name,
            "previous-project-hash",
            service.Image,
            $"id-{service.Name}",
            service.ContainerName,
            AppliedAt)
        {
            Fingerprint = fingerprint ?? ComposeConfigurationHasher.ComputeService(service, Desired(service)),
            ImageIdentity = imageIdentity
        };

    private static ContainerCardData Container(ComposeServiceConfig service, string status) => new()
    {
        Id = $"id-{service.Name}",
        Name = service.ContainerName ?? $"demo-{service.Name}",
        Status = status,
        Image = service.Image,
        Labels = ComposeLabels.ForContainer(Project, service.Name, "previous-project-hash")
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal)
    };

    private static ImageIdentityEvidence Identity(ComposeServiceConfig service, string id) =>
        new(service.Image, ImageId: id);
}
