using System.Globalization;

namespace WinContainers.Runtime.Compose;

/// <summary>
/// Parsed short-form Compose port specification used by parser validation and whole-graph
/// duplicate host-port preflight. The normalized values are value-free and safe for diagnostics.
/// </summary>
internal sealed record ComposePortBinding(
    string? HostIp,
    bool HasPublishedPort,
    int PublishedStart,
    int PublishedEnd,
    int TargetStart,
    int TargetEnd,
    string Protocol)
{
    public static bool TryParse(string? value, out ComposePortBinding? binding, out string? error)
    {
        binding = null;
        error = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            error = "The port entry is empty.";
            return false;
        }

        var text = value.Trim();
        var protocol = "tcp";
        var slash = text.LastIndexOf('/');
        if (slash >= 0)
        {
            protocol = text[(slash + 1)..].Trim().ToLowerInvariant();
            text = text[..slash];
            if (protocol is not ("tcp" or "udp" or "sctp"))
            {
                error = "The port protocol must be tcp, udp, or sctp.";
                return false;
            }
        }

        string? hostIp = null;
        var remainder = text;
        if (remainder.StartsWith('['))
        {
            var closing = remainder.IndexOf(']');
            if (closing <= 1 || closing + 1 >= remainder.Length || remainder[closing + 1] != ':')
            {
                error = "The IPv6 host address in the port entry is invalid.";
                return false;
            }

            hostIp = remainder[1..closing];
            remainder = remainder[(closing + 2)..];
        }

        var parts = remainder.Split(':');
        if (parts.Length > 3)
        {
            error = "The port entry has too many ':' separated segments.";
            return false;
        }

        string? publishedText = null;
        string targetText;
        if (parts.Length == 1)
        {
            targetText = parts[0];
        }
        else if (parts.Length == 2)
        {
            if (hostIp is not null)
            {
                error = "The port entry has an unexpected segment after the host address.";
                return false;
            }

            publishedText = parts[0];
            targetText = parts[1];
        }
        else
        {
            if (hostIp is not null)
            {
                error = "The port entry mixes bracketed and unbracketed host address syntax.";
                return false;
            }

            hostIp = parts[0].Trim();
            publishedText = parts[1];
            targetText = parts[2];
        }

        if (!TryParseRange(targetText, out var targetStart, out var targetEnd))
        {
            error = "The container port must be a number from 1 to 65535 or a valid range.";
            return false;
        }

        var hasPublished = !string.IsNullOrWhiteSpace(publishedText);
        var publishedStart = 0;
        var publishedEnd = 0;
        if (hasPublished)
        {
            if (!TryParseRange(publishedText!, out publishedStart, out publishedEnd))
            {
                error = "The published port must be a number from 1 to 65535 or a valid range.";
                return false;
            }

            if ((publishedEnd - publishedStart) != (targetEnd - targetStart))
            {
                error = "The published port range must match the container port range length.";
                return false;
            }

            if (string.IsNullOrWhiteSpace(hostIp))
                hostIp = null;
        }

        binding = new ComposePortBinding(
            hostIp,
            hasPublished,
            publishedStart,
            publishedEnd,
            targetStart,
            targetEnd,
            protocol);
        return true;
    }

    public bool ConflictsWith(ComposePortBinding other)
    {
        if (!HasPublishedPort || !other.HasPublishedPort)
            return false;
        if (!string.Equals(Protocol, other.Protocol, StringComparison.OrdinalIgnoreCase))
            return false;
        if (!RangesOverlap(PublishedStart, PublishedEnd, other.PublishedStart, other.PublishedEnd))
            return false;
        return HostIpsConflict(HostIp, other.HostIp);
    }

    private static bool RangesOverlap(int firstStart, int firstEnd, int secondStart, int secondEnd) =>
        firstStart <= secondEnd && secondStart <= firstEnd;

    private static bool HostIpsConflict(string? first, string? second)
    {
        if (IsWildcard(first) || IsWildcard(second))
            return true;
        return string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsWildcard(string? hostIp) =>
        string.IsNullOrWhiteSpace(hostIp)
        || string.Equals(hostIp, "0.0.0.0", StringComparison.Ordinal)
        || string.Equals(hostIp, "::", StringComparison.Ordinal);

    private static bool TryParseRange(string text, out int start, out int end)
    {
        start = 0;
        end = 0;
        var trimmed = text.Trim();
        if (trimmed.Length == 0)
            return false;
        var dash = trimmed.IndexOf('-');
        if (dash < 0)
        {
            if (!int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out start))
                return false;
            end = start;
            return start is >= 1 and <= 65535;
        }

        if (dash != trimmed.LastIndexOf('-'))
            return false;
        if (!int.TryParse(trimmed[..dash], NumberStyles.None, CultureInfo.InvariantCulture, out start)
            || !int.TryParse(trimmed[(dash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out end))
        {
            return false;
        }

        return start is >= 1 and <= 65535
            && end is >= 1 and <= 65535
            && start <= end;
    }
}
