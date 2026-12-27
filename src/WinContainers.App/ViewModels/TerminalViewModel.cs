using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using WinContainers.Core;
using WinContainers.Core.Models;
using WinContainers.Runtime;
using WinContainers.Runtime.Models;
using WinContainers_App.Services;
using ServiceLogLevel = WinContainers_App.Services.LogLevel;

namespace WinContainers_App.ViewModels;

public sealed class CommandParamValue : ObservableObject
{
    private string? _value;
    public string? Value
    {
        get => _value;
        set => SetProperty(ref _value, value);
    }

    public string Name { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public CommandParamType Type { get; set; }
    public bool Required { get; set; } = true;
    public ObservableCollection<string> Options { get; set; } = new();

    public bool IsDropdown => Type != CommandParamType.Text;
    public bool IsTextbox => Type == CommandParamType.Text;
}

public partial class TerminalViewModel : ViewModelBase
{

    #region Constructor and Fields

    private readonly IOutputService _output;
    private readonly IWslcServiceClient _serviceClient;

    #endregion

    #region Observable Properties

    public ObservableCollection<TerminalCategory> Categories { get; } = new();
    public ObservableCollection<CommandParamValue> ParameterValues { get; } = new();
    public ObservableCollection<TerminalHistoryEntry> History { get; } = new();

    private TerminalCommand? _selectedCommand;
    public TerminalCommand? SelectedCommand
    {
        get => _selectedCommand;
        set
        {
            if (SetProperty(ref _selectedCommand, value))
            {
                OnCommandChanged();
                OnPropertyChanged(nameof(HasSelectedCommand));
            }
        }
    }

    public bool HasSelectedCommand => _selectedCommand is not null;

    private bool _isRunning;
    public bool IsRunning
    {
        get => _isRunning;
        set => SetProperty(ref _isRunning, value);
    }

    private string? _outputText;
    public string? OutputText
    {
        get => _outputText;
        set
        {
            if (SetProperty(ref _outputText, value))
                OnPropertyChanged(nameof(HasOutput));
        }
    }

    public bool HasOutput => !string.IsNullOrWhiteSpace(_outputText);

    private string? _commandPreview;
    public string? CommandPreview
    {
        get => _commandPreview;
        set
        {
            if (SetProperty(ref _commandPreview, value))
                OnPropertyChanged(nameof(HasCommandPreview));
        }
    }

    public bool HasCommandPreview => !string.IsNullOrWhiteSpace(_commandPreview);

    private string? _wslcCommandPreview;
    public string? WslcCommandPreview
    {
        get => _wslcCommandPreview;
        set
        {
            if (SetProperty(ref _wslcCommandPreview, value))
                OnPropertyChanged(nameof(HasWslcCommandPreview));
        }
    }

    public bool HasWslcCommandPreview => !string.IsNullOrWhiteSpace(_wslcCommandPreview);

    #endregion

    #region Command Management

    private sealed record CommandParameterMetadata(
        string Name,
        string DisplayName,
        CommandParamType Type,
        bool Required = true);

    private sealed record TerminalCommandMetadata(
        string Name,
        string DisplayName,
        string Category,
        string Description,
        string ApiTemplate,
        CommandParameterMetadata[] Parameters,
        Func<IReadOnlyDictionary<string, string>, IReadOnlyList<string>?> BuildWslcArgs,
        Func<IReadOnlyDictionary<string, string>, Task<string>> ExecuteAsync);

    private readonly TerminalCommandMetadata[] CommandDefinitions;

    private readonly IReadOnlyDictionary<string, TerminalCommandMetadata> CommandDefinitionsByName;

    public TerminalViewModel(IOutputService output, IWslcServiceClient serviceClient)
    {
        _output = output;
        _serviceClient = serviceClient;

        CommandDefinitions =
        [
            new(
                Name: "Get-Health",
                DisplayName: "Check Health",
                Category: "System",
                Description: "Check if WSLC service is healthy",
                ApiTemplate: "GET /api/health",
                Parameters: [],
                BuildWslcArgs: _ => WslcCommands.Version(),
                ExecuteAsync: async _ => await _serviceClient.IsHealthyAsync() ? "Healthy" : "Unhealthy"),
            new(
                Name: "Get-Version",
                DisplayName: "Get Version",
                Category: "System",
                Description: "Show WSLC runtime version",
                ApiTemplate: "GET /api/runtime/version",
                Parameters: [],
                BuildWslcArgs: _ => WslcCommands.Version(),
                ExecuteAsync: async _ => await _serviceClient.GetVersionAsync()),
            new(
                Name: "Get-Container",
                DisplayName: "List Containers",
                Category: "Containers",
                Description: "List all containers",
                ApiTemplate: "GET /api/containers",
                Parameters: [new("Format", "Output Format", CommandParamType.Format, Required: false)],
                BuildWslcArgs: _ => WslcCommands.ContainerPs(),
                ExecuteAsync: async p => FormatContainerList(await _serviceClient.GetContainersAsync(), GetParam(p, "Format", "default"))),
            new(
                Name: "Get-Stats",
                DisplayName: "Container Stats",
                Category: "Containers",
                Description: "Show CPU and memory stats (runtime-wide; WSLC does not expose per-container stats)",
                ApiTemplate: "GET /api/containers",
                Parameters: [new("Format", "Output Format", CommandParamType.Format, Required: false)],
                BuildWslcArgs: _ => null,
                ExecuteAsync: ExecuteStatsAsync),
            new(
                Name: "Start-Container",
                DisplayName: "Start Container",
                Category: "Containers",
                Description: "Start a stopped container",
                ApiTemplate: "POST /api/containers/{Id}/start",
                Parameters: [new("Id", "Container", CommandParamType.ContainerId)],
                BuildWslcArgs: p => WslcCommands.ContainerStart(GetParam(p, "Id", "<id>")),
                ExecuteAsync: async p => await _serviceClient.StartContainerAsync(GetParam(p, "Id"))),
            new(
                Name: "Stop-Container",
                DisplayName: "Stop Container",
                Category: "Containers",
                Description: "Stop a running container",
                ApiTemplate: "POST /api/containers/{Id}/stop",
                Parameters: [new("Id", "Container", CommandParamType.ContainerId)],
                BuildWslcArgs: p => WslcCommands.ContainerStop(GetParam(p, "Id", "<id>")),
                ExecuteAsync: async p => await _serviceClient.StopContainerAsync(GetParam(p, "Id"))),
            new(
                Name: "Remove-Container",
                DisplayName: "Remove Container",
                Category: "Containers",
                Description: "Delete a container",
                ApiTemplate: "DELETE /api/containers/{Id}",
                Parameters: [new("Id", "Container", CommandParamType.ContainerId)],
                BuildWslcArgs: p => WslcCommands.ContainerRemove(GetParam(p, "Id", "<id>")),
                ExecuteAsync: async p => await _serviceClient.RemoveContainerAsync(GetParam(p, "Id"))),
            new(
                Name: "Get-ContainerLogs",
                DisplayName: "Container Logs",
                Category: "Containers",
                Description: "Show container logs",
                ApiTemplate: "GET /api/containers/{Id}/logs",
                Parameters:
                [
                    new("Id", "Container", CommandParamType.ContainerId),
                    new("Tail", "Tail Lines", CommandParamType.Text, Required: false)
                ],
                BuildWslcArgs: p => WslcCommands.ContainerLogs(GetParam(p, "Id", "<id>"), GetTailLines(p, 500)),
                ExecuteAsync: async p => await _serviceClient.GetContainerLogsAsync(GetParam(p, "Id"), GetTailLines(p, 500))),
            new(
                Name: "Get-Image",
                DisplayName: "List Images",
                Category: "Images",
                Description: "List pulled images",
                ApiTemplate: "GET /api/images",
                Parameters: [],
                BuildWslcArgs: _ => WslcCommands.ImageLs(),
                ExecuteAsync: async _ => await _serviceClient.GetImagesAsync()),
            new(
                Name: "Pull-Image",
                DisplayName: "Pull Image",
                Category: "Images",
                Description: "Download an image from a registry",
                ApiTemplate: "POST /api/images/pull",
                Parameters: [new("Image", "Image", CommandParamType.ImageName)],
                BuildWslcArgs: p => WslcCommands.ImagePull(GetParam(p, "Image", "<image>")),
                ExecuteAsync: async p => await _serviceClient.PullImageAsync(GetParam(p, "Image"))),
            new(
                Name: "Remove-Image",
                DisplayName: "Remove Image",
                Category: "Images",
                Description: "Delete an image from local storage",
                ApiTemplate: "DELETE /api/images/{Id}",
                Parameters: [new("Id", "Container", CommandParamType.ContainerId)],
                BuildWslcArgs: p => WslcCommands.ImageRemove(GetParam(p, "Id", "<id>")),
                ExecuteAsync: async p => await _serviceClient.RemoveImageAsync(GetParam(p, "Id"))),
            new(
                Name: "Get-Volumes",
                DisplayName: "List Volumes",
                Category: "Volumes",
                Description: "List all volumes",
                ApiTemplate: "GET /api/volumes",
                Parameters: [],
                BuildWslcArgs: _ => WslcCommands.VolumeLs(),
                ExecuteAsync: async _ => await _serviceClient.GetVolumesAsync()),
            new(
                Name: "Create-Volume",
                DisplayName: "Create Volume",
                Category: "Volumes",
                Description: "Create a new volume",
                ApiTemplate: "POST /api/volumes",
                Parameters: [new("Name", "Name", CommandParamType.Text)],
                BuildWslcArgs: p => WslcCommands.VolumeCreate(GetParam(p, "Name", "<name>")),
                ExecuteAsync: async p => await _serviceClient.CreateVolumeAsync(GetParam(p, "Name"))),
            new(
                Name: "Remove-Volume",
                DisplayName: "Remove Volume",
                Category: "Volumes",
                Description: "Delete a volume",
                ApiTemplate: "DELETE /api/volumes/{Name}",
                Parameters: [new("Name", "Name", CommandParamType.Text)],
                BuildWslcArgs: p => WslcCommands.VolumeRemove(GetParam(p, "Name", "<name>")),
                ExecuteAsync: async p => await _serviceClient.RemoveVolumeAsync(GetParam(p, "Name"))),
            new(
                Name: "Get-Networks",
                DisplayName: "List Networks",
                Category: "Networks",
                Description: "List all networks",
                ApiTemplate: "GET /api/networks",
                Parameters: [],
                BuildWslcArgs: _ => WslcCommands.NetworkLs(),
                ExecuteAsync: async _ => await _serviceClient.GetNetworksAsync()),
            new(
                Name: "Create-Network",
                DisplayName: "Create Network",
                Category: "Networks",
                Description: "Create a new network",
                ApiTemplate: "POST /api/networks",
                Parameters: [new("Name", "Name", CommandParamType.Text)],
                BuildWslcArgs: p => WslcCommands.NetworkCreate(GetParam(p, "Name", "<name>")),
                ExecuteAsync: async p => await _serviceClient.CreateNetworkAsync(GetParam(p, "Name"))),
            new(
                Name: "Remove-Network",
                DisplayName: "Remove Network",
                Category: "Networks",
                Description: "Delete a network",
                ApiTemplate: "DELETE /api/networks/{Name}",
                Parameters: [new("Name", "Name", CommandParamType.Text)],
                BuildWslcArgs: p => WslcCommands.NetworkRemove(GetParam(p, "Name", "<name>")),
                ExecuteAsync: async p => await _serviceClient.RemoveNetworkAsync(GetParam(p, "Name")))
        ];

        CommandDefinitionsByName = CommandDefinitions.ToDictionary(cmd => cmd.Name, StringComparer.Ordinal);
        BuildCommandList();
    }

    private void BuildCommandPreview()
    {
        if (SelectedCommand is null || !CommandDefinitionsByName.TryGetValue(SelectedCommand.Name, out var commandDef))
        {
            CommandPreview = null;
            WslcCommandPreview = null;
            return;
        }

        var parameters = new Dictionary<string, string>();
        foreach (var pv in ParameterValues)
        {
            if (!string.IsNullOrWhiteSpace(pv.Value))
                parameters[pv.Name] = pv.Value;
        }

        var parametersByName = ParameterValues.ToDictionary(p => p.Name, StringComparer.Ordinal);
        var result = ParamRegex.Replace(commandDef.ApiTemplate, match =>
        {
            var parameterName = match.Groups[1].Value;
            if (parameters.TryGetValue(parameterName, out var value))
                return value;

            return parametersByName.TryGetValue(parameterName, out var parameter) && parameter.Required
                ? $"<{parameter.DisplayName}>"
                : string.Empty;
        });

        CommandPreview = result;
        WslcCommandPreview = BuildWslcCommandPreview(commandDef, parameters);
    }

    private static string? BuildWslcCommandPreview(TerminalCommandMetadata commandDef, IReadOnlyDictionary<string, string> parameters)
    {
        var args = commandDef.BuildWslcArgs(parameters);

        return args is null ? null : $"wslc {WslcCommands.FormatCommandLine(args)}";
    }

    public async Task InitializeAsync()
    {
        await RefreshDropdownOptionsAsync();
    }

    private async Task RefreshDropdownOptionsAsync()
    {
        var containerIds = await FetchContainerIdsAsync();
        var imageNames = await FetchImageNamesAsync();

        foreach (var param in ParameterValues)
        {
            if (param.Type == CommandParamType.ContainerId)
            {
                param.Options.Clear();
                foreach (var id in containerIds)
                    param.Options.Add(id);
            }
            else if (param.Type == CommandParamType.ImageName)
            {
                param.Options.Clear();
                foreach (var img in imageNames)
                    param.Options.Add(img);
            }
            else if (param.Type == CommandParamType.RestartPolicy)
            {
                param.Options.Clear();
                param.Options.Add("no");
                param.Options.Add("always");
                param.Options.Add("unless-stopped");
            }
            else if (param.Type == CommandParamType.Format)
            {
                param.Options.Clear();
                param.Options.Add("default");
                param.Options.Add("table");
                param.Options.Add("json");
                param.Options.Add("csv");
            }
        }
    }

    private void OnCommandChanged()
    {
        ParameterValues.Clear();
        OutputText = null;
        CommandPreview = null;
        WslcCommandPreview = null;

        if (SelectedCommand is null) return;

        foreach (var def in SelectedCommand.Parameters)
        {
            var pv = new CommandParamValue
            {
                Name = def.Name,
                DisplayName = def.DisplayName,
                Type = def.Type,
                Required = def.Required
            };
            pv.PropertyChanged += (_, _) => BuildCommandPreview();
            ParameterValues.Add(pv);
        }

        BuildCommandPreview();
    }

    #endregion

    #region History

    private bool _historyLoaded;
    private const string HistoryFile = "terminal-history.json";

    private static string? GetHistoryPath()
    {
        try
        {
            return System.IO.Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, HistoryFile);
        }
        catch
        {
            var fallback = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WinContainers", "terminal-history.json");
            var dir = System.IO.Path.GetDirectoryName(fallback);
            if (!string.IsNullOrEmpty(dir) && !System.IO.Directory.Exists(dir))
                System.IO.Directory.CreateDirectory(dir);
            return fallback;
        }
    }

    public void LoadHistory()
    {
        if (_historyLoaded) return;
        _historyLoaded = true;

        try
        {
            var path = GetHistoryPath();
            if (path is null) return;
            if (!System.IO.File.Exists(path)) return;
            var json = System.IO.File.ReadAllText(path);
            var entries = JsonSerializer.Deserialize<List<TerminalHistoryEntry>>(json);
            if (entries is null) return;
            History.Clear();
            foreach (var e in entries)
                History.Add(e);
        }
        catch (Exception ex) { _output.Write($"LoadHistory failed: {ex.Message}", ServiceLogLevel.Warning); }
    }

    public void SaveHistory()
    {
        try
        {
            var path = GetHistoryPath();
            if (path is null) return;
            var json = JsonSerializer.Serialize(History.ToList());
            System.IO.File.WriteAllText(path, json);
        }
        catch (Exception ex) { _output.Write($"SaveHistory failed: {ex.Message}", ServiceLogLevel.Warning); }
    }

    #endregion

    #region Execution

    [RelayCommand]
    private async Task RunAsync()
    {
        if (SelectedCommand is null || IsRunning) return;

        var missing = ParameterValues.FirstOrDefault(p => p.Required && string.IsNullOrWhiteSpace(p.Value));
        if (missing is not null)
        {
            OutputText = $"Please fill in: {missing.DisplayName}";
            return;
        }

        IsRunning = true;
        OutputText = null;

        try
        {
            var parameters = new Dictionary<string, string>();
            foreach (var pv in ParameterValues)
            {
                if (!string.IsNullOrWhiteSpace(pv.Value))
                    parameters[pv.Name] = pv.Value;
            }

            _output.Write($"Running {SelectedCommand.Name}...");
            var output = await ExecuteCommandAsync(SelectedCommand.Name, parameters);
            _output.Write($"{SelectedCommand.Name}: {output}");

            OutputText = string.IsNullOrWhiteSpace(output) ? "(completed)" : output;

            var entry = new TerminalHistoryEntry
            {
                ScriptName = SelectedCommand.Name,
                Parameters = parameters,
                Timestamp = DateTime.Now,
                Output = output
            };
            History.Insert(0, entry);
            SaveHistory();

            await RefreshDropdownOptionsAsync();
        }
        catch (Exception ex)
        {
            _output.Write($"Run command failed: {ex}", ServiceLogLevel.Warning);
            OutputText = $"Error: {ex.GetType().Name}: {ex.Message}";
        }
        finally
        {
            IsRunning = false;
        }
    }

    [RelayCommand]
    private async Task ReRunAsync(TerminalHistoryEntry entry)
    {
        if (IsRunning) return;
        IsRunning = true;
        try
        {
            _output.Write($"Running {entry.ScriptName}...");
            var output = await ExecuteCommandAsync(entry.ScriptName, entry.Parameters);
            _output.Write($"{entry.ScriptName}: {output}");
            OutputText = output;
            entry.Output = output;
            entry.Timestamp = DateTime.Now;
            var idx = History.IndexOf(entry);
            if (idx >= 0)
            {
                History.RemoveAt(idx);
                History.Insert(0, entry);
            }
            SaveHistory();
        }
        catch (Exception ex)
        {
            _output.Write($"Re-run command failed: {ex}", ServiceLogLevel.Warning);
            OutputText = $"Error: {ex.GetType().Name}: {ex.Message}";
        }
        finally
        {
            IsRunning = false;
        }
    }

    [RelayCommand]
    private void ToggleFavorite(TerminalHistoryEntry entry)
    {
        entry.IsFavorite = !entry.IsFavorite;
        SaveHistory();
    }

    [RelayCommand]
    private void ClearHistory()
    {
        History.Clear();
        SaveHistory();
    }

    private async Task<string> ExecuteCommandAsync(string scriptName, Dictionary<string, string> parameters)
    {
        if (!CommandDefinitionsByName.TryGetValue(scriptName, out var commandDef))
            throw new NotSupportedException($"Command '{scriptName}' is not supported via WSLC API");

        return await commandDef.ExecuteAsync(parameters);
    }

    private static string GetParam(IReadOnlyDictionary<string, string> parameters, string key, string fallback = "")
        => parameters.TryGetValue(key, out var val) ? val : fallback;

    private static int GetTailLines(IReadOnlyDictionary<string, string> parameters, int fallback)
    {
        return int.TryParse(GetParam(parameters, "Tail"), out var tail) && tail > 0
            ? tail
            : fallback;
    }

    #endregion

    #region Helpers

    private static readonly Regex ParamRegex = new(@"\{(\w+)\}", RegexOptions.Compiled);

    private void BuildCommandList()
    {
        Categories.Clear();
        foreach (var group in CommandDefinitions.GroupBy(def => def.Category).OrderBy(group => group.Key))
        {
            var cat = new TerminalCategory { Name = group.Key };
            foreach (var commandDef in group)
            {
                var command = new TerminalCommand
                {
                    Name = commandDef.Name,
                    DisplayName = commandDef.DisplayName,
                    Category = commandDef.Category,
                    Description = commandDef.Description,
                    HasOutput = true,
                    Parameters = commandDef.Parameters
                        .Select(parameter => new CommandParamDef
                        {
                            Name = parameter.Name,
                            DisplayName = parameter.DisplayName,
                            Type = parameter.Type,
                            Required = parameter.Required
                        })
                        .ToList()
                };

                cat.Commands.Add(command);
            }

            Categories.Add(cat);
        }
    }

    private string FormatContainerList(string rawOutput, string format)
    {
        var normalized = format.ToLowerInvariant();
        if (normalized is not ("table" or "csv"))
            return rawOutput;

        var containers = WslcContainerParser.ParseContainers(rawOutput);
        if (containers.Count == 0)
            return string.IsNullOrWhiteSpace(rawOutput) ? "(no containers)" : rawOutput;

        var text = normalized == "table" ? BuildContainerTable(containers) : BuildContainerCsv(containers);
        if (normalized == "csv")
            TryCopyToClipboard(text);
        return text;
    }

    private async Task<string> ExecuteStatsAsync(IReadOnlyDictionary<string, string> parameters)
    {
        var format = GetParam(parameters, "Format", "table");
        var containersOutput = await _serviceClient.GetContainersAsync();
        var containers = WslcContainerParser.ParseContainers(containersOutput ?? "");
        var stats = await WslcProcessStatsCollector.CaptureAsync();

        var text = format.ToLowerInvariant() switch
        {
            "csv" => BuildStatsCsv(containers, stats),
            "json" => BuildStatsJson(containers, stats),
            _ => BuildStatsTable(containers, stats)
        };

        if (format.Equals("csv", StringComparison.OrdinalIgnoreCase))
            TryCopyToClipboard(text);
        return text;
    }

    private static string BuildContainerTable(List<ContainerCardData> containers)
    {
        var rows = containers
            .Select(c => new[] { c.Name, c.Image, c.Status, c.Ports })
            .ToList();
        return BuildTable(new[] { "NAME", "IMAGE", "STATUS", "PORTS" }, rows);
    }

    private static string BuildContainerCsv(List<ContainerCardData> containers)
    {
        var sb = new StringBuilder("Name,Image,Status,Ports");
        sb.AppendLine();
        foreach (var container in containers)
            sb.AppendLine(string.Join(',', new[] { container.Name, container.Image, container.Status, container.Ports }.Select(CsvField)));
        return sb.ToString().TrimEnd();
    }

    private static string BuildStatsTable(List<ContainerCardData> containers, WslcProcessStats? stats)
    {
        var rows = containers
            .Select(c => new[]
            {
                c.Name,
                ContainerStatsFormatter.Unavailable,
                ContainerStatsFormatter.Unavailable,
                ContainerStatsFormatter.Unavailable
            })
            .ToList();

        var table = BuildTable(new[] { "NAME", "CPU%", "MEM USAGE", "MEM%" }, rows);
        return $"{table}{Environment.NewLine}{Environment.NewLine}{DescribeRuntimeStats(stats)}";
    }

    private static string BuildStatsCsv(List<ContainerCardData> containers, WslcProcessStats? stats)
    {
        var sb = new StringBuilder("Name,CPU%,MemUsage,Mem%");
        sb.AppendLine();

        foreach (var container in containers)
        {
            sb.AppendLine(string.Join(',', new[]
            {
                container.Name,
                ContainerStatsFormatter.Unavailable,
                ContainerStatsFormatter.Unavailable,
                ContainerStatsFormatter.Unavailable
            }.Select(CsvField)));
        }

        var runtimeName = "wslc-runtime (all containers)";
        var runtimeFields = stats is null
            ? new[] { runtimeName, ContainerStatsFormatter.Unavailable, ContainerStatsFormatter.Unavailable, ContainerStatsFormatter.Unavailable }
            : new[]
            {
                runtimeName,
                stats.CpuDisplay,
                $"WS {stats.WorkingSetDisplay} / PM {stats.PrivateMemoryDisplay}",
                ContainerStatsFormatter.Unavailable
            };
        sb.AppendLine(string.Join(',', runtimeFields.Select(CsvField)));
        return sb.ToString().TrimEnd();
    }

    private static string BuildStatsJson(List<ContainerCardData> containers, WslcProcessStats? stats)
    {
        var payload = new
        {
            scope = "runtime-wide",
            note = "WSLC does not expose per-container CPU or memory stats; runtime values cover all wslc* processes and are not per container.",
            runtime = stats is null
                ? (object?)null
                : new
                {
                    processCount = stats.ProcessCount,
                    cpuPercent = stats.CpuPercent,
                    cpuTimeSeconds = Math.Round(stats.TotalCpuTime.TotalSeconds, 1),
                    workingSetBytes = stats.WorkingSetBytes,
                    privateMemoryBytes = stats.PrivateMemoryBytes
                },
            containers = containers.Select(c => new
            {
                name = c.Name,
                cpuPercent = c.CpuPercent,
                memoryUsageBytes = c.MemoryUsageBytes,
                memoryPercent = c.MemoryPercent
            }).ToList()
        };

        return JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
    }

    private static string DescribeRuntimeStats(WslcProcessStats? stats) => stats is null
        ? "WSLC runtime-wide (not per container): stats unavailable (no running wslc process was found)."
        : stats.Summary;

    private static string BuildTable(IReadOnlyList<string> headers, IReadOnlyList<string[]> rows)
    {
        var widths = new int[headers.Count];
        for (var column = 0; column < headers.Count; column++)
        {
            widths[column] = headers[column].Length;
            foreach (var row in rows)
                widths[column] = Math.Max(widths[column], row[column].Length);
        }

        var sb = new StringBuilder();
        AppendRow(sb, headers, widths);
        foreach (var row in rows)
            AppendRow(sb, row, widths);
        return sb.ToString().TrimEnd();
    }

    private static void AppendRow(StringBuilder sb, IReadOnlyList<string> values, IReadOnlyList<int> widths)
    {
        for (var column = 0; column < values.Count; column++)
        {
            if (column > 0)
                sb.Append("  ");
            sb.Append(column == values.Count - 1 ? values[column] : values[column].PadRight(widths[column]));
        }
        sb.AppendLine();
    }

    private static string CsvField(string value) =>
        value.IndexOfAny([',', '"', '\r', '\n']) < 0
            ? value
            : $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

    private void TryCopyToClipboard(string text)
    {
        try
        {
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(text);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
        }
        catch (Exception ex)
        {
            _output.Write($"Clipboard copy failed: {ex.Message}", ServiceLogLevel.Warning);
        }
    }

    private async Task<List<string>> FetchContainerIdsAsync()
    {
        try
        {
            var output = await _serviceClient.GetContainersAsync();
            var containers = WslcContainerParser.ParseContainers(output ?? "");
            return containers.Select(c => c.Name).ToList();
        }
        catch (Exception ex)
        {
            _output.Write($"Failed to load container IDs for terminal dropdown: {ex.Message}", ServiceLogLevel.Warning);
            return new();
        }
    }

    private async Task<List<string>> FetchImageNamesAsync()
    {
        try
        {
            var output = await _serviceClient.GetImagesAsync();
            var images = WslcContainerParser.ParseImages(output ?? "");
            return images.Select(i => string.IsNullOrWhiteSpace(i.Tag) || i.Tag == "(none)"
                ? i.Repository
                : $"{i.Repository}:{i.Tag}").ToList();
        }
        catch (Exception ex)
        {
            _output.Write($"Failed to load image names for terminal dropdown: {ex.Message}", ServiceLogLevel.Warning);
            return new();
        }
    }

    #endregion
}
