using System.Globalization;

namespace WinContainers.Core;

public static class WslcCommands
{
    public static string Version() => "--version";

    public static string ContainerPs() => "container ps --all --format json";

    public static string ContainerStart(string id) => $"container start {Quote(id)}";

    public static string ContainerStop(string id) => $"container stop {Quote(id)}";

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

    public static string ImageLs() => "image ls --format json";

    public static string ImagePull(string image) => $"image pull {Quote(image)}";

    public static string ImageLoad(string path) => $"image load --input {Quote(path)}";

    public static string ImageRemove(string id) => $"image rm --force {Quote(id)}";

    public static string ImageInspect(string id) => $"image inspect {Quote(id)}";

    public static string VolumeLs() => "volume ls --format json";

    public static string VolumeCreate(string name) => $"volume create {Quote(name)}";

    public static string VolumeRemove(string name) => $"volume rm {Quote(name)}";

    public static string VolumeInspect(string name) => $"volume inspect {Quote(name)}";

    public static string NetworkLs() => "network ls --format json";

    public static string NetworkCreate(string name) => $"network create {Quote(name)}";

    public static string NetworkRemove(string name) => $"network rm {Quote(name)}";

    public static string NetworkInspect(string name) => $"network inspect {Quote(name)}";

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
