using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Users;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Files;

/// <summary>
/// The project's sharing settings, in <c>.gears/sharing.json</c> (File-Viewer-Plan step 4): committed
/// with the project, the same in every environment. Public links are allowed when it's missing.
/// </summary>
public sealed class SharingSettings
{
    /// <summary>The settings file, in the repository.</summary>
    public const string FilePath = ".gears/sharing.json";

    /// <summary>Whether files can be shared by public links (no sign-in); signed-in links always can.</summary>
    public bool PublicLinks { get; set; } = true;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>The settings in the repository at <paramref name="root"/>; the defaults when there's none, or it can't be read.</summary>
    public static SharingSettings Read(string root)
    {
        var path = Path.Combine(root, FilePath);
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<SharingSettings>(File.ReadAllText(path), Json) ?? new() : new();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return new();
        }
    }

    /// <summary>Writes the settings to the repository at <paramref name="root"/>.</summary>
    public static void Write(string root, SharingSettings settings)
    {
        var path = Path.Combine(root, FilePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(settings, Json) + "\n");
    }
}

/// <summary>Where a share link stands.</summary>
public enum FileShareState
{
    /// <summary>It opens.</summary>
    Active,
    /// <summary>Its time ran out.</summary>
    Expired,
    /// <summary>Someone revoked it.</summary>
    Revoked,
    /// <summary>A public link, while the project's public links are switched off: it opens again if they're switched back on.</summary>
    Off
}

/// <summary>A share link, as listed (never its token).</summary>
public sealed record FileShareView(string Id, string Environment, string FileId, string FileName, bool Public, DateTime Created, string CreatedBy, DateTime? Expires,
    int Opens, DateTime? LastOpened, DateTime? Revoked, string? RevokedBy, FileShareState State, bool Mine);

/// <summary>A new share link: its view, and the token for its address (<c>/share/{token}</c>), shown only now.</summary>
public sealed record FileShareCreated(FileShareView Share, string Token);

/// <summary>The file a link opens, for its page: no project, environment or person.</summary>
public sealed record SharedFileView(string Name, long Size, string Type, bool Public, DateTime? Expires);

/// <summary>
/// Share links (File-Viewer-Plan step 3): a link to one file of an environment, public (no sign-in)
/// or for people signed in to Gears. A link never widens access: a signed-in link opens only for
/// someone who can see the file themselves, and a public one only while the person who shared it
/// still can. Its token is random and only its hash is kept; a link can expire, be revoked, and a
/// public one stops while the project's public links are off (<see cref="SharingSettings"/>).
/// </summary>
public sealed class FileShareService(IDataSourceProvider<IGearsRecord, Key> db, ProjectService projects, GroupService groups, UserService users,
    EnvironmentCatalogs catalogs, ProjectWorkspace workspace, LicenseService licenses, BuildQueue queue, EnvironmentService environments)
{
    /// <summary>The expiries a link can be given, in days (none for never).</summary>
    public static readonly int[] ExpiryDays = [1, 7, 30];

    /// <summary>What every link that doesn't open says, whatever the reason: it gives nothing away.</summary>
    public const string Gone = "This link no longer works.";

    /// <summary>Whether the project's public links are on.</summary>
    public bool PublicLinksOn(GearsProject project) => !workspace.Exists(project) || SharingSettings.Read(workspace.Root(project)).PublicLinks;

    /// <summary>
    /// Switches the project's public links on or off (File-Viewer-Plan step 4), Builders and up: saved
    /// in <c>.gears/sharing.json</c> as a commit to Development, with no build. Off, every public link
    /// stops at once; back on, those that haven't expired or been revoked open again.
    /// </summary>
    public async Task<bool> SetPublicLinksAsync(GearsProject project, GearsUser user, bool on, CancellationToken token = default)
    {
        licenses.EnsureWritable();
        projects.Get(user, project.Id, ProjectRole.Builder);
        using (await queue.LockAsync(project, TimeSpan.FromSeconds(30)))
        {
            await workspace.EnsureCreatedAsync(project, user, null, token);
            var root = workspace.Root(project);
            if (SharingSettings.Read(root).PublicLinks == on)
                return on;
            var head = await workspace.HeadAsync(project, token);
            SharingSettings.Write(root, new SharingSettings { PublicLinks = on });
            var commit = await workspace.CommitAsync(project, user, on ? "File sharing: public links on" : "File sharing: public links off", null, token);
            // Like the File Categories, this needs no build or database change.
            if (commit != head && environments.Info(project, EnvironmentSlug.Development).AppliedCommit == head)
                environments.MarkApplied(project, EnvironmentSlug.Development, commit);
            return on;
        }
    }

    /// <summary>
    /// Shares a file <paramref name="caller"/> can see: public, or for people signed in, expiring
    /// after <paramref name="days"/> (one of <see cref="ExpiryDays"/>) or never.
    /// </summary>
    /// <exception cref="GearsException">The file isn't there for them, it's deleted, public links are off, or the expiry isn't one offered.</exception>
    public async Task<FileShareCreated> CreateAsync(GearsProject project, GearsUser user, EnvironmentSlug slug, FileCaller caller, string fileId, bool isPublic, int? days,
        CancellationToken token = default)
    {
        licenses.EnsureWritable();
        if (days is { } d && !ExpiryDays.Contains(d))
            throw new GearsException(GearsError.Validation, $"A link expires after {string.Join(", ", ExpiryDays)} days, or never.");
        if (isPublic && !PublicLinksOn(project))
            throw new GearsException(GearsError.Forbidden, "Public links are switched off for this project. Share it with people signed in, or ask a Builder.");
        StoredFileInfo? file;
        try { file = await SeeAsync(project, slug, caller, fileId, token); }
        catch (GearsException e) when (e.Error == GearsError.NotFound) { throw new GearsException(GearsError.NotFound, "There's no such file."); }
        if (file is null)
            throw new GearsException(GearsError.NotFound, "That file is deleted: restore it to share it.");

        var secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var now = DateTime.UtcNow;
        var share = db.Insert(new GearsFileShare
        {
            ProjectId = project.Id.ToString(), Environment = slug.Value, FileId = file.Id, FileName = file.FileName, Public = isPublic, TokenHash = Hash(secret),
            Created = now, CreatedById = user.Id.ToString(), CreatedBy = user.Name, Expires = days is { } n ? now.AddDays(n) : null
        });
        return new(View(share, user, project), secret);
    }

    /// <summary>
    /// A project's links, newest first: a file's (<paramref name="fileId"/>, in <paramref name="slug"/>),
    /// or all of them. People see their own; Builders and Owners see everyone's.
    /// </summary>
    public IReadOnlyList<FileShareView> List(GearsProject project, GearsUser user, EnvironmentSlug? slug = null, string? fileId = null)
    {
        var all = Everyone(projects.Get(user, project.Id).Role);
        return [.. Of(project)
            .Where(s => (slug is null || s.Environment == slug.Value.Value) && (fileId is null || s.FileId == fileId) && (all || s.CreatedById == user.Id.ToString()))
            .OrderByDescending(s => s.Created)
            .Select(s => View(s, user, project))];
    }

    /// <summary>Revokes a link: the person who made it, or a Builder or Owner. Revoking one again changes nothing.</summary>
    public FileShareView Revoke(GearsProject project, GearsUser user, string id)
    {
        var role = projects.Get(user, project.Id).Role;
        var share = Of(project).FirstOrDefault(s => s.Id.ToString() == id) ?? throw new GearsException(GearsError.NotFound, "No such link.");
        if (share.CreatedById != user.Id.ToString() && !Everyone(role))
            throw new GearsException(GearsError.Forbidden, "Only the person who shared it, or a Builder, can revoke this link.");
        if (share.Revoked is null)
        {
            share.Revoked = DateTime.UtcNow;
            share.RevokedBy = user.Name;
            db.Update(share);
        }
        return View(share, user, project);
    }

    /// <summary>
    /// The file a link opens, for <paramref name="viewer"/> (null when no one's signed in), counted as
    /// an open when <paramref name="count"/>.
    /// </summary>
    /// <exception cref="GearsException">
    /// <see cref="GearsError.NotFound"/> with <see cref="Gone"/> for a link that doesn't open;
    /// <see cref="GearsError.Unauthorized"/> for a signed-in link with no one signed in;
    /// <see cref="GearsError.Forbidden"/> for someone who can't see the file.
    /// </exception>
    public async Task<SharedFileView> DescribeAsync(string secret, GearsUser? viewer, bool count, CancellationToken token = default)
    {
        var (share, project, caller) = Resolve(secret, viewer);
        var slug = new EnvironmentSlug(share.Environment);
        StoredFileInfo? file;
        try { file = await SeeAsync(project, slug, caller, share.FileId, token); }
        catch (GearsException e) when (!share.Public && e.Message == Gone) { if (await ThereAsync(project, slug, share.FileId, token)) throw NoAccess(); throw; }
        if (file is null)
            throw Dead();
        if (count)
        {
            share.Opens++;
            share.LastOpened = DateTime.UtcNow;
            db.Update(share);
        }
        return new(file.FileName, file.Size, string.IsNullOrEmpty(file.MimeType) ? "application/octet-stream" : file.MimeType, share.Public, share.Expires);
    }

    /// <summary>A link's file content, or a range of it, as <see cref="DescribeAsync"/> allows.</summary>
    public async Task<OpenedFile> OpenAsync(string secret, GearsUser? viewer, ByteRange? range, CancellationToken token = default)
    {
        var (share, project, caller) = Resolve(secret, viewer);
        var slug = new EnvironmentSlug(share.Environment);
        OpenedFile opened;
        try { opened = await Open(project, slug, caller, share.FileId, range, token); }
        catch (GearsException e) when (!share.Public && e.Message == Gone) { if (await ThereAsync(project, slug, share.FileId, token)) throw NoAccess(); throw; }
        if (opened.Info.DeletedAt is null)
            return opened;
        await opened.Content.DisposeAsync();
        throw Dead();
    }

    // ---- How a link opens ----

    /// <summary>The link, its project and who it opens as; anything that stops it is <see cref="Gone"/>, or who's asking can't see it.</summary>
    private (GearsFileShare Share, GearsProject Project, FileCaller Caller) Resolve(string secret, GearsUser? viewer)
    {
        if (string.IsNullOrWhiteSpace(secret) || secret.Length > 100)
            throw Dead();
        var hash = Hash(secret.Trim());
        var share = db.Find<GearsFileShare>(q => q.Where(s => s.TokenHash == hash).ToList()).FirstOrDefault() ?? throw Dead();
        if (share.Revoked is not null || share.Expires is { } ends && ends <= DateTime.UtcNow || !EnvironmentSlug.IsValid(share.Environment)
            || !Key.TryParse(share.ProjectId, out var projectId))
            throw Dead();
        GearsProject project;
        try { project = projects.Find(projectId); }
        catch (GearsException) { throw Dead(); }
        var slug = new EnvironmentSlug(share.Environment);

        if (share.Public)
        {
            if (!PublicLinksOn(project))
                throw Dead();
            // A public link opens as the person who shared it, as they are now: one who's lost the file loses their links.
            return (share, project, CallerOf(project, slug, Sharer(share)) ?? throw Dead());
        }
        if (viewer is null)
            throw new GearsException(GearsError.Unauthorized, "Sign in to open this file.");
        return (share, project, CallerOf(project, slug, viewer) ?? throw NoAccess());
    }

    /// <summary>
    /// Whether a link's file is still there (not deleted), whoever may see it: a signed-in link's file
    /// that someone can't see (its category's grants) is theirs to be told so, not that the link is gone.
    /// </summary>
    private async Task<bool> ThereAsync(GearsProject project, EnvironmentSlug slug, string fileId, CancellationToken token)
    {
        try { return await SeeAsync(project, slug, new FileCaller(ProjectRole.Owner, []), fileId, token) is not null; }
        catch (GearsException) { return false; }
    }

    private static GearsException NoAccess() => new(GearsError.Forbidden, "You don't have access to this file.");

    private GearsUser? Sharer(GearsFileShare share)
    {
        if (!Key.TryParse(share.CreatedById, out var id))
            return null;
        try
        {
            var user = users.Get(id);
            return user.Disabled ? null : user;
        }
        catch (GearsException) { return null; }
    }

    /// <summary>Who someone is in a project's environment, for its files; null when they aren't in it.</summary>
    private FileCaller? CallerOf(GearsProject project, EnvironmentSlug slug, GearsUser? user)
    {
        if (user is null)
            return null;
        try
        {
            var access = projects.Get(user, project.Id);
            return new FileCaller(access.Role, groups.GroupsOf(project.Id, slug, user.Id));
        }
        catch (GearsException e) when (e.Error is GearsError.NotFound or GearsError.Forbidden)
        {
            return null;
        }
    }

    /// <summary>A file's details if the caller can see it and it isn't deleted; null when it's deleted.</summary>
    private async Task<StoredFileInfo?> SeeAsync(GearsProject project, EnvironmentSlug slug, FileCaller caller, string fileId, CancellationToken token)
    {
        var opened = await Open(project, slug, caller, fileId, new ByteRange(0, 1), token);
        await opened.Content.DisposeAsync();
        return opened.Info.DeletedAt is null ? opened.Info : null;
    }

    /// <summary>Opens the file as the caller; a file that's gone, or one they can't see, is <see cref="Gone"/> for a link (and not found to share).</summary>
    private async Task<OpenedFile> Open(GearsProject project, EnvironmentSlug slug, FileCaller caller, string fileId, ByteRange? range, CancellationToken token)
    {
        try
        {
            return await catalogs.OpenFileAsync(project, slug, caller, fileId, range, token);
        }
        catch (GearsException e) when (e.Error is GearsError.NotFound or GearsError.Forbidden)
        {
            throw Dead();
        }
        catch (GearsException e) when (e.Error is GearsError.Validation && range is { Offset: 0, Length: 1 })
        {
            // An empty file has no first byte to read: open it whole.
            return await catalogs.OpenFileAsync(project, slug, caller, fileId, null, token);
        }
    }

    // ---- The records ----

    private IEnumerable<GearsFileShare> Of(GearsProject project)
    {
        var id = project.Id.ToString();
        return db.Find<GearsFileShare>(q => q.Where(s => s.ProjectId == id).ToList());
    }

    private static bool Everyone(ProjectRole role) => role >= ProjectRole.Builder;

    private FileShareView View(GearsFileShare s, GearsUser user, GearsProject project)
    {
        var state = s.Revoked is not null ? FileShareState.Revoked
            : s.Expires is { } ends && ends <= DateTime.UtcNow ? FileShareState.Expired
            : s.Public && !PublicLinksOn(project) ? FileShareState.Off
            : FileShareState.Active;
        return new(s.Id.ToString(), s.Environment, s.FileId, s.FileName, s.Public, s.Created, s.CreatedBy, s.Expires, s.Opens, s.LastOpened, s.Revoked, s.RevokedBy,
            state, s.CreatedById == user.Id.ToString());
    }

    private static string Hash(string secret) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));

    private static GearsException Dead() => new(GearsError.NotFound, Gone);
}
