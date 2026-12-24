using System.Text;

namespace WinContainers.Runtime.Compose;

/// <summary>
/// Safe Compose variable interpolation with the full operator set (<c>:-</c>, <c>-</c>,
/// <c>:?</c>, <c>?</c>, <c>:+</c>, <c>+</c>) and <c>$$</c> escaping. Error messages only
/// identify the missing variable name and never echo values or raw YAML.
/// </summary>
public static class ComposeInterpolation
{
    public static string Interpolate(string? input, Func<string, string?> lookup)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        if (string.IsNullOrEmpty(input))
            return input ?? string.Empty;

        var output = new StringBuilder(input.Length);
        var index = 0;
        while (index < input.Length)
        {
            var character = input[index];
            if (character != '$')
            {
                output.Append(character);
                index++;
                continue;
            }

            if (index + 1 >= input.Length)
            {
                output.Append('$');
                index++;
                continue;
            }

            var next = input[index + 1];
            if (next == '$')
            {
                output.Append('$');
                index += 2;
                continue;
            }

            if (next == '{')
            {
                var close = FindClosingBrace(input, index + 2);
                if (close < 0)
                    throw new ComposeParseException("Invalid Compose interpolation expression.");

                var expression = input[(index + 2)..close];
                output.Append(EvaluateExpression(expression, lookup));
                index = close + 1;
                continue;
            }

            if (IsNameStart(next))
            {
                var end = index + 2;
                while (end < input.Length && IsNameCharacter(input[end]))
                    end++;

                var name = input[(index + 1)..end];
                output.Append(lookup(name) ?? string.Empty);
                index = end;
                continue;
            }

            output.Append('$');
            index++;
        }

        return output.ToString();
    }

    private static string EvaluateExpression(string expression, Func<string, string?> lookup)
    {
        if (string.IsNullOrEmpty(expression) || !IsNameStart(expression[0]))
            throw new ComposeParseException("Invalid Compose interpolation expression.");

        var nameEnd = 1;
        while (nameEnd < expression.Length && IsNameCharacter(expression[nameEnd]))
            nameEnd++;

        var name = expression[..nameEnd];
        var rest = expression[nameEnd..];
        if (rest.Length == 0)
            return lookup(name) ?? string.Empty;

        var colon = false;
        var operatorIndex = 0;
        if (rest[0] == ':')
        {
            if (rest.Length < 2)
                throw new ComposeParseException("Invalid Compose interpolation expression.");
            colon = true;
            operatorIndex = 1;
        }

        var operatorCharacter = rest[operatorIndex];
        if (operatorCharacter is not ('-' or '?' or '+'))
            throw new ComposeParseException("Invalid Compose interpolation expression.");

        var argument = rest[(operatorIndex + 1)..];
        var value = lookup(name);
        var isSet = value is not null;
        var isNonEmpty = !string.IsNullOrEmpty(value);

        return (operatorCharacter, colon) switch
        {
            ('-', true) => isNonEmpty ? value! : Interpolate(argument, lookup),
            ('-', false) => isSet ? value! : Interpolate(argument, lookup),
            ('?', true) => isNonEmpty
                ? value!
                : throw new ComposeParseException($"Required variable '{name}' is not set or is empty."),
            ('?', false) => isSet
                ? value!
                : throw new ComposeParseException($"Required variable '{name}' is not set."),
            ('+', true) => isNonEmpty ? Interpolate(argument, lookup) : string.Empty,
            ('+', false) => isSet ? Interpolate(argument, lookup) : string.Empty,
            _ => throw new ComposeParseException("Invalid Compose interpolation expression.")
        };
    }

    private static int FindClosingBrace(string input, int start)
    {
        var depth = 1;
        for (var index = start; index < input.Length; index++)
        {
            var character = input[index];
            if (character == '{')
            {
                depth++;
            }
            else if (character == '}')
            {
                depth--;
                if (depth == 0)
                    return index;
            }
        }

        return -1;
    }

    private static bool IsNameStart(char character)
        => char.IsAsciiLetter(character) || character == '_';

    private static bool IsNameCharacter(char character)
        => char.IsAsciiLetterOrDigit(character) || character == '_';
}
