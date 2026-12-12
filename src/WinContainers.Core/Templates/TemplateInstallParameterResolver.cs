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
    private const string VolumeNamePattern = "^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,254}$";

    /// <summary>
    /// Runtime resource names share the volume-name syntax, so a name that reaches the
    /// runtime can never be read as an option or a path.
    /// </summary>
    private const string ResourceNamePattern = VolumeNamePattern;

    private const string ContainerNameTarget = "container_name";
    private const string NetworkNameTarget = "network_name";
    private const string VolumeNameTarget = "volume_name";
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

        ValidateVolumeBindings(plan, values, failures);

        return new TemplateInstallParameterResolution(values, failures);
    }

    /// <summary>
    /// A volume_name value only becomes a volume if it can be bound to exactly one declared
    /// volume: by name when the default names one, or by position when the plan declares a
    /// single volume. Anything else would silently drop the value, so it fails closed.
    /// </summary>
    private static void ValidateVolumeBindings(
        TemplateInstallPlan plan,
        IReadOnlyDictionary<string, string> values,
        List<TemplateInstallParameterFailure> failures)
    {
        var volumes = plan.Service.Volumes;

        foreach (var parameter in plan.Parameters)
        {
            if (parameter.Target != VolumeNameTarget || !values.ContainsKey(parameter.Name))
                continue;

            var boundByName = volumes.Any(volume =>
                string.Equals(volume.Name, parameter.DefaultValue, StringComparison.Ordinal));

            if (boundByName || volumes.Count == 1)
                continue;

            failures.Add(new TemplateInstallParameterFailure(
                parameter.Name,
                "ambiguous_binding",
                $"'{parameter.Name}' cannot be bound to a declared volume: the plan declares {volumes.Count} volumes and the parameter does not name one."));
        }
    }

    private static void Validate(
        TemplateInstallParameterPlan parameter,
        string value,
        List<TemplateInstallParameterFailure> failures)
    {
        switch (parameter.Type)
        {
            case TemplateInstallValidator.IntegerParameterType:
                ValidateInteger(parameter, value, failures);
                return;
            case TemplateInstallValidator.PortParameterType:
                ValidatePort(parameter, value, failures);
                return;
            case TemplateInstallValidator.VolumeNameParameterType:
                ValidateVolumeName(parameter, value, failures);
                return;
        }

        if (parameter.Target is ContainerNameTarget or NetworkNameTarget)
        {
            ValidateResourceName(parameter, value, failures);
            return;
        }

        ValidateString(parameter, value, failures);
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

    private static void ValidateResourceName(
        TemplateInstallParameterPlan parameter,
        string value,
        List<TemplateInstallParameterFailure> failures)
    {
        // A template's declared pattern is authoritative; the built-in syntax only backstops
        // parameters that declare none, so a resource name is never left unvalidated.
        var before = failures.Count;
        ValidateString(parameter, value, failures);

        if (!string.IsNullOrEmpty(parameter.Pattern) || failures.Count > before)
        {
            return;
        }

        if (!Matches(value, ResourceNamePattern))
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
