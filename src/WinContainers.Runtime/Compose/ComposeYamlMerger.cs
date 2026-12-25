namespace WinContainers.Runtime.Compose;

/// <summary>
/// Merges already-safe YAML trees using Compose override precedence. Mappings merge
/// recursively, environment/labels merge by key, volumes merge by target, multi-value lists
/// concatenate, and scalar/replace keys use the override value.
/// </summary>
internal static class ComposeYamlMerger
{
    private static readonly HashSet<string> ConcatenatedListKeys = new(StringComparer.Ordinal)
    {
        "ports",
        "expose",
        "external_links",
        "dns",
        "dns_search",
        "dns_opt",
        "tmpfs",
        "cap_add",
        "cap_drop"
    };

    private static readonly HashSet<string> UnionListKeys = new(StringComparer.Ordinal)
    {
        "profiles"
    };

    private static readonly HashSet<string> ReplaceKeys = new(StringComparer.Ordinal)
    {
        "command",
        "entrypoint"
    };

    public static Dictionary<string, object?> MergeRoot(
        Dictionary<string, object?> baseRoot,
        Dictionary<string, object?> overrideRoot)
        => MergeMappings(baseRoot, overrideRoot, parentKey: null);

    private static Dictionary<string, object?> MergeMappings(
        Dictionary<string, object?> baseMap,
        Dictionary<string, object?> overrideMap,
        string? parentKey)
    {
        var result = new Dictionary<string, object?>(baseMap, StringComparer.Ordinal);
        foreach (var pair in overrideMap)
        {
            var key = pair.Key;
            if (!result.TryGetValue(key, out var baseValue))
            {
                result[key] = pair.Value;
                continue;
            }

            if (ReplaceKeys.Contains(key))
            {
                result[key] = pair.Value;
                continue;
            }

            if (key == "environment" || key == "labels")
            {
                result[key] = MergeKeyedMapOrList(baseValue, pair.Value);
                continue;
            }

            if (key == "volumes" && baseValue is List<object?> && pair.Value is List<object?>)
            {
                result[key] = MergeVolumes((List<object?>)baseValue, (List<object?>)pair.Value);
                continue;
            }

            if (key == "env_file")
            {
                result[key] = MergeEnvFiles(baseValue, pair.Value);
                continue;
            }

            if (key == "depends_on")
            {
                result[key] = MergeDependsOn(baseValue, pair.Value);
                continue;
            }

            if (key == "networks")
            {
                result[key] = MergeNetworks(baseValue, pair.Value);
                continue;
            }

            if (baseValue is List<object?> baseList && pair.Value is List<object?> overrideList)
            {
                if (ConcatenatedListKeys.Contains(key))
                {
                    var combined = new List<object?>(baseList);
                    combined.AddRange(overrideList);
                    result[key] = combined;
                    continue;
                }

                if (UnionListKeys.Contains(key))
                {
                    result[key] = UnionList(baseList, overrideList);
                    continue;
                }

                result[key] = overrideList;
                continue;
            }

            if (baseValue is Dictionary<string, object?> baseChild
                && pair.Value is Dictionary<string, object?> overrideChild)
            {
                result[key] = MergeMappings(baseChild, overrideChild, parentKey: key);
                continue;
            }

            result[key] = pair.Value;
        }

        return result;
    }

    private static object MergeKeyedMapOrList(object? baseValue, object? overrideValue)
    {
        var merged = ToKeyedMap(baseValue);
        foreach (var pair in ToKeyedMap(overrideValue))
            merged[pair.Key] = pair.Value;
        return merged;
    }

    private static Dictionary<string, object?> ToKeyedMap(object? value)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (value is Dictionary<string, object?> map)
        {
            foreach (var pair in map)
                result[pair.Key] = pair.Value;
            return result;
        }

        if (value is List<object?> list)
        {
            foreach (var item in list)
            {
                if (item is not string entry)
                    continue;
                var separator = entry.IndexOf('=', StringComparison.Ordinal);
                if (separator < 0)
                {
                    result[entry] = null;
                }
                else
                {
                    result[entry[..separator]] = entry[(separator + 1)..];
                }
            }
        }

        return result;
    }

    private static object MergeEnvFiles(object? baseValue, object? overrideValue)
    {
        var combined = new List<object?>();
        combined.AddRange(ToSequence(baseValue));
        combined.AddRange(ToSequence(overrideValue));
        return combined;
    }

    private static List<object?> ToSequence(object? value)
    {
        if (value is null)
            return [];
        if (value is List<object?> list)
            return [.. list];
        return [value];
    }

    private static object MergeDependsOn(object? baseValue, object? overrideValue)
    {
        var merged = ToDependencyMap(baseValue);
        foreach (var pair in ToDependencyMap(overrideValue))
            merged[pair.Key] = pair.Value;
        return merged;
    }

    private static Dictionary<string, object?> ToDependencyMap(object? value)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (value is Dictionary<string, object?> map)
        {
            foreach (var pair in map)
            {
                result[pair.Key] = pair.Value ?? new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["condition"] = "service_started"
                };
            }
            return result;
        }

        if (value is List<object?> list)
        {
            foreach (var item in list)
            {
                if (item is string entry && !string.IsNullOrWhiteSpace(entry))
                {
                    result[entry] = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["condition"] = "service_started"
                    };
                }
            }
        }

        return result;
    }

    private static Dictionary<string, object?> ToNullableKeyedMap(object? value)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (value is Dictionary<string, object?> map)
        {
            foreach (var pair in map)
                result[pair.Key] = pair.Value;
            return result;
        }

        if (value is List<object?> list)
        {
            foreach (var item in list)
            {
                if (item is string entry)
                    result[entry] = null;
            }
        }

        return result;
    }

    private static object MergeNetworks(object? baseValue, object? overrideValue)
    {
        if (baseValue is List<object?> baseList && overrideValue is List<object?> overrideList)
            return UnionList(baseList, overrideList);

        var merged = ToNullableKeyedMap(baseValue);
        if (overrideValue is Dictionary<string, object?> overrideMap)
        {
            foreach (var pair in overrideMap)
            {
                if (merged.TryGetValue(pair.Key, out var baseChild)
                    && baseChild is Dictionary<string, object?> baseNetwork
                    && pair.Value is Dictionary<string, object?> overrideNetwork)
                {
                    merged[pair.Key] = MergeMappings(baseNetwork, overrideNetwork, parentKey: "network");
                }
                else
                {
                    merged[pair.Key] = pair.Value;
                }
            }
        }
        else
        {
            foreach (var pair in ToNullableKeyedMap(overrideValue))
                merged[pair.Key] = pair.Value;
        }

        return merged;
    }

    private static List<object?> MergeVolumes(List<object?> baseList, List<object?> overrideList)
    {
        var result = new List<object?>(baseList);
        var targets = new List<string?>(baseList.Count);
        foreach (var entry in baseList)
            targets.Add(GetVolumeTarget(entry));

        foreach (var entry in overrideList)
        {
            var target = GetVolumeTarget(entry);
            var existingIndex = target is null
                ? -1
                : targets.FindIndex(candidate => string.Equals(candidate, target, StringComparison.Ordinal));
            if (existingIndex >= 0)
            {
                result[existingIndex] = entry;
                targets[existingIndex] = target;
            }
            else
            {
                result.Add(entry);
                targets.Add(target);
            }
        }

        return result;
    }

    private static string? GetVolumeTarget(object? entry)
    {
        if (entry is Dictionary<string, object?> map
            && map.TryGetValue("target", out var targetNode)
            && targetNode is string target
            && !string.IsNullOrWhiteSpace(target))
        {
            return target;
        }

        if (entry is not string value)
            return null;

        var segments = new List<string>();
        var current = new System.Text.StringBuilder();
        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            if (character == ':'
                && !(current.Length == 1
                    && char.IsLetter(current[0])
                    && index + 1 < value.Length
                    && (value[index + 1] == '\\' || value[index + 1] == '/')))
            {
                segments.Add(current.ToString());
                current.Clear();
                continue;
            }

            current.Append(character);
        }

        segments.Add(current.ToString());
        return segments.Count >= 2 ? segments[1].Trim() : null;
    }

    private static List<object?> UnionList(List<object?> first, List<object?> second)
    {
        var result = new List<object?>(first);
        foreach (var item in second)
        {
            if (!result.Any(existing => Equals(existing, item)))
                result.Add(item);
        }

        return result;
    }
}
