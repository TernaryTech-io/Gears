# Ternary Platform Plan

**Status:** Phase 0 output for [Gears-Plan.md](Gears-Plan.md). The scope and the
[Gears contract](#the-gears-contract-frozen) are ready for review. The platform itself isn't
scheduled yet; Gears codes against the contract and a local stub until it is.

## What the platform is

A Ternary-hosted, multi-tenant service where customers manage their Ternary account,
organizations, subscriptions and licenses. Self-hosted Gears instances activate and check in
against it. A strong free Community edition is central to the alpha and beta.

## Components

One ASP.NET Core application with a Vue 3 portal. It is split into services only if load or team
size calls for it.

| Component | Purpose |
|---|---|
| Site | Public pages, docs and downloads. |
| Portal | Account, organizations, members, invitations, subscription, licenses, instances, seat usage. |
| Identity | Ternary accounts and sign-in. An OpenID Connect provider with the device authorization flow (RFC 8628). |
| Licensing API | Activation, check-in, refresh, revocation and offline license files. |
| Billing | Subscriptions through a payment provider. Webhooks update `Subscription`; nothing else talks to the provider. |

## Tenancy

- **The organization is the tenant.** Every tenant-owned table has an `OrganizationId`.
- **Postgres row-level security:**
  - Each tenant table has a policy `USING (organization_id = current_setting('app.org_id')::uuid)`.
  - An EF Core `DbConnectionInterceptor` runs `set_config('app.org_id', …, false)` when a
    connection opens, inside the request scope.
  - It is registered through the existing
    `UsePgSqlDataSource<T>(settings, Action<DbContextOptionsBuilder>)` overload, so Ternary.Data
    doesn't change.
- **Cross-tenant work** (billing webhooks, the licensing API, admin) uses a separate database role
  with `BYPASSRLS`, from separate code paths.
- **Defense in depth:** service methods take the organization from the authenticated principal,
  never from the request body. Tests assert that a second tenant's rows are invisible.
- **Hosting:** the design runs on Supabase's Postgres or on a self-managed Postgres (VPS).
  `Ternary.Data.PgSql` works against both, so the hosting decision can wait.

## Records

| Record | Fields | Tenant |
|---|---|---|
| `Account` | id, email (unique), name, password hash, email confirmed, MFA, `ExternalLogins` | no (global) |
| `Organization` | id, name, slug (unique), billing email, created | is the tenant |
| `Membership` | organization, account, role (`Owner`, `Billing`, `Member`) | yes |
| `Invitation` | organization, email, role, token hash, expires, accepted | yes |
| `Plan` | id, edition, project limit, builder seats, editor seats, viewer cap, price ids, public | no (catalog) |
| `Subscription` | organization, plan, status (`Active`, `PastDue`, `Canceled`), period end, provider customer id, provider subscription id | yes |
| `License` | id, organization, edition, limits (from the plan), issued, status (`Active`, `Revoked`) | yes |
| `Instance` | id, organization, license, name, Gears version, activated, last check-in, last usage, status | yes |
| `AuditEvent` | organization, actor account, action, target, data, time | yes |

## Editions

| Edition | Projects | Seats (builder + editor) | Viewers |
|---|---|---|---|
| Community | 1 | 5 | 100 (proposed) |
| Small Business | 3 | 10 | 500 (proposed) |
| Department | 5 | 25 | 2,500 (proposed) |
| Enterprise | unlimited | unlimited | unlimited |

- In v1 the seat limit is **combined**: Builder/Developer seats plus Editor seats together.
  Usage is still reported by type, so pricing can split them later.
- **Seat types:**
  - *builder*: Owner, Builder or Developer on any project;
  - *editor*: Editor (and nothing higher) on any project.
  - A user counts once, at their highest role across projects.
- Viewers don't take seats. Viewer caps are a pricing proposal.

## Flows

### Sign-up

1. Create an account (email and password, or a social login).
2. Confirm the email address.
3. The platform creates a personal organization with a Community subscription and a license.

### Activation (Gears setup)

1. The Gears setup page calls `POST /api/licensing/v1/device/authorize`. The Ternary identity
   provider returns a `user_code` and a `verification_uri`.
2. Gears shows the code and link. The admin opens the link, signs in, picks an organization and
   approves.
3. Gears polls `POST /api/licensing/v1/device/token` until it receives an access token.
4. Gears calls `POST /api/licensing/v1/activate` with that token and the instance details. The
   platform creates the `Instance` and returns a signed license token and the account profile.
5. Gears stores the token and creates its first admin, linked to the Ternary account
   (external login `ternary`, subject = account id).

### Check-in

- Daily, Gears calls `POST /api/licensing/v1/check-in` with the instance token and its usage. It
  receives a fresh license token, or a `revoked` status.
- "Refresh license" in Gears calls the same endpoint.
- **Grace period:** a license token expires 30 days after issue. If check-ins fail, Gears warns
  from day 7. After expiry, Gears is read-only for paid editions. **Community never locks
  existing data:** after expiry it only blocks new projects and new seats.

### Offline activation

1. In the portal, the user creates an offline instance (name and expected Gears version) and
   downloads a license file.
2. The Gears setup page accepts the file and asks for a local admin password.
3. Offline tokens last 365 days and are renewed by uploading a new file.

### Plan change

The portal changes the subscription, and the billing webhook updates the subscription and license
limits. Instances pick up the change on their next check-in, or on "Refresh license".

## The Gears contract (frozen)

This is the only surface Gears depends on. Changing it requires a new `v2` path.

### Endpoints

Base: `https://platform.ternary.tech/api/licensing/v1` (placeholder host). All bodies are JSON,
camelCase.

| Method and path | Auth | Request | Response |
|---|---|---|---|
| `POST /device/authorize` | none | `{ "clientId": "gears" }` | `{ "deviceCode", "userCode", "verificationUri", "verificationUriComplete", "expiresIn", "interval" }` |
| `POST /device/token` | none | `{ "clientId": "gears", "deviceCode" }` | `200 { "accessToken", "expiresIn" }`, or `400 { "error": "authorization_pending" \| "slow_down" \| "expired_token" \| "access_denied" }` |
| `GET /me` | `Bearer {accessToken}` | none | `{ "id", "email", "name" }`: the signed-in account. Gears uses it to sign a Ternary account in to an instance that's already activated. |
| `POST /activate` | `Bearer {accessToken}` | `{ "instanceId", "instanceName", "gearsVersion" }` | `{ "license", "account": { "id", "email", "name" }, "organization": { "id", "name" } }` |
| `POST /check-in` | `Bearer {license}` | `{ "instanceId", "gearsVersion", "usage": { "projects", "builderSeats", "editorSeats", "viewers" } }` | `{ "status": "active" \| "revoked", "license" }` |

- `instanceId` is a GUID that Gears generates once, at setup.
- The device endpoints mirror RFC 8628 but sit under the licensing path, so Gears needs only one
  base URL. The platform may proxy them to whichever identity system it adopts.

### License token

A compact JWS, signed with ES256. Gears ships the platform's public keys (JWK set) and verifies
offline. The `kid` header selects the key.

| Claim | Meaning |
|---|---|
| `iss` | `https://platform.ternary.tech` |
| `sub` | instance id |
| `org` | organization id |
| `orgName` | organization name |
| `edition` | `community`, `smallBusiness`, `department` or `enterprise` |
| `maxProjects` | integer, `-1` = unlimited |
| `maxSeats` | integer (builder and editor seats combined), `-1` = unlimited |
| `maxViewers` | integer, `-1` = unlimited |
| `offline` | `true` for license files |
| `iat`, `nbf`, `exp` | standard; `exp` = issue + 30 days (365 offline) |

### Offline license file

A UTF-8 text file named `*.ternary-license`. It contains the license token alone, and Gears
ignores surrounding whitespace.

### Gears side (implemented in Gears Phase 2)

- `ILicensingClient`: authorize device, poll token, activate, check in.
  - `PlatformLicensingClient` calls the endpoints above.
  - `DevLicensingClient` is the stub. It approves the device immediately, with a dev account, and
    signs tokens with a local key created at startup. It's enabled only when
    `Gears:Licensing:Mode = Dev`.
- `LicenseValidator` verifies the signature against the trusted keys (the shipped JWK set, plus
  the dev key in dev mode) and reads the claims.
- `ILicenseService` enforces limits from the validated claims.

## Decisions still open

| Question | Options | Recommendation |
|---|---|---|
| Identity | **Build** (OpenIddict + ASP.NET Core Identity in the platform app, on its Postgres) or **buy/adopt** (Auth0, Entra External ID, Clerk, Keycloak, Supabase Auth). | Decide with hosting. VPS: build with OpenIddict. Supabase: use Supabase Auth if it supports the device flow; otherwise put a small OpenIddict service in front of it. The contract above doesn't change either way. |
| Billing | Stripe, or a merchant of record (Paddle, Lemon Squeezy) that also handles sales tax and VAT. | Research, then pick. Billing sits behind webhooks, so the provider can change later. |
| Hosting | Supabase, or Postgres on a VPS. | Defer. Nothing above depends on it. |
| Viewer caps and seat pricing | See [Editions](#editions). | Pricing call. |
| Schedule | Before Gears, alongside it, or after Gears Phase 2. | After Gears Phase 2. The stub covers Gears until then, and the alpha needs the platform before public Community installs. |
