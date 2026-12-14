using System.Text;

namespace Ternary.Gears.Integrations;

/// <summary>
/// Marks a node project's assembly as an <b>integration</b>: everything Gears needs to work with
/// one outside system. Its node types are listed under its name, and Gears finds its credential
/// shapes (<see cref="CredentialShapeAttribute"/>), its capabilities (such as
/// <see cref="IStorageCapability"/>) and its options (<see cref="IIntegrationOptions"/>) in the
/// same assembly (see <see cref="IntegrationRegistry"/>).
/// </summary>
/// <example><c>[assembly: GearsIntegration("Dropbox", Icon = "brand-dropbox", DocsUrl = "https://www.dropbox.com/developers")]</c></example>
/// <param name="name">What Gears calls it.</param>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false)]
public sealed class GearsIntegrationAttribute(string name) : Attribute
{
    /// <summary>What Gears calls it.</summary>
    public string Name { get; } = name;

    /// <summary>What definitions and storages refer to it by: its name in lower case, with dashes, unless it's set.</summary>
    public string Key
    {
        get => field ?? KeyOf(Name);
        set;
    }

    /// <summary>What it's for, for people.</summary>
    public string? Description { get; set; }

    /// <summary>Its icon: a Tabler icon's name (<c>cloud</c>, <c>brand-dropbox</c>).</summary>
    public string? Icon { get; set; }

    /// <summary>Where the outside system's documentation is.</summary>
    public string? DocsUrl { get; set; }

    /// <summary>A key from a name: lower case letters and digits, with dashes between words.</summary>
    public static string KeyOf(string name)
    {
        var key = new StringBuilder();
        foreach (var c in name.Trim())
        {
            if (char.IsAsciiLetterOrDigit(c))
                key.Append(char.ToLowerInvariant(c));
            else if (key.Length > 0 && key[^1] != '-')
                key.Append('-');
        }
        return key.ToString().TrimEnd('-');
    }
}
