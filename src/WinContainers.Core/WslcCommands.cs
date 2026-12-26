using System.Globalization;
using System.Text;

namespace WinContainers.Core;

public static class WslcCommands
{
    public static string Version() => "--version";

    public static string RunHelp() => "run --help";

    public static string NetworkCreateHelp() => "network create --help";

    public static string VolumeCreateHelp() => "volume create --help";

    public static string NetworkConnectHelp() => "network connect --help";

    public static string ContainerStopHelp() => "container stop --help";

    public static string ContainerRestartHelp() => "container restart --help";

    public static string ImageBuildHelp() => "image build --help";

    public static string ContainerPs() => "container ps --all --format json";

    public static string ContainerStart(string id) => $"container start {Quote(id)}";

    public static string ContainerStop(string id) => $"container stop {Quote(id)}";

    public static string ContainerStop(string id, string? signal, int? timeoutSeconds)
    {
        var sb = new StringBuilder("container stop");
        if (!string.IsNullOrWhiteSpace(signal))
            sb.Append($" --signal {Quote(signal)}");
        if (timeoutSeconds is not null)
            sb.Append($" --time {timeoutSeconds.Value.ToString(CultureInfo.InvariantCulture)}");
        sb.Append($" {Quote(id)}");
        return sb.ToString();
    }

    public static string ContainerRestart(string id) => $"container restart {Quote(id)}";

    public static string ContainerRemove(string id, bool force = false) =>
        $"container rm {(force ? "--force " : string.Empty)}{Quote(id)}";

    public static string ContainerKill(string id) => $"container kill {Quote(id)}";

    public static string ContainerInspect(string id) => $"container inspect {Quote(id)}";

    public static string ContainerLogs(string id, int tail = 500) => $"logs --tail {tail} {Quote(id)}";

    public static string ContainerLogsFollow(string id, DateTimeOffset? since = null) =>
        since is { } value
            ? $"logs --follow --since {Quote(FormatLogTimestamp(value))} {Quote(id)}"
            : $"logs --follow {Quote(id)}";

    /// <summary>
    /// Formats a lower-bound timestamp for <c>logs --since</c> and the matching SSE query.
    /// The runtime accepts whole seconds in UTC, so callers must share this single format.
    /// </summary>
    public static string FormatLogTimestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    public static string ContainerExec(string id) => $"exec --interactive --tty {Quote(id)} sh";
    public static string ContainerExecCommand(string id, string command) => $"container exec {Quote(id)} {command}";
    public static string ContainerExecShell(string id, string shellCommand, string shell = "sh")
    {
        return $"container exec {Quote(id)} {Quote(shell)} -c {Quote(shellCommand)}";
    }

    public static string ContainerAddHostEntry(string id, string hostname, string ip)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(hostname);
        ArgumentException.ThrowIfNullOrWhiteSpace(ip);
        var shellCommand = $"printf '%s %s\\n' {ShellQuote(ip)} {ShellQuote(hostname)} >> /etc/hosts";
        return ContainerExecShell(id, shellCommand);
    }

    public static string ImageLs() => "image ls --format json";

    public static string ImagePull(string image) => $"image pull {Quote(image)}";

    public static string ImageLoad(string path) => $"image load --input {Quote(path)}";

    public static string ImageRemove(string id) => $"image rm --force {Quote(id)}";

    public static string ImageInspect(string id) => $"image inspect {Quote(id)}";

    public static string ImageBuild(ImageBuildRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Tag))
            throw new ArgumentException("An image build tag is required.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.ContextPath))
            throw new ArgumentException("An image build requires a Build Context path.", nameof(request));

        var sb = new StringBuilder("image build --progress plain");
        sb.Append($" --tag {Quote(request.Tag)}");
        if (!string.IsNullOrWhiteSpace(request.Dockerfile))
            sb.Append($" --file {Quote(request.Dockerfile)}");
        if (request.BuildArgs is not null)
        {
            foreach (var pair in request.BuildArgs.OrderBy(entry => entry.Key, StringComparer.Ordinal))
            {
                if (string.IsNullOrWhiteSpace(pair.Key))
                    continue;
                sb.Append($" --build-arg {Quote($"{pair.Key}={pair.Value}")}");
            }
        }
        if (!string.IsNullOrWhiteSpace(request.Target))
            sb.Append($" --target {Quote(request.Target)}");
        AppendLabels(sb, request.Labels);
        if (request.NoCache)
            sb.Append(" --no-cache");
        if (request.Pull)
            sb.Append(" --pull");
        sb.Append($" {Quote(request.ContextPath)}");
        return sb.ToString();
    }

    public static string VolumeLs() => "volume ls --format json";

    public static string VolumeCreate(string name, IReadOnlyDictionary<string, string>? labels = null)
    {
        var sb = new StringBuilder("volume create");
        AppendLabels(sb, labels);
        sb.Append($" {Quote(name)}");
        return sb.ToString();
    }

    public static string VolumeRemove(string name) => $"volume rm {Quote(name)}";

    public static string VolumeInspect(string name) => $"volume inspect {Quote(name)}";

    public static string NetworkLs() => "network ls --format json";

    public static string NetworkCreate(string name, IReadOnlyDictionary<string, string>? labels = null)
    {
        var sb = new StringBuilder("network create");
        AppendLabels(sb, labels);
        sb.Append($" {Quote(name)}");
        return sb.ToString();
    }

    public static string NetworkRemove(string name) => $"network rm {Quote(name)}";

    public static string NetworkInspect(string name) => $"network inspect {Quote(name)}";

    public static string NetworkConnect(string network, string container, IEnumerable<string>? aliases = null)
    {
        var sb = new StringBuilder("network connect");
        if (aliases is not null)
        {
            foreach (var alias in aliases.Where(alias => !string.IsNullOrWhiteSpace(alias)))
                sb.Append($" --network-alias {Quote(alias)}");
        }

        sb.Append($" {Quote(network)} {Quote(container)}");
        return sb.ToString();
    }

    public static string Login(string host, string username) => $"login {Quote(host)} --username {Quote(username)} --password-stdin";

    public static string Run(string image, string? name = null, IEnumerable<string>? ports = null, IEnumerable<string>? volumes = null, IEnumerable<string>? env = null, string? network = null, string? entrypoint = null, string? command = null)
    {
        var sb = new System.Text.StringBuilder("run --detach");
        if (!string.IsNullOrWhiteSpace(name))
            sb.Append($" --name {Quote(name)}");
        if (ports is not null)
            foreach (var p in ports.Where(p => !string.IsNullOrWhiteSpace(p)))
                sb.Append($" --publish {Quote(p)}");
        if (volumes is not null)
            foreach (var v in volumes.Where(v => !string.IsNullOrWhiteSpace(v)))
                sb.Append($" --volume {Quote(v)}");
        if (env is not null)
            foreach (var e in env.Where(e => !string.IsNullOrWhiteSpace(e)))
                sb.Append($" --env {Quote(e)}");
        if (!string.IsNullOrWhiteSpace(network))
            sb.Append($" --network {Quote(network)}");
        if (!string.IsNullOrWhiteSpace(entrypoint))
            sb.Append($" --entrypoint {Quote(entrypoint)}");
        sb.Append($" {Quote(image)}");
        if (!string.IsNullOrWhiteSpace(command))
        {
            // wslc run accepts the command as separate argv tokens, not a single
            // quoted string. Splitting on whitespace lets callers pass "sleep 300"
            // and have it exec as [sleep, 300] instead of a single nonexistent
            // executable named "sleep 300".
            foreach (var token in command.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                sb.Append($" {Quote(token)}");
        }
        return sb.ToString();
    }

    public static string Run(ContainerRunSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);

        var sb = new StringBuilder("run --detach");
        if (!string.IsNullOrWhiteSpace(spec.Name))
            sb.Append($" --name {Quote(spec.Name)}");
        foreach (var port in spec.Ports.Where(port => !string.IsNullOrWhiteSpace(port)))
            sb.Append($" --publish {Quote(port)}");
        foreach (var volume in spec.Volumes.Where(volume => !string.IsNullOrWhiteSpace(volume)))
            sb.Append($" --volume {Quote(volume)}");
        foreach (var env in spec.Environment.Where(entry => !string.IsNullOrWhiteSpace(entry)))
            sb.Append($" --env {Quote(env)}");
        foreach (var tmpfs in spec.Tmpfs.Where(value => !string.IsNullOrWhiteSpace(value)))
            sb.Append($" --tmpfs {Quote(tmpfs)}");
        foreach (var dns in spec.Dns.Where(value => !string.IsNullOrWhiteSpace(value)))
            sb.Append($" --dns {Quote(dns)}");
        foreach (var search in spec.DnsSearch.Where(value => !string.IsNullOrWhiteSpace(value)))
            sb.Append($" --dns-search {Quote(search)}");
        foreach (var option in spec.DnsOptions.Where(value => !string.IsNullOrWhiteSpace(value)))
            sb.Append($" --dns-option {Quote(option)}");
        if (!string.IsNullOrWhiteSpace(spec.Network))
            sb.Append($" --network {Quote(spec.Network)}");
        foreach (var alias in spec.NetworkAliases.Where(value => !string.IsNullOrWhiteSpace(value)))
            sb.Append($" --network-alias {Quote(alias)}");
        AppendLabels(sb, spec.Labels);
        if (!string.IsNullOrWhiteSpace(spec.RestartPolicy))
            sb.Append($" --restart {Quote(spec.RestartPolicy)}");
        if (!string.IsNullOrWhiteSpace(spec.StopSignal))
            sb.Append($" --stop-signal {Quote(spec.StopSignal)}");
        if (spec.StopTimeoutSeconds is not null)
            sb.Append($" --stop-timeout {spec.StopTimeoutSeconds.Value.ToString(CultureInfo.InvariantCulture)}");
        if (!string.IsNullOrWhiteSpace(spec.CpuLimit))
            sb.Append($" --cpus {Quote(spec.CpuLimit)}");
        if (!string.IsNullOrWhiteSpace(spec.MemoryLimit))
            sb.Append($" --memory {Quote(spec.MemoryLimit)}");
        if (spec.PidsLimit is not null)
            sb.Append($" --pids-limit {spec.PidsLimit.Value.ToString(CultureInfo.InvariantCulture)}");
        AppendHealthcheck(sb, spec.Healthcheck);
        if (!string.IsNullOrWhiteSpace(spec.Entrypoint))
            sb.Append($" --entrypoint {Quote(spec.Entrypoint)}");
        sb.Append($" {Quote(spec.Image)}");
        if (!string.IsNullOrWhiteSpace(spec.Command))
        {
            foreach (var token in spec.Command.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                sb.Append($" {Quote(token)}");
        }

        return sb.ToString();
    }

    private static void AppendHealthcheck(StringBuilder sb, ContainerHealthcheckSpec? healthcheck)
    {
        if (healthcheck is null)
            return;
        if (healthcheck.Disabled)
        {
            sb.Append(" --no-healthcheck");
            return;
        }

        if (healthcheck.Test.Count > 0)
        {
            var test = healthcheck.Test.Count > 1
                && (string.Equals(healthcheck.Test[0], "CMD", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(healthcheck.Test[0], "CMD-SHELL", StringComparison.OrdinalIgnoreCase))
                ? string.Join(" ", healthcheck.Test.Skip(1))
                : string.Join(" ", healthcheck.Test);
            sb.Append($" --health-cmd {Quote(test)}");
        }
        if (!string.IsNullOrWhiteSpace(healthcheck.Interval))
            sb.Append($" --health-interval {Quote(healthcheck.Interval)}");
        if (!string.IsNullOrWhiteSpace(healthcheck.Timeout))
            sb.Append($" --health-timeout {Quote(healthcheck.Timeout)}");
        if (healthcheck.Retries is not null)
            sb.Append($" --health-retries {healthcheck.Retries.Value.ToString(CultureInfo.InvariantCulture)}");
        if (!string.IsNullOrWhiteSpace(healthcheck.StartPeriod))
            sb.Append($" --health-start-period {Quote(healthcheck.StartPeriod)}");
    }

    private static void AppendLabels(StringBuilder sb, IReadOnlyDictionary<string, string>? labels)
    {
        if (labels is null || labels.Count == 0)
            return;

        foreach (var pair in labels.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(pair.Key))
                continue;
            sb.Append($" --label {Quote($"{pair.Key}={pair.Value}")}");
        }
    }

    /// <summary>
    /// Renders one argv token for the single command line wslc is started with. Anything a
    /// command-line parser could read as a separator - whitespace, a literal quote, a trailing
    /// backslash - has to be quoted the way the Windows argument parser expects, or a value
    /// like <c>ab"cd</c> silently changes the arguments that follow it. Backslashes are only
    /// special immediately before a closing quote, so they are doubled there and nowhere else.
    /// </summary>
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

    private static string Optional(string flag, string? value) =>
        string.IsNullOrWhiteSpace(value) ? "" : $" {flag} {Quote(value)}";
}
