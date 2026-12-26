using System.Text.RegularExpressions;
using FluentAssertions;

namespace WinContainers.Tests.Unit;

/// <summary>
/// Shared helpers for source-contract tests that inspect App/Core files the unit test
/// project cannot reference directly.
/// </summary>
internal static class TestSource
{
    public static string ReadRepository(params string[] segments) =>
        File.ReadAllText(GetRepositoryPath(segments));

    public static string GetRepositoryPath(params string[] segments)
    {
        var pathParts = new List<string>
        {
            AppContext.BaseDirectory,
            "..",
            "..",
            "..",
            "..",
            ".."
        };
        pathParts.AddRange(segments);
        return Path.GetFullPath(Path.Combine(pathParts.ToArray()));
    }

    public static string ExtractMethod(string source, string methodName)
    {
        var lines = source.Replace("\r\n", "\n").Split('\n');
        var signature = new Regex($@"\b{Regex.Escape(methodName)}\s*\(");
        for (var index = 0; index < lines.Length; index++)
        {
            var trimmed = lines[index].TrimStart();
            if (trimmed.Length == lines[index].Length ||
                !(trimmed.StartsWith("private ", StringComparison.Ordinal)
                  || trimmed.StartsWith("public ", StringComparison.Ordinal)
                  || trimmed.StartsWith("internal ", StringComparison.Ordinal)
                  || trimmed.StartsWith("protected ", StringComparison.Ordinal)
                  || trimmed.StartsWith("static ", StringComparison.Ordinal))
                || !signature.IsMatch(lines[index]))
            {
                continue;
            }

            var indent = lines[index][..(lines[index].Length - trimmed.Length)];
            var closing = indent + "}";
            for (var end = index + 1; end < lines.Length; end++)
            {
                if (lines[end].TrimEnd() == closing)
                {
                    return string.Join("\n", lines[index..(end + 1)]);
                }
            }
        }

        throw new InvalidOperationException($"Method '{methodName}' was not found in the source.");
    }

    public static string ExtractBlockAfter(string source, string marker)
    {
        var markerIndex = source.IndexOf(marker, StringComparison.Ordinal);
        markerIndex.Should().BeGreaterThanOrEqualTo(0, $"'{marker}' should exist");
        var openIndex = source.IndexOf('{', markerIndex + marker.Length);
        openIndex.Should().BeGreaterThan(markerIndex, $"'{marker}' should open a block");
        var depth = 0;
        for (var index = openIndex; index < source.Length; index++)
        {
            if (source[index] == '{')
            {
                depth++;
            }
            else if (source[index] == '}')
            {
                depth--;
                if (depth == 0)
                {
                    return source[(openIndex + 1)..index];
                }
            }
        }

        throw new InvalidOperationException($"Block after '{marker}' was not closed.");
    }

    public static string ExtractXamlOpeningTag(string xaml, string xName)
    {
        var marker = $"x:Name=\"{xName}\"";
        var index = xaml.IndexOf(marker, StringComparison.Ordinal);
        index.Should().BeGreaterThanOrEqualTo(0, $"expected XAML element x:Name='{xName}'");
        var start = xaml.LastIndexOf('<', index);
        start.Should().BeGreaterThanOrEqualTo(0);
        var end = xaml.IndexOf('>', index);
        end.Should().BeGreaterThan(index);
        return xaml[start..(end + 1)];
    }
}
