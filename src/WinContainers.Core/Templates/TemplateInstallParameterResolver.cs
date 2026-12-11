using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WinContainers.Core.Templates;

/// <summary>
/// A single reason an Install Parameter input cannot be resolved into a preview value.
/// Failures name the parameter and the violated bound; they never echo the supplied value.
/// </summary>
public sealed record TemplateInstallParameterFailure(string Parameter, string Reason, string Message);

/// <summary>
/// The resolved Install Parameter values for a preview, plus every input failure found.
/// </summary>
public sealed record TemplateInstallParameterResolution(
    IReadOnlyDictionary<string, string> Values,
    IReadOnlyList<TemplateInstallParameterFailure> Failures)
{
    public bool IsSuccess => Failures.Count == 0;
}

/// <summary>
/// Resolves caller-supplied Install Parameter inputs against the declared plan. Values are
/// always strings: the preview shows exactly what would be applied, never a secret.
/// </summary>
public static class TemplateInstallParameterResolver
{
    private const string IntegerType = "integer";
    private const string PortType = "port";
    private const string VolumeNameType = "volume_name";
    private const string VolumeNamePattern = "^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,254}$";
    private const int MinPort = 1;
    private const int MaxPort = 65535;

    private static readonly IReadOnlyDictionary<string, JsonElement> EmptyInputs =
        new Dictionary<string, JsonElement>(StringComparer.Ordinal);

    public static TemplateInstallParameterResolution Resolve(
        TemplateInstallPlan plan,
        IReadOnlyDictionary<string, JsonElement>? inputs = null)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var failures = new List<TemplateInstallParameterFailure>();

        var declared = plan.Parameters.ToDictionary(parameter => parameter.Name, StringComparer.Ordinal);
        var acceptedNames = string.Join(", ", plan.Parameters.Select(parameter => parameter.Name));

        foreach (var input in inputs ?? EmptyInputs)
        {
            if (!declared.ContainsKey(input.Key))
            {
                failures.Add(new TemplateInstallParameterFailure(
                    input.Key,
                    "unknown_parameter",
                    $"'{input.Key}' is not a declared Install Parameter. Accepted names: {acceptedNames}."));
            }
        }

        foreach (var parameter in plan.Parameters)
        {
            string value;

            if (inputs is not null && inputs.TryGetValue(parameter.Name, out var supplied))
            {
                if (supplied.ValueKind != JsonValueKind.String)
                {
                    failures.Add(new TemplateInstallParameterFailure(
                        parameter.Name,
                        "type_mismatch",
                        $"'{parameter.Name}' must be supplied as a string; received a JSON {DescribeValueKind(supplied.ValueKind)}."));

                    continue;
                }

                value = supplied.GetString() ?? string.Empty;
            }
            else if (string.IsNullOrEmpty(parameter.DefaultValue))
            {
                if (parameter.Required)
                {
                    failures.Add(new TemplateInstallParameterFailure(
                        parameter.Name,
                        "missing",
                        $"'{parameter.Name}' is required and no value was supplied."));
                }

                continue;
            }
            else
            {
                value = parameter.DefaultValue;
            }

            values[parameter.Name] = value;
            Validate(parameter, value, failures);
        }

        return new TemplateInstallParameterResolution(values, failures);
    }

    private static void Validate(
        TemplateInstallParameterPlan parameter,
        string value,
        List<TemplateInstallParameterFailure> failures)
    {
        switch (parameter.Type)
        {
            case IntegerType:
                ValidateInteger(parameter, value, failures);
                return;
            case PortType:
                ValidatePort(parameter, value, failures);
                return;
            case VolumeNameType:
                ValidateVolumeName(parameter, value, failures);
                return;
            default:
                ValidateString(parameter, value, failures);
                return;
        }
    }

    private static void ValidateInteger(
        TemplateInstallParameterPlan parameter,
        string value,
        List<TemplateInstallParameterFailure> failures)
    {
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
        {
            failures.Add(new TemplateInstallParameterFailure(
                parameter.Name,
                "invalid_value",
                $"'{parameter.Name}' must be a whole number."));

            return;
        }

        if (parameter.Minimum is { } minimum && number < minimum)
        {
            failures.Add(new TemplateInstallParameterFailure(
                parameter.Name,
                "out_of_range",
                $"'{parameter.Name}' must be between {minimum} and {parameter.Maximum?.ToString(CultureInfo.InvariantCulture) ?? "no maximum"}."));

            return;
        }

        if (parameter.Maximum is { } maximum && number > maximum)
        {
            failures.Add(new TemplateInstallParameterFailure(
                parameter.Name,
                "out_of_range",
                $"'{parameter.Name}' must be between {parameter.Minimum?.ToString(CultureInfo.InvariantCulture) ?? "no minimum"} and {maximum}."));
        }
    }

    private static void ValidatePort(
        TemplateInstallParameterPlan parameter,
        string value,
        List<TemplateInstallParameterFailure> failures)
    {
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var port))
        {
            failures.Add(new TemplateInstallParameterFailure(
                parameter.Name,
                "invalid_value",
                $"'{parameter.Name}' must be a whole number host port."));

            return;
        }

        if (port is < MinPort or > MaxPort)
        {
            failures.Add(new TemplateInstallParameterFailure(
                parameter.Name,
                "out_of_range",
                $"'{parameter.Name}' must be a host port between {MinPort} and {MaxPort}."));
        }
    }

    private static void ValidateVolumeName(
        TemplateInstallParameterPlan parameter,
        string value,
        List<TemplateInstallParameterFailure> failures)
    {
        if (!Matches(value, VolumeNamePattern))
        {
            failures.Add(new TemplateInstallParameterFailure(
                parameter.Name,
                "invalid_value",
                $"'{parameter.Name}' must be 1 to 255 characters of letters, digits, '_', '.' or '-', starting with a letter or digit."));
        }
    }

    private static void ValidateString(
        TemplateInstallParameterPlan parameter,
        string value,
        List<TemplateInstallParameterFailure> failures)
    {
        if (parameter.MinLength is { } minimumLength && value.Length < minimumLength)
        {
            failures.Add(new TemplateInstallParameterFailure(
                parameter.Name,
                "out_of_range",
                $"'{parameter.Name}' must be at least {minimumLength} characters."));

            return;
        }

        if (parameter.MaxLength is { } maximumLength && value.Length > maximumLength)
        {
            failures.Add(new TemplateInstallParameterFailure(
                parameter.Name,
                "out_of_range",
                $"'{parameter.Name}' must be at most {maximumLength} characters."));

            return;
        }

        if (!string.IsNullOrEmpty(parameter.Pattern) && !Matches(value, parameter.Pattern))
        {
            failures.Add(new TemplateInstallParameterFailure(
                parameter.Name,
                "pattern_mismatch",
                $"'{parameter.Name}' must match the pattern {parameter.Pattern}."));
        }
    }

    private static bool Matches(string value, string pattern)
    {
        try
        {
            return Regex.IsMatch(value, pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static string DescribeValueKind(JsonValueKind kind) => kind switch
    {
        JsonValueKind.Number => "number",
        JsonValueKind.True or JsonValueKind.False => "boolean",
        JsonValueKind.Array => "array",
        JsonValueKind.Object => "object",
        JsonValueKind.Null => "null",
        _ => "value",
    };
}
