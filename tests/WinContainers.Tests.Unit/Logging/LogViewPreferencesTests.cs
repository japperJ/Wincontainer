using System.Text.Json;
using FluentAssertions;
using WinContainers.Core.Logging;

namespace WinContainers.Tests.Unit.Logging;

/// <summary>
/// Guards the per-Log-Source view preferences that a Log Window persists through
/// AppSettingsService: stable keys, independent entries, and a JSON round trip.
/// </summary>
public sealed class LogViewPreferencesTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    [Fact]
    public void Store_KeysPreferencesByTheStableLogSourceKey()
    {
        var entries = new Dictionary<string, LogViewPreferences>();
        var store = new LogViewPreferencesStore(entries);

        store.SaveGeometry(
            LogSource.Container("abc"),
            new LogWindowGeometry { X = 10, Y = 20, Width = 800, Height = 500 });

        entries.Keys.Should().ContainSingle().Which.Should().Be("container:abc");
    }

    [Fact]
    public void Store_KeepsEachSourcesSettingsSeparate()
    {
        var store = new LogViewPreferencesStore(new Dictionary<string, LogViewPreferences>());
        var first = LogSource.Container("abc");
        var second = LogSource.Container("def");

        store.SaveGeometry(first, new LogWindowGeometry { X = 1, Y = 2, Width = 300, Height = 200 });
        store.SaveGeometry(second, new LogWindowGeometry { X = 100, Y = 200, Width = 1200, Height = 800 });

        store.GetGeometry(first)!.X.Should().Be(1);
        store.GetGeometry(first)!.Width.Should().Be(300);
        store.GetGeometry(second)!.X.Should().Be(100);
        store.GetGeometry(second)!.Width.Should().Be(1200);
    }

    [Fact]
    public void Store_ReturnsDefaultsForAnUnknownSource()
    {
        var store = new LogViewPreferencesStore(new Dictionary<string, LogViewPreferences>());

        store.Get(LogSource.Output).WordWrap.Should().BeTrue();
        store.Get(LogSource.Output).AlwaysOnTop.Should().BeFalse();
        store.GetGeometry(LogSource.Output).Should().BeNull();
    }

    [Fact]
    public void Store_ReadsWhatWasSavedForTheSameSourceOnly()
    {
        var store = new LogViewPreferencesStore(new Dictionary<string, LogViewPreferences>());
        store.SaveGeometry(LogSource.Output, new LogWindowGeometry { X = 4, Y = 5, Width = 640, Height = 480 });

        store.GetGeometry(LogSource.Output)!.Width.Should().Be(640);
        store.GetGeometry(LogSource.Container("abc")).Should().BeNull();
    }

    [Fact]
    public void Store_UpdatesAFlagWithoutLosingGeometry()
    {
        var store = new LogViewPreferencesStore(new Dictionary<string, LogViewPreferences>());
        var source = LogSource.Output;
        store.SaveGeometry(source, new LogWindowGeometry { X = 5, Y = 6, Width = 700, Height = 400 });

        store.SaveAlwaysOnTop(source, true);
        store.SaveWordWrap(source, false);

        store.GetGeometry(source).Should().NotBeNull();
        store.Get(source).AlwaysOnTop.Should().BeTrue();
        store.Get(source).WordWrap.Should().BeFalse();
    }

    [Fact]
    public void Preferences_RoundTripThroughJsonLikeAppSettingsDoes()
    {
        var original = new Dictionary<string, LogViewPreferences>
        {
            ["container:abc"] = new()
            {
                Geometry = new LogWindowGeometry
                {
                    X = 12, Y = 34, Width = 800, Height = 500, IsMaximized = true,
                },
                AlwaysOnTop = true,
                WordWrap = false,
                LevelFilter = "Warnings",
            },
            ["output"] = new()
            {
                Geometry = new LogWindowGeometry { X = 0, Y = 0, Width = 640, Height = 480 },
            },
        };

        var json = JsonSerializer.Serialize(original, JsonOptions);
        var restored = JsonSerializer.Deserialize<Dictionary<string, LogViewPreferences>>(json, JsonOptions);

        restored.Should().BeEquivalentTo(original);
        json.Should().Contain("\"container:abc\"");
        json.Should().Contain("\"alwaysOnTop\":true");
        json.Should().Contain("\"isMaximized\":true");
    }
}
