using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

[assembly: System.Reflection.AssemblyMetadata(Ternary.Gears.Workspaces.TemplateContract.MetadataKey, Ternary.Gears.Workspaces.TemplateContract.Value)]

namespace Ternary.Gears.Workspaces;

/// <summary>
/// What the files Gears writes into a project (the <c>gears-solution</c> template's Worker and API
/// files) need of the <c>Ternary.Gears.Core</c> package they build against (Project-Build-Plan step
/// 4b). Every Core assembly carries its contract in its metadata; before Gears writes its files
/// into a project, the feed's package must carry this one or later, so a feed packed before a
/// template change says so rather than failing a build on missing types.
/// </summary>
/// <remarks>Raise <see cref="Value"/> when a template file starts using Core API an earlier package doesn't have.</remarks>
public static class TemplateContract
{
    /// <summary>The assembly metadata key it's kept under.</summary>
    public const string MetadataKey = "GearsTemplateContract";

    /// <summary>
    /// The contract, as the assembly attribute holds it. 1: the work store with profiles
    /// (<c>AddPipelineStore</c>'s seven type arguments) and node services (<c>IGearsNodeServices</c>).
    /// 2: the Workers' table (<c>AddPipelineStore</c>'s eighth, Project-Build-Plan step 5).
    /// </summary>
    public const string Value = "2";

    /// <summary><see cref="Value"/> as a number.</summary>
    public static int Current => int.Parse(Value, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// The contract a <c>Ternary.Gears.Core</c> package carries, read from its assembly's metadata
    /// without loading it; <see langword="null"/> when it carries none (packed before contracts) or
    /// has no Core assembly.
    /// </summary>
    public static int? Of(string nupkg)
    {
        using var zip = ZipFile.OpenRead(nupkg);
        var entry = zip.Entries.FirstOrDefault(e => e.FullName.StartsWith("lib/", StringComparison.OrdinalIgnoreCase)
            && e.Name.Equals("Ternary.Gears.Core.dll", StringComparison.OrdinalIgnoreCase));
        if (entry is null)
            return null;
        using var bytes = new MemoryStream();
        using (var stream = entry.Open())
            stream.CopyTo(bytes);
        bytes.Position = 0;
        return OfAssembly(bytes);
    }

    /// <summary>The contract an assembly's metadata carries (see <see cref="Of"/>).</summary>
    public static int? OfAssembly(Stream assembly)
    {
        using var pe = new PEReader(assembly, PEStreamOptions.LeaveOpen);
        if (!pe.HasMetadata)
            return null;
        var metadata = pe.GetMetadataReader();
        if (!metadata.IsAssembly)
            return null;
        foreach (var handle in metadata.GetAssemblyDefinition().GetCustomAttributes())
        {
            var attribute = metadata.GetCustomAttribute(handle);
            if (attribute.Constructor.Kind != HandleKind.MemberReference)
                continue;
            var constructor = metadata.GetMemberReference((MemberReferenceHandle)attribute.Constructor);
            if (constructor.Parent.Kind != HandleKind.TypeReference
                || metadata.GetString(metadata.GetTypeReference((TypeReferenceHandle)constructor.Parent).Name) != "AssemblyMetadataAttribute")
                continue;
            var blob = metadata.GetBlobReader(attribute.Value);
            if (blob.ReadUInt16() != 1)
                continue;
            if (blob.ReadSerializedString() == MetadataKey && int.TryParse(blob.ReadSerializedString(), System.Globalization.CultureInfo.InvariantCulture, out var contract))
                return contract;
        }
        return null;
    }
}
