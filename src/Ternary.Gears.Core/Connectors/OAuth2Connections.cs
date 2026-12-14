using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Vault;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Connectors;

/// <summary>
/// A sign-in credential Gears keeps signed in: where it is, and when its token is next
/// refreshed. The token itself is with the credential, in the environment's Vault; this is the
/// server's index of what to refresh.
/// </summary>
[DbTable("gears_oauth_connections")]
public class GearsOAuthConnection : RecordBase, IGearsRecord
{
    /// <summary>The project.</summary>
    public Key ProjectId { get; set; } = Key.NewKey();

    /// <summary>The environment's slug.</summary>
    public string Environment { get; set; } = string.Empty;

    /// <summary>The credential's Vault name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>When someone signed in (UTC).</summary>
    public DateTime ConnectedAt { get; set; }

    /// <summary>Who signed in: a Gears user's id.</summary>
    public string? ConnectedBy { get; set; }

    /// <summary>When the token stops working (UTC); null when it doesn't say.</summary>
    public DateTime? ExpiresAt { get; set; }

    /// <summary>When the server refreshes it next (UTC); null when it can't.</summary>
    public DateTime? RefreshAt { get; set; }

    /// <summary>When it was last refreshed (UTC).</summary>
    public DateTime? RefreshedAt { get; set; }

    /// <summary>When a refresh last failed (UTC).</summary>
    public DateTime? FailedAt { get; set; }

    /// <summary>Why it last failed; cleared by a refresh that works.</summary>
    public string? Error { get; set; }
}

/// <summary>Where a sign-in credential stands, for the Studio.</summary>
/// <param name="Connected">Whether it has a token.</param>
/// <param name="ExpiresAt">When the token stops working.</param>
/// <param name="CanRefresh">Whether the server can refresh it (the provider gave a refresh token, and didn't refuse it).</param>
/// <param name="ConnectedAt">When someone signed in.</param>
/// <param name="ConnectedBy">Who.</param>
/// <param name="RefreshedAt">When it was last refreshed.</param>
/// <param name="Error">Why the last refresh failed.</param>
public sealed record OAuth2Status(bool Connected, DateTime? ExpiresAt, bool CanRefresh, DateTime? ConnectedAt, string? ConnectedBy,
    DateTime? RefreshedAt, string? Error);

/// <summary>Where to send someone to sign in.</summary>
/// <param name="Url">The provider's sign-in address.</param>
/// <param name="RedirectUri">Where the provider sends them back: the address to register with it.</param>
public sealed record OAuth2Start(string Url, string RedirectUri);

/// <summary>How a sign-in ended.</summary>
/// <param name="Succeeded">Whether Gears got a token.</param>
/// <param name="Message">What happened, for people.</param>
/// <param name="Name">The credential, when the sign-in was known.</param>
public sealed record OAuth2Finish(bool Succeeded, string Message, string? Name);

/// <summary>
/// OAuth 2 sign-in on the Gears server: Connect (send someone to the provider), the callback
/// (exchange the code for a token, kept with the credential in the Vault), Disconnect, and
/// refreshing. Only the server refreshes a sign-in's token, so a provider that replaces its
/// refresh token each time never sees two hosts race; the Worker and the app read the token
/// the server keeps fresh.
/// </summary>
public sealed class OAuth2Connections(ProjectVault vault, ProjectConnectors connectors, ProjectService projects, LicenseService licenses,
    IDataSourceProvider<IGearsRecord, Key> db, TimeProvider time, ILogger<OAuth2Connections> logger, IHttpClientFactory? clients = null)
{
    /// <summary>How long someone has to sign in after Connect.</summary>
    public static TimeSpan SignInTime { get; } = TimeSpan.FromMinutes(10);

    /// <summary>How long after a failed refresh it's tried again.</summary>
    public static TimeSpan RetryAfter { get; } = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<string, Pending> _pending = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Starts a sign-in: the provider's address to send someone to, valid for <see cref="SignInTime"/>.</summary>
    /// <param name="project">The project.</param>
    /// <param name="user">Who signs in.</param>
    /// <param name="slug">The environment.</param>
    /// <param name="name">The credential's Vault name.</param>
    /// <param name="redirectUri">Gears' callback address, as the provider must know it.</param>
    /// <exception cref="GearsException">It isn't a sign-in credential, or its client isn't set.</exception>
    public OAuth2Start Start(GearsProject project, GearsUser user, EnvironmentSlug slug, string name, string redirectUri)
    {
        licenses.EnsureWritable();
        var (stored, json) = SignInCredential(project, slug, name);
        var client = OAuth2.SignInOf(json);
        var now = time.GetUtcNow();
        foreach (var old in _pending.Where(p => p.Value.Until < now).Select(p => p.Key).ToList())
            _pending.TryRemove(old, out _);
        var state = OAuth2.NewState();
        var verifier = client.UsePkce ? OAuth2.NewVerifier() : null;
        var url = OAuth2.AuthorizeUrl(client, redirectUri, state, verifier is null ? null : OAuth2.ChallengeOf(verifier));
        _pending[state] = new Pending(project.Id, slug, stored, (string)user.Id, redirectUri, verifier, now + SignInTime);
        return new OAuth2Start(url, redirectUri);
    }

    /// <summary>Finishes a sign-in: the provider sent someone back with a code (or an error) and the state from <see cref="Start"/>.</summary>
    public async Task<OAuth2Finish> CompleteAsync(string? state, string? code, string? error, string? errorDescription, CancellationToken token = default)
    {
        if (string.IsNullOrEmpty(state) || !_pending.TryRemove(state, out var pending) || pending.Until < time.GetUtcNow())
            return new(false, "This sign-in isn't one Gears started, or it took too long. Choose Connect again.", null);
        if (error is not null)
            return new(false, $"The provider didn't sign in: {errorDescription ?? error}.", pending.Name);
        if (string.IsNullOrEmpty(code))
            return new(false, "The provider sent no code back.", pending.Name);
        try
        {
            var project = projects.Find(pending.ProjectId);
            var (_, json) = SignInCredential(project, pending.Slug, pending.Name);
            var got = await OAuth2.ExchangeCodeAsync(Http(), OAuth2.SignInOf(json), code, pending.RedirectUri, pending.Verifier, time, token);
            Keep(project, pending.Slug, pending.Name, got);
            var record = Record(project, pending.Slug, pending.Name);
            var added = record is null;
            record ??= new GearsOAuthConnection { ProjectId = project.Id, Environment = pending.Slug.Value, Name = pending.Name };
            record.ConnectedAt = time.GetUtcNow().UtcDateTime;
            record.ConnectedBy = pending.UserId;
            record.RefreshedAt = null;
            Track(record, got);
            Save(record, added);
            logger.LogInformation("{Name} in {Project} ({Environment}) was connected.", pending.Name, project.Name, pending.Slug);
            return new(true, got.ExpiresAt is { } at ? $"Connected. The token is good until {at:u}{(got.RefreshToken is null ? "; the provider gave no refresh token, so Connect again then" : ", and Gears refreshes it")}." : "Connected.", pending.Name);
        }
        catch (Exception e) when (e is OAuth2Exception or GearsException or HttpRequestException or TaskCanceledException)
        {
            return new(false, e.Message, pending.Name);
        }
    }

    /// <summary>Forgets a credential's token: it's no longer signed in (its client is kept).</summary>
    public void Disconnect(GearsProject project, EnvironmentSlug slug, string name)
    {
        licenses.EnsureWritable();
        var (stored, json) = SignInCredential(project, slug, name);
        if (json.Remove(OAuth2.TokenProperty))
            vault.Replace(project, slug, stored, json.ToJsonString());
        if (Record(project, slug, stored) is { } record)
            db.Delete<GearsOAuthConnection>([record]);
    }

    /// <summary>Refreshes a credential's token now. One refresh at a time per credential.</summary>
    /// <exception cref="GearsException">It isn't a connected sign-in credential, has no refresh token, or the provider refused.</exception>
    public async Task<OAuth2Status> RefreshAsync(GearsProject project, EnvironmentSlug slug, string name, CancellationToken token = default)
    {
        var gate = _gates.GetOrAdd($"{project.Id}/{slug}/{name}", _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(token);
        try
        {
            var (stored, json) = SignInCredential(project, slug, name);
            var client = OAuth2.SignInOf(json);
            var current = client.Token ?? throw new GearsException(GearsError.Validation, $"{stored} isn't connected: choose Connect first.");
            if (current.RefreshToken is null)
                throw new GearsException(GearsError.Validation, $"{stored} has no refresh token: Connect again when it expires.");
            var record = Record(project, slug, stored);
            var added = record is null;
            record ??= new GearsOAuthConnection { ProjectId = project.Id, Environment = slug.Value, Name = stored, ConnectedAt = current.ObtainedAt.UtcDateTime };
            OAuth2Token fresh;
            try
            {
                fresh = await OAuth2.RefreshAsync(Http(), client, current, time, token);
            }
            catch (Exception e) when (e is OAuth2Exception or HttpRequestException or TaskCanceledException && !token.IsCancellationRequested)
            {
                record.FailedAt = time.GetUtcNow().UtcDateTime;
                record.Error = e.Message;
                // A refresh token the provider refused won't work later either: someone has to Connect again.
                if (e is OAuth2Exception { IsPermanent: true })
                    record.RefreshAt = null;
                Save(record, added);
                throw new GearsException(GearsError.Validation, $"{stored} couldn't be refreshed: {e.Message}");
            }
            Keep(project, slug, stored, fresh);
            record.RefreshedAt = time.GetUtcNow().UtcDateTime;
            Track(record, fresh);
            Save(record, added);
            return Status(project, slug, stored);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Refreshes every token that's due. Returns how many were refreshed.</summary>
    public async Task<int> RefreshDueAsync(CancellationToken token = default)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var due = db.Find<GearsOAuthConnection>(q => q.ToList())
            .Where(r => Utc(r.RefreshAt) is { } at && at <= now && (Utc(r.FailedAt) is not { } failed || failed + RetryAfter <= now))
            .ToList();
        var refreshed = 0;
        foreach (var record in due)
        {
            token.ThrowIfCancellationRequested();
            GearsProject project;
            try
            {
                project = projects.Find(record.ProjectId);
            }
            catch (GearsException)
            {
                db.Delete<GearsOAuthConnection>([record]);
                continue;
            }
            if (!EnvironmentSlug.TryParse(record.Environment, out var slug))
                continue;
            try
            {
                // The credential was deleted, or saved with a new client (its token dropped): nothing's left to refresh.
                if (!HasToken(project, slug, record.Name))
                {
                    db.Delete<GearsOAuthConnection>([record]);
                    continue;
                }
                await RefreshAsync(project, slug, record.Name, token);
                refreshed++;
            }
            catch (GearsException e)
            {
                logger.LogWarning("{Name} in {Project} ({Environment}) couldn't be refreshed: {Message}", record.Name, project.Name, slug, e.Message);
            }
        }
        return refreshed;
    }

    /// <summary>Where a sign-in credential stands; null when it isn't one.</summary>
    public OAuth2Status? Status(GearsProject project, EnvironmentSlug slug, string name)
    {
        string stored;
        JsonObject json;
        try
        {
            (stored, json) = SignInCredential(project, slug, name);
        }
        catch (GearsException)
        {
            return null;
        }
        var kept = OAuth2.TokenIn(json);
        var record = Record(project, slug, stored);
        var users = record?.ConnectedBy is { } by ? db.Find<GearsUser>(q => q.ToList()).FirstOrDefault(u => (string)u.Id == by) : null;
        return new OAuth2Status(kept is not null, kept?.ExpiresAt?.UtcDateTime, kept?.RefreshToken is not null && (record is null || record.RefreshAt is not null),
            Utc(record?.ConnectedAt) ?? kept?.ObtainedAt.UtcDateTime, users is null ? record?.ConnectedBy : string.IsNullOrWhiteSpace(users.Name) ? users.Email : users.Name,
            Utc(record?.RefreshedAt), record?.Error);
    }

    /// <summary>A credential of a sign-in shape: its stored name and its Vault JSON.</summary>
    /// <exception cref="GearsException">There's no such secret, or it isn't a sign-in credential.</exception>
    private (string Name, JsonObject Json) SignInCredential(GearsProject project, EnvironmentSlug slug, string name)
    {
        var info = vault.List(project, slug).Secrets.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? throw new GearsException(GearsError.NotFound, $"The vault has no secret named {name}.");
        var value = vault.Reveal(project, slug, info.Name);
        if (CredentialJson.ShapeIn(value) is not { } key || JsonNode.Parse(value!) is not JsonObject json)
            throw new GearsException(GearsError.Validation, $"{info.Name} isn't a credential.");
        var shape = connectors.Known(project, slug).AllShapes.FirstOrDefault(s => string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase));
        if (shape?.Kind != CredentialKind.OAuth2AuthorizationCode)
            throw new GearsException(GearsError.Validation, $"{info.Name} isn't an OAuth 2 sign-in credential: only those Connect.");
        return (info.Name, json);
    }

    /// <summary>Whether the secret still holds a token; false when it's gone. Throws when the Vault can't be read (an unreachable database isn't a deleted credential).</summary>
    private bool HasToken(GearsProject project, EnvironmentSlug slug, string name)
    {
        string? value;
        try
        {
            value = vault.Reveal(project, slug, name);
        }
        catch (GearsException e) when (e.Error == GearsError.NotFound)
        {
            return false;
        }
        try
        {
            return value is not null && JsonNode.Parse(value) is JsonObject json && json[OAuth2.TokenProperty] is JsonObject;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Keeps a token with its credential in the Vault.</summary>
    private void Keep(GearsProject project, EnvironmentSlug slug, string name, OAuth2Token token)
    {
        var (_, json) = SignInCredential(project, slug, name);
        json[OAuth2.TokenProperty] = JsonSerializer.SerializeToNode(token, CredentialJson.Options);
        vault.Replace(project, slug, name, json.ToJsonString());
    }

    private static void Track(GearsOAuthConnection record, OAuth2Token token)
    {
        record.ExpiresAt = token.ExpiresAt?.UtcDateTime;
        record.RefreshAt = token.RefreshAt?.UtcDateTime;
        record.FailedAt = null;
        record.Error = null;
    }

    private GearsOAuthConnection? Record(GearsProject project, EnvironmentSlug slug, string name)
        => db.Find<GearsOAuthConnection>(q => q.ToList())
            .FirstOrDefault(r => r.ProjectId == project.Id && r.Environment == slug.Value && string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));

    private void Save(GearsOAuthConnection record, bool added)
    {
        if (added)
            db.Insert(record);
        else
            db.Update(record);
    }

    private static readonly HttpClient Fallback = new() { Timeout = TimeSpan.FromSeconds(100) };

    private HttpClient Http() => clients?.CreateClient(OAuth2.ClientName) ?? Fallback;

    private static DateTime? Utc(DateTime? value) => Files.ProjectFiles.Utc(value);

    private sealed record Pending(Key ProjectId, EnvironmentSlug Slug, string Name, string UserId, string RedirectUri, string? Verifier, DateTimeOffset Until);
}
