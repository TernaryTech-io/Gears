using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ternary.Gears.Connectors.GoogleDrive;

/// <summary>
/// A Google credential: a service account or a person's sign-in. Drive's storage, pickers and
/// nodes take either.
/// </summary>
[CredentialShapes(typeof(GoogleServiceAccountCredentials), typeof(GoogleSignInCredentials))]
public interface IGoogleCredentials
{
    /// <summary>Drive's API address: Google's, unless a proxy or a test double stands in for it.</summary>
    string ApiUrl { get; }
}

/// <summary>
/// A Google Cloud service account, signing in with its key (the JWT bearer flow). On its own it
/// sees what's shared with it, such as a shared drive it's a member of. With domain-wide
/// delegation it can act as a Workspace user instead.
/// </summary>
[CredentialShape(Shape, "Google service account", Kind = CredentialKind.Custom,
    Description = "A Google Cloud service account's key. Add the account to a shared drive (or share folders with it), or give it domain-wide delegation to act as a user.")]
public sealed class GoogleServiceAccountCredentials : IGoogleCredentials
{
    /// <summary>The shape's key.</summary>
    public const string Shape = "google-service-account";

    /// <summary>The key file Google gives for the account, as JSON.</summary>
    [Required, Display(Name = "Key (JSON)"),
     CredentialField(Secret = true, Help = "In the Google Cloud console: IAM & Admin › Service accounts › the account › Keys › Add key › JSON. Paste the whole file.")]
    public string Key { get; set; } = "";

    /// <summary>A Workspace user to act as (domain-wide delegation); empty to act as the account itself.</summary>
    [Display(Name = "Act as", Description = "A Workspace user's email, when the account has domain-wide delegation. Empty to act as the service account itself.")]
    public string Subject { get; set; } = "";

    /// <summary>The scopes asked for, separated by spaces.</summary>
    [Required, Display(Name = "Scopes", Description = "Separated by spaces. Drive's full scope lets Gears read and write what the account can see.")]
    public string Scopes { get; set; } = GoogleDriveConnector.DriveScope;

    /// <inheritdoc/>
    [Required, Display(Name = "API address", Description = "Leave it as it is, unless a proxy stands in for Google.")]
    public string ApiUrl { get; set; } = GoogleDriveConnector.ApiUrl;
}

/// <summary>
/// A person's Google sign-in (OAuth 2, authorization code): someone signs in once with Connect,
/// and the Gears server keeps the token fresh. It sees what that person can.
/// </summary>
[CredentialShape(Shape, "Google sign-in", Kind = CredentialKind.OAuth2AuthorizationCode,
    Description = "Someone signs in to Google once, with Connect. Needs an OAuth client (a web application) from the Google Cloud console, with Gears' callback as its redirect URI.")]
public sealed class GoogleSignInCredentials : OAuth2SignInCredentials, IGoogleCredentials
{
    /// <summary>The shape's key.</summary>
    public const string Shape = "google-sign-in";

    /// <summary>Google's addresses, Drive's scope, and what gets a refresh token, as the form's defaults: people fill in only the client.</summary>
    public GoogleSignInCredentials()
    {
        AuthorizeUrl = "https://accounts.google.com/o/oauth2/v2/auth";
        TokenUrl = "https://oauth2.googleapis.com/token";
        Scopes = GoogleDriveConnector.DriveScope;
        ExtraParameters = "access_type=offline&prompt=consent";
    }

    /// <inheritdoc/>
    [Required, Display(Name = "API address", Description = "Leave it as it is, unless a proxy stands in for Google.")]
    public string ApiUrl { get; set; } = GoogleDriveConnector.ApiUrl;
}

/// <summary>A service account's key file: what signing in needs from it.</summary>
public sealed record ServiceAccountKey
{
    /// <summary>The account's email: who the token is for.</summary>
    [JsonPropertyName("client_email")]
    public string ClientEmail { get; init; } = "";

    /// <summary>The private key, as PEM.</summary>
    [JsonPropertyName("private_key")]
    public string PrivateKey { get; init; } = "";

    /// <summary>The key's id.</summary>
    [JsonPropertyName("private_key_id")]
    public string? PrivateKeyId { get; init; }

    /// <summary>Where tokens come from.</summary>
    [JsonPropertyName("token_uri")]
    public string TokenUri { get; init; } = "https://oauth2.googleapis.com/token";

    /// <summary>The file's type: <c>service_account</c>.</summary>
    [JsonPropertyName("type")]
    public string? Type { get; init; }

    /// <summary>Reads a key file.</summary>
    /// <exception cref="GearsException">It isn't a service account's key.</exception>
    public static ServiceAccountKey Parse(string json)
    {
        ServiceAccountKey? key;
        try
        {
            key = JsonSerializer.Deserialize<ServiceAccountKey>(json);
        }
        catch (JsonException)
        {
            key = null;
        }
        if (key is null || string.IsNullOrWhiteSpace(key.ClientEmail) || string.IsNullOrWhiteSpace(key.PrivateKey))
            throw new GearsException(GearsError.Validation, "The key isn't a service account's JSON key: paste the whole file Google gave (it has client_email and private_key).");
        if (key.Type is { } type && type != "service_account")
            throw new GearsException(GearsError.Validation, $"The key is a {type} key, not a service account's.");
        return key;
    }
}
