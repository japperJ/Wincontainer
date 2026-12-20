using System.Collections.Concurrent;
using FluentAssertions;
using WinContainers.Core.Logging;

namespace WinContainers.Tests.Unit.Logging;

public sealed class LogSessionRegistryTests
{
    private static readonly LogSource ContainerSource = LogSource.Container("c1");

    [Fact]
    public void GetOrCreate_ReturnsTheSameSessionForTheSameSource()
    {
        using var registry = new LogSessionRegistry(new FakeLogStreamSource());

        var first = registry.GetOrCreate(ContainerSource);
        var second = registry.GetOrCreate(ContainerSource);

        second.Should().BeSameAs(first);
        first.Source.Should().Be(ContainerSource);
    }

    [Fact]
    public void GetOrCreate_ReturnsDifferentSessionsForDifferentSources()
    {
        using var registry = new LogSessionRegistry(new FakeLogStreamSource());

        registry.GetOrCreate(ContainerSource)
            .Should().NotBeSameAs(registry.GetOrCreate(LogSource.Output));
    }

    [Fact]
    public void TryGet_ReportsOnlySourcesWithASession()
    {
        using var registry = new LogSessionRegistry(new FakeLogStreamSource());

        registry.TryGet(ContainerSource, out _).Should().BeFalse();

        var session = registry.GetOrCreate(ContainerSource);

        registry.TryGet(ContainerSource, out var found).Should().BeTrue();
        found.Should().BeSameAs(session);
    }

    [Fact]
    public void Sessions_ListsEveryCreatedSession()
    {
        using var registry = new LogSessionRegistry(new FakeLogStreamSource());
        var container = registry.GetOrCreate(ContainerSource);
        var output = registry.GetOrCreate(LogSource.Output);

        registry.Sessions.Should().BeEquivalentTo([container, output]);
    }

    [Fact]
    public void Remove_DropsAndDisposesTheSession()
    {
        using var registry = new LogSessionRegistry(new FakeLogStreamSource());
        var session = registry.GetOrCreate(ContainerSource);

        registry.Remove(ContainerSource).Should().BeTrue();
        registry.Remove(ContainerSource).Should().BeFalse();

        registry.TryGet(ContainerSource, out _).Should().BeFalse();
        session.Status.State.Should().Be(LogConnectionState.Stopped);
        registry.GetOrCreate(ContainerSource).Should().NotBeSameAs(session);
    }

    [Fact]
    public void GetOrCreate_EvictsTheLeastRecentlyUsedUnsubscribedSession()
    {
        using var registry = new LogSessionRegistry(
            new FakeLogStreamSource(), new LogSessionOptions { MaxRetainedSessions = 2 });
        var sourceA = LogSource.Container("a");
        var sourceB = LogSource.Container("b");
        var sourceC = LogSource.Container("c");

        var a = registry.GetOrCreate(sourceA);
        var b = registry.GetOrCreate(sourceB);
        registry.GetOrCreate(sourceA).Should().BeSameAs(a);
        registry.GetOrCreate(sourceC);

        registry.TryGet(sourceA, out var keptA).Should().BeTrue();
        keptA.Should().BeSameAs(a);
        registry.TryGet(sourceB, out _).Should().BeFalse();
        registry.TryGet(sourceC, out _).Should().BeTrue();
        b.Status.State.Should().Be(LogConnectionState.Stopped);
    }

    [Fact]
    public void GetOrCreate_NeverEvictsAnActivelySubscribedSession()
    {
        using var registry = new LogSessionRegistry(
            new FakeLogStreamSource(), new LogSessionOptions { MaxRetainedSessions = 1 });
        var sourceA = LogSource.Container("a");
        var sourceB = LogSource.Container("b");

        var a = registry.GetOrCreate(sourceA);
        using var subscription = a.Subscribe();

        registry.GetOrCreate(sourceB);

        registry.TryGet(sourceA, out var keptA).Should().BeTrue();
        keptA.Should().BeSameAs(a);
        registry.TryGet(sourceB, out _).Should().BeTrue();
    }

    [Fact]
    public void GetOrCreate_IsSafeUnderConcurrency()
    {
        using var registry = new LogSessionRegistry(new FakeLogStreamSource());
        var sessions = new ConcurrentBag<LogSession>();

        Parallel.For(0, 200, _ => sessions.Add(registry.GetOrCreate(ContainerSource)));

        sessions.Distinct(ReferenceEqualityComparer.Instance).Should().ContainSingle();
    }
}
