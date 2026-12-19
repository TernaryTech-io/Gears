# Authentication: a plan (2026-12-18)

Gears signs people in itself. **The Ternary platform only licenses**: it activates an instance
and checks the license in, but no longer signs anyone in to Gears. This replaces the earlier
idea that identity would come from the platform ([Ternary platform plan](archive/Ternary-Platform-Plan.md)),
and fills in Phase 9 (SSO) of the [Gears plan](archive/Gears-Plan.md).

The user's brief, 2026-12-18:
1. Get basic sign-in working. Every instance has a break-glass admin account, whose password is
   set in the setup wizard.
2. SSO is the preferred way in: OpenID Connect first, SAML 2.0 second, as paid features.
3. Users have an immutable identifier, never just an email. Provision users (and groups) where
   possible.
4. Always verify a token's signature, issuer, audience, expiry, and nonce and state. HTTPS
   everywhere.
5. Map identity-provider group claims to Gears roles through a maintained mapping table, with
   just-in-time (JIT) provisioning.
6. Idle and absolute session timeouts, and front- and back-channel logout, so sessions at the
   identity provider don't linger.
7. MFA stays with the identity provider (open to suggestions).
8. Test first against FusionAuth (SAML) and Pocket ID (OIDC), then Google, GitHub and
   Microsoft Entra ID.

## What there is today

| Part | Where | State |
|---|---|---|
| Schemes | `Server/Auth/GearsAuth.cs`: a policy scheme picks the access-token handler for `Bearer gears_…`, otherwise the cookie | done |
| Cookie | `gears.session`: HttpOnly, `SameSite=Strict`, `SecurePolicy.SameAsRequest`, 12 hours sliding | **no absolute timeout; Strict and SameAsRequest both break SSO (below)** |
| Current user | `GearsAuth.CurrentUser` reloads the user on each request | done: disabling a user or removing admin takes effect at once |
| Password sign-in | `POST /api/auth/login`, `UserService.VerifyPassword` (Identity's `IPasswordHasher`, constant time for unknown emails), 12-character minimum, `PasswordChangeGate` for temporary passwords | done; **no rate limit or lockout** |
| Setup | `SetupService`: a one-time setup code from the server's log, then activation by a Ternary account (device flow) or an offline license file | **Ternary activation creates the first admin with no password** (`SetupService.cs:78`) |
| Ternary sign-in | `Server/Auth/TernarySignIn.cs`, "Sign in with Ternary" on `LoginView.vue` | to be removed |
| External logins | `UserLogin { UserId, Provider, Subject }`, unique on (Provider, Subject); `UserService.Link`, `FindByExternalLogin` | done, used only for `ternary` |
| Access tokens | `AccessTokenService`: `gears_…` personal tokens for the CLI, optional expiry | done; `gears login` in the browser or with a device code since AU8 |
| Apps | Gears' proxy forwards `X-Gears-User`, `X-Gears-Role` and `X-Gears-Groups`; `GearsHost.cs` makes them the request's user | done, so **SSO at the Gears level covers the apps too** |
| User Groups | `GearsGroup` and `GearsGroupMember`, per project and environment (File Storage S6a) | done; made in the Studio only |
| Editions | Community (free), Small Business, Department, Enterprise; `EditionLimits` gates projects, seats and viewers | **no feature gates yet** |
| Proxies | no forwarded-headers handling, no public-URL setting | **missing** |
| Data Protection | keys in `{DataPath}/keys`, so cookies survive restarts | done |
| Schema changes | `GearsDatabase.EnsureCreated` adds a newer Gears' missing columns | done, so new record properties need no migration code |

**Why basic sign-in wasn't working** (found and fixed 2026-12-18, before AU1):
- **What happened:** a new user signed in with their temporary password. The sign-in worked,
  but the Studio then loaded the license. `PasswordChangeGate` refused that request. Its redirect
  restarted the router's navigation, which loaded the license again, and so on. The Studio stayed
  on the sign-in page.
- **The second error:** the next click (Sign in, or Sign in with Ternary) sent the new cookie.
  The gate refused the sign-in endpoints themselves: "Change your temporary password first."
- **The fix:**
  - the gate lets `/api/auth/login` and `/api/auth/ternary` through;
  - the router and the sign-in page go straight to Change password, without loading the license;
  - `TemporaryPasswords_MustBeChangedFirst` now signs in again with the cookie present.

**A separate problem, for AU1:** the default setup (and the only one in Dev mode) activates
through a Ternary account. The first admin it creates has only a Ternary login and no password.
Once the platform stops signing people in, that admin is locked out.

**Two settings today would break SSO:**
- **No forwarded headers.** Behind a reverse proxy that ends TLS, Gears sees `http://`. The cookie
  isn't marked Secure (`SameAsRequest`), and the OIDC handler would build an `http://` redirect
  URI, which identity providers refuse.
- **`SameSite=Strict`.** After the identity provider redirects back (a cross-site navigation),
  browsers don't send a Strict cookie on the redirects that follow. The user looks signed out
  until they reload.

## Shape of the design

- **Identity providers are set up per instance,** by an admin on a new **Settings › Sign-in**
  page. A mapping can target a project role or an environment's User Group, so one provider
  serves every project.
- **The Studio's cookie stays Gears' own session.** An identity provider's tokens only prove who
  someone is at sign-in. Gears doesn't keep or forward their access tokens. It keeps only what
  logout needs (the session id `sid`, and the ID token, protected, for `id_token_hint`).
- **A user's identity at a provider is (provider, issuer, subject)**, never an email. Email is a
  profile field that the provider updates at each sign-in.
- **Sessions are kept on the server** (`ITicketStore`), so a session can be ended from outside:
  by back-channel logout, an admin, or "sign out everywhere".
- **Password sign-in never goes away.** Break-glass accounts can always use it. The admin decides
  whether anyone else can.

### New and changed records

| Record | Table | Holds |
|---|---|---|
| `IdentityProvider` (new) | `gears_identity_providers` | Name, slug (for `/api/auth/sso/{slug}/…`), kind (`Oidc`, `GitHub`, `Saml`), enabled, the kind's settings as JSON (the secret through the existing `ISecretProtector`), JIT mode, allowed email domains or tenants, link-by-verified-email, sign-out-at-provider, required `amr` values |
| `UserLogin` (changed) | `gears_user_logins` | Gains `Issuer`. `Provider` becomes the `IdentityProvider`'s id (not its slug, which can change) |
| `GearsUser` (changed) | `gears_users` | Gains `BreakGlass`, `CreatedBy` (null for local, or the provider's id for a JIT user) and `LastSignIn` |
| `GearsSession` (new) | `gears_sessions` | User, method, provider, the provider's `sid` and subject, the protected ID token, created, last seen, absolute expiry, IP, user agent, revoked |
| `SignInEvent` (new) | `gears_sign_in_events` | Time, user (if known), email tried, method, provider, success or the failure reason, IP, user agent |
| `GroupMapping` (new) | `gears_group_mappings` | Provider, the group's value in the claim (an id where the provider has one), and a target: instance admin, a project role, or a User Group |
| `ProjectMember`, `GearsGroupMember` (changed) | | Gain `Source`: null when made by hand, or the provider's id when a mapping made it |

## Phases

### AU1: Break-glass and sign-in basics

Makes password sign-in work on every instance, and gets the server ready for SSO.

- **Setup always makes a password.** The Ternary path's Activate step only activates the
  license. A last step, for both paths, asks for the first admin's email, name and password.
  That admin is marked `BreakGlass`. (Done 2026-12-18, without the `BreakGlass` mark yet.)
- **Remove "Sign in with Ternary"** (done 2026-12-18): `TernarySignIn`, `/api/auth/ternary/*`, the button and
  `DeviceSignIn` on `LoginView.vue`. The device flow stays for activation only. The CLI's
  `gears login` is unaffected, since it uses access tokens.
- **Existing instances** (done 2026-12-18): when no enabled admin has a password, the server
  logs a one-time link, as for setup, to `/recover?code=…`, where an admin sets one.
- **Recovery:** a server-side reset for a lost break-glass password. `gears-server reset-admin
  <email>` (run on the server, so whoever can run it already controls the instance) sets a
  temporary password that must be changed.
- **Rate limits:** ASP.NET Core's rate limiter on `/api/auth/login` and the setup and recovery
  POSTs (per address), and a short lockout after repeated failures (per email *and* address, so
  nobody elsewhere can lock a break-glass admin out). A locked-out attempt is told only "try again
  later".
- **Behind a proxy:** a `Gears:PublicUrl` setting and `UseForwardedHeaders` with configured
  known proxies. When the public URL is HTTPS, the cookie is `SecurePolicy.Always`, and HSTS is on.
- **The cookie becomes `SameSite=Lax`.** Lax still keeps the cookie off cross-site POSTs, and
  the API takes JSON only, so this doesn't open a cross-site request forgery (CSRF) hole.
- **Absolute timeout:** the cookie records when the user signed in, and `OnValidatePrincipal`
  rejects it after the absolute limit. 8 hours idle and 7 days absolute to start, as server
  settings (`Gears:SignIn`) until the Settings › Sign-in page comes in AU3.
- **Sign-in audit:** every attempt is a `SignInEvent`. The Users page gets a Sign-ins card.
- **Break-glass rules:**
  - at least one enabled break-glass admin always exists (beside today's "at least one enabled
    admin");
  - a break-glass account can't be linked to an identity provider, or changed by a mapping.

**Exit:**
- A fresh Dev-mode setup ends with an admin who signs in with a password.
- An instance set up the old way logs the recovery link, and the admin sets a password with it.
- Behind a TLS-terminating proxy in Docker, the cookie is Secure and sign-in works.
- The tenth wrong password in a row is refused for a while, even if the right one follows.

### AU2: Sessions on the server

Needed before back-channel logout can work.

- An `ITicketStore` keeps the authentication ticket in `gears_sessions`, and the cookie carries
  only its id. Idle and absolute limits are checked against the stored session.
- **Account › Sessions:** your signed-in sessions, with "sign out" for each and "sign out
  other sessions". Changing your password ends your other sessions.
- **Users page:** an admin ends a user's sessions. Disabling a user ends them too.
- Expired sessions are cleaned up by the server's existing background work.

**Exit:** a session ended from the Users page is signed out on its next request. Sessions survive a
restart.

### AU3: OpenID Connect

- **Providers:** the Settings › Sign-in page adds, tests and turns off providers. An OIDC
  provider is set up from its issuer (discovery), a client id and secret, scopes, and the claim
  names for email, name and groups. The page shows the redirect URI to register:
  `{PublicUrl}/api/auth/sso/{slug}/callback`.
- **Dynamic schemes:** each enabled provider is an authentication scheme, added and removed at
  runtime through `IAuthenticationSchemeProvider`. Its options come from the record through
  `IConfigureNamedOptions`, and the options cache is cleared when the record changes.
- **The flow:** authorization code with PKCE, a confidential client, `response_mode=form_post`.
  ASP.NET's `OpenIdConnectHandler` checks the ID token's signature against the provider's keys
  (which it refreshes), and its issuer, audience, `azp`, expiry, nonce and state. On top of that:
  - `RequireHttpsMetadata` is always on, except in Development;
  - only asymmetric algorithms are accepted (RS256, PS256, ES256), never `none`;
  - the clock skew is 2 minutes;
  - the handler's correlation and nonce cookies are `SameSite=None; Secure`.
- **Matching the user:** by (provider, issuer, `sub`). With Entra (AU7), by `tid` and `oid`.
- **Signing in someone with no link:**
  - **Link by verified email** (a per-provider setting, off by default): only when the token's
    `email_verified` is true and the email's domain is in the provider's allowed domains.
  - **JIT** (a per-provider setting): creates the user from the claims, within the license's
    viewer cap. With no free room, the sign-in is refused with a message that names the license.
  - Otherwise the sign-in is refused: "No Gears user is linked to this account. Ask an admin."
- **Linking while signed in:** Account › Sign-in methods lists the user's links and links another
  provider. This is the safe way to link an existing password user.
- **Allowed domains and tenants:** required before JIT can be turned on for a provider where
  anyone can have an account (Google, GitHub, multi-tenant Entra).
- **Email is still unique.** If an identity provider's email belongs to another Gears user, the
  sign-in is refused, and the event says why. A provider must send an email (AU7 covers GitHub).
- **Requiring MFA:** an optional per-provider list of `amr` values (or an `acr_values` request).
  A token without one is refused.
- **Sign-in page:** one button per enabled provider. The password form sits behind "Sign in with
  a password" when password sign-in is limited to break-glass accounts (an instance setting).
- **Editions:** an `EditionFeatures.For(edition)` beside `EditionLimits`, checked in Gears, so
  the license's contract doesn't change. Which editions get which feature is decision 1.
- **Tests:**
  - a fake identity provider in the test host: a discovery document, keys, and an authorize and
    token endpoint that issues tokens a test can corrupt;
  - one test each for: a bad signature, another issuer, another audience, an expired token, a
    nonce mismatch, a replayed state, `alg: none`, an HS256 token signed with the public key,
    and a missing `email_verified` when linking by email.

**Exit:** with Pocket ID, a user signs in and is created by JIT, an existing user links from the
Account page, and every failure test is refused with a `SignInEvent` that names the reason.

### AU4: Group and role mapping

- **Settings › Sign-in › a provider › Mappings:** rows mapping a group value to:
  - instance admin;
  - a role on a project;
  - a User Group in a project's environment.
- **Group ids, not names,** where the provider has ids (Entra's object ids, for example). Pocket
  ID and FusionAuth send names, so matching is exact and case-sensitive.
- **Sync at each sign-in:**
  - the mappings that match are applied;
  - memberships whose `Source` is this provider and that no longer match are removed;
  - memberships made by hand are never touched.
- **Seats:** a mapping that would give a builder or editor seat with none left is skipped and
  logged. The user still signs in, with what fits.
- **Admin by mapping** is allowed. Today's "at least one enabled admin" check, and AU1's
  break-glass rule, still apply.
- **No match:** with JIT on, whether someone who matches no mapping gets in is a per-provider
  setting. *Recommended default:* refused.
- **Users page:** shows each membership's source.

**Exit:** with Pocket ID groups:
- a user mapped to a project's Builder role and a User Group signs in, and has both;
- removed from the group at Pocket ID, they lose both at their next sign-in;
- a role given by hand stays.

### AU5: Logout

- **Signing out of Gears** ends the Gears session. With the provider's "sign out at provider"
  setting, it then goes to the provider's `end_session_endpoint` with `id_token_hint` and
  `post_logout_redirect_uri`. *Recommended default:* off for Google and GitHub, on for an
  organization's own identity provider.
- **Back-channel logout** (OpenID Connect Back-Channel Logout 1.0): `POST
  /api/auth/sso/{slug}/backchannel`.
  - The logout token is checked like an ID token: signature, issuer, audience, `iat`, the
    `events` claim, and no `nonce`.
  - Its `jti` goes in a replay cache.
  - The sessions with its `sid`, or its `sub` when there's no `sid`, are ended.
- **Front-channel logout:** `GET /api/auth/sso/{slug}/frontchannel?iss=…&sid=…` ends the matching
  session. It's best effort, because the identity provider loads it in an iframe, and browsers
  that block third-party cookies often won't send the cookie. Back-channel is the one to rely on.
- Which of these Pocket ID, FusionAuth, Google, GitHub and Entra support is checked at the start of
  the phase. Each provider's page says which logouts it offers.

**Exit:** signing out at Pocket ID ends the Gears session through back-channel logout. Signing
out of Gears with "sign out at provider" on ends the Pocket ID session.

### AU6: SAML 2.0

- **A SAML library,** chosen at the start of the phase after a licence check (ITfoxtec.Identity.Saml2
  or Sustainsys.Saml2). Its notice goes in `THIRD-PARTY-NOTICES.md`. *Chosen 2026-12-18:
  ITfoxtec.Identity.Saml2 (see the log).*
- **Setup:**
  - the identity provider is set up from its metadata URL or XML;
  - Gears publishes service-provider metadata at `/api/auth/sso/{slug}/metadata`;
  - the assertion consumer service URL is `/api/auth/sso/{slug}/acs`.
- **Checks:**
  - the response or assertion must be signed, and unsigned assertions are refused;
  - signature wrapping is guarded against by the library and by a test;
  - audience restriction, recipient and destination are checked;
  - `NotBefore` and `NotOnOrAfter` are checked;
  - `InResponseTo` must match a request Gears sent (IdP-initiated sign-in is off by default);
  - assertion ids go in a replay cache;
  - encrypted assertions are accepted when the provider sends them.
- **Identity:** a persistent `NameID` (or a configured attribute), never the email format.
  FusionAuth is set to send the user's id.
- **Attributes:** the attribute names for email, name and groups are set per provider. Mapping
  and JIT reuse AU3 and AU4.
- **Single Logout:** SP-initiated is supported, IdP-initiated is best effort, and both are
  off by default.
- **Cookies:** the request-tracking cookie is `SameSite=None; Secure`, since the assertion comes
  back as a cross-site POST.

**Exit:** with FusionAuth, a user signs in by SAML, is created by JIT, and gets mapped groups.
Unsigned, expired, replayed and wrong-audience assertions are refused.

### AU7: More providers (the second round)

- **Google:** OIDC, but its tokens carry no groups.
  - The `hd` claim (Workspace domain) feeds the allowed domains.
  - Groups would need the Cloud Identity API. *Recommended:* none at first; mappings on Google
    are by domain only.
- **GitHub:** not OpenID Connect. A `GitHub` kind uses OAuth 2 sign-in.
  - The identity is the numeric user id from `/user`, never the login, which users can change.
  - The email is the primary verified one from `/user/emails`.
  - Organizations and teams come from the API, as mapping values (`org`, `org/team`).
  - GitHub Enterprise Server gets a base-URL setting.
- **Microsoft Entra ID:** OIDC.
  - The identity is `tid` and `oid`.
  - A multi-tenant provider (`organizations` or `common`) has an issuer with `{tenantid}` in it,
    so its issuer check fills the tenant in and then checks it against the allowed tenants.
  - Past 200 groups, Entra leaves out the groups claim and sends a pointer to Graph instead.
    Gears reads the groups from Graph then, or the provider is set to send only groups assigned
    to the application.

**Exit:** each provider signs a user in and maps their groups (Google by domain). GitHub's
renamed login still finds the same user.

### AU8: The CLI with SSO

- **`gears login` opens the browser** at `/cli/authorize` with a loopback redirect and PKCE.
  The user signs in by any method, and Gears issues a personal access token for the CLI. For a
  machine with no browser, there's a device code. Pasting a token still works.
- **Tokens for SSO users** get a maximum lifetime (an instance setting, 90 days to start), so
  someone removed at the identity provider loses CLI access in time, even before SCIM (AU9).

**Exit:** a Pocket ID user runs `gears login`, signs in in the browser, and the CLI works.

### AU9: SCIM provisioning

- A SCIM 2.0 server at `/scim/v2` (`Users` and `Groups`), with a bearer token per provider.
  It's the only reliable way to remove a user who was deleted at the identity provider.
  - Creating and updating users works like JIT.
  - Deactivating a user disables them and ends their sessions and tokens.
  - Groups go through AU4's mappings.
- Which providers can send SCIM (checked 2026-12-19):
  - Entra can, with PATCH and filters.
  - Pocket ID can (its client's SCIM tab). It uses GET, POST, PUT and DELETE, never PATCH or
    filters. It matches users by its own user id (`externalId`), and deletes app accounts it
    doesn't know. It syncs hourly and after changes.
  - FusionAuth only receives SCIM, so it can't provision Gears.
- Decided the same day (decision 11).

### AU10: A second factor for passwords

- **TOTP for password accounts,** since break-glass accounts don't go through an identity
  provider: enrol from Account, with recovery codes. An instance setting can require it for
  break-glass accounts (decision 9).
- Passkeys could come after TOTP.
- SSO users' MFA stays with the identity provider, as the brief says. AU3's `amr` check lets an
  admin require it.

### AU11: App sign-in for people who aren't project members (issue #6)

- Today only users with a project role can open an app, and a role (even Viewer) also opens the
  project in the Studio: its models, repository, pipelines and AI. AU12's group roles let a
  provider's mapping give that role without anyone adding people by hand.
- Decided 2026-12-19 (decision 12), built in three steps:
  1. **App grants.** A project's Owners give users or server groups one environment's app.
     - Granted people count as Viewers inside that app only: its pages, their data, the Files
       page and the app's API. The Studio's project endpoints still need a project role.
     - They take no seat. An Apps page lists the apps someone can open; app-only people land
       there, and the Studio's menus are hidden from them.
  2. **Pages open to everyone signed in.** A page's access in the App Builder's menu settings
     can be "anyone signed in to Gears", view only. Such a person reaches only those pages and
     what they show; they aren't listed on the Apps page, so the page's address is shared.
  3. **Submitting without edit rights.** A form can let people who only view submit it (new
     records, with its file inputs' uploads), and Record files can let them add files. The
     server checks the component, the page and the fields on each call.
- Later, not in AU11: pages anyone can open without signing in.

### AU12: Groups on the server

Asked for by the user on 2026-12-19, after trying AU4. Today User Groups belong to one
environment of one project, and a provider's mappings reach into projects from Settings ›
Sign-in. That split is confusing. Users and groups are managed on the server, in the admin
section, and projects only map them. Decided the same day (decision 10).

- **Server groups (`GearsGroup` without a project).** Name and description, unique on the server.
  - Members are users. Each membership has a `Source`: given by hand, or by a provider (as AU4's
    memberships have).
  - Managed in Administration › Users, on a **Groups** tab next to the users. The user's page
    shows their groups.
  - SCIM (AU9) later pushes members into the same groups.
- **Environments map group names.**
  - Pages, model access and file grants keep naming groups as text in the project's repo
    (`Finance`). That is unchanged, and so is what the app is told about a caller's groups.
  - Each environment maps a name to one or more server groups. Development's `Finance` can be
    "Finance testers", while Production's is "Finance".
  - A name with no mapping uses the server group of the same name, if there is one.
  - Set on the environment's Groups panel, which replaces today's per-environment groups. Names
    the repo uses but nothing maps are flagged there.
- **Projects give groups roles.**
  - A project's Members page adds users or server groups, each with a role (Viewer, Editor,
    Developer or Owner). A user's role is the highest of their own and their groups' roles.
  - The list shows where each role comes from ("via Finance").
  - Removing a group takes away only what it gave.
- **Provider mappings get simpler.**
  - Settings › Sign-in maps a provider's group to a server group or to instance admin, nothing
    else. It offers "create a server group for it".
  - At each sign-in, the provider's memberships of server groups follow its groups, as AU4's
    did. Memberships given by hand stay.
  - The ProjectRole and UserGroup targets go. Through groups, a provider group still reaches a
    project role (provider → server group → project role).
  - Just-in-time rules stay. "Only people in a mapped group" means: in a group that has a
    mapping.
- **Migration (automatic, on start):**
  - Each per-environment group becomes a server group with its members, named as it was. When
    names clash it takes a suffix ("Finance (Shop, Production)"). Its environment maps its name
    to it.
  - Each ProjectRole mapping becomes a server group ("{provider}: {group}"), which gets the role
    on the project. Each UserGroup mapping points to its converted group.
  - Memberships a provider gave keep their `Source`.
- **Export and import:** a project carries its environments' group names, never members. Import
  maps them to server groups of the same name, and lists those it couldn't map.
- **Tests:**
  - server groups and their sources;
  - mapping names per environment, and the same-name default;
  - roles through groups (highest wins, removal takes only its part);
  - provider sync into server groups;
  - the migration, from a database with today's groups and mappings;
  - export and import by name;
  - page, model and file access unchanged through the mapping.

**Order:**
- AU1 first, since it's what's broken.
- AU2 before AU5.
- AU3 before AU4, AU6, AU7 and AU8. AU4 and AU5 are independent of each other.
- AU6 (SAML) after AU4, so it reuses the mappings.
- AU12 (asked for and built 2026-12-19), before AU9 (SCIM fills server groups) and AU11 (apps for
  non-members reuse the groups).
- AU9, AU10 and AU11 built 2026-12-19.

## Decisions to make

1. **Which editions get what?** *Decided by the user, 2026-12-18:*
   - OIDC (with Google, GitHub and Entra) in **every edition**, Community included;
   - SAML in **Department and Enterprise**;
   - password sign-in and break-glass accounts in every edition.
   - SCIM in **Department and Enterprise**, with SAML (decided 2026-12-19, decision 11).
2. ~~Is "basic sign-in doesn't work" the passwordless admin?~~ No. It was the temporary-password
   loop, fixed 2026-12-18 (see "What there is today").
3. **Remove "Sign in with Ternary" completely?** *Decided by the user, 2026-12-18: yes.* Done the
   same day (see the log). The roadmap's "link a Ternary account by email" goes with it.
4. **Where do providers live?** *Recommended: per instance,* with mappings that reach
   projects and environments. Per-environment providers would be more flexible, but would make
   the Studio's own sign-in ambiguous.
5. **Password sign-in once SSO is on:** *Recommended:* an instance setting, "only break-glass
   accounts", off by default. *Built that way in AU3 (2026-12-18), so it's easy to change if the
   user decides otherwise.*
6. **Group sync:** *Recommended:* the identity provider decides only the memberships it made
   (`Source`), and memberships made by hand stay. *Built that way in AU4 (2026-12-18).*
7. **JIT users who match no mapping:** *Recommended: refused by default,* with a per-provider
   setting to let them in with no projects. *Built that way in AU4 (2026-12-18):* the refusal
   applies once the provider has mappings, and to the people it created.
8. **Starting timeouts:** *Recommended:* 8 hours idle and 7 days absolute, as instance
   settings; 90 days for SSO users' tokens.
9. **TOTP for break-glass accounts (AU10):** *Decided by the user, 2026-12-19, all as
   recommended:*
   - optional for anyone with a password, in every edition, turned on from Account;
   - an instance setting, off by default, requires it for break-glass admins;
   - a break-glass admin it's required of who hasn't set it up does so at the next password
     sign-in, before anything else (as with a temporary password).
10. **Groups on the server (AU12).** *Decided by the user, 2026-12-19, all as recommended:*
    - environments map group names to server groups, with the same name as the default;
    - provider groups reach server groups only through explicit mappings, with "create a server
      group for it";
    - server groups can be given project roles, replacing the provider → project role mappings;
    - today's per-environment groups and mappings are converted automatically.
11. **SCIM (AU9).** *Decided by the user, 2026-12-19, all as recommended:*
    - Department and Enterprise only, like SAML;
    - SCIM groups count only through the provider's group mappings, matched by name or id, as
      at sign-in;
    - a user the provider deletes is disabled and unlinked: signed out, tokens revoked, the
      provider's memberships removed; their history and what they own stay;
    - SCIM creates users before their first sign-in, linked to the provider by its id, whether
      or not just-in-time is on.
12. **App-only people (AU11).** *Decided by the user, 2026-12-19:*
    - **Grants:** a project gives users or server groups access to one environment's app (for
      example Production only). It reaches that app and nothing of the project in the Studio.
    - **Rights:** they view data, and take no seat. They can submit a form or upload a document
      only where a builder allows it, on that form or file component.
    - **Everyone signed in:** a page can be opened by anyone signed in to Gears, view only. It's
      off by default and turned on per page, for a shared dashboard, a landing page or a
      contact form.
    - **Later, not in AU11:** pages anyone can open without signing in. Which components such
      a page may hold needs its own planning.
    - **Landing:** app-only people land on an Apps page listing the apps they can open; the
      Studio's project pages and builder menus are hidden from them.

## Testing

- **Automated:** the fake identity provider (AU3) and a fake SAML identity provider (AU6) in
  `Ternary.Gears.Server.Tests`, with the failure tests listed in each phase.
- **First round, by hand:** Pocket ID (OIDC) and FusionAuth (SAML), against the Docker image
  behind a TLS proxy. Real secrets go through environment variables, as the connectors'
  real-account tests do (for example `GEARS_SSO_POCKETID`).
- **Second round:** Google, GitHub and Microsoft Entra ID (AU7).

## Tracker

| # | Phase | State |
|---|---|---|
| AU1 | Break-glass and sign-in basics | done, 2026-12-18 (see the log). Not yet tried behind a real proxy |
| AU2 | Sessions on the server | done, 2026-12-18 (see the log). A real restart not tried by hand |
| AU3 | OpenID Connect | built, 2026-12-18 (see the log). The exit check with Pocket ID by hand is still to do |
| AU4 | Group and role mapping | built, 2026-12-18 (see the log). The exit check with Pocket ID groups by hand is still to do |
| AU5 | Logout | built, 2026-12-18 (see the log). The exit check with Pocket ID by hand is still to do |
| AU6 | SAML 2.0 | built, 2026-12-18 (see the log). The exit check with FusionAuth by hand is still to do |
| AU7 | More providers | built, 2026-12-18 (see the log). The checks with Google, GitHub and Entra by hand are still to do |
| AU8 | The CLI with SSO | built, 2026-12-19 (see the log). The exit check with a Pocket ID user by hand is still to do |
| AU9 | SCIM provisioning | built, 2026-12-19 (see the log). Trying it with Pocket ID and Entra by hand is still to do |
| AU10 | A second factor for passwords | built, 2026-12-19 (see the log). Trying it with an authenticator app by hand is still to do |
| AU11 | App sign-in for non-members | built, 2026-12-19 (see the log). Trying it in the Studio by hand is still to do |
| AU12 | Groups on the server | built, 2026-12-19 (see the log). Trying it in the Studio by hand is still to do |

## Log

- 2026-12-18: Plan written from the user's brief and the current code, on the
  `feature/authentication` branch. Decisions 1–9 are open.
- 2026-12-18: The user's report (a new user's temporary password gives "Change your temporary
  password first" on the sign-in page, with no Change password screen) traced to
  `PasswordChangeGate` and the router's license load, and fixed. Decision 2 answered by it.
- 2026-12-18: Decisions 1 (OIDC in every edition, SAML in Department and Enterprise) and 3
  (remove Ternary sign-in) decided by the user. **AU1, first part, done:**
  - **Removed:** `TernarySignIn`, `/api/auth/ternary/*`, and the button on the sign-in page.
    Existing `ternary` links stay in `gears_user_logins` but `LoginsOf` leaves them out.
  - **Setup:** the wizard has three steps: Instance, Admin (email, name, password), Activate.
    `/api/setup/activate` takes the admin's details and hashes the password at once
    (`UserService.HashNewPassword`). The Ternary account only activates, and the first admin
    isn't linked to it.
  - **Recovery:** while no enabled admin has a password, the server logs
    `/recover?code=…` (`SetupService.RecoveryCode`). `/api/setup/recover` sets an enabled
    admin's password and signs them in. `GET /api/setup` says `recovery`, and the sign-in page
    then points to the log.
  - **New users** in the Studio need a temporary password. The API still allows none, for SSO
    users later.
  - **Tests:** `Recovery_SetsAnAdminPassword_OnlyWhileNoAdminHasOne`,
    `Recovery_SignsInAnAdminWhoHadNoPassword` and
    `TernaryAccounts_OnlyActivate_AndTheAdminSignsInWithThePassword`.
- 2026-12-18: **AU1 done.**
  - **Break-glass:** `GearsUser.BreakGlass`.
    - The first admin is one, and the recovery link and `reset-admin` make one.
    - `UserService.Update` keeps one enabled. A break-glass user must be an admin with a
      password and no identity-provider link, and `Link` refuses one.
    - On start, `EnsureBreakGlass` marks every enabled admin with a password on an instance that
      has none (instances from before).
    - The Users page shows the mark, with "Make break-glass" and "Take break-glass off".
  - **`reset-admin <email>`:** a command of the server (`Program.cs`, `GearsServer.ResetAdmin`).
    It prints a temporary password, enables the admin, and makes them break-glass. Sessions
    already signed in stay until AU2.
  - **Lockout:** `SignInThrottle`, in memory: 10 failures in a row for one email from one
    address lock it out there for 15 minutes, even for the right password. Unknown emails count
    the same way.
  - **Rate limit:** the `sign-in` policy, 30 requests a minute an address, on `/api/auth/login`
    and the setup and recovery POSTs (not `GET /api/setup`). It answers 429 `busy`.
  - **Proxy:**
    - `Gears:TrustedProxies` (addresses or networks) feeds `UseForwardedHeaders`.
    - An HTTPS `Gears:PublicUrl` makes every request HTTPS, the cookie always Secure, and turns
      on HSTS.
    - The setup and recovery links use `PublicUrl`.
  - **Cookie:** `SameSite=Lax`. The idle timeout is `Gears:SignIn:IdleTimeout`.
    `OnValidatePrincipal` ends a session at `AbsoluteTimeout`, from the `gears:signed-in`
    claim. Cookies from before the claim end at once, so everyone signs in again once.
  - **Sign-in log:** `SignInEvent` (`gears_sign_in_events`) and `SignInLog`.
    - Logged: password sign-ins with why they failed, setup, recovery, `reset-admin` and
      sign-outs.
    - Kept 90 days, and pruned daily.
    - `GET /api/users/sign-ins[?user=]` (admins), and a Sign-ins card on the Users page.
    - `GearsUser.LastSignIn` shows in the Users list.
  - **Docs:** the README's Sign-in section, and commented `Gears__PublicUrl` and
    `Gears__TrustedProxies__0` in `docker-compose.yaml`.
  - **Tests:** `SignInTests` (lockout, rate limit, the cookie behind an HTTPS public URL, the
    absolute timeout, `reset-admin`, the log), and break-glass, migration, reset, outcome and log
    tests in `GearsServiceTests`.
  - **Not done:** trying it behind a real TLS proxy in Docker, which was one of the exit checks.
    The forwarded-headers path isn't covered by a test, because the test server has no client
    address.
- 2026-12-18: **AU2 done.**
  - **Ticket store:** `GearsTicketStore` (`ITicketStore`) keeps each ticket in `gears_sessions`
    (`GearsSession`), protected with Data Protection. The cookie carries only the session id.
    - The stored ticket names its session (`gears:session` claim), so a request knows which
      session it belongs to (`HttpContext.CurrentSessionId`).
    - A session ends after `IdleTimeout` without a request, and at its absolute expiry. "Last
      seen" is written at most once a minute, and a write that conflicts is ignored (renewals
      try twice).
    - A ticket that can't be read (the Data Protection keys changed) counts as ended.
  - **A new session at every sign-in:** `FreshSessionOnSignIn`. Left alone, ASP.NET writes a
    sign-in from a browser that has a session into that session, under its old id. That's session
    fixation, and a different user would take over the old row. So on the sign-in endpoints the
    session cookie is hidden from the request, and the old session is ended once the sign-in
    succeeds.
  - **`SessionService`** (Core): list, end one, end all (optionally keeping one), and prune.
    - Disabling a user, an admin's password reset and `reset-admin` end all of the user's
      sessions.
    - Changing your own password ends your other sessions.
    - `SignInCleanupService` (renamed from `SignInLogCleanupService`) prunes ended sessions and
      old events hourly.
  - **API:**
    - your own sessions: `GET /api/auth/sessions`, `DELETE /api/auth/sessions/{id}` (ending
      the current one signs the browser out), `POST /api/auth/sessions/end-others`;
    - admins: `GET` and `DELETE /api/users/{id}/sessions`.
    - Ending sessions is logged as `SessionsEnded`.
  - **Studio:**
    - Account has a Sessions panel: the browser, sign-in time, last active, the address, "End",
      and "Sign out other sessions".
    - Users has "Sign out everywhere".
  - **Tests:** `SessionTests` cover ending from another browser, deleting the row on the server, a
    new session at every sign-in, ending the current session and the others, admins and
    disabling, password changes and resets, and the idle timeout and pruning. Plus
    `Sessions_EndOnlyTheirUsers_AndDisablingOrAResetEndsThemAll` in Core.
  - **Restarts:** sessions survive a restart by design: the row is in the database and the keys
    are on disk. The test harness can't restart onto the same database, so that's covered only by
    deleting the row on the server, which signs the browser out.
- 2026-12-18: **AU3 built.** Not yet tried with Pocket ID by hand (the exit check).
  - **Records:**
    - `IdentityProvider` (`gears_identity_providers`). The OIDC settings are columns, not the
      JSON the plan had: there's one kind so far, and `EnsureCreated` adds columns for SAML later.
    - `UserLogin.Issuer`. `UserLogin.Provider` is now the provider's id.
    - `GearsUser.CreatedBy` (just-in-time users).
    - `GearsSession.Provider`, `ProviderSubject` and `ProviderSessionId` (`sid`), for AU5.
    - `SignInEvent.Provider` and `Detail`.
    - `GearsInstance.PasswordsForBreakGlassOnly`.
    - New `SignInOutcome` values, added at the end of the enum.
  - **Core:**
    - `IdentityProviderService` checks the settings, protects the secret, and raises `Changed`.
      It rejects an `http://` issuer outside Development, and linking by email without allowed
      domains. JIT at Google or multi-tenant Entra needs allowed domains too.
    - `ExternalSignIn` matches by (provider, issuer, subject). Then, in order:
      - linking by verified email;
      - just-in-time creation, within the viewer cap (`UserService.CreateFromProvider`);
      - otherwise refused.
    - At each sign-in the provider's email and name update the profile. An email that another
      user has refuses the sign-in.
    - `EditionFeatures.For(edition)`: OIDC in every edition, SAML in Department and
      Enterprise.
  - **Server:**
    - `IdentityProviderSchemes` adds and removes one `OpenIdConnectHandler` scheme per enabled
      provider, named `idp-{id}`, at runtime.
    - `ConfigureIdentityProvider` sets the options:
      - the code flow with PKCE, as a confidential client;
      - `form_post`, falling back to the query when discovery doesn't list it;
      - `RequireHttpsMetadata` except in Development (or `AllowHttpIdentityProviders`);
      - RS, PS and ES algorithms only, a clock skew of 2 minutes, and no tokens kept.
    - `IdentityProviderEvents`:
      - the redirect URI from `PublicUrl`, and `acr_values`;
      - a replay check on `state` (`SsoStateCache`);
      - `TicketReceived` runs `ExternalSignIn` and signs in with `GearsAuth.SignInAsync`, or
        links;
      - every refusal and failed check is logged with its reason (`Signature:`, `Issuer:`,
        `Audience:`, `Lifetime:`, `Nonce:`, `State:`).
    - **Found while testing:** in the code flow, ASP.NET's handler accepts an *unsigned* ID token
      (`alg: none`) from the token endpoint. It turns `RequireSignedTokens` off there, because
      OpenID Connect lets TLS stand in for the signature. The brief says always verify the
      signature, so `TokenValidated` refuses a token without one. A wrong signature was always
      refused.
    - **Linking:** `POST /api/auth/sso/{slug}/link` returns a start address with a token,
      protected and good for 5 minutes. The start refuses it unless the browser is signed in as
      the same user, so another site can't link its account to someone else.
    - **Callbacks:** `FreshSessionOnSignIn` hides the cookie on the callbacks too. It now ends the
      old session when the request signed someone in (`GearsAuth.SignedInItem`), so a link
      callback keeps the session.
    - **API:**
      - for anyone: `GET /api/auth/providers`, and `GET /api/auth/sso/{slug}/start?next=`;
      - for you: `GET /api/auth/logins` and `DELETE /api/auth/logins/{providerId}`;
      - for admins: `GET`, `POST`, `PUT` and `DELETE /api/identity-providers`, and
        `POST /api/identity-providers/discover`;
      - `GET` and `PUT /api/sign-in-settings`.
    - A password sign-in by a user who isn't break-glass is refused (403) while passwords are for
      break-glass admins only.
  - **Studio:**
    - The sign-in page has a button per provider, and the reason when one was refused. The
      password form waits behind "Sign in with a password" when passwords are for break-glass
      admins only.
    - Account › Sign-in methods links and unlinks providers.
    - Administration › Sign-in: the providers, with a discovery check and the redirect URI to
      copy, and the password setting.
    - The Users page's sign-in log shows the provider and the reason; sessions show the
      provider.
  - **Tests:**
    - `SsoTests` run against `FakeIdentityProvider`, a real OIDC provider on a loopback port that
      checks the client secret and PKCE:
      - JIT, and the profile updating;
      - not linked, and an email that's taken;
      - every failed check: another key, `alg: none`, HS256 keyed with the public key, the
        issuer, audience, expiry, nonce, and a replayed state;
      - linking and unlinking, linking by email, a required `amr`;
      - the settings and passwords for break-glass admins only.
    - `ExternalSignInTests` in Core.
  - **Decided along the way:**
    - The allowed domains apply only to creating users and linking by email. A user linked by
      hand gets in from any domain.
    - With allowed domains, JIT needs `email_verified`. Without them (an organization's own
      provider), it doesn't.
    - Removing a provider removes its links. Turning it off keeps them.
- 2026-12-18: **AU4 built.** Not yet tried with Pocket ID groups by hand (the exit check).
  - **Records:**
    - `GroupMapping` (`gears_group_mappings`): a provider, a group value, and a target. The
      target is instance admin, a role on a project, or a User Group.
    - `ProjectMember.Source` and `GearsGroupMember.Source`.
    - `GearsUser.AdminSource`, so a mapping can take away the admin flag it gave.
    - `IdentityProvider.AllowUnmapped`, and the `NoMapping` outcome.
  - **`GroupMappingService.Apply`** runs at each sign-in through a provider, after the user is
    matched:
    - Groups are matched exactly, case and all.
    - A project gets the highest role mapped. A User Group mapping makes the user at least a
      Viewer on its project, because only members can be in a project's groups.
    - What the provider gave (`Source` is its id) and no longer matches is removed. Leaving a
      project removes the user from its groups.
    - Memberships and admin rights given by hand are never touched. Changing a provider's
      membership by hand (`SetMember`, `AddMember`, `Update` of the admin flag) clears its
      `Source`, so it's the hand's from then on.
    - A role the license has no seat for is skipped. A new member then gets Viewer, which takes no
      seat, so User Group mappings still work. A project's last Owner and the last enabled admin
      stay.
    - What changed and what was skipped go in the sign-in event's detail.
  - **Who gets in (decision 7):** once a provider has mappings, it creates only people in a
    mapped group. Someone it created who now matches nothing loses what it gave, and is then
    refused (`NoMapping`). People linked by hand or by email always get in. `AllowUnmapped`
    lets everyone in.
  - **Clean-up:**
    - Deleting a project or a User Group deletes the mappings to it.
    - Deleting a provider deletes its mappings, and keeps what they gave as if given by hand
      (`Forget`), so nobody loses access by surprise.
  - **API:** `GET`, `POST` and `DELETE /api/identity-providers/{id}/mappings[/{mappingId}]`.
    - `MemberDto.Source` and `UserDto.AdminSource` name the provider.
    - The provider's DTO counts its mappings.
  - **Studio:**
    - The provider's edit card has a Group mappings table and the "let in people whose groups
      match no mapping" switch.
    - Project › Members marks a provider's memberships ("From Pocket ID"), and Users marks an
      admin by mapping.
    - **Where the plan differed:** it put the membership sources on the Users page. They're on
      each project's Members list instead, where memberships are shown and changed.
  - **Tests (`SsoMappingTests`):**
    - roles, User Groups and admin given and taken away;
    - a hand-given role stays, and a provider's membership changed by hand stays;
    - exact matching;
    - an unmapped person refused, then let in with `AllowUnmapped`;
    - a seat skipped, the user signing in as a Viewer in the User Group;
    - the mapping API, and clean-up when a group or the provider goes.
  - **Not done:**
    - Groups as Entra object ids with its overage claim (AU7).
    - Linking from the Account page applies no mappings until the next sign-in.
- 2026-12-18: **AU5 built.** Not yet tried with Pocket ID by hand (the exit check).
  - **Signing out at the provider:** `IdentityProvider.SignOutAtProvider`.
    - When it's on, `POST /api/auth/logout` still ends Gears' session, then answers with the
      provider's `end_session_endpoint`, carrying `id_token_hint`, `client_id`, and
      `post_logout_redirect_uri` (`{public address}/login`). The Studio goes there.
    - When it's off, or the provider has no sign-out page or can't be reached, the answer is 204
      as before.
    - The setting is on for a provider added in the Studio, and off for existing providers and
      through the API, so turning it on is a choice. AU7's Google and GitHub presets will turn it
      off.
  - **The ID token for the hint:**
    - It's kept on the session (`GearsSession.ProviderIdToken`), protected with its own Data
      Protection purpose.
    - It's taken out of the ticket, so requests never carry it.
    - The `sid` is now read from the ID token itself, because the user info doesn't carry it.
  - **Back-channel logout:** `POST /api/auth/sso/{slug}/backchannel` takes a `logout_token`.
    - It's checked against the provider's keys, read again once if the key is unknown. It must:
      - be signed with an RS, PS or ES algorithm (never `none` or an HMAC);
      - carry the issuer, and the client id as audience;
      - not be expired (when it has `exp`);
      - have an `iat` within 10 minutes, with 2 minutes' skew;
      - have a `typ` of `logout+jwt` or `JWT`, when it has one;
      - hold the back-channel logout event in `events`, and no `nonce`;
      - name a `sid` or `sub`;
      - have a `jti` not seen before, kept in the replay cache.
    - It ends the sessions through this provider with that `sid`, or the `sub`'s sessions when
      there's no `sid`. With both, both must match.
    - Answers: 200, or 400 with `invalid_request` and the reason, and `Cache-Control: no-store`.
    - Refusals go to the server's log, not the sign-in log, because anyone can post here.
  - **Front-channel logout:** `GET /api/auth/sso/{slug}/frontchannel?iss=&sid=`.
    - It ends the sessions with that `sid`. With no `sid`, it ends this browser's session if that
      session is through this provider.
    - `iss` is checked only when present, because Entra sends `sid` alone.
    - It answers with an empty page that isn't cached. Gears sets no frame headers, so the
      provider's hidden frame can load it.
  - **The log:** each ended session's user gets a `SignedOutByProvider` entry, naming the channel
    and the count.
  - **Studio:** the provider's edit card has a Logout section with the switch, and the
    post-logout redirect, back-channel and front-channel URIs to register at the provider.
  - **Which providers support what,** checked at the start of the phase. The discovery check on
    the provider's page shows it for any provider: "logout: back-channel, front-channel,
    sign-out page".
    - **Pocket ID:** a sign-out page (`/api/oidc/end-session`). Back-channel logout wasn't
      confirmed from its documentation. If its discovery check doesn't list it, the exit check's
      first half can't pass with Pocket ID: sessions there end only when Gears signs out first.
    - **Entra:** a sign-out page and front-channel logout, with `sid` and no `iss`. No
      back-channel logout.
    - **FusionAuth:** to be checked with the user's instance.
    - **Google:** no logout to the relying party. **GitHub:** not OpenID Connect (AU7).
  - **Tests (`SsoLogoutTests`):**
    - Back-channel: every check refused (three bad signatures, issuer, audience, an old `iat`,
      `nonce`, no events, the wrong `typ`, no `sid` or `sub`, no `jti`), a replay, the named
      session ended alone, and a subject's sessions ended.
    - Front-channel: by `sid`, by the cookie, the issuer check, and a password session left alone.
    - Signing out with the setting off and on, checking the hint and that the stored token is
      protected.
  - **Not done:** the Studio doesn't tell the person that the provider's sign-out page is next.
    It just goes there.
- 2026-12-18: **AU6 built.** Not yet tried with FusionAuth by hand (the exit check).
  - **The library: ITfoxtec.Identity.Saml2 4.23.1** (BSD 3-Clause; its notice is in
    `THIRD-PARTY-NOTICES.md`).
    - It's maintained, targets .NET 10, and OSV lists no advisories for it.
    - Sustainsys.Saml2 has three advisories: token replay, issuer validation and subject
      confirmation. Aggregators also list a 2026 signature flaw in its HTTP-Redirect binding. Its
      v3 isn't out.
    - ITfoxtec works below the handler level. That fits Gears' own sign-in flow, and it plays the
      identity provider in the tests.
    - It needs IdentityModel 8.23, so the whole family moved from 8.21 to 8.23.0 (Core's pin
      too), and the local feed was repacked.
  - **Records:**
    - `IdentityProviderKind.Saml`. `Issuer` is the provider's entity id, and `ClientId` is
      Gears' entity id at the provider; empty means Gears' metadata address.
    - New fields:
      - `SamlMetadataUrl`, `SamlSsoUrl`, `SamlSloUrl`;
      - `SamlCertificates`: the provider's signing certificates, pinned;
      - `SamlSpCertificate`: Gears' own RSA 3072 key pair for the provider, self-signed for ten
        years, protected;
      - `SubjectAttribute`, `TrustEmails`.
  - **Editions:** SAML is for Department and Enterprise.
    - Adding or changing a SAML provider is refused in other editions.
    - `Enabled()` leaves out SAML providers when the edition lacks SAML, so they drop off the
      sign-in page and their answers are refused.
    - Settings › Sign-in marks such a provider "Not in this edition".
  - **Setup:**
    - `POST /api/identity-providers/saml-metadata` reads the provider's metadata, from its
      address or pasted, and fills in the entity id, single sign-on and logout addresses, and
      certificates. It needs single sign-on by HTTP-Redirect.
    - Gears publishes its metadata at `/api/auth/sso/{slug}/metadata`: its certificate for
      signing and encryption, the ACS (HTTP-POST), a persistent NameID, and single logout when
      it's on.
  - **Sign-in:**
    - `/start` sends a signed `AuthnRequest` by HTTP-Redirect, asking for a persistent NameID.
    - The request is remembered in a time-limited, protected `gears.saml.{slug}` cookie that
      lasts 10 minutes. It's `SameSite=None; Secure` over HTTPS, and `Lax` over plain http.
    - The answer comes back to `/acs`, which the fresh-session guard covers.
  - **The checks:**
    - **Shape, before the library:** one Response, exactly one assertion (plain or
      encrypted), and signatures only on the response or that assertion, each naming its own
      element. This guards against signature wrapping.
    - **The library:** the signature, against the pinned certificates only (no chain, nothing
      from the message); SHA-256 and up (SHA-1 refused); the issuer; the audience; the
      conditions' times; decryption.
    - **Then Gears:**
      - a signature present on the response or the assertion;
      - `InResponseTo` against this browser's request;
      - `Destination` and the bearer confirmation's `Recipient`, both the ACS;
      - the confirmation not expired;
      - the request id and the assertion id each used once.
  - **Identity:**
    - The subject is the persistent (or unspecified) NameID, or the configured attribute. Email
      and transient NameIDs are refused.
    - Email, name and groups come from the named attributes. Mapping and just-in-time sign-in
      are AU3's and AU4's.
    - An email counts as verified only with `TrustEmails`, because SAML doesn't say. Linking by
      email, and email domains for new users, need it.
  - **Not offered:** sign-in started at the provider (IdP-initiated). An answer without this
    browser's request is refused ("State"). The plan had it off by default; it isn't built.
  - **Single logout:** the provider's "sign out at provider" setting (`SignOutAtProvider`), off
    by default for SAML.
    - Signing out of Gears sends a signed `LogoutRequest` with the NameID and `SessionIndex`.
      Both are kept on the session: the NameID protected in `ProviderIdToken`, the
      `SessionIndex` in `ProviderSessionId`.
    - `/slo` takes the provider's answer and returns to `/login`.
    - It also takes the provider's own `LogoutRequest`, which must be signed. That ends the
      sessions with its `SessionIndex`, or the NameID's sessions when there's none, and is
      answered.
  - **Studio:** "SAML 2.0" next to "OpenID Connect" on Settings › Sign-in. The SAML form has:
    - the metadata's address, with Read, or the metadata pasted;
    - the entity id, single sign-on address and certificates;
    - Gears' entity id, metadata, ACS and single logout addresses, to copy;
    - the single logout switch, and the "count its emails as verified" switch;
    - attribute names, and the subject attribute.
  - **Tests (`SsoSamlTests`, with `FakeSamlIdentityProvider` built on the library's identity
    provider side):**
    - Sign-in: Gears' request is signed and asks for a persistent NameID; just-in-time sign-in
      with a mapped group; an encrypted, assertion-signed answer.
    - Refusals:
      - unsigned, another certificate, SHA-1, an answer changed after signing;
      - wrong audience, issuer, recipient, destination or `InResponseTo`;
      - expired;
      - the provider's refusal;
      - an email NameID;
      - two kinds of signature wrapping;
      - a replay;
      - an answer posted into a browser that didn't ask.
    - Editions and the checks on settings, PEM certificates, linking by a trusted email, and the
      kind not changing.
    - Single logout both ways, with an unsigned logout request refused.
  - **Not done:**
    - Gears' certificate for a provider is never renewed. It lasts ten years. Renewing it would
      need the new certificate registered at the provider.
    - Metadata isn't read again on its own, and metadata signatures aren't checked. The admin
      reads it over HTTPS.
    - The Artifact binding isn't offered.
- 2026-12-18: **AU7 built.** Not yet tried with Google, GitHub or Entra by hand (the exit check).
  - **Records:** a `GitHub` kind, and on OpenID Connect providers a `Vendor` (Generic, Google,
    Entra) and `AllowedTenants`. The vendor is told from the issuer unless the API names it.
  - **Providers anyone can join:** Google, GitHub, and Entra for any tenant with no allowed
    tenants.
    - Just-in-time users there need allowed email domains or a mapped group. Saving refuses
      just-in-time with neither only when "let in unmapped" is on. Without it, people outside
      the mapped groups are refused anyway.
  - **Google:**
    - The groups claim is `hd` (the Workspace domain) by default, so mappings are by domain, as
      recommended.
    - Allowed domains are checked against `hd`, not the email's domain: a Gmail address with a
      Workspace domain's name isn't let in. A personal account (no `hd`) is refused when domains
      are set.
    - The preset turns signing out at the provider off.
  - **Microsoft Entra ID:**
    - The subject is `oid`, which is a GUID unique across tenants. `tid` is checked by the
      issuer, and `xms_edov` counts as a verified email.
    - A multi-tenant issuer (`organizations` or `common`) gets its own issuer check. The token's
      `tid` must be on the allowed list, and the issuer must be the configured one with that
      tenant in place of `organizations`. An enabled multi-tenant provider needs allowed tenants,
      which must be GUIDs. Other providers can't have them.
    - Discovery's issuer with `{tenantid}` in it counts as matching.
    - Past the groups limit (`_claim_names` naming `groups`), the groups are read from Microsoft
      Graph (`/me/transitiveMemberOf/microsoft.graph.group`, all pages) with the access token.
      That needs `GroupMember.Read.All` (delegated). If Graph refuses, the sign-in fails when the
      provider has mappings, and goes on without groups when it hasn't. `Gears:SignIn:GraphUrl`
      is for national clouds and the tests.
  - **GitHub:** OAuth 2 with PKCE, through ASP.NET's OAuth handler, added at runtime as the OIDC
    schemes are.
    - The subject is the numeric id from `/user` (`iss` is GitHub's address). A renamed login
      still finds the user.
    - The email is the primary verified one from `/user/emails`, or else the first verified.
    - Groups are organizations (`acme`) and teams (`acme/ops`), from `/user/orgs` and
      `/user/teams`, with up to 10 pages each. If GitHub refuses them (no `read:org`, or the
      organization hasn't granted the app access), the sign-in fails when the provider has
      mappings.
    - The scopes must include `user:email`; the default is `read:user user:email read:org`.
      Claim names are fixed, and amr/acr and signing out at the provider are refused.
    - GitHub Enterprise Server: its address as the issuer. The API is `{address}/api/v3`.
    - A refusal in `OnCreatingTicket` is thrown, because the OAuth handler ignores a failed
      result there, and so it reaches `RemoteFailure` like the others.
  - **Studio:** an "Add a provider" menu on Settings › Sign-in with OpenID Connect, Google,
    Microsoft Entra ID, GitHub and SAML 2.0 (SAML only in its editions).
    - The presets fill in the issuer, name, slug and defaults.
    - Entra for any tenant shows the allowed tenants. Each vendor gets a note on what to set up
      there.
    - GitHub hides discovery, logout, the claims and the second factor.
    - The list badges Google, Entra ID and GitHub providers.
  - **Tests:**
    - Core: the settings rules, and who's let in at providers anyone can join.
    - Server (`SsoProvidersTests`, with the fake provider's multi-tenant and Graph modes, and
      `FakeGitHub`):
      - Google by domain, with a Gmail address refused;
      - Entra by object id in an allowed tenant, another tenant refused, and groups past the
        limit read from Graph, with Graph refusing failing the sign-in;
      - GitHub by id after a rename, with organizations and teams mapped and their refusal
        failing the sign-in.
  - **Not done:**
    - Google groups through the Cloud Identity API.
    - Entra's front-channel logout is AU5's.
    - GitHub's redirect URI comes from the request, as for the other providers, so a proxy must
      forward the scheme and host (AU1's settings).
- 2026-12-19: **AU8 built.** Not yet tried with a Pocket ID user by hand (the exit check).
  - **Browser:** `gears login` listens on `http://127.0.0.1:{free port}/callback` and opens
    `/cli/authorize` in the Studio. It sends the address, an S256 PKCE challenge, a state and the
    machine's name.
    - The page is behind the Studio's sign-in, so any method works, SSO included, with `next`
      bringing the user back. It shows the machine's name, with Allow and Refuse.
    - Allowing posts to `/api/cli/authorize`, which needs a Studio session (an access token is
      refused: a token can't make tokens). That returns the loopback address with a one-time
      code, or `error=access_denied` when refused.
    - The address must be `http` at 127.0.0.1, [::1] or localhost, with a port and no user or
      query.
    - The code lasts 2 minutes and is bound to the user, the challenge and the address. Any try
      spends it: a wrong verifier or address can't be followed by the right one.
    - The CLI answers only a request with its own state. Another page can't hand it a code
      (login CSRF).
  - **Device code (RFC 8628's shape):** `gears login --device`, or when no browser opens (Linux
    with no `DISPLAY` or `WAYLAND_DISPLAY`, over SSH).
    - `POST /api/cli/device` (anonymous, rate-limited like sign-in) gives a device code, and an
      eight-letter user code from 20 consonants (`BCDF-GHJK`).
    - The code is entered, in any case and with any separator, at `/cli/device`, where someone
      signed in to the Studio allows or refuses it. The page warns to allow only your own codes.
    - The CLI polls `/api/cli/token` and gets `authorization_pending`, `slow_down` (when polling
      faster than half the interval; it adds 5 seconds), `access_denied`, `expired_token` or
      `invalid_grant`.
    - A device code lasts 10 minutes and is polled every 5 seconds. At most 1000 are pending.
  - **Codes are kept in memory, hashed.** A restart drops pending sign-ins, which then start
    again. `CliCodeLifetime`, `CliDeviceLifetime` and `CliPollInterval` are in `Gears:SignIn`.
  - **The token:** a personal access token named `gears CLI on {machine}`, listed on the
    Account page. It's refused if the user was disabled or removed meanwhile. The sign-in log
    records `CliSignedIn` with the method `cli` and "Browser" or "Device code".
  - **Tokens for SSO users:** `GearsInstance.SsoTokenDays`, 90 by default, 1 to 365, on
    Settings › Sign-in.
    - An SSO user is one linked to an identity provider that still exists, and not a
      break-glass admin.
    - Their new tokens, from `gears login` or the Account page, expire by then at the latest.
    - A token made earlier with a longer life, or before the user was linked, stops once it's
      older than the limit. This is checked on use.
    - `PUT /api/sign-in-settings` now leaves out what isn't sent.
  - **CLI:** `-t` takes a token as before, and `--paste` asks for one. The credentials file
    takes a `Location`, so tests don't write to `~/.gears`.
  - **Tests (`CliSignInTests`):**
    - the real CLI through a loopback listener, with a forged state ignored, and a refusal;
    - addresses refused;
    - a token's or an anonymous approval refused;
    - verifier, address and replay checks;
    - the device code end to end, with pending, slow-down, refusal, unknown codes and one
      approval only;
    - the SSO token limit, with a moved clock: the 90-day cap, the setting's range, and an
      older token stopping at a lower limit while a break-glass admin's doesn't.
  - **Framing:** `/cli/…` pages are sent with `X-Frame-Options: DENY` and
    `frame-ancestors 'none'`. The pages also refuse to offer Allow inside a frame, since the
    service worker may serve them from its cache. A framed device page could otherwise have
    someone allow an attacker's code. The rest of the Studio still sends no anti-framing
    header; that's older than AU8.
  - **Not done:** a page in the Studio for pending device codes (the code is typed); refresh
    tokens (the CLI signs in again when its token ends).
  - **Found trying it (2026-12-19):** with `gears login --server http://localhost:5180` in
    development, the browser opened 5180's own copy of the Studio. That copy was an old
    `wwwroot` build, which still had "Sign in with Ternary" and no `/cli/` pages.
    - Fixed: the server tells the CLI where the Studio is (`GET /api/cli`), from
      `Gears:StudioUrl`. That's `http://localhost:5173` in `appsettings.Development.json`, and
      otherwise the public address. The device code's address uses it too.
    - An older server without it gets `{server}/cli/authorize`.

### AU12: groups on the server (built 2026-12-19)

- **Records.** New tables, so nothing old is changed in place:
  - `ServerGroup` (name, description). Names are unique on the server, case aside: letters,
    digits, spaces, `_` and `-`, up to 50.
  - `ServerGroupMember` (group, user, `Source`). `Source` is the provider that put them there,
    or null when put there by hand.
  - `ProjectGroupRole` (project, group, role) and `EnvironmentGroupMap` (project, environment,
    name, group).
  - `GearsGroup` and `GearsGroupMember` are now only read by the migration.
- **Roles through groups.** `Memberships.Effective` is a project's members by hand plus one per
  group role and group member. A user's role is the highest of them.
  - Seats, project lists, role checks and the members list all go through it.
  - Owners give groups roles; adding someone to a group checks the seat they'd gain.
  - A project keeps an Owner by hand or through a group: removing the group's role, a member
    from the group, or the group itself is refused when it would leave none.
  - Removing someone who's on a project only through a group is refused (409): change the
    group's role or who's in it.
- **Group names per environment.** `GroupService.GroupsOf` gives a user's names in an
  environment, which every access check already used:
  - each name an environment maps to groups the user is in;
  - and the name of each of the user's own groups, unless a map takes that name.
  - So by default a page limited to `Finance` is the `Finance` group's everywhere. An app is
    also told the names of all the groups its caller is in. They are names only, not who's in
    them.
  - Mapping a name to no groups means nobody, even if a group has the name. It's kept as a map
    to a group id that doesn't exist.
  - The environment's list flags the names the project's pages, models and file grants use
    that nothing stands for.
- **Provider mappings** give `Admin` or `Group` (a server group) only. The `ProjectRole` and
  `UserGroup` targets are refused now.
  - At each sign-in the provider's memberships follow its groups. Joining a group checks the
    seat its roles need, and is skipped with a reason in the sign-in log when there's none.
  - Leaving a group is skipped when it would leave a project without an Owner.
  - Adding someone to a group by hand makes a provider's membership yours. Removing the
    provider keeps its memberships, as given by hand.
- **Migration** (`GroupMigration`, at each start; nothing to do once done):
  - Each per-environment group becomes a server group with its members and their sources,
    and its environment maps its old name to it.
  - Names that clash take their place, e.g. "Finance Shop Production". The plan's
    "Finance (Shop, Production)" isn't a valid name; brackets and commas aren't allowed.
  - Each provider group with `ProjectRole` mappings becomes one server group, named
    "{provider} {group}" (e.g. "Pocket ID eng ops"), with each mapping's role on its project.
  - `UserGroup` mappings point at the converted group.
  - Members a provider had given a project role move into that group, keeping the provider
    as source. Where no group gives the same role, the highest one does.
- **Endpoints:**
  - `GET/POST/PUT/DELETE /api/groups[/{id}]` and `PUT/DELETE /api/groups/{id}/members/{user}`
    are for admins. `GET /api/groups/names` is for anyone signed in.
  - `GET/PUT/DELETE /api/projects/{id}/groups[/{group}]` lists, gives and takes away roles.
  - `GET/PUT/DELETE /api/projects/{id}/environments/{env}/groups[/{name}]` reads and sets the
    maps.
  - Members now have `direct` (the role by hand) and `via` (the groups that give one), not
    `source`.
- **Studio:**
  - Administration › Users has a Groups tab: members with a link badge for a provider's, roles
    on projects, make, rename and delete.
  - A project's Members page has a "Groups with a role" card. Each member's own role shows next
    to "Builder through Ops".
  - The environment's Groups card maps names and flags the unmatched ones.
  - The provider's mappings choose a Gears group or make one for it.
  - The import wizard has admins make the missing groups.
- **Tests:**
  - `GroupTests`, rewritten: server groups for admins only; maps and the same-name default;
    roles through groups with seats and Owners; the migration and running it twice.
  - `SsoMappingTests`, rewritten for groups.
  - Every test that made per-environment groups now makes server groups, or maps a name per
    environment where its members differ.
- **Not done:** the user's own page doesn't list their groups yet. Export and import still
  carry only group names, which the same-name default now resolves.
- **Also fixed:** `gears login` picked a free port and then bound it, so something else could
  take it in between. Under the full test suite it did. It now tries another port.

### AU9: SCIM provisioning (built 2026-12-19)

- **Where:** `/scim/v2` (`ScimEndpoints`, `ScimService`).
  - Users and Groups: GET (one, or a list with filters and pages), POST, PUT, PATCH and DELETE.
  - Also `ServiceProviderConfig`, `ResourceTypes` and a brief `Schemas`.
  - Answers are `application/scim+json`. Errors use SCIM's schema, with `scimType`
    (`uniqueness`, `invalidFilter`, `invalidValue`, `invalidSyntax`).
- **The token:** one per provider, made on the provider's card in Settings › Sign-in and shown
  once. It starts with `gears_scim_`, and only its SHA-256 is kept.
  - A new token replaces the old one. Stopping provisioning removes it.
  - Only in Department and Enterprise: making one is refused elsewhere, and requests get 403.
  - The access-token handler leaves `/scim` alone, so a user's token never works there.
- **A provider sees only the users linked to it.** It can't list, change or remove anyone made
  by hand, or a break-glass admin. Pocket ID's first sync deletes the accounts it doesn't know,
  so this matters.
- **Users** (decision 11):
  - Created before their first sign-in and linked by `externalId`, which must be the subject
    the provider signs them in with. Without it the request is refused.
  - The link has no issuer until the first sign-in fills it in. A multi-tenant Entra
    provider's issuer is the tenant's.
  - A user with the same email is linked only if the provider links by verified email (in its
    allowed domains), or if it's one the provider removed before. Otherwise 409.
  - `userName` is kept on the link (`UserLogin.ScimUserName`), unique per provider, case
    aside, for Entra's `userName eq` lookups.
  - The email comes from `emails` (primary, else work, else first), or from a `userName` that is
    one. The name comes from `displayName`, then `name.formatted`, then given and family names.
  - `active: false` disables them and ends their sessions; `GearsUser.DisabledBy` remembers the
    provider. Only the provider that turned someone off turns them on again. Someone an admin
    disabled stays off, and an admin turning a user on or off makes it theirs.
  - DELETE disables them and revokes their access tokens. It also takes away what the
    provider's mappings gave (admin and group places, Owners kept as at sign-in), their SCIM
    groups, and the link. They stay a user, with their history.
  - A PUT that changes nothing writes nothing to the sign-in log, since Pocket ID sends one
    every hour. Changes are logged as Provisioned or Deprovisioned.
  - PATCH takes ops in any case (Entra sends `Replace`) and `active` as `"False"` text. It takes
    paths, or objects of attributes with dotted or filtered keys. It passes over attributes
    Gears doesn't keep (the enterprise extension, titles…).
- **Groups** are kept as the provider's (`ScimGroup`, `ScimGroupMember`). They give nothing
  by themselves.
  - The provider's group mappings match a group's `displayName` or `externalId`, as they match
    a groups claim. Entra's group claims are object ids, which its SCIM sends as
    `externalId`.
  - Once a provider with a token has sent a group, its SCIM groups decide its mappings, at
    sign-in too, and the groups claim is no longer used. Before that the claim decides, so a
    provider that sends only users keeps working.
  - Members the provider hasn't sent as users are passed over.
  - Every change to a group, its name or its members brings its members' mapped groups in line
    at once.
- **Lists:** filters `attribute eq "value"` joined by `and`.
  - Users by `userName` (case aside), `externalId`, `id`, `emails.value` and `displayName`.
  - Groups by `displayName`, `externalId` and `id`.
  - Without `count` a list returns everything, since Pocket ID doesn't page. With one, at most
    1000.
  - `excludedAttributes=members` leaves groups' members out.
- **A removed provider** leaves the users it turned off still off, as if turned off by hand.
  Its SCIM groups go.
- **Studio:**
  - The provider's card has a Provisioning (SCIM) section: the address to copy, the token shown
    once, made and last-used times, a new token, stopping, and how to set up Pocket ID and
    Entra.
  - Users shows "Turned off by {provider}".
  - The sign-in log shows Provisioned and Deprovisioned.
- **Tests (`ScimTests`):**
  - tokens: editions, admins, replaced and removed, other tokens refused;
  - Pocket ID's way: made before sign-in and found by it with just-in-time off, a provider sees
    only its own, turned off and on, an admin's off kept, removal, sent again, the provider
    removed;
  - Entra's way: filters, PATCH as Entra sends it, linking by email, conflicts;
  - groups through mappings, PATCH members, renamed, deleted, deciding over the groups claim,
    and a removed user's places.
- **Not done:** ETags, bulk operations and sorting (the service provider config says so);
  `attributes=`, which returns everything; and Entra's enterprise extension, which is accepted
  and passed over.

### AU10: a second factor for passwords (built 2026-12-19)

- **What it is:** TOTP (RFC 6238: HMAC-SHA1, 6 digits, 30 seconds), the kind any authenticator
  app reads from a QR code, with 10 recovery codes. It's for password sign-in only: identity
  providers keep their own multi-factor sign-in (AU3's `amr` check).
- **Who** (decision 9): anyone with a password, in every edition, from Account. An instance
  setting in Settings › Sign-in, off by default, requires it of break-glass admins.
- **Setting it up** (`SecondFactorService`, `/api/auth/second-factor`):
  - `start` makes a secret, kept protected (`ISecretProtector`) as pending, and returns it with
    its `otpauth://` address. The issuer is "Gears (instance name)". Refused for someone with
    no password, or who has one set up: turning it off comes first.
  - `confirm` takes a code from the app, turns it on, returns the recovery codes this once, and
    ends the user's other sessions.
  - `recovery-codes` replaces them for a code. `disable` turns it off for the password, refused
    while it's required of them.
  - All of these refuse access tokens: only a Studio session changes a second factor.
- **Signing in:** the right password for an account with one returns
  `{ secondFactor: true, challenge }` and no session.
  - `POST /api/auth/login/second-factor` takes the challenge and a code. A challenge lasts 5
    minutes (`SignInOptions.SecondFactorLifetime`) and takes 5 wrong codes, then the password
    is asked for again. Challenges are kept in memory, at most 1000.
  - Wrong codes count as failed sign-ins (the lockout), and the right password alone doesn't
    forgive earlier ones: only the right code does.
  - A code works within a step either side of now, and once: one already used (or older) is
    refused, so a code seen over a shoulder can't be replayed.
  - A recovery code (`xxxxx-xxxxx`, typed in any case, with or without the dash) works once.
    Only SHA-256 hashes are kept.
  - The code step is a sign-in path for `FreshSessionOnSignIn`, so it starts a new session and
    ends a cookie already in the browser.
  - The log shows WrongCode and SecondFactorChanged. Successes say whether it was the
    authenticator or a recovery code, and how many are left.
- **Required, without one:** after a temporary password's change, every other request answers
  403 `second_factor_setup_required` until it's set up. The Studio sends them to
  `/second-factor`, a setup page in the sign-in frame, with "Sign out" as the way out.
- **Lost:** an admin uses "Reset second factor" on Users (`POST /api/users/{id}/reset-second-factor`).
  On the server, `reset-admin` takes it away too. If it's required of them, they
  set it up again at their next sign-in.
- **Studio:**
  - The sign-in page asks for the code after the password.
  - Account has a Second factor card: set up (QR code drawn with `uqr`, the key to type,
    a code), recovery codes to copy or download, new codes, turning it off.
  - Users shows a 2FA badge and "Reset second factor". The sign-in settings have the switch.
- **Tests:**
  - `SecondFactorServiceTests` (Core): RFC 6238's test vectors, and the server reset.
  - `SecondFactorTests` (Server): set up, the code step, replay, wrong codes and the challenge's
    5, recovery codes, new codes, tokens refused, turning off, a fresh session; the setting,
    the gate, set up before anything else, an admin's reset.
- **Not done:** passkeys (later, perhaps); the code step for `gears login`, which signs in
  through the browser anyway (AU8).

### AU11: app sign-in for people who aren't project members (built 2026-12-19)

- **Access to one app** (`ProjectService.App`, `ProjectAccess.App`): a project member gets their
  role, as before. Someone given the environment's app gets Viewer, with the audience `Granted`.
  Where an endpoint takes it, anyone signed in gets Viewer with the audience `SignedIn`. Neither
  reaches past Viewer.
- **Grants** (`AppGrant`, table `gears_app_grants`): an environment's app for a user or a
  server group, at `/api/projects/{id}/app-grants`. Owners give them; anyone on the project sees
  them. Every edition, no seat.
  - A project's deletion takes its grants, and a group's takes the group's.
  - Members → App access on the project's Members page: a group or a user, and an environment.
- **What reaches the app:** the runtime, saved pages' data and `record()` reads, the files kept
  with the pages, the logo, page actions, the Files page and its explorer (`FileEndpoints.At`
  with `app`), and the app's API through the proxy. Everything else, the Studio's project
  endpoints included, still needs a project role. File share links stay members'.
- **The runtime** now says the project's name, the environments the caller can switch between
  (a member's every one, someone given apps theirs) and the audience. The app view reads these
  from it, not from the project's endpoints.
- **Pages open to everyone signed in** (`AppNavigation.SignedIn`, `.gears/navigation.json`):
  - set in the Navigation Builder's "Who can open it" as "Anyone signed in to Gears";
  - not the Files page, and not with groups too; renaming and deleting a page keeps the list in step;
  - anyone signed in gets only those pages, the modules they place and their data. The footer,
    page files and the logo need the app to have such a page. Nothing else: the Files page, file
    content, the app's API (but forms, below), page actions, the Studio;
  - members and people given the app open them too, whatever their groups;
  - such pages aren't listed on the Apps page: their address is shared.
- **Forms people who only view can submit** (`SubmitRules`, the Form's "Viewers can submit",
  Create mode only):
  - the runtime sends the form's place with the record (`X-Gears-Form: page=…&component=…`, or
    `module=…`), and with its file inputs' uploads (the same as query values);
  - the proxy checks the form is on a page the caller may open, that the call creates a record
    of its model and nothing else, and passes on only its inputs' fields;
  - an upload must carry the input's tag and storage, into no folder. The file catalog then lets
    the caller add files (`FileCaller.Submitting`), with File Category grants still applying;
  - model group grants still apply to the create.
- **Apps page** (`/apps`, `GET /api/apps`): the apps someone can open, every environment of their
  projects and the environments given them. Someone on no project (and not an admin) lands there,
  with one app opening at once. Their shell shows only Apps and Account, and the app's user menu
  has "Your apps" and "Sign out" in place of "Back to the Studio".
- **Tests:**
  - `AppGrantTests` (no build): grants, the runtime and the Apps list, the Studio refused, the
    files and the proxy reached; pages open to everyone signed in, with the rest refused.
  - `AppSubmitTests` (integration): forms, refusals, uploads.
  - `SubmitRulesTests` (Core).
- **Not done:**
  - Record files' "Add files" for people who only view: it links a file to an existing record,
    which needs its own check of which records.
  - Uploads over 16 MB from them: the chunked path is still Editors'.
  - A form whose new record is linked to a parent item: the link is an edit.
  - Relation inputs that look records up, for someone only signed in: the app's API isn't theirs
    to read.
  - Grants in project export and import.
  - Pages anyone can open without signing in (decision 12: later).
