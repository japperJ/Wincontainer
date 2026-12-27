using System.Globalization;

namespace WinContainers.Core;

/// <summary>
/// Builds the <c>wslc</c> argv for every runtime operation as a structured token list.
/// Callers pass these tokens to <see cref="System.Diagnostics.ProcessStartInfo.ArgumentList"/>
/// so request values are never concatenated into a single process command line.
/// </summary>
public static class WslcCommands
{
    private const int MaxContainerReferenceLength = 255;
    private const int MaxResourceNameLength = 255;
    private const int MaxImageReferenceLength = 512;
    private const int MaxHostValueLength = 253;
    private const int MaxShellLength = 256;

    public static IReadOnlyList<string> Version() => ["--version"];

    public static IReadOnlyList<string> RunHelp() => ["run", "--help"];

    public static IReadOnlyList<string> NetworkCreateHelp() => ["network", "create", "--help"];

    public static IReadOnlyList<string> VolumeCreateHelp() => ["volume", "create", "--help"];

    public static IReadOnlyList<string> NetworkConnectHelp() => ["network", "connect", "--help"];

    public static IReadOnlyList<string> ContainerStopHelp() => ["container", "stop", "--help"];

    public static IReadOnlyList<string> ContainerRestartHelp() => ["container", "restart", "--help"];

    public static IReadOnlyList<string> ImageBuildHelp() => ["image", "build", "--help"];

    public static IReadOnlyList<string> ContainerPs() => ["container", "ps", "--all", "--format", "json"];

    public static IReadOnlyList<string> ContainerStart(string id) =>
        ["container", "start", ValidateContainerReference(id, nameof(id))];

    public static IReadOnlyList<string> ContainerStop(string id) =>
        ["container", "stop", ValidateContainerReference(id, nameof(id))];

    public static IReadOnlyList<string> ContainerStop(string id, string? signal, int? timeoutSeconds)
    {
        var args = new List<string> { "container", "stop" };
        if (!string.IsNullOrWhiteSpace(signal))
        {
            args.Add("--signal");
            args.Add(ValidateOptionToken(signal, nameof(signal), MaxShellLength));
        }
        if (timeoutSeconds is not null)
        {
            args.Add("--time");
            args.Add(timeoutSeconds.Value.ToString(CultureInfo.InvariantCulture));
        }
        args.Add(ValidateContainerReference(id, nameof(id)));
        return args;
    }

    public static IReadOnlyList<string> ContainerRestart(string id) =>
        ["container", "restart", ValidateContainerReference(id, nameof(id))];

    public static IReadOnlyList<string> ContainerRemove(string id, bool force = false)
    {
        var args = new List<string> { "container", "rm" };
        if (force)
            args.Add("--force");
        args.Add(ValidateContainerReference(id, nameof(id)));
        return args;
    }

    public static IReadOnlyList<string> ContainerKill(string id) =>
        ["container", "kill", ValidateContainerReference(id, nameof(id))];

    public static IReadOnlyList<string> ContainerInspect(string id) =>
        ["container", "inspect", ValidateContainerReference(id, nameof(id))];

    public static IReadOnlyList<string> ContainerLogs(string id, int tail = 500) =>
        ["logs", "--tail", tail.ToString(CultureInfo.InvariantCulture), ValidateContainerReference(id, nameof(id))];

    public static IReadOnlyList<string> ContainerLogsFollow(string id, DateTimeOffset? since = null)
    {
        var args = new List<string> { "logs", "--follow" };
        if (since is { } value)
        {
            args.Add("--since");
            args.Add(FormatLogTimestamp(value));
        }
        args.Add(ValidateContainerReference(id, nameof(id)));
        return args;
    }

    /// <summary>
    /// Formats a lower-bound timestamp for <c>logs --since</c> and the matching SSE query.
    /// The runtime accepts whole seconds in UTC, so callers must share this single format.
    /// </summary>
    public static string FormatLogTimestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    public static IReadOnlyList<string> ContainerExec(string id) =>
        ["exec", "--interactive", "--tty", ValidateContainerReference(id, nameof(id)), "sh"];

    /// <summary>
    /// Builds the intentionally raw <c>container exec</c> pass-through. Callers supply a command
    /// line that must be dispatched to the container process as argv tokens; unlike the typed
    /// builders this API deliberately accepts free-form commands (for example
    /// <c>ls -lap /</c> or <c>sh -c "echo hi"</c>). The container reference is still validated,
    /// and the command line is tokenized with Windows <c>CommandLineToArgvW</c> rules to match
    /// the historical behavior where the raw string was appended to wslc's command line. The
    /// resulting tokens are passed separately through <c>ArgumentList</c>, so no shell or
    /// <c>cmd.exe</c> parses the input: option/command syntax inside the container is the
    /// caller's explicit intent.
    /// </summary>
    public static IReadOnlyList<string> ContainerExecCommand(string id, string command)
    {
        ArgumentNullException.ThrowIfNull(command);
        EnsureNoNul(command, nameof(command));

        var args = new List<string>
        {
            "container",
            "exec",
            ValidateContainerReference(id, nameof(id))
        };
        args.AddRange(SplitWindowsCommandLine(command));
        return args;
    }

    public static IReadOnlyList<string> ContainerExecShell(string id, string shellCommand, string shell = "sh")
    {
        ArgumentNullException.ThrowIfNull(shellCommand);
        EnsureNoNul(shellCommand, nameof(shellCommand));

        return
        [
            "container",
            "exec",
            ValidateContainerReference(id, nameof(id)),
            ValidateOptionToken(shell, nameof(shell), MaxShellLength),
            "-c",
            shellCommand
        ];
    }

    public static IReadOnlyList<string> ContainerAddHostEntry(string id, string hostname, string ip)
    {
        var container = ValidateContainerReference(id, nameof(id));
        var host = ValidateHostValue(hostname, nameof(hostname));
        var address = ValidateHostValue(ip, nameof(ip));
        var shellCommand = $"printf '%s %s\\n' {ShellQuote(address)} {ShellQuote(host)} >> /etc/hosts";
        return ContainerExecShell(container, shellCommand);
    }

    public static IReadOnlyList<string> ImageLs() => ["image", "ls", "--format", "json"];

    public static IReadOnlyList<string> ImagePull(string image) =>
        ["image", "pull", ValidateImageReference(image, nameof(image))];

    public static IReadOnlyList<string> ImageLoad(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        EnsureNoNul(path, nameof(path));
        return ["image", "load", "--input", path];
    }

    public static IReadOnlyList<string> ImageRemove(string id) =>
        ["image", "rm", "--force", ValidateImageReference(id, nameof(id))];

    public static IReadOnlyList<string> ImageInspect(string id) =>
        ["image", "inspect", ValidateImageReference(id, nameof(id))];

    /// <summary>
    /// Validates an image build request without touching the filesystem so the shared
    /// ImageBuildService can surface validation failures through its typed error path.
    /// </summary>
    public static void ValidateImageBuildRequest(ImageBuildRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Tag))
            throw new ArgumentException("An image build tag is required.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.ContextPath))
            throw new ArgumentException("An image build requires a Build Context path.", nameof(request));

        ValidateImageReference(request.Tag, nameof(request));
        if (!string.IsNullOrWhiteSpace(request.Dockerfile))
            EnsureNoNul(request.Dockerfile, nameof(request));
        if (request.BuildArgs is not null)
        {
            foreach (var pair in request.BuildArgs)
            {
                if (string.IsNullOrWhiteSpace(pair.Key))
                    continue;
                if (pair.Value is null)
                    throw new ArgumentException("Build Argument values cannot be null.");
                EnsureNoNul(pair.Key, nameof(request));
                EnsureNoNul(pair.Value, nameof(request));
            }
        }
        if (!string.IsNullOrWhiteSpace(request.Target))
            ValidateResourceName(request.Target, nameof(request), "Image build target");
        ValidateLabels(request.Labels, nameof(request));
        EnsureNoNul(request.ContextPath, nameof(request));
    }

    public static IReadOnlyList<string> ImageBuild(ImageBuildRequest request)
    {
        ValidateImageBuildRequest(request);

        var args = new List<string>
        {
            "image",
            "build",
            "--progress",
            "plain",
            "--tag",
            request.Tag
        };
        if (!string.IsNullOrWhiteSpace(request.Dockerfile))
            args.AddRange(["--file", request.Dockerfile]);
        if (request.BuildArgs is not null)
        {
            foreach (var pair in request.BuildArgs.OrderBy(entry => entry.Key, StringComparer.Ordinal))
            {
                if (string.IsNullOrWhiteSpace(pair.Key))
                    continue;
                args.AddRange(["--build-arg", $"{pair.Key}={pair.Value}"]);
            }
        }
        if (!string.IsNullOrWhiteSpace(request.Target))
            args.AddRange(["--target", request.Target]);
        AppendLabels(args, request.Labels);
        if (request.NoCache)
            args.Add("--no-cache");
        if (request.Pull)
            args.Add("--pull");
        args.Add(request.ContextPath);
        return args;
    }

    public static IReadOnlyList<string> VolumeLs() => ["volume", "ls", "--format", "json"];

    public static IReadOnlyList<string> VolumeCreate(string name, IReadOnlyDictionary<string, string>? labels = null)
    {
        var args = new List<string> { "volume", "create" };
        AppendLabels(args, labels);
        args.Add(ValidateResourceName(name, nameof(name), "Volume name"));
        return args;
    }

    public static IReadOnlyList<string> VolumeRemove(string name) =>
        ["volume", "rm", ValidateResourceName(name, nameof(name), "Volume name")];

    public static IReadOnlyList<string> VolumeInspect(string name) =>
        ["volume", "inspect", ValidateResourceName(name, nameof(name), "Volume name")];

    public static IReadOnlyList<string> NetworkLs() => ["network", "ls", "--format", "json"];

    public static IReadOnlyList<string> NetworkCreate(string name, IReadOnlyDictionary<string, string>? labels = null)
    {
        var args = new List<string> { "network", "create" };
        AppendLabels(args, labels);
        args.Add(ValidateResourceName(name, nameof(name), "Network name"));
        return args;
    }

    public static IReadOnlyList<string> NetworkRemove(string name) =>
        ["network", "rm", ValidateResourceName(name, nameof(name), "Network name")];

    public static IReadOnlyList<string> NetworkInspect(string name) =>
        ["network", "inspect", ValidateResourceName(name, nameof(name), "Network name")];

    public static IReadOnlyList<string> NetworkConnect(string network, string container, IEnumerable<string>? aliases = null)
    {
        var args = new List<string> { "network", "connect" };
        if (aliases is not null)
        {
            foreach (var alias in aliases.Where(alias => !string.IsNullOrWhiteSpace(alias)))
            {
                args.Add("--network-alias");
                args.Add(ValidateResourceName(alias, nameof(aliases), "Network alias"));
            }
        }

        args.Add(ValidateResourceName(network, nameof(network), "Network name"));
        args.Add(ValidateContainerReference(container, nameof(container)));
        return args;
    }

    public static IReadOnlyList<string> Login(string host, string username) =>
        ["login", ValidateHostValue(host, nameof(host)), "--username", ValidateOptionToken(username, nameof(username), MaxHostValueLength), "--password-stdin"];

    public static IReadOnlyList<string> Run(string image, string? name = null, IEnumerable<string>? ports = null, IEnumerable<string>? volumes = null, IEnumerable<string>? env = null, string? network = null, string? entrypoint = null, string? command = null)
    {
        var args = new List<string> { "run", "--detach" };
        if (!string.IsNullOrWhiteSpace(name))
            args.AddRange(["--name", ValidateContainerReference(name, nameof(name))]);
        if (ports is not null)
        {
            foreach (var p in ports.Where(p => !string.IsNullOrWhiteSpace(p)))
                args.AddRange(["--publish", ValidatePassThroughToken(p, nameof(ports))]);
        }
        if (volumes is not null)
        {
            foreach (var v in volumes.Where(v => !string.IsNullOrWhiteSpace(v)))
                args.AddRange(["--volume", ValidatePassThroughToken(v, nameof(volumes))]);
        }
        if (env is not null)
        {
            foreach (var e in env.Where(e => !string.IsNullOrWhiteSpace(e)))
                args.AddRange(["--env", ValidatePassThroughToken(e, nameof(env))]);
        }
        if (!string.IsNullOrWhiteSpace(network))
            args.AddRange(["--network", ValidateResourceName(network, nameof(network), "Network name")]);
        if (!string.IsNullOrWhiteSpace(entrypoint))
            args.AddRange(["--entrypoint", ValidatePassThroughToken(entrypoint, nameof(entrypoint))]);
        args.Add(ValidateImageReference(image, nameof(image)));
        AppendCommandTokens(args, command);
        return args;
    }

    public static IReadOnlyList<string> Run(ContainerRunSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);

        var args = new List<string> { "run", "--detach" };
        if (!string.IsNullOrWhiteSpace(spec.Name))
            args.AddRange(["--name", ValidateContainerReference(spec.Name, nameof(spec))]);
        foreach (var port in spec.Ports.Where(port => !string.IsNullOrWhiteSpace(port)))
            args.AddRange(["--publish", ValidatePassThroughToken(port, nameof(spec))]);
        foreach (var volume in spec.Volumes.Where(volume => !string.IsNullOrWhiteSpace(volume)))
            args.AddRange(["--volume", ValidatePassThroughToken(volume, nameof(spec))]);
        foreach (var env in spec.Environment.Where(entry => !string.IsNullOrWhiteSpace(entry)))
            args.AddRange(["--env", ValidatePassThroughToken(env, nameof(spec))]);
        foreach (var tmpfs in spec.Tmpfs.Where(value => !string.IsNullOrWhiteSpace(value)))
            args.AddRange(["--tmpfs", ValidatePassThroughToken(tmpfs, nameof(spec))]);
        foreach (var dns in spec.Dns.Where(value => !string.IsNullOrWhiteSpace(value)))
            args.AddRange(["--dns", ValidateHostValue(dns, nameof(spec))]);
        foreach (var search in spec.DnsSearch.Where(value => !string.IsNullOrWhiteSpace(value)))
            args.AddRange(["--dns-search", ValidateHostValue(search, nameof(spec))]);
        foreach (var option in spec.DnsOptions.Where(value => !string.IsNullOrWhiteSpace(value)))
            args.AddRange(["--dns-option", ValidatePassThroughToken(option, nameof(spec))]);
        if (!string.IsNullOrWhiteSpace(spec.Network))
            args.AddRange(["--network", ValidateResourceName(spec.Network, nameof(spec), "Network name")]);
        foreach (var alias in spec.NetworkAliases.Where(value => !string.IsNullOrWhiteSpace(value)))
            args.AddRange(["--network-alias", ValidateResourceName(alias, nameof(spec), "Network alias")]);
        AppendLabels(args, spec.Labels);
        if (!string.IsNullOrWhiteSpace(spec.RestartPolicy))
            args.AddRange(["--restart", ValidateOptionToken(spec.RestartPolicy, nameof(spec), MaxShellLength)]);
        if (!string.IsNullOrWhiteSpace(spec.StopSignal))
            args.AddRange(["--stop-signal", ValidateOptionToken(spec.StopSignal, nameof(spec), MaxShellLength)]);
        if (spec.StopTimeoutSeconds is not null)
            args.AddRange(["--stop-timeout", spec.StopTimeoutSeconds.Value.ToString(CultureInfo.InvariantCulture)]);
        if (!string.IsNullOrWhiteSpace(spec.CpuLimit))
            args.AddRange(["--cpus", ValidateOptionToken(spec.CpuLimit, nameof(spec), MaxShellLength)]);
        if (!string.IsNullOrWhiteSpace(spec.MemoryLimit))
            args.AddRange(["--memory", ValidateOptionToken(spec.MemoryLimit, nameof(spec), MaxShellLength)]);
        if (spec.PidsLimit is not null)
            args.AddRange(["--pids-limit", spec.PidsLimit.Value.ToString(CultureInfo.InvariantCulture)]);
        AppendHealthcheck(args, spec.Healthcheck);
        if (!string.IsNullOrWhiteSpace(spec.Entrypoint))
            args.AddRange(["--entrypoint", ValidatePassThroughToken(spec.Entrypoint, nameof(spec))]);
        args.Add(ValidateImageReference(spec.Image, nameof(spec)));
        AppendCommandTokens(args, spec.Command);

        return args;
    }

    private static void AppendCommandTokens(List<string> args, string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
            return;

        EnsureNoNul(command, nameof(command));

        // wslc run accepts the command as separate argv tokens, not a single
        // quoted string. Splitting on whitespace lets callers pass "sleep 300"
        // and have it exec as [sleep, 300] instead of a single nonexistent
        // executable named "sleep 300".
        foreach (var token in command.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            args.Add(token);
    }

    private static void AppendHealthcheck(List<string> args, ContainerHealthcheckSpec? healthcheck)
    {
        if (healthcheck is null)
            return;
        if (healthcheck.Disabled)
        {
            args.Add("--no-healthcheck");
            return;
        }

        if (healthcheck.Test.Count > 0)
        {
            var test = healthcheck.Test.Count > 1
                && (string.Equals(healthcheck.Test[0], "CMD", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(healthcheck.Test[0], "CMD-SHELL", StringComparison.OrdinalIgnoreCase))
                ? string.Join(" ", healthcheck.Test.Skip(1))
                : string.Join(" ", healthcheck.Test);
            EnsureNoNul(test, nameof(healthcheck));
            args.AddRange(["--health-cmd", test]);
        }
        if (!string.IsNullOrWhiteSpace(healthcheck.Interval))
            args.AddRange(["--health-interval", ValidateOptionToken(healthcheck.Interval, nameof(healthcheck), MaxShellLength)]);
        if (!string.IsNullOrWhiteSpace(healthcheck.Timeout))
            args.AddRange(["--health-timeout", ValidateOptionToken(healthcheck.Timeout, nameof(healthcheck), MaxShellLength)]);
        if (healthcheck.Retries is not null)
            args.AddRange(["--health-retries", healthcheck.Retries.Value.ToString(CultureInfo.InvariantCulture)]);
        if (!string.IsNullOrWhiteSpace(healthcheck.StartPeriod))
            args.AddRange(["--health-start-period", ValidateOptionToken(healthcheck.StartPeriod, nameof(healthcheck), MaxShellLength)]);
    }

    private static void AppendLabels(List<string> args, IReadOnlyDictionary<string, string>? labels)
    {
        ValidateLabels(labels, nameof(labels));
        if (labels is null || labels.Count == 0)
            return;

        foreach (var pair in labels.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(pair.Key))
                continue;
            args.AddRange(["--label", $"{pair.Key}={pair.Value}"]);
        }
    }

    private static void ValidateLabels(IReadOnlyDictionary<string, string>? labels, string paramName)
    {
        if (labels is null)
            return;

        foreach (var pair in labels)
        {
            if (string.IsNullOrWhiteSpace(pair.Key))
                continue;
            if (pair.Value is null)
                throw new ArgumentException("Label values cannot be null.");
            EnsureNoNul(pair.Key, paramName);
            EnsureNoNul(pair.Value, paramName);
        }
    }

    /// <summary>
    /// Renders argv tokens as a Windows command line for human-readable previews and command
    /// length checks. Actual process execution adds each token to
    /// <see cref="System.Diagnostics.ProcessStartInfo.ArgumentList"/> instead of using this
    /// string, so every token - including non-exec arguments, paths, labels and shell scripts -
    /// is quoted with the Windows rules below rather than concatenated into the launched line.
    /// Anything a command-line parser could read as a separator - whitespace, a literal quote,
    /// a trailing backslash - has to be quoted the way the Windows argument parser expects, or a
    /// value like <c>ab"cd</c> silently changes the arguments that follow it. Backslashes are
    /// only special immediately before a closing quote, so they are doubled there and nowhere
    /// else.
    /// </summary>
    public static string FormatCommandLine(IReadOnlyList<string> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        return string.Join(" ", tokens.Select(Quote));
    }

    private static string Quote(string value)
    {
        if (value.Length > 0 && value.IndexOfAny([' ', '\t', '"', '\\', '\n', '\v', '\r']) < 0)
            return value;

        var sb = new System.Text.StringBuilder(value.Length + 2);
        sb.Append('"');
        var pendingBackslashes = 0;

        foreach (var character in value)
        {
            switch (character)
            {
                case '\\':
                    pendingBackslashes++;
                    break;
                case '"':
                    sb.Append('\\', (pendingBackslashes * 2) + 1).Append('"');
                    pendingBackslashes = 0;
                    break;
                default:
                    sb.Append('\\', pendingBackslashes).Append(character);
                    pendingBackslashes = 0;
                    break;
            }
        }

        sb.Append('\\', pendingBackslashes * 2);
        sb.Append('"');
        return sb.ToString();
    }

    public static string ShellQuote(string value) =>
        $"'{value.Replace("'", "'\\''", StringComparison.Ordinal)}'";

    /// <summary>
    /// Splits a raw command line with the same rules Windows uses in <c>CommandLineToArgvW</c>.
    /// This preserves the argv wslc received when <see cref="ContainerExecCommand"/> used to
    /// append the raw command to the process command line.
    /// </summary>
    internal static IReadOnlyList<string> SplitWindowsCommandLine(string commandLine)
    {
        var arguments = new List<string>();
        var index = 0;

        while (index < commandLine.Length)
        {
            while (index < commandLine.Length && (commandLine[index] == ' ' || commandLine[index] == '\t'))
            {
                index++;
            }

            if (index >= commandLine.Length)
            {
                break;
            }

            var argument = new System.Text.StringBuilder();
            var inQuotes = false;

            while (index < commandLine.Length)
            {
                var current = commandLine[index];

                if (current == '\\')
                {
                    var backslashes = 0;
                    while (index < commandLine.Length && commandLine[index] == '\\')
                    {
                        backslashes++;
                        index++;
                    }

                    if (index < commandLine.Length && commandLine[index] == '"')
                    {
                        argument.Append('\\', backslashes / 2);
                        if (backslashes % 2 == 1)
                        {
                            argument.Append('"');
                            index++;
                        }
                    }
                    else
                    {
                        argument.Append('\\', backslashes);
                    }
                }
                else if (current == '"')
                {
                    if (inQuotes && index + 1 < commandLine.Length && commandLine[index + 1] == '"')
                    {
                        argument.Append('"');
                        index += 2;
                    }
                    else
                    {
                        inQuotes = !inQuotes;
                        index++;
                    }
                }
                else if (!inQuotes && (current == ' ' || current == '\t'))
                {
                    break;
                }
                else
                {
                    argument.Append(current);
                    index++;
                }
            }

            arguments.Add(argument.ToString());
        }

        return arguments;
    }

    private static string ValidateContainerReference(string value, string paramName)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("A container id or name is required.", paramName);
        if (value.Length > MaxContainerReferenceLength || !IsValidIdentifier(value))
        {
            throw new ArgumentException(
                $"Container id or name must start with a letter or digit and contain only letters, digits, '.', '_' or '-' (maximum {MaxContainerReferenceLength} characters).",
                paramName);
        }
        return value;
    }

    private static string ValidateResourceName(string value, string paramName, string label)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException($"A {label.ToLowerInvariant()} is required.", paramName);
        if (value.Length > MaxResourceNameLength || !IsValidIdentifier(value))
        {
            throw new ArgumentException(
                $"{label} must start with a letter or digit and contain only letters, digits, '.', '_' or '-' (maximum {MaxResourceNameLength} characters).",
                paramName);
        }
        return value;
    }

    private static bool IsValidIdentifier(string value)
    {
        if (value.Length == 0 || !char.IsAsciiLetterOrDigit(value[0]))
            return false;

        foreach (var character in value)
        {
            if (!char.IsAsciiLetterOrDigit(character) && character is not ('.' or '_' or '-'))
                return false;
        }

        return true;
    }

    private static string ValidateImageReference(string value, string paramName)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("An image name or id is required.", paramName);
        if (value.Length > MaxImageReferenceLength || !IsValidImageReference(value))
        {
            throw new ArgumentException(
                $"Image name or id must start with a letter or digit and contain only letters, digits, '.', '_', '-', '+', ':', '/', '@', '[' or ']' (maximum {MaxImageReferenceLength} characters).",
                paramName);
        }

        return value;
    }

    private static bool IsValidImageReference(string value)
    {
        if (value.Length == 0 || !char.IsAsciiLetterOrDigit(value[0]))
            return false;

        foreach (var character in value)
        {
            if (!char.IsAsciiLetterOrDigit(character)
                && character is not ('.' or '_' or '-' or '+' or ':' or '/' or '@' or '[' or ']'))
                return false;
        }

        return true;
    }

    private static string ValidateHostValue(string value, string paramName)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("A hostname or IP address is required.", paramName);
        if (value.Length > MaxHostValueLength)
            throw new ArgumentException($"Hostname or IP address cannot exceed {MaxHostValueLength} characters.", paramName);
        foreach (var character in value)
        {
            if (char.IsControl(character) || char.IsWhiteSpace(character))
                throw new ArgumentException("Hostname or IP address cannot contain whitespace or control characters.", paramName);
        }
        return value;
    }

    private static string ValidateOptionToken(string value, string paramName, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("A non-empty option value is required.", paramName);
        if (value.Length > maxLength)
            throw new ArgumentException($"Option value cannot exceed {maxLength} characters.", paramName);
        EnsureNoNul(value, paramName);
        return value;
    }

    private static string ValidatePassThroughToken(string value, string paramName)
    {
        ArgumentNullException.ThrowIfNull(value, paramName);
        EnsureNoNul(value, paramName);
        return value;
    }

    private static void EnsureNoNul(string value, string paramName)
    {
        ArgumentNullException.ThrowIfNull(value, paramName);
        if (value.IndexOf('\0') >= 0)
            throw new ArgumentException("Arguments cannot contain NUL characters.", paramName);
    }
}
