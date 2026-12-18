using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;

namespace Ternary.Gears.Core.Tests;

public class GearsServiceTests
{
    [Fact]
    public async Task Setup_ActivatesAndCreatesTheFirstAdmin_WithAPassword()
    {
        using var host = new GearsHost();
        Assert.False(host.Setup.IsComplete);
        Assert.Equal(LicenseState.Missing, host.Licenses.Status().State);

        var admin = await host.ActivateAsync();

        Assert.True(host.Setup.IsComplete);
        Assert.True(admin.IsAdmin);
        // The Ternary account only activates: the admin signs in with the password, and isn't linked to it.
        Assert.Equal(admin.Id, host.Users.VerifyPassword("dev@ternary.local", GearsHost.AdminPassword)!.Id);
        Assert.Empty(host.Users.LoginsOf(admin.Id));
        Assert.Null(host.Users.FindByExternalLogin(GearsUser.TernaryProvider, "dev-account"));
        Assert.False(host.Setup.NeedsRecovery);
        var status = host.Licenses.Status();
        Assert.Equal((LicenseState.Valid, Edition.Community), (status.State, status.Claims!.Edition));
        Assert.Equal(new LicenseUsage(0, 1, 0, 0), status.Usage);
    }

    [Fact]
    public async Task Recovery_SetsAnAdminPassword_OnlyWhileNoAdminHasOne()
    {
        using var host = new GearsHost();
        var admin = await host.ActivateAsync();
        Assert.False(host.Setup.NeedsRecovery);
        Assert.Equal(GearsError.Conflict, Assert.Throws<GearsException>(() => host.Setup.Recover(host.Setup.RecoveryCode, admin.Email, "a new passphrase")).Error);

        // An admin set up when Ternary accounts signed in has no password.
        admin.PasswordHash = null;
        host.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>().Update(admin);
        Assert.True(host.Setup.NeedsRecovery);

        Assert.Equal(GearsError.Forbidden, Assert.Throws<GearsException>(() => host.Setup.Recover("not-the-code", admin.Email, "a new passphrase")).Error);
        Assert.Equal(GearsError.Validation, Assert.Throws<GearsException>(() => host.Setup.Recover(host.Setup.RecoveryCode, "nobody@example.com", "a new passphrase")).Error);
        Assert.Equal(GearsError.Validation, Assert.Throws<GearsException>(() => host.Setup.Recover(host.Setup.RecoveryCode, admin.Email, "short")).Error);

        Assert.True(host.Setup.Recover(host.Setup.RecoveryCode, admin.Email, "a new passphrase").BreakGlass);
        Assert.NotNull(host.Users.VerifyPassword(admin.Email, "a new passphrase"));
        Assert.False(host.Setup.NeedsRecovery);
        Assert.Equal(GearsError.Conflict, Assert.Throws<GearsException>(() => host.Setup.Recover(host.Setup.RecoveryCode, admin.Email, "another passphrase")).Error);
    }

    [Fact]
    public async Task Setup_NeedsTheSetupCode_AndRunsOnce()
    {
        using var host = new GearsHost();
        var wrong = await Assert.ThrowsAsync<GearsException>(() => host.Setup.StartActivationAsync("not-the-code", "x", "a@b.co", "A", GearsHost.AdminPassword));
        Assert.Equal(GearsError.Forbidden, wrong.Error);

        await host.ActivateAsync();

        var again = await Assert.ThrowsAsync<GearsException>(() => host.Setup.StartActivationAsync(host.Setup.SetupCode, "x", "a@b.co", "A", GearsHost.AdminPassword));
        Assert.Equal(GearsError.Conflict, again.Error);
    }

    [Fact]
    public void OfflineSetup_UsesTheLicenseFileAndALocalPassword()
    {
        using var host = new GearsHost();
        var instanceId = Guid.NewGuid();
        var file = host.DevClient.Issue(instanceId, offline: true);

        var admin = host.Setup.ActivateOffline(host.Setup.SetupCode, file, "Air-gapped", "Admin@Example.com", "Admin", "correct horse battery");

        Assert.Equal("admin@example.com", admin.Email);
        Assert.Equal(instanceId, host.Licenses.Instance()!.InstanceId);
        Assert.NotNull(host.Users.VerifyPassword("admin@example.com", "correct horse battery"));
        Assert.Null(host.Users.VerifyPassword("admin@example.com", "wrong password!!"));
    }

    [Fact]
    public void OfflineSetup_RefusesAnActivationLicense()
    {
        using var host = new GearsHost();
        var online = host.DevClient.Issue(Guid.NewGuid(), offline: false);

        var error = Assert.Throws<GearsException>(() =>
            host.Setup.ActivateOffline(host.Setup.SetupCode, online, "x", "a@b.co", "A", "correct horse battery"));
        Assert.Equal(GearsError.Validation, error.Error);
    }

    [Fact]
    public async Task Community_AllowsOneProject()
    {
        using var host = new GearsHost(Edition.Community);
        var admin = await host.ActivateAsync();

        var project = host.Projects.Create(admin, "Online Shop!", "Sells things");
        var error = Assert.Throws<GearsException>(() => host.Projects.Create(admin, "Second", null));

        Assert.Equal(("online-shop", "OnlineShop"), (project.Slug, project.RootNamespace));
        Assert.Equal(GearsError.LicenseLimit, error.Error);
    }

    [Fact]
    public async Task Community_AllowsFiveSeats_ButViewersAreFree()
    {
        using var host = new GearsHost(Edition.Community);
        var admin = await host.ActivateAsync();
        var project = host.Projects.Create(admin, "Shop", null);

        // The admin holds one seat; four more fill the edition.
        for (var i = 1; i <= 4; i++)
        {
            var user = host.Users.Create($"editor{i}@example.com", $"Editor {i}", "correct horse battery");
            host.Projects.SetMember(admin, project.Id, user.Id, ProjectRole.Editor);
        }
        var sixth = host.Users.Create("sixth@example.com", "Sixth", "correct horse battery");

        var error = Assert.Throws<GearsException>(() => host.Projects.SetMember(admin, project.Id, sixth.Id, ProjectRole.Builder));
        Assert.Equal(GearsError.LicenseLimit, error.Error);

        host.Projects.SetMember(admin, project.Id, sixth.Id, ProjectRole.Viewer);
        Assert.Equal(new LicenseUsage(1, 1, 4, 1), host.Licenses.Usage());
    }

    [Fact]
    public async Task ChangingAnExistingSeatHolder_NeedsNoFreeSeat()
    {
        using var host = new GearsHost(Edition.Community);
        var admin = await host.ActivateAsync();
        var project = host.Projects.Create(admin, "Shop", null);
        List<GearsUser> editors = [];
        for (var i = 1; i <= 4; i++)
        {
            var user = host.Users.Create($"e{i}@example.com", $"E{i}", "correct horse battery");
            host.Projects.SetMember(admin, project.Id, user.Id, ProjectRole.Editor);
            editors.Add(user);
        }

        host.Projects.SetMember(admin, project.Id, editors[0].Id, ProjectRole.Developer);

        Assert.Equal(new LicenseUsage(1, 2, 3, 0), host.Licenses.Usage());
    }

    [Fact]
    public async Task Projects_KeepAnOwner_AndHideFromNonMembers()
    {
        using var host = new GearsHost(Edition.Enterprise);
        var admin = await host.ActivateAsync();
        var owner = host.Users.Create("owner@example.com", "Owner", "correct horse battery");
        var stranger = host.Users.Create("stranger@example.com", "Stranger", "correct horse battery");
        var project = host.Projects.Create(owner, "Shop", null);

        Assert.Single(host.Projects.List(owner));
        Assert.Empty(host.Projects.List(stranger));
        Assert.Single(host.Projects.List(admin));
        Assert.Equal(GearsError.NotFound, Assert.Throws<GearsException>(() => host.Projects.Get(stranger, project.Id)).Error);
        Assert.Equal(GearsError.Conflict, Assert.Throws<GearsException>(() =>
            host.Projects.SetMember(owner, project.Id, owner.Id, ProjectRole.Builder)).Error);

        host.Projects.SetMember(owner, project.Id, stranger.Id, ProjectRole.Viewer);
        Assert.Equal(GearsError.Forbidden, Assert.Throws<GearsException>(() =>
            host.Projects.SetMember(stranger, project.Id, stranger.Id, ProjectRole.Owner)).Error);
    }

    [Fact]
    public async Task Users_KeepAnEnabledAdmin()
    {
        using var host = new GearsHost();
        var admin = await host.ActivateAsync();

        Assert.Equal(GearsError.Conflict, Assert.Throws<GearsException>(() => host.Users.Update(admin.Id, null, isAdmin: false, null)).Error);
        Assert.Equal(GearsError.Conflict, Assert.Throws<GearsException>(() => host.Users.Update(admin.Id, null, null, disabled: true)).Error);
    }

    [Fact]
    public async Task BreakGlass_TheFirstAdminIsOne_AndOneStaysEnabled()
    {
        using var host = new GearsHost(Edition.Enterprise);
        var admin = await host.ActivateAsync();
        Assert.True(admin.BreakGlass);
        Conflict(() => host.Users.Update(admin.Id, null, null, null, breakGlass: false)); // the last one
        Conflict(() => host.Users.Link(admin.Id, "pocket-id", "subject-1"));

        var second = host.Users.Create("second@example.com", "Second", "correct horse battery", isAdmin: true);
        Assert.False(second.BreakGlass);
        var viewer = host.Users.Create("viewer@example.com", "Viewer", "correct horse battery");
        Conflict(() => host.Users.Update(viewer.Id, null, null, null, breakGlass: true)); // not an admin
        var linked = host.Users.Create("linked@example.com", "Linked", "correct horse battery", isAdmin: true);
        host.Users.Link(linked.Id, "pocket-id", "subject-2");
        Conflict(() => host.Users.Update(linked.Id, null, null, null, breakGlass: true)); // linked

        Assert.True(host.Users.Update(second.Id, null, null, null, breakGlass: true).BreakGlass);
        Conflict(() => host.Users.Update(second.Id, null, isAdmin: false, null)); // break-glass stays admin
        Assert.False(host.Users.Update(admin.Id, null, null, null, breakGlass: false).BreakGlass);
        Conflict(() => host.Users.Update(second.Id, null, null, disabled: true)); // now the last one

        static void Conflict(Action action) => Assert.Equal(GearsError.Conflict, Assert.Throws<GearsException>(action).Error);
    }

    [Fact]
    public async Task BreakGlass_IsGivenToPasswordAdmins_OnInstancesFromBefore()
    {
        using var host = new GearsHost();
        var admin = await host.ActivateAsync();
        admin.BreakGlass = false;
        host.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>().Update(admin);

        Assert.Equal(1, host.Users.EnsureBreakGlass());
        Assert.True(host.Users.Get(admin.Id).BreakGlass);
        Assert.Equal(0, host.Users.EnsureBreakGlass());
    }

    [Fact]
    public async Task ResetFromServer_GivesAnAdminATemporaryPassword()
    {
        using var host = new GearsHost();
        var admin = await host.ActivateAsync();
        host.Users.Create("viewer@example.com", "Viewer", "correct horse battery");

        var (reset, temporary) = host.Users.ResetFromServer("DEV@ternary.local");
        Assert.Equal(admin.Id, reset.Id);
        Assert.True(reset.MustChangePassword);
        Assert.Equal((admin.Id, SignInOutcome.Success), (host.Users.CheckPassword(admin.Email, temporary).User!.Id, host.Users.CheckPassword(admin.Email, temporary).Outcome));
        Assert.Null(host.Users.VerifyPassword(admin.Email, GearsHost.AdminPassword));
        Assert.Equal(GearsError.NotFound, Assert.Throws<GearsException>(() => host.Users.ResetFromServer("viewer@example.com")).Error);
        Assert.Equal(GearsError.NotFound, Assert.Throws<GearsException>(() => host.Users.ResetFromServer("nobody@example.com")).Error);
    }

    [Fact]
    public async Task CheckPassword_SaysWhy_ForTheLog()
    {
        using var host = new GearsHost();
        var admin = await host.ActivateAsync();

        Assert.Equal(SignInOutcome.WrongPassword, host.Users.CheckPassword(admin.Email, "wrong password!!").Outcome);
        Assert.Equal(admin.Id, host.Users.CheckPassword(admin.Email, "wrong password!!").User!.Id);
        Assert.Equal(SignInOutcome.UnknownEmail, host.Users.CheckPassword("nobody@example.com", "whatever").Outcome);
        Assert.Equal(SignInOutcome.UnknownEmail, host.Users.CheckPassword("not an email", "whatever").Outcome);
        Assert.Equal(SignInOutcome.Success, host.Users.CheckPassword(admin.Email, GearsHost.AdminPassword).Outcome);
    }

    [Fact]
    public async Task Sessions_EndOnlyTheirUsers_AndDisablingOrAResetEndsThemAll()
    {
        using var host = new GearsHost(Edition.Enterprise);
        var admin = await host.ActivateAsync();
        var user = host.Users.Create("user@example.com", "User", "correct horse battery");
        var db = host.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>();
        var sessions = host.Services.GetRequiredService<Users.SessionService>();
        GearsSession Open(GearsUser who, DateTime lastSeen) => db.Insert(new GearsSession
        {
            UserId = who.Id, Method = "password", Created = lastSeen, LastSeen = lastSeen, AbsoluteExpiry = DateTime.UtcNow.AddDays(7)
        });
        var mine = Open(admin, DateTime.UtcNow);
        var theirs = Open(user, DateTime.UtcNow);
        Open(user, DateTime.UtcNow);

        Assert.Equal(GearsError.NotFound, Assert.Throws<GearsException>(() => sessions.End(admin.Id, theirs.Id)).Error);
        Assert.Equal(1, sessions.EndAll(user.Id, keep: theirs.Id));
        Assert.Equal(theirs.Id, Assert.Single(sessions.List(user.Id)).Id);
        host.Users.Update(user.Id, null, null, disabled: true);
        Assert.Empty(sessions.List(user.Id));

        host.Users.ResetPassword(admin.Id);
        Assert.Empty(sessions.List(admin.Id));
        Assert.Null(sessions.Find(mine.Id));

        Open(admin, DateTime.UtcNow.AddHours(-9));
        Open(admin, DateTime.UtcNow);
        Assert.Equal(1, sessions.Prune(TimeSpan.FromHours(8)));
    }

    [Fact]
    public async Task SignInLog_KeepsRecentEvents_AndPrunesOldOnes()
    {
        using var host = new GearsHost();
        var admin = await host.ActivateAsync();
        var log = host.Services.GetRequiredService<Users.SignInLog>();
        log.Record(admin, null, "password", SignInOutcome.Success, "10.0.0.1", "Browser");
        log.Record(null, "Nobody@Example.com", "password", SignInOutcome.UnknownEmail, "10.0.0.2");
        host.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>().Insert(new SignInEvent
        {
            At = DateTime.UtcNow - Users.SignInLog.Retention - TimeSpan.FromDays(1), Email = "old@example.com", Method = "password"
        });

        var recent = log.Recent();
        Assert.Equal(new[] { "nobody@example.com", admin.Email }.Order(), recent.Select(e => e.Email).Order());
        Assert.Equal(admin.Id.ToString(), Assert.Single(log.Recent(admin.Id)).UserId);
        Assert.Equal(1, log.Prune());
        Assert.Equal(0, log.Prune());
    }

    [Fact]
    public async Task Passwords_MustBeLongEnough_AndTemporaryOnesMustChange()
    {
        using var host = new GearsHost(Edition.Enterprise);
        await host.ActivateAsync();
        Assert.Equal(GearsError.Validation, Assert.Throws<GearsException>(() => host.Users.Create("a@example.com", "A", "short")).Error);

        var user = host.Users.Create("a@example.com", "A", "correct horse battery");
        Assert.True(user.MustChangePassword);
        var temporary = host.Users.ResetPassword(user.Id);
        Assert.NotNull(host.Users.VerifyPassword("a@example.com", temporary));

        host.Users.ChangePassword(user.Id, temporary, "a much better passphrase");
        Assert.False(host.Users.Get(user.Id).MustChangePassword);
        Assert.Null(host.Users.VerifyPassword("a@example.com", temporary));
    }

    [Fact]
    public async Task AccessTokens_AreShownOnce_AndRevocable()
    {
        using var host = new GearsHost();
        var admin = await host.ActivateAsync();

        var (record, token) = host.Tokens.Create(admin.Id, "laptop");

        Assert.StartsWith("gears_", token);
        Assert.DoesNotContain(token, record.TokenHash);
        Assert.Equal(record.Id, host.Tokens.Validate(token)!.Id);
        Assert.Null(host.Tokens.Validate(token + "x"));
        host.Tokens.Revoke(admin.Id, record.Id);
        Assert.Null(host.Tokens.Validate(token));
    }

    [Fact]
    public async Task ExpiredPaidLicense_IsReadOnly_ButCommunityOnlyStopsGrowing()
    {
        using var paid = new GearsHost(Edition.Department);
        var admin = await paid.ActivateAsync();
        Expire(paid);
        Assert.True(paid.Licenses.Status().ReadOnly);
        Assert.Equal(GearsError.LicenseExpired, Assert.Throws<GearsException>(() => paid.Projects.Create(admin, "Shop", null)).Error);

        using var community = new GearsHost(Edition.Community);
        var communityAdmin = await community.ActivateAsync();
        var project = community.Projects.Create(communityAdmin, "Shop", null);
        Expire(community);
        var status = community.Licenses.Status();
        Assert.Equal(LicenseState.Expired, status.State);
        Assert.False(status.ReadOnly);
        Assert.True(status.GrowthBlocked);
        community.Projects.Update(communityAdmin, project.Id, "Renamed shop", null);
    }

    [Fact]
    public async Task CheckIn_RefreshesTheLicense()
    {
        using var host = new GearsHost();
        await host.ActivateAsync();
        Expire(host);

        var status = await host.Licenses.CheckInAsync(throwOnError: true);

        Assert.Equal(LicenseState.Valid, status.State);
        Assert.NotNull(host.Licenses.Instance()!.LastCheckIn);
    }

    /// <summary>Replaces the license with one that expired yesterday.</summary>
    private static void Expire(GearsHost host)
    {
        var instance = host.Licenses.Instance()!;
        instance.License = host.DevClient.Issue(instance.InstanceId, offline: false, lifetime: TimeSpan.FromDays(-1));
        host.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>().Update(instance);
    }
}
