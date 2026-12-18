using System.Text.Json;

namespace WinContainers.Tests.Ui;

public sealed class AppLaunchTests : IClassFixture<WinAppDriverFixture>
{
    private readonly WinAppDriverFixture _fixture;

    public AppLaunchTests(WinAppDriverFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public void App_Launches_And_Navigation_Is_Visible()
    {
        var navId = _fixture.Session.FindElementByAccessibilityId("RootNavigation");
        Assert.NotNull(navId);
    }

    [Fact]
    public void Navigate_To_Terminal_Tab()
    {
        GoToTerminalTab();

        var treeViewId = _fixture.Session.FindElementByName("CommandTree");
        Assert.NotNull(treeViewId);
    }

    [Fact]
    public void List_Containers_Shows_Command_Output()
    {
        GoToTerminalTab();

        var listContainers = _fixture.Session.WaitForElementByName("List Containers", 5000);
        Assert.NotNull(listContainers);
        _fixture.Session.Click(listContainers);

        var runBtn = _fixture.Session.WaitForElementByName("RunButton", 60000);
        Assert.NotNull(runBtn);
        _fixture.Session.Click(runBtn);

        var outputText = _fixture.Session.WaitForElementByName("OutputText", 60000);
        Assert.NotNull(outputText);

        var output = _fixture.Session.GetText(outputText);
        Assert.False(string.IsNullOrEmpty(output));

        var containerNames = ParseContainerNames(output);
        if (containerNames.Count == 0)
        {
            Assert.True(
                IsEmptyContainerOutput(output),
                $"Expected an empty container list output. Raw output (first 500):\n{output[..Math.Min(output.Length, 500)]}");
            Console.Error.WriteLine("WSLC session has no containers; empty list output verified.");
            return;
        }

        Console.Error.WriteLine($"Containers: {string.Join(", ", containerNames)}");
    }

    private static bool IsEmptyContainerOutput(string output)
    {
        var trimmed = output.Trim();
        if (trimmed == "(completed)")
        {
            return true;
        }

        try
        {
            using var document = JsonDocument.Parse(trimmed);
            return document.RootElement.ValueKind == JsonValueKind.Array &&
                   document.RootElement.GetArrayLength() == 0;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static List<string> ParseContainerNames(string output)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(output)) return result;

        var trimmedOutput = output.Trim();
        if (trimmedOutput.StartsWith('{') || trimmedOutput.StartsWith('['))
        {
            if (TryParseJsonContainerNames(trimmedOutput, result))
            {
                return result;
            }

            foreach (var line in trimmedOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                if (TryParseJsonContainerNames(line.Trim(), result))
                {
                    continue;
                }
            }

            if (result.Count > 0)
            {
                return result;
            }
        }

        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = line.Trim();
            if (string.IsNullOrWhiteSpace(trimmed)) continue;

            // Skip the header line
            if (trimmed.StartsWith("CONTAINER ID", StringComparison.OrdinalIgnoreCase)) continue;

            // Split on 2+ spaces, last field is the container name
            var parts = trimmed.Split(new[] { "  ", "\t" }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                var name = parts[^1].Trim(); // Last element
                if (!string.IsNullOrWhiteSpace(name) && name != "NAMES")
                    result.Add(name);
            }
        }
        return result;
    }

    private static bool TryParseJsonContainerNames(string json, List<string> result)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in root.EnumerateArray())
                {
                    AddContainerName(item, result);
                }
                return true;
            }

            if (root.ValueKind == JsonValueKind.Object)
            {
                AddContainerName(root, result);
                return true;
            }
        }
        catch (JsonException)
        {
        }

        return false;
    }

    private static void AddContainerName(JsonElement item, List<string> result)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        foreach (var property in item.EnumerateObject())
        {
            if ((string.Equals(property.Name, "Names", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(property.Name, "Name", StringComparison.OrdinalIgnoreCase)) &&
                property.Value.ValueKind == JsonValueKind.String)
            {
                var name = property.Value.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(name))
                {
                    result.Add(name);
                }
                return;
            }
        }
    }

    private void GoToTerminalTab()
    {
        var terminalName = _fixture.Session.WaitForElementByAccessibilityId("TerminalNavItem", 3000);
        Assert.NotNull(terminalName);
        _fixture.Session.Click(terminalName);
        var header = _fixture.Session.WaitForElementByName("Commands", 8000);
        Assert.NotNull(header);
    }
}

public sealed class WinAppDriverFixture : IDisposable
{
    public WinAppDriverSession Session { get; }

    public WinAppDriverFixture()
    {
        var path = AppExePath;
        Console.Error.WriteLine($"AppExePath = {path}");
        Console.Error.WriteLine($"Exists = {File.Exists(path)}");
        Session = new WinAppDriverSession(path);
    }

    public void Dispose()
    {
        Session?.Dispose();
    }

    private static string AppExePath =>
        Path.GetFullPath(
            Path.Combine(
                AppContext.BaseDirectory,
                "..", "..", "..", "..", "..",
                "publish", "WinContainers", "WinContainers.App.exe"));
}
