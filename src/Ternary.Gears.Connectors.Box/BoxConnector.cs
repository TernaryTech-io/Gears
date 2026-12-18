using Ternary.Gears.Connectors;
using Ternary.Gears.Connectors.Box;

[assembly: GearsConnector("Box", Key = BoxConnector.Key, Icon = "box",
    Description = "A Box folder as connected storage, with a folder picker and nodes.",
    DocsUrl = "https://developer.box.com/reference/")]

namespace Ternary.Gears.Connectors.Box;

/// <summary>The Box connector's names.</summary>
public static class BoxConnector
{
    /// <summary>The connector's key.</summary>
    public const string Key = "box";

    /// <summary>The storage kind's key.</summary>
    public const string StorageKind = "Box";

    /// <summary>The folder picker's key.</summary>
    public const string Folders = "box.folders";

    /// <summary>What a node's credential picker takes: either Box shape.</summary>
    public const string CredentialKinds = BoxAppCredentials.Shape + "," + BoxSignInCredentials.Shape;

    /// <summary>Box's API address.</summary>
    public const string ApiUrl = "https://api.box.com/2.0/";

    /// <summary>Box's upload address.</summary>
    public const string UploadUrl = "https://upload.box.com/api/2.0/";

    /// <summary>Box's token address.</summary>
    public const string TokenUrl = "https://api.box.com/oauth2/token";

    /// <summary>The id of a Box account's top folder, All Files.</summary>
    public const string AllFiles = "0";
}
