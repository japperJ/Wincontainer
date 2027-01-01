using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace WinContainers.Runtime.Compose;

/// <summary>
/// Loads YAML through YamlDotNet's node representation model only. No object deserialization
/// or CLR type activation is performed; local/custom tags are rejected, anchors and merge
/// keys are resolved, and block scalar values are preserved.
/// </summary>
internal static class ComposeYamlLoader
{
    private const int MaxDepth = 100;

    private static readonly HashSet<string> AllowedGlobalTags = new(StringComparer.Ordinal)
    {
        "tag:yaml.org,2002:str",
        "tag:yaml.org,2002:int",
        "tag:yaml.org,2002:float",
        "tag:yaml.org,2002:bool",
        "tag:yaml.org,2002:null",
        "tag:yaml.org,2002:seq",
        "tag:yaml.org,2002:map",
        "tag:yaml.org,2002:timestamp",
        "tag:yaml.org,2002:merge"
    };

    public static Dictionary<string, object?> LoadDictionary(string yaml, Func<string, string?>? lookup)
    {
        if (string.IsNullOrWhiteSpace(yaml))
            throw new ComposeParseException("The Compose YAML is empty.");

        YamlStream stream;
        try
        {
            stream = new YamlStream();
            using var reader = new StringReader(yaml);
            stream.Load(reader);
        }
        catch (YamlException ex)
        {
            // Only report the position: YamlDotNet messages can quote the offending scalar,
            // which could be a secret value.
            throw new ComposeParseException(
                $"Invalid Compose YAML at line {ex.Start.Line}, column {ex.Start.Column}.",
                ex);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            throw new ComposeParseException("Invalid Compose YAML.", ex);
        }

        if (stream.Documents.Count != 1)
            throw new ComposeParseException("A Compose file must contain exactly one YAML document.");

        if (stream.Documents[0].RootNode is not YamlMappingNode root)
            throw new ComposeParseException("The Compose file root must be a mapping.");

        var stack = new HashSet<YamlNode>(ReferenceEqualityComparer.Instance);
        var converted = ConvertNode(root, lookup, stack, 0);
        if (converted is not Dictionary<string, object?> mapping)
            throw new ComposeParseException("The Compose file root must be a mapping.");

        return mapping;
    }

    private static object? ConvertNode(
        YamlNode node,
        Func<string, string?>? lookup,
        HashSet<YamlNode> stack,
        int depth)
    {
        if (depth > MaxDepth)
            throw new ComposeParseException("The Compose YAML nesting is too deep.");

        ValidateTag(node);

        if (!stack.Add(node))
            throw new ComposeParseException("Cyclic YAML anchors are not supported.");

        try
        {
            switch (node)
            {
                case YamlScalarNode scalar:
                    if (IsNullScalar(scalar))
                        return null;
                    var value = scalar.Value ?? string.Empty;
                    return lookup is null ? value : ComposeInterpolation.Interpolate(value, lookup);

                case YamlSequenceNode sequence:
                {
                    var list = new List<object?>(sequence.Children.Count);
                    foreach (var child in sequence.Children)
                        list.Add(ConvertNode(child, lookup, stack, depth + 1));
                    return list;
                }

                case YamlMappingNode mapping:
                {
                    var result = new Dictionary<string, object?>(StringComparer.Ordinal);
                    var merges = new List<YamlNode>();
                    foreach (var pair in mapping.Children)
                    {
                        var key = ReadKey(pair.Key);
                        if (key == "<<"
                            && pair.Key is YamlScalarNode keyScalar
                            && keyScalar.Style == ScalarStyle.Plain)
                        {
                            merges.Add(pair.Value);
                            continue;
                        }

                        if (result.ContainsKey(key))
                            throw new ComposeParseException($"Duplicate YAML key '{key}'.");

                        result[key] = ConvertNode(pair.Value, lookup, stack, depth + 1);
                    }

                    foreach (var mergeNode in merges)
                        ApplyMerge(result, mergeNode, lookup, stack, depth + 1);

                    return result;
                }

                default:
                    throw new ComposeParseException("Invalid Compose YAML.");
            }
        }
        finally
        {
            stack.Remove(node);
        }
    }

    private static void ApplyMerge(
        Dictionary<string, object?> target,
        YamlNode mergeNode,
        Func<string, string?>? lookup,
        HashSet<YamlNode> stack,
        int depth)
    {
        if (mergeNode is YamlMappingNode)
        {
            if (ConvertNode(mergeNode, lookup, stack, depth) is not Dictionary<string, object?> merged)
                throw new ComposeParseException("YAML merge key '<<' must reference a mapping or list of mappings.");

            foreach (var pair in merged)
            {
                if (!target.ContainsKey(pair.Key))
                    target[pair.Key] = pair.Value;
            }

            return;
        }

        if (mergeNode is YamlSequenceNode sequence)
        {
            foreach (var child in sequence.Children)
            {
                if (child is not YamlMappingNode)
                    throw new ComposeParseException("YAML merge key '<<' must reference a mapping or list of mappings.");

                if (ConvertNode(child, lookup, stack, depth) is not Dictionary<string, object?> merged)
                    throw new ComposeParseException("YAML merge key '<<' must reference a mapping or list of mappings.");

                // Earlier entries in a merge sequence take precedence.
                foreach (var pair in merged)
                {
                    if (!target.ContainsKey(pair.Key))
                        target[pair.Key] = pair.Value;
                }
            }

            return;
        }

        throw new ComposeParseException("YAML merge key '<<' must reference a mapping or list of mappings.");
    }

    private static bool IsNullScalar(YamlScalarNode scalar)
    {
        if (!scalar.Tag.IsEmpty && !scalar.Tag.IsNonSpecific
            && string.Equals(scalar.Tag.Value, "tag:yaml.org,2002:null", StringComparison.Ordinal))
        {
            return true;
        }

        if (scalar.Style != ScalarStyle.Plain)
            return false;

        var value = scalar.Value;
        return string.IsNullOrEmpty(value)
            || value == "~"
            || string.Equals(value, "null", StringComparison.OrdinalIgnoreCase);
    }

    private static string ReadKey(YamlNode node)
    {
        if (node is not YamlScalarNode scalar || string.IsNullOrWhiteSpace(scalar.Value))
            throw new ComposeParseException("A Compose mapping key must be a non-empty scalar.");
        return scalar.Value;
    }

    private static void ValidateTag(YamlNode node)
    {
        var tag = node.Tag;
        if (tag.IsEmpty || tag.IsNonSpecific)
            return;

        if (tag.IsLocal || !AllowedGlobalTags.Contains(tag.Value))
            throw new ComposeParseException("Custom YAML tags are not supported in Compose files.");
    }
}
