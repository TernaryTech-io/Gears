using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.IdentityModel.Tokens;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;

namespace Ternary.Gears.Users;

/// <summary>A SCIM request that can't be done: its HTTP status, SCIM error type and message (RFC 7644 §3.12).</summary>
public sealed class ScimException(int status, string detail, string? scimType = null) : Exception(detail)
{
    /// <summary>The HTTP status.</summary>
    public int Status { get; } = status;

    /// <summary>The SCIM error type (<c>uniqueness</c>, <c>invalidFilter</c>, <c>invalidValue</c>…), if any.</summary>
    public string? ScimType { get; } = scimType;
}

/// <summary>
/// Provisioning by identity providers over SCIM 2.0 (Authentication plan, AU9; decision 11). A
/// provider holds a bearer token and sees only the users linked to it: it creates them before
/// their first sign-in (linked by its id, its <c>externalId</c>), updates them, turns them off and
/// on, and removes them, which disables and unlinks them in Gears. Its groups count only through
/// its group mappings, as a groups claim does at sign-in. Break-glass admins are never linked, so
/// no provider ever sees or changes them.
/// </summary>
public sealed partial class ScimService(IDataSourceProvider<IGearsRecord, Key> db, UserService users, GroupMappingService mappings,
    AccessTokenService tokens, LicenseService licenses, SignInLog log, TimeProvider clock)
{
    /// <summary>What a SCIM token starts with.</summary>
    public const string TokenPrefix = "gears_scim_";

    /// <summary>The core User schema.</summary>
    public const string UserSchema = "urn:ietf:params:scim:schemas:core:2.0:User";

    /// <summary>The core Group schema.</summary>
    public const string GroupSchema = "urn:ietf:params:scim:schemas:core:2.0:Group";

    /// <summary>A list response's schema.</summary>
    public const string ListSchema = "urn:ietf:params:scim:api:messages:2.0:ListResponse";

    /// <summary>An error's schema.</summary>
    public const string ErrorSchema = "urn:ietf:params:scim:api:messages:2.0:Error";

    /// <summary>
    /// The most resources a list asked for a page (<c>count</c>) returns at once. A list asked
    /// without one returns them all: Pocket ID lists without paging.
    /// </summary>
    public const int MaxPage = 1000;

    private const string Method = "scim";

    // ---- The token ----

    /// <summary>Whether the license's edition has SCIM (Department and Enterprise).</summary>
    public bool Allowed() => EditionFeatures.For(licenses.Status().Claims?.Edition ?? Edition.Community).Scim;

    /// <summary>Makes the provider a new SCIM token, replacing any it had. Shown once.</summary>
    /// <exception cref="GearsException">The edition has no SCIM, or the license is read-only.</exception>
    public string CreateToken(IdentityProvider provider)
    {
        licenses.EnsureWritable();
        if (!Allowed())
            throw new GearsException(GearsError.LicenseLimit, "Provisioning over SCIM comes with the Department and Enterprise editions.");
        var token = TokenPrefix + Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        provider.ScimTokenHash = Hash(token);
        provider.ScimTokenCreated = clock.GetUtcNow().UtcDateTime;
        provider.ScimLastUsed = null;
        db.Update(provider);
        return token;
    }

    /// <summary>
    /// Stops the provider provisioning: its token goes. Its users, their links and the groups it
    /// sent stay; its groups no longer decide its mappings, so its groups claim does again.
    /// </summary>
    public void RemoveToken(IdentityProvider provider)
    {
        licenses.EnsureWritable();
        provider.ScimTokenHash = null;
        provider.ScimTokenCreated = null;
        provider.ScimLastUsed = null;
        db.Update(provider);
    }

    /// <summary>The provider a SCIM bearer token belongs to.</summary>
    /// <exception cref="ScimException">401 for no or a wrong token; 403 when the edition has no SCIM.</exception>
    public IdentityProvider Authenticate(string? authorization)
    {
        const string bearer = "Bearer ";
        var token = authorization is not null && authorization.StartsWith(bearer, StringComparison.OrdinalIgnoreCase) ? authorization[bearer.Length..].Trim() : null;
        if (token is null || !token.StartsWith(TokenPrefix, StringComparison.Ordinal))
            throw new ScimException(401, "Send the provider's SCIM token as a bearer token.");
        var hash = Hash(token);
        var provider = db.Find<IdentityProvider>(q => q.FirstOrDefault(p => p.ScimTokenHash == hash))
            ?? throw new ScimException(401, "The SCIM token is wrong, or was replaced or removed.");
        if (!Allowed())
            throw new ScimException(403, "Provisioning over SCIM comes with the Department and Enterprise editions.");
        var now = clock.GetUtcNow().UtcDateTime;
        if (provider.ScimLastUsed is null || now - provider.ScimLastUsed > TimeSpan.FromMinutes(5))
        {
            provider.ScimLastUsed = now;
            db.Update(provider);
        }
        return provider;
    }

    // ---- Users ----

    /// <summary>One of the provider's users.</summary>
    public JsonObject GetUser(IdentityProvider provider, string id, string baseUrl)
    {
        var (user, link) = FindUser(provider, id);
        return UserResource(provider, user, link, baseUrl);
    }

    /// <summary>The provider's users, filtered and a page at a time.</summary>
    public JsonObject ListUsers(IdentityProvider provider, string? filter, int? startIndex, int? count, string baseUrl)
    {
        var conditions = ParseFilter(filter);
        var byId = users.List().ToDictionary(u => u.Id.ToString());
        var linked = Links(provider).Where(l => byId.ContainsKey(l.UserId.ToString()))
            .Select(l => (User: byId[l.UserId.ToString()], Link: l))
            .Where(p => conditions.All(c => UserMatches(p.User, p.Link, c)))
            .OrderBy(p => p.User.Version.CreatedAt).ToList();
        return Page(linked.Select(p => (JsonNode)UserResource(provider, p.User, p.Link, baseUrl)).ToList(), startIndex, count);
    }

    /// <summary>
    /// Creates a user the provider sends, linked to it by its <c>externalId</c>, so their first
    /// sign-in finds them. A user with the email is linked only when the provider links by verified
    /// email, or when it's one the provider removed before.
    /// </summary>
    public JsonObject CreateUser(IdentityProvider provider, JsonObject body, string baseUrl)
    {
        var input = ScimUser.Read(body);
        var externalId = Required(input.ExternalId, "externalId", "Gears needs the provider's id for the user (externalId): the one it signs them in with.");
        var userName = Required(input.UserName, "userName", "Send the user's userName.");
        var pid = provider.Id.ToString();
        if (Links(provider).Any(l => l.Subject == externalId))
            throw new ScimException(409, $"A user with externalId {externalId} exists.", "uniqueness");
        if (Links(provider).Any(l => string.Equals(l.ScimUserName, userName, StringComparison.OrdinalIgnoreCase)))
            throw new ScimException(409, $"A user with userName {userName} exists.", "uniqueness");
        var email = EmailOf(input);
        var name = input.Name() ?? email;

        GearsUser user;
        string detail;
        var existing = users.FindByEmail(email);
        if (existing is not null)
        {
            var returning = existing.CreatedBy == pid && existing.DisabledBy == pid;
            if (existing.BreakGlass || users.LinksOf(existing.Id).Any(l => l.Provider == pid)
                || !(returning || (provider.LinkByVerifiedEmail && IdentityProviderService.AllowsDomain(provider, email))))
                throw new ScimException(409, $"A Gears user already has the email {email}.", "uniqueness");
            Link(existing, pid, externalId);
            user = existing;
            detail = returning ? "Linked again by the provider, which had removed them." : "Linked by email, as the provider links by verified email.";
        }
        else
        {
            try
            {
                user = users.CreateFromProvider(email, name, pid);
            }
            catch (GearsException e) when (e.Error is GearsError.LicenseLimit or GearsError.LicenseExpired)
            {
                log.Record(null, email, Method, SignInOutcome.NoRoom, provider: pid, detail: e.Message);
                throw new ScimException(403, e.Message);
            }
            Link(user, pid, externalId);
            detail = "Created before their first sign-in.";
        }
        var link = LinkOf(provider, user.Id)!;
        link.ScimUserName = userName;
        db.Update(link);
        user = Profile(user, input, email, name);
        user = SetActive(provider, user, input.Active ?? true, out _);
        var sync = Resync(provider, user);
        log.Record(user, null, Method, SignInOutcome.Provisioned, provider: pid, detail: Join(detail, sync?.Describe()));
        return UserResource(provider, users.Get(user.Id), link, baseUrl);
    }

    /// <summary>Replaces what Gears keeps of a user (PUT): what's left out of the body stays as it is, but for <c>active</c>, which is on.</summary>
    public JsonObject ReplaceUser(IdentityProvider provider, string id, JsonObject body, string baseUrl)
    {
        var (user, link) = FindUser(provider, id);
        var input = ScimUser.Read(body);
        input.Active ??= true;
        return SaveUser(provider, user, link, input, baseUrl);
    }

    /// <summary>Changes a user by PATCH operations (RFC 7644 §3.5.2): add, replace and remove, with or without a path.</summary>
    public JsonObject PatchUser(IdentityProvider provider, string id, JsonObject body, string baseUrl)
    {
        var (user, link) = FindUser(provider, id);
        var input = new ScimUser { UserName = link.ScimUserName, ExternalId = link.Subject, Email = user.Email, DisplayName = user.Name, Active = !user.Disabled };
        foreach (var (op, path, value) in Operations(body))
        {
            if (path is null)
            {
                if (value is not JsonObject values)
                    throw new ScimException(400, "An operation without a path takes an object of attributes.", "invalidValue");
                foreach (var (key, attribute) in values)
                    input.Set(key, op == "remove" ? null : attribute);
            }
            else
                input.Set(path, op == "remove" ? null : value);
        }
        return SaveUser(provider, user, link, input, baseUrl);
    }

    /// <summary>
    /// Removes a user, as far as the provider goes (decision 11): they're disabled, signed out
    /// everywhere and their access tokens revoked; what the provider's mappings gave them goes,
    /// with its groups; and they're unlinked. Their history and what they own stay; an admin can
    /// delete them.
    /// </summary>
    public void DeleteUser(IdentityProvider provider, string id)
    {
        var (user, link) = FindUser(provider, id);
        var pid = provider.Id.ToString();
        var sync = mappings.Apply(provider, user, []);
        user = sync.User;
        if (!user.Disabled)
            user = users.DisableFromProvider(user.Id, pid);
        var revoked = tokens.RevokeAll(user.Id);
        var groups = Groups(provider).Select(g => g.Id).ToHashSet();
        var memberships = db.Find<ScimGroupMember>(q => q.Where(m => m.UserId == user.Id).ToList()).Where(m => groups.Contains(m.ScimGroupId)).ToList();
        if (memberships.Count > 0)
            db.Delete<ScimGroupMember>(memberships);
        db.Delete(link);
        log.Record(user, null, Method, SignInOutcome.Deprovisioned, provider: pid,
            detail: Join($"Removed by the provider: disabled and unlinked{(revoked > 0 ? $", {revoked} access token(s) revoked" : "")}.", sync.Describe()));
    }

    private JsonObject SaveUser(IdentityProvider provider, GearsUser user, UserLogin link, ScimUser input, string baseUrl)
    {
        var pid = provider.Id.ToString();
        List<string> changes = [];
        if (input.ExternalId is { Length: > 0 } externalId && externalId != link.Subject)
        {
            if (Links(provider).Any(l => l.Subject == externalId))
                throw new ScimException(409, $"A user with externalId {externalId} exists.", "uniqueness");
            link.Subject = externalId;
            // Its issuer is found again at the next sign-in.
            link.Issuer = string.Empty;
            changes.Add("its id at the provider");
        }
        if (input.UserName is { Length: > 0 } userName && userName != link.ScimUserName)
        {
            if (Links(provider).Any(l => l.Id != link.Id && string.Equals(l.ScimUserName, userName, StringComparison.OrdinalIgnoreCase)))
                throw new ScimException(409, $"A user with userName {userName} exists.", "uniqueness");
            link.ScimUserName = userName;
        }
        db.Update(link);

        var email = input.Email is not null || input.UserName is not null ? EmailOf(input, user.Email) : user.Email;
        var before = (user.Email, user.Name);
        user = Profile(user, input, email, input.Name());
        if (before != (user.Email, user.Name))
            changes.Add("name or email");
        var wasActive = !user.Disabled;
        user = SetActive(provider, user, input.Active ?? wasActive, out var stays);
        if (wasActive != !user.Disabled)
            changes.Add(user.Disabled ? "turned off" : "turned on");
        if (changes.Count > 0 || stays is not null)
            log.Record(user, null, Method, wasActive && user.Disabled ? SignInOutcome.Deprovisioned : SignInOutcome.Provisioned, provider: pid,
                detail: Join(changes.Count > 0 ? $"Changed by the provider: {string.Join(", ", changes)}." : null, stays));
        return UserResource(provider, user, link, baseUrl);
    }

    private GearsUser Profile(GearsUser user, ScimUser input, string email, string? name)
    {
        try
        {
            return users.UpdateProfile(user, email, name);
        }
        catch (GearsException e) when (e.Error == GearsError.Conflict)
        {
            throw new ScimException(409, e.Message, "uniqueness");
        }
        catch (GearsException e) when (e.Error == GearsError.Validation)
        {
            throw new ScimException(400, e.Message, "invalidValue");
        }
    }

    /// <summary>
    /// Turns a user off or on for the provider. A user an admin turned off stays off: the provider
    /// turns on only those it turned off.
    /// </summary>
    /// <param name="stays">Why a user the provider turns on stays off, if one does.</param>
    private GearsUser SetActive(IdentityProvider provider, GearsUser user, bool active, out string? stays)
    {
        stays = null;
        var pid = provider.Id.ToString();
        if (!active && !user.Disabled)
            return users.DisableFromProvider(user.Id, pid);
        if (active && user.Disabled)
        {
            if (user.DisabledBy != pid)
            {
                stays = "An admin turned them off, so they stay off.";
                return user;
            }
            try
            {
                return users.EnableFromProvider(user.Id, pid);
            }
            catch (GearsException e) when (e.Error is GearsError.LicenseLimit or GearsError.LicenseExpired)
            {
                throw new ScimException(403, $"They can't be turned on: {e.Message}");
            }
        }
        return user;
    }

    private void Link(GearsUser user, string pid, string externalId)
    {
        try
        {
            // No issuer yet: the first sign-in fills it in (a multi-tenant Entra provider's is the tenant's).
            users.Link(user.Id, pid, externalId);
        }
        catch (GearsException e)
        {
            throw new ScimException(409, e.Message, "uniqueness");
        }
    }

    private static string EmailOf(ScimUser input, string? fallback = null)
    {
        var email = input.Email ?? (input.UserName is { } name && name.Contains('@') ? name : fallback)
            ?? throw new ScimException(400, "Send the user's email (emails), or a userName that is one.", "invalidValue");
        try
        {
            return UserService.NormalizeEmail(email);
        }
        catch (GearsException e)
        {
            throw new ScimException(400, e.Message, "invalidValue");
        }
    }

    private (GearsUser User, UserLogin Link) FindUser(IdentityProvider provider, string id)
    {
        if (!Key.TryParse(id, out var key) || LinkOf(provider, key) is not { } link)
            throw new ScimException(404, "No such user.");
        try
        {
            return (users.Get(key), link);
        }
        catch (GearsException)
        {
            throw new ScimException(404, "No such user.");
        }
    }

    private UserLogin? LinkOf(IdentityProvider provider, Key userId)
    {
        var pid = provider.Id.ToString();
        return db.Find<UserLogin>(q => q.FirstOrDefault(l => l.Provider == pid && l.UserId == userId));
    }

    private List<UserLogin> Links(IdentityProvider provider)
    {
        var pid = provider.Id.ToString();
        return [.. db.Find<UserLogin>(q => q.Where(l => l.Provider == pid).ToList())];
    }

    private JsonObject UserResource(IdentityProvider provider, GearsUser user, UserLogin link, string baseUrl)
    {
        var groups = new JsonArray();
        var mine = Groups(provider).ToDictionary(g => g.Id);
        foreach (var member in db.Find<ScimGroupMember>(q => q.Where(m => m.UserId == user.Id).ToList()).Where(m => mine.ContainsKey(m.ScimGroupId)))
        {
            var group = mine[member.ScimGroupId];
            groups.Add(new JsonObject { ["value"] = group.Id.ToString(), ["display"] = group.DisplayName, ["$ref"] = $"{baseUrl}/Groups/{group.Id}" });
        }
        return new JsonObject
        {
            ["schemas"] = new JsonArray(UserSchema),
            ["id"] = user.Id.ToString(),
            ["externalId"] = link.Subject,
            ["userName"] = link.ScimUserName ?? user.Email,
            ["displayName"] = user.Name,
            ["name"] = new JsonObject { ["formatted"] = user.Name },
            ["emails"] = new JsonArray(new JsonObject { ["value"] = user.Email, ["type"] = "work", ["primary"] = true }),
            ["active"] = !user.Disabled,
            ["groups"] = groups,
            ["meta"] = Meta("User", user, $"{baseUrl}/Users/{user.Id}")
        };
    }

    // ---- Groups ----

    /// <summary>One of the provider's groups.</summary>
    public JsonObject GetGroup(IdentityProvider provider, string id, string baseUrl, bool members = true)
        => GroupResource(FindGroup(provider, id), baseUrl, members);

    /// <summary>The provider's groups, filtered and a page at a time.</summary>
    public JsonObject ListGroups(IdentityProvider provider, string? filter, int? startIndex, int? count, string baseUrl, bool members = true)
    {
        var conditions = ParseFilter(filter);
        var list = Groups(provider).Where(g => conditions.All(c => GroupMatches(g, c))).OrderBy(g => g.Version.CreatedAt).ToList();
        return Page(list.Select(g => (JsonNode)GroupResource(g, baseUrl, members)).ToList(), startIndex, count);
    }

    /// <summary>Keeps a group the provider sends; its members' mapped Gears groups follow.</summary>
    public JsonObject CreateGroup(IdentityProvider provider, JsonObject body, string baseUrl)
    {
        var name = Required(Text(Attribute(body, "displayName")), "displayName", "Send the group's displayName.");
        if (Groups(provider).Any(g => string.Equals(g.DisplayName, name, StringComparison.OrdinalIgnoreCase)))
            throw new ScimException(409, $"A group named {name} exists.", "uniqueness");
        var group = db.Insert(new ScimGroup { Provider = provider.Id.ToString(), DisplayName = name, ExternalId = Text(Attribute(body, "externalId")) });
        var members = MemberIds(provider, Attribute(body, "members"));
        foreach (var member in members)
            db.Insert(new ScimGroupMember { ScimGroupId = group.Id, UserId = member });
        Resync(provider, members);
        return GroupResource(group, baseUrl, true);
    }

    /// <summary>Replaces a group's name, id and members (PUT).</summary>
    public JsonObject ReplaceGroup(IdentityProvider provider, string id, JsonObject body, string baseUrl)
    {
        var group = FindGroup(provider, id);
        var before = MembersOf(group).ToHashSet();
        Rename(provider, group, Text(Attribute(body, "displayName")) ?? group.DisplayName, Attribute(body, "externalId") is { } external ? Text(external) : group.ExternalId);
        var after = Attribute(body, "members") is { } list ? MemberIds(provider, list).ToHashSet() : before;
        SetMembers(group, before, after);
        Resync(provider, [.. before.Union(after)]);
        return GroupResource(group, baseUrl, true);
    }

    /// <summary>Changes a group by PATCH operations: its members added, removed or replaced, its name and id.</summary>
    public JsonObject PatchGroup(IdentityProvider provider, string id, JsonObject body, string baseUrl, bool members = true)
    {
        var group = FindGroup(provider, id);
        var before = MembersOf(group).ToHashSet();
        var after = new HashSet<Key>(before);
        string name = group.DisplayName;
        var externalId = group.ExternalId;
        void Apply(string op, string attribute, JsonNode? value)
        {
            var filtered = MemberFilter().Match(attribute);
            if (filtered.Success)
            {
                // members[value eq "id"]: only remove makes sense.
                if (op == "remove" && Key.TryParse(filtered.Groups[1].Value, out var one))
                    after.Remove(one);
                return;
            }
            switch (attribute.ToLowerInvariant())
            {
                case "members":
                    var ids = MemberIds(provider, value);
                    if (op == "add")
                        after.UnionWith(ids);
                    else if (op == "remove")
                    {
                        if (value is null)
                            after.Clear();
                        else
                            after.ExceptWith(MemberValues(value));
                    }
                    else
                        after = [.. ids];
                    break;
                case "displayname":
                    if (op != "remove" && Text(value) is { Length: > 0 } text)
                        name = text;
                    break;
                case "externalid":
                    externalId = op == "remove" ? null : Text(value);
                    break;
            }
        }
        foreach (var (op, path, value) in Operations(body))
        {
            if (path is not null)
                Apply(op, path, value);
            else if (value is JsonObject values)
                foreach (var (key, attribute) in values)
                    Apply(op, key, attribute);
            else
                throw new ScimException(400, "An operation without a path takes an object of attributes.", "invalidValue");
        }
        Rename(provider, group, name, externalId);
        SetMembers(group, before, after);
        Resync(provider, [.. before.Union(after)]);
        return GroupResource(group, baseUrl, members);
    }

    /// <summary>Forgets a group; what its mappings gave its members goes.</summary>
    public void DeleteGroup(IdentityProvider provider, string id)
    {
        var group = FindGroup(provider, id);
        var members = MembersOf(group);
        var rows = db.Find<ScimGroupMember>(q => q.Where(m => m.ScimGroupId == group.Id).ToList()).ToList();
        if (rows.Count > 0)
            db.Delete<ScimGroupMember>(rows);
        db.Delete(group);
        Resync(provider, members);
    }

    private void Rename(IdentityProvider provider, ScimGroup group, string name, string? externalId)
    {
        name = name.Trim();
        if (name.Length == 0)
            throw new ScimException(400, "A group needs a displayName.", "invalidValue");
        if (name != group.DisplayName && Groups(provider).Any(g => g.Id != group.Id && string.Equals(g.DisplayName, name, StringComparison.OrdinalIgnoreCase)))
            throw new ScimException(409, $"A group named {name} exists.", "uniqueness");
        if (name == group.DisplayName && externalId == group.ExternalId)
            return;
        var renamed = name != group.DisplayName || externalId != group.ExternalId;
        group.DisplayName = name;
        group.ExternalId = string.IsNullOrWhiteSpace(externalId) ? null : externalId.Trim();
        db.Update(group);
        // A new name or id can match other mappings.
        if (renamed)
            Resync(provider, MembersOf(group));
    }

    private void SetMembers(ScimGroup group, HashSet<Key> before, HashSet<Key> after)
    {
        var gone = db.Find<ScimGroupMember>(q => q.Where(m => m.ScimGroupId == group.Id).ToList()).Where(m => !after.Contains(m.UserId)).ToList();
        if (gone.Count > 0)
            db.Delete<ScimGroupMember>(gone);
        foreach (var member in after.Where(m => !before.Contains(m)))
            db.Insert(new ScimGroupMember { ScimGroupId = group.Id, UserId = member });
    }

    private ScimGroup FindGroup(IdentityProvider provider, string id)
        => Key.TryParse(id, out var key) && Groups(provider).FirstOrDefault(g => g.Id == key) is { } group
            ? group
            : throw new ScimException(404, "No such group.");

    private List<ScimGroup> Groups(IdentityProvider provider)
    {
        var pid = provider.Id.ToString();
        return [.. db.Find<ScimGroup>(q => q.Where(g => g.Provider == pid).ToList())];
    }

    private List<Key> MembersOf(ScimGroup group)
        => [.. db.Find<ScimGroupMember>(q => q.Where(m => m.ScimGroupId == group.Id).ToList()).Select(m => m.UserId)];

    /// <summary>The users a members list names that the provider has; others are passed over, as a provider can name someone it hasn't sent yet.</summary>
    private List<Key> MemberIds(IdentityProvider provider, JsonNode? members)
    {
        var mine = Links(provider).Select(l => l.UserId).ToHashSet();
        return [.. MemberValues(members).Where(mine.Contains).Distinct()];
    }

    private static IEnumerable<Key> MemberValues(JsonNode? members)
    {
        IEnumerable<JsonNode?> items = members switch
        {
            JsonArray array => array,
            JsonObject one => [one],
            _ => []
        };
        foreach (var item in items)
            if (Text(item is JsonObject o ? Attribute(o, "value") : item) is { } value && Key.TryParse(value, out var key))
                yield return key;
    }

    private JsonObject GroupResource(ScimGroup group, string baseUrl, bool withMembers)
    {
        var resource = new JsonObject
        {
            ["schemas"] = new JsonArray(GroupSchema),
            ["id"] = group.Id.ToString(),
            ["displayName"] = group.DisplayName,
        };
        if (group.ExternalId is not null)
            resource["externalId"] = group.ExternalId;
        if (withMembers)
        {
            var names = users.List().ToDictionary(u => u.Id.ToString(), u => u.Name);
            var members = new JsonArray();
            foreach (var member in MembersOf(group))
                members.Add(new JsonObject
                {
                    ["value"] = member.ToString(), ["display"] = names.GetValueOrDefault(member.ToString()), ["$ref"] = $"{baseUrl}/Users/{member}"
                });
            resource["members"] = members;
        }
        resource["meta"] = Meta("Group", group, $"{baseUrl}/Groups/{group.Id}");
        return resource;
    }

    // ---- Group mappings ----

    private void Resync(IdentityProvider provider, IEnumerable<Key> userIds)
    {
        var pid = provider.Id.ToString();
        foreach (var id in userIds.Distinct())
        {
            GearsUser user;
            try
            {
                user = users.Get(id);
            }
            catch (GearsException)
            {
                continue;
            }
            if (Resync(provider, user) is { } sync && (sync.Applied.Count > 0 || sync.Skipped.Count > 0))
                log.Record(user, null, Method, SignInOutcome.Provisioned, provider: pid, detail: sync.Describe());
        }
    }

    /// <summary>What the provider's mappings give the user, from its SCIM groups, once those decide.</summary>
    private GroupSyncResult? Resync(IdentityProvider provider, GearsUser user)
        => mappings.ScimDecides(provider) ? mappings.Apply(provider, user, mappings.ScimGroupsOf(provider, user.Id)) : null;

    // ---- Filters, pages, PATCH ----

    private sealed record Condition(string Path, string Value);

    /// <summary>
    /// Reads a filter: <c>attribute eq "value"</c>, joined by <c>and</c>. That's what providers send
    /// to look someone up (Entra: <c>userName eq "…"</c>, <c>externalId eq "…"</c>).
    /// </summary>
    private static List<Condition> ParseFilter(string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter))
            return [];
        List<Condition> conditions = [];
        var rest = filter.Trim();
        while (true)
        {
            var match = FilterPattern().Match(rest);
            if (!match.Success)
                throw new ScimException(400, "Gears understands filters of the form attribute eq \"value\", joined by and.", "invalidFilter");
            conditions.Add(new Condition(match.Groups["path"].Value, Regex.Unescape(match.Groups["value"].Value)));
            rest = rest[match.Length..];
            if (rest.Length == 0)
                return conditions;
            var and = AndPattern().Match(rest);
            if (!and.Success)
                throw new ScimException(400, "Gears understands filters of the form attribute eq \"value\", joined by and.", "invalidFilter");
            rest = rest[and.Length..];
        }
    }

    private static bool UserMatches(GearsUser user, UserLogin link, Condition c) => c.Path.ToLowerInvariant() switch
    {
        "username" => string.Equals(link.ScimUserName ?? user.Email, c.Value, StringComparison.OrdinalIgnoreCase),
        "externalid" => link.Subject == c.Value,
        "id" => user.Id.ToString() == c.Value,
        "emails.value" or "emails[type eq \"work\"].value" or "emails[primary eq true].value" => string.Equals(user.Email, c.Value, StringComparison.OrdinalIgnoreCase),
        "displayname" => user.Name == c.Value,
        _ => throw new ScimException(400, $"Gears can't filter users by {c.Path}.", "invalidFilter")
    };

    private static bool GroupMatches(ScimGroup group, Condition c) => c.Path.ToLowerInvariant() switch
    {
        "displayname" => string.Equals(group.DisplayName, c.Value, StringComparison.OrdinalIgnoreCase),
        "externalid" => group.ExternalId == c.Value,
        "id" => group.Id.ToString() == c.Value,
        _ => throw new ScimException(400, $"Gears can't filter groups by {c.Path}.", "invalidFilter")
    };

    private static JsonObject Page(List<JsonNode> all, int? startIndex, int? count)
    {
        var start = Math.Max(1, startIndex ?? 1);
        var take = count is { } asked ? Math.Clamp(asked, 0, MaxPage) : all.Count;
        var page = all.Skip(start - 1).Take(take).ToList();
        return new JsonObject
        {
            ["schemas"] = new JsonArray(ListSchema),
            ["totalResults"] = all.Count,
            ["startIndex"] = start,
            ["itemsPerPage"] = page.Count,
            ["Resources"] = new JsonArray([.. page])
        };
    }

    /// <summary>A PATCH request's operations: op lower-case (Entra sends Add, Replace), path, value.</summary>
    private static IEnumerable<(string Op, string? Path, JsonNode? Value)> Operations(JsonObject body)
    {
        if (Attribute(body, "Operations") is not JsonArray operations)
            throw new ScimException(400, "A PATCH request needs Operations.", "invalidSyntax");
        foreach (var node in operations)
        {
            var op = node is JsonObject o ? Text(Attribute(o, "op"))?.ToLowerInvariant() : null;
            if (node is not JsonObject operation || op is not ("add" or "replace" or "remove"))
                throw new ScimException(400, "Each operation's op is add, replace or remove.", "invalidSyntax");
            var path = Text(Attribute(operation, "path"));
            if (op == "remove" && path is null)
                throw new ScimException(400, "A remove operation needs a path.", "noTarget");
            yield return (op, path, Attribute(operation, "value")?.DeepClone());
        }
    }

    // ---- JSON helpers ----

    /// <summary>An attribute, its name's case aside (SCIM's names aren't case-sensitive).</summary>
    internal static JsonNode? Attribute(JsonObject body, string name)
        => body.FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase)).Value;

    internal static string? Text(JsonNode? node)
    {
        if (node is not JsonValue value)
            return null;
        var text = value.TryGetValue<string>(out var s) ? s : value.ToJsonString();
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    /// <summary>A boolean, sent as one or (by Entra) as the text True or False.</summary>
    internal static bool? Bool(JsonNode? node)
    {
        if (node is not JsonValue value)
            return null;
        if (value.TryGetValue<bool>(out var b))
            return b;
        if (value.TryGetValue<string>(out var s) && bool.TryParse(s.Trim(), out var parsed))
            return parsed;
        throw new ScimException(400, "active is true or false.", "invalidValue");
    }

    private static string Required(string? value, string attribute, string message)
        => string.IsNullOrWhiteSpace(value) ? throw new ScimException(400, message, "invalidValue") : value.Trim();

    private static JsonObject Meta(string type, RecordBase record, string location)
    {
        var created = DateTime.SpecifyKind(record.Version.CreatedAt, DateTimeKind.Utc);
        var updated = (DateTime?)record.Version.UpdatedAt is { } u && u > created ? DateTime.SpecifyKind(u, DateTimeKind.Utc) : created;
        return new JsonObject
        {
            ["resourceType"] = type,
            ["created"] = created.ToString("O", CultureInfo.InvariantCulture),
            ["lastModified"] = updated.ToString("O", CultureInfo.InvariantCulture),
            ["location"] = location
        };
    }

    private static string? Join(string? first, string? second)
        => first is null ? second : second is null ? first : $"{first} {second}";

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    [GeneratedRegex("""^\s*(?<path>[A-Za-z][\w.:]*(?:\[[^\]]*\])?(?:\.\w+)?)\s+eq\s+"(?<value>(?:[^"\\]|\\.)*)"\s*""", RegexOptions.IgnoreCase)]
    private static partial Regex FilterPattern();

    [GeneratedRegex(@"^\s*and\s+", RegexOptions.IgnoreCase)]
    private static partial Regex AndPattern();

    [GeneratedRegex("""^members\[\s*value\s+eq\s+"([^"]*)"\s*\]$""", RegexOptions.IgnoreCase)]
    private static partial Regex MemberFilter();
}

/// <summary>What a SCIM User resource says, as far as Gears keeps it.</summary>
internal sealed class ScimUser
{
    public string? UserName { get; set; }
    public string? ExternalId { get; set; }
    public string? Email { get; set; }
    public string? DisplayName { get; set; }
    public string? Formatted { get; set; }
    public string? GivenName { get; set; }
    public string? FamilyName { get; set; }
    public bool? Active { get; set; }

    /// <summary>The display name: displayName, else name.formatted, else given and family names.</summary>
    public string? Name()
    {
        if (DisplayName is { Length: > 0 } display)
            return display;
        if (Formatted is { Length: > 0 } formatted)
            return formatted;
        var joined = string.Join(' ', new[] { GivenName, FamilyName }.Where(p => !string.IsNullOrWhiteSpace(p))).Trim();
        return joined.Length > 0 ? joined : null;
    }

    public static ScimUser Read(JsonObject body)
    {
        var user = new ScimUser();
        foreach (var (key, value) in body)
            user.Set(key, value);
        return user;
    }

    /// <summary>
    /// Sets an attribute by its path; <see langword="null"/> clears it. Attributes Gears doesn't
    /// keep (titles, the enterprise extension…) are passed over, as providers send many.
    /// </summary>
    public void Set(string path, JsonNode? value)
    {
        switch (path.Trim().ToLowerInvariant())
        {
            case "username":
                UserName = ScimService.Text(value);
                break;
            case "externalid":
                ExternalId = ScimService.Text(value);
                break;
            case "displayname":
                DisplayName = ScimService.Text(value);
                break;
            case "active":
                if (value is not null)
                    Active = ScimService.Bool(value);
                break;
            case "name":
                if (value is JsonObject name)
                    foreach (var (key, part) in name)
                        Set($"name.{key}", part);
                break;
            case "name.formatted":
                Formatted = ScimService.Text(value);
                break;
            case "name.givenname":
                GivenName = ScimService.Text(value);
                break;
            case "name.familyname":
                FamilyName = ScimService.Text(value);
                break;
            case "emails":
                Email = PrimaryEmail(value) ?? Email;
                break;
            case "emails.value" or "emails[type eq \"work\"].value" or "emails[primary eq true].value":
                Email = ScimService.Text(value) ?? Email;
                break;
        }
    }

    private static string? PrimaryEmail(JsonNode? value)
    {
        if (value is not JsonArray emails)
            return value is JsonObject one ? ScimService.Text(ScimService.Attribute(one, "value")) : null;
        var items = emails.OfType<JsonObject>().ToList();
        var chosen = items.FirstOrDefault(e => ScimService.Attribute(e, "primary") is JsonValue p && p.TryGetValue<bool>(out var b) && b)
            ?? items.FirstOrDefault(e => string.Equals(ScimService.Text(ScimService.Attribute(e, "type")), "work", StringComparison.OrdinalIgnoreCase))
            ?? items.FirstOrDefault();
        return chosen is null ? null : ScimService.Text(ScimService.Attribute(chosen, "value"));
    }
}
