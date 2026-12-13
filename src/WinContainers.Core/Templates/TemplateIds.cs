using System.Text;

namespace WinContainers.Core.Templates;

/// <summary>
/// The single derivation of a Template's stable public identity. Once the versioned
/// installable schema publishes an explicit template ID it takes precedence; until then
/// the ID is a deterministic lowercase slug of the entry name.
/// </summary>
public static class TemplateIds
{
    public static string FromName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "";

        var builder = new StringBuilder(name.Length);
        var separatorPending = false;

        foreach (var character in name.Trim())
        {
            if (char.IsLetterOrDigit(character))
            {
                if (separatorPending && builder.Length > 0)
                    builder.Append('-');

                separatorPending = false;
                builder.Append(char.ToLowerInvariant(character));
            }
            else
            {
                separatorPending = true;
            }
        }

        return builder.ToString();
    }

    public static string For(TemplateCatalogEntry entry)
    {
        var declared = entry.Install?.TemplateId;
        return string.IsNullOrWhiteSpace(declared) ? FromName(entry.Name) : declared;
    }
}
