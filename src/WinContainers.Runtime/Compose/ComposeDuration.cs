using System.Globalization;
using System.Text.RegularExpressions;

namespace WinContainers.Runtime.Compose;

/// <summary>
/// Parses Compose duration strings (for example <c>0s</c>, <c>1500ms</c>, or <c>1m30s</c>).
/// Negative and malformed values are rejected rather than silently treated as omitted.
/// </summary>
internal static class ComposeDuration
{
    public static bool TryParse(string? value, out TimeSpan duration)
    {
        duration = TimeSpan.Zero;
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var trimmed = value.Trim();
        if (TimeSpan.TryParse(trimmed, CultureInfo.InvariantCulture, out var parsed))
        {
            if (parsed < TimeSpan.Zero)
                return false;
            duration = parsed;
            return true;
        }

        var total = TimeSpan.Zero;
        var position = 0;
        foreach (Match match in Regex.Matches(trimmed, @"(?<number>[0-9]+(?:\.[0-9]+)?)(?<unit>ns|us|µs|ms|s|m|h)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        {
            if (match.Index != position)
                return false;
            position += match.Length;
            if (!double.TryParse(match.Groups["number"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                return false;
            var unit = match.Groups["unit"].Value.ToLowerInvariant();
            var ticks = unit switch
            {
                "h" => number * TimeSpan.TicksPerHour,
                "m" => number * TimeSpan.TicksPerMinute,
                "s" => number * TimeSpan.TicksPerSecond,
                "ms" => number * TimeSpan.TicksPerMillisecond,
                "us" or "µs" => number * 10,
                "ns" => number / 100,
                _ => -1
            };
            if (ticks < 0 || ticks > TimeSpan.MaxValue.Ticks - total.Ticks)
                return false;
            total += TimeSpan.FromTicks((long)Math.Ceiling(ticks));
        }

        if (position != trimmed.Length || total < TimeSpan.Zero)
            return false;

        duration = total;
        return true;
    }
}
