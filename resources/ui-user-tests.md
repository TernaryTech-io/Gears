# UI User Tests

Manual tests of Gears Studio in a browser, covering Phase 2 (setup, sign-in, users, projects,
members, license) and Phase 3 (the model builder).

**How to record a result:** tick **Pass** or **Fail**, then write what you saw under **Response**:
anything unexpected, error text, or a screenshot path. A test that can't be run (for example, no
second browser) can be left unticked, with the reason in its response.

**Before you start**

- Run the Gears server (`dotnet run` in `Ternary.Gears/src/Ternary.Gears.Server`) and open
  http://localhost:5180.
- For the setup tests (1.x), start with an empty data folder. The server prints the setup code in
  its log.
- The dev licensing stub stands in for the Ternary platform: device sign-in approves itself, and
  the edition is Community unless `Gears__Licensing__DevEdition` says otherwise.
- Keep a second browser or a private window handy for the role tests.

**Tester:** ____________ **Date:** ____________ **Build / commit:** ____________

---

## 1. Setup

### 1.1 Setup is required on a fresh install
**Steps:** On a fresh install, open http://localhost:5180/projects.
**Expected:** You're sent to "Set up Gears". No other page opens until setup is done.
- [ ] Pass
- [ ] Fail

**Response:**

### 1.2 The setup code is required
**Steps:** Enter a wrong setup code and continue. Then enter the code from the server log.
**Expected:** The wrong code is refused with an error; the right one moves on to the next step.
- [ ] Pass
- [ ] Fail

**Response:**

### 1.3 Activate with a Ternary account
**Steps:** Enter an instance name, choose "Sign in with Ternary", and follow the device sign-in
(link and code). Finish setup.
**Expected:** The sign-in approves itself, the instance activates, and you're signed in as the
first admin on Projects.
- [ ] Pass
- [ ] Fail

**Response:**

### 1.4 Activate with an offline license file
**Steps:** On another fresh install, choose the offline license option. Drop a license file on the
drop zone, or paste the license text. Enter the admin's name, email and password, then
**Activate**.
**Expected:** The instance activates and the admin can sign in with that email and password.
- [ ] Pass
- [ ] Fail

**Response:**

### 1.5 A tampered or invalid license is refused
**Steps:** During offline activation, paste a license with one character changed, or random text.
**Expected:** Activation is refused with a clear error, and setup stays open.
- [ ] Pass
- [ ] Fail

**Response:**

### 1.6 Setup can't run twice
**Steps:** After setup, open http://localhost:5180/setup.
**Expected:** You're sent to Projects (or to sign-in), not to setup.
- [ ] Pass
- [ ] Fail

**Response:**

---

## 2. Signing in and the account

### 2.1 Sign in with email and password
**Steps:** Sign out. Sign in with the admin's email and password.
**Expected:** You land on Projects. A wrong password shows an error and doesn't sign in.
- [ ] Pass
- [ ] Fail

**Response:**

### 2.2 Sign in with Ternary
**Steps:** Sign out. Choose "Sign in with Ternary" on the sign-in page.
**Expected:** A user linked to that Ternary account is signed in. An unlinked account is refused
with an explanation.
- [ ] Pass
- [ ] Fail

**Response:**

### 2.3 Return to the page you asked for
**Steps:** Sign out, then open a project's URL directly (for example `/projects/{id}/members`).
Sign in.
**Expected:** After sign-in you land on that page, not just on Projects. There's no redirect loop.
- [ ] Pass
- [ ] Fail

**Response:**

### 2.4 Forced password change
**Steps:** As admin, create a user with a temporary password (see 4.1). Sign in as that user.
**Expected:** "Change your password" opens, saying the password is temporary. No other page opens
until it's changed. After saving, the new password works and the temporary one doesn't.
- [ ] Pass
- [ ] Fail

**Response:**

### 2.5 Change your own password
**Steps:** Account → Password. Try a wrong current password, then mismatched new and confirm
passwords, then a valid change.
**Expected:** The first two are refused with errors; the valid change works at the next sign-in.
- [ ] Pass
- [ ] Fail

**Response:**

### 2.6 Edit your name
**Steps:** Account → change Name → **Save**.
**Expected:** The new name shows in the sidebar's user menu and in user lists.
- [ ] Pass
- [ ] Fail

**Response:**

### 2.7 Access tokens
**Steps:** Account → Access tokens. Create a token with a name and an expiry. Copy it. Then
**Revoke** it.
**Expected:** The token is shown once, with "Copy this token now". It appears in the list without
its value. After revoking, it's gone, and `gears login` with it fails.
- [ ] Pass
- [ ] Fail

**Response:**

### 2.8 Sign out
**Steps:** Use sign-out in the sidebar's user menu, then press the browser's Back button.
**Expected:** You're on the sign-in page; Back doesn't show signed-in data.
- [ ] Pass
- [ ] Fail

**Response:**

### 2.9 `gears login` in the browser
**Steps:** Sign out of the Studio. Run `gears login --server <the Studio's address>`. Sign in in
the browser that opens (with a password, or through an identity provider), then **Allow**.
Run `gears projects`.
**Expected:** The browser asks you to sign in first, then shows "Sign in the Gears CLI" with
this machine's name. After Allow, the tab says you can close it, the terminal says "Signed in",
and `gears projects` lists your projects. The token is on your Account page, and the Users
page's sign-in log shows "CLI signed in". **Refuse** instead: the terminal says the sign-in was
refused.
- [ ] Pass
- [ ] Fail

**Response:**

### 2.10 `gears login --device`
**Steps:** Run `gears login --server <address> --device`. Open the address it shows, on any
device, signed in. Enter the code, then **Allow**.
**Expected:** The page shows the machine's name and a warning to allow only your own codes.
After Allow, the terminal says "Signed in" within a few seconds. A made-up code is refused.
- [ ] Pass
- [ ] Fail

**Response:**

---

### 2.11 Provisioning from Pocket ID (SCIM)
**Steps:** On Department or Enterprise, open Settings › Sign-in, edit the Pocket ID provider, and
under **Provisioning (SCIM)** choose **Make a token**. In Pocket ID, on the client's SCIM tab,
enter the address and the token, then **Sync now**.
**Expected:**
- Pocket ID's users who may use the client appear in Administration › Users before they sign in,
  and their first sign-in finds them (just-in-time can be off).
- The card shows when the token was last used.
- Users made by hand and the break-glass admin are untouched.
- Disabling a user in Pocket ID shows them as "Turned off by Pocket ID" after the next sync;
  enabling them turns them on again.
- Deleting a user in Pocket ID disables them in Gears, removes their link and revokes their
  access tokens; the sign-in log shows Deprovisioned.
- A Pocket ID group mapped to a Gears group puts its members in it.
- [ ] Pass
- [ ] Fail

**Response:**

### 2.12 A second factor (authenticator app)
**Steps:** As a user with a password, open Account → Second factor → **Set up an authenticator**.
Scan the QR code with an authenticator app (or type the key), enter its code, and save the
recovery codes. Sign out and sign in again with the password. Then try a code already used, a
recovery code, **New recovery codes**, and **Turn off**.
**Expected:**
- The app shows "Gears (instance name)" and the email. After the code, the card says On, with
  10 recovery codes left. Other browsers signed in as the user are signed out.
- After the password, the sign-in page asks for a code; the app's code signs in. A code used
  once is refused. A recovery code signs in once (9 left), and Users' sign-in log says so.
- New recovery codes need a code from the app; the old ones stop working.
- Turning it off needs the password; then the password alone signs in.
- [ ] Pass
- [ ] Fail

**Response:**

### 2.13 A second factor required of break-glass admins
**Steps:** As the break-glass admin without a second factor, open Settings › Sign-in and turn on
**Break-glass admins need a second factor**. Then, as another admin, use Users → **Reset second
factor** on them.
**Expected:**
- At once, "Set up a second factor" opens, and no other page opens until it's done (or **Sign
  out**). After setting up, the Studio opens as usual, and Account won't turn it off.
- Users shows a 2FA badge on them. After the reset, their password alone signs them in, and the
  setup page opens again before anything else.
- [ ] Pass
- [ ] Fail

**Response:**

## 3. Studio shell

### 3.1 Light and dark themes
**Steps:** Toggle the theme in the top bar. Reload.
**Expected:** Every page switches between light and dark. The sidebar stays dark in both. The
choice survives a reload.
- [ ] Pass
- [ ] Fail

**Response:**

### 3.2 Collapsible sidebar
**Steps:** Collapse the sidebar with its round toggle, hover the icons, then expand it.
**Expected:** Collapsed, it's an icon rail with tooltips. Expanded, it shows "Gears Studio" and
the nav groups. The active page is highlighted.
- [ ] Pass
- [ ] Fail

**Response:**

### 3.3 Search (⌘K / Ctrl+K)
**Steps:** Press Ctrl+K (⌘K on a Mac). Search for a page, then for a project.
**Expected:** The palette lists matching pages and projects; picking one opens it.
- [ ] Pass
- [ ] Fail

**Response:**

### 3.4 Narrow window
**Steps:** Shrink the window to phone width.
**Expected:** The layout stays usable: no overlapping text and no sideways scrolling of the page.
- [ ] Pass
- [ ] Fail

**Response:**

---

## 4. Users (instance admin)

### 4.1 Create a user
**Steps:** Users → **New user**. Enter a name, an email and a temporary password → **Create**.
**Expected:** The user appears in the list. Creating a second user with the same email is refused.
- [ ] Pass
- [ ] Fail

**Response:**

### 4.2 Make and remove an admin
**Steps:** In a user's actions menu, choose **Make admin**, then **Remove admin**.
**Expected:** The Admin badge appears and disappears. As an admin, that user sees Users in the
nav; otherwise they don't, and `/users` sends them to Projects.
- [ ] Pass
- [ ] Fail

**Response:**

### 4.3 Reset a password
**Steps:** In a user's actions menu, choose **Reset password**. Sign in as them with the new
temporary password.
**Expected:** They're asked to choose a new password (as in 2.4).
- [ ] Pass
- [ ] Fail

**Response:**

### 4.4 Disable and enable a user
**Steps:** **Disable** a user, then try to sign in as them. Then **Enable** them.
**Expected:** A disabled user can't sign in and shows a Disabled badge. Once enabled, they can
sign in again.
- [ ] Pass
- [ ] Fail

**Response:**

### 4.5 You can't lock yourself out
**Steps:** Find your own row (marked "You").
**Expected:** You can't disable yourself or remove your own admin role.
- [ ] Pass
- [ ] Fail

**Response:**

### 4.6 Non-admins can't manage users
**Steps:** Sign in as a non-admin and open `/users`.
**Expected:** You're sent to Projects; Users isn't in the nav.
- [ ] Pass
- [ ] Fail

**Response:**

---

## 5. Projects

### 5.1 No projects yet
**Steps:** On a fresh install, open Projects.
**Expected:** An empty state ("No projects yet") with a **New project** button. Stat cards show
projects and seats used.
- [ ] Pass
- [ ] Fail

**Response:**

### 5.2 Create a project
**Steps:** **New project**. Step 1: enter a name (for example "Online Shop") and a description →
**Next**. Step 2: pick a database type → **Next**. Step 3: review → **Create project**.
**Expected:** Each step validates before moving on (an empty name is refused). The project opens
on its Model builder. Its root namespace comes from the name (for example `OnlineShop`).
- [ ] Pass
- [ ] Fail

**Response:**

### 5.3 Each database type
**Steps:** On the database step, look at each type (SQLite, PostgreSQL, SQL Server, MySQL,
MongoDB, LiteDB).
**Expected:** Each shows what it supports (navigations, references, migrations). The choice shows
on the review step and in the project's Settings afterwards.
- [ ] Pass
- [ ] Fail

**Response:**

### 5.4 Project limit on Community
**Steps:** With one project on a Community license, try to create a second.
**Expected:** It's refused with a message about the license's project limit.
- [ ] Pass
- [ ] Fail

**Response:**

### 5.5 Switch between projects
**Steps:** With access to two or more projects, use the project switcher in the sidebar.
**Expected:** The chosen project opens on the same section.
- [ ] Pass
- [ ] Fail

**Response:**

### 5.6 Edit project settings
**Steps:** Project → Settings. Change the name and description → **Save**. Reload.
**Expected:** The changes stay. Database and root namespace are shown but can't be edited.
- [ ] Pass
- [ ] Fail

**Response:**

### 5.7 Delete a project
**Steps:** Project → Settings → **Delete project**. Cancel once, then confirm.
**Expected:** Cancelling keeps it. Confirming removes it from Projects, and creating a new one is
allowed again on Community.
- [ ] Pass
- [ ] Fail

**Response:**

---

## 6. Members, roles and seats

### 6.1 Add a member
**Steps:** Project → Members. Pick a user in "Add a user…", pick a role → **Add**.
**Expected:** They're listed with that role and can now see the project.
- [ ] Pass
- [ ] Fail

**Response:**

### 6.2 Change a role and remove a member
**Steps:** Change a member's role, then **Remove** them.
**Expected:** The role updates; once removed, they can't open the project.
- [ ] Pass
- [ ] Fail

**Response:**

### 6.3 The last Owner stays
**Steps:** As the only Owner, try to change your own role or remove yourself.
**Expected:** It's refused: a project always keeps an Owner.
- [ ] Pass
- [ ] Fail

**Response:**

### 6.4 What each role can do
**Steps:** Sign in as an Owner, a Builder, a Developer, an Editor and a Viewer of the same
project, in turn.
**Expected:**
- **Owner:** everything, including Members and Settings.
- **Builder** and **Developer:** can edit the model, but can't manage members, settings or deletion.
- **Editor** and **Viewer:** see the model read-only. The model builder has no save button.
- [ ] Pass
- [ ] Fail

**Response:**

### 6.5 Sixth seat refused on Community
**Steps:** On Community (5 seats), give five different users seat-taking roles (Owner, Builder,
Developer or Editor; admins count too). Try to give a sixth user one.
**Expected:** The sixth is refused with a seat-limit message.
- [ ] Pass
- [ ] Fail

**Response:**

### 6.6 Viewers are free
**Steps:** With all seats used (6.5), add another user as a **Viewer**.
**Expected:** It's allowed. The seat counts don't change; the Viewers count goes up.
- [ ] Pass
- [ ] Fail

**Response:**

### 6.7 Groups give roles
**Steps:** As an admin, open Administration › Users › **Groups**. Make a group "Ops" and add a user
who isn't on the project. In the project's Members, under **Groups with a role**, give Ops the
Builder role.
**Expected:**
- The user is listed in Members as Builder, with "Builder through Ops" and no role of their own.
- They can open the project and edit the model.
- **Remove** isn't offered for them. Taking Ops' role away takes them off the project.
- [ ] Pass
- [ ] Fail

**Response:**

### 6.8 Group names per environment
**Steps:** Make server groups "Finance" (with user A) and "Finance testers" (with user B), both
users Editors. Limit a page to Finance (Pages › menu). In the Members page's **Groups in
Development** card, **Map a name**: Finance → Finance testers. Switch the top bar to Production.
**Expected:**
- In Development, the card shows Finance as Mapped and Used, with B in it. B sees the page and A
  doesn't.
- In Production, Finance is the group of the same name: A sees the page, B doesn't.
- A name a page uses that no group has is flagged with a warning.
- [ ] Pass
- [ ] Fail

**Response:**

### 6.9 An app for someone who isn't on the project
**Steps:** As the project's Owner, open Members › **App access**. Give the Development app to a
user who is on no project (or to a group they're in). Sign in as them.
**Expected:**
- They land on **Apps**, or straight in the app if it's their only one. The side menu has only
  Apps and Account, and the command palette offers no project.
- The app opens as a Viewer: pages and files are view only, and the environment switch offers
  only Development.
- Its user menu has **Your apps** and **Sign out**, not "Back to the Studio".
- The project's address in the Studio, and Production's app, both say not found.
- Removing the grant takes the app off their Apps page.
- [ ] Pass
- [ ] Fail

**Response:**

### 6.10 A page open to everyone signed in
**Steps:** In the Navigation Builder, set a page's **Who can open it** to **Anyone signed in to
Gears** and save. Send its address to a user with no project and no app.
**Expected:**
- The page shows the "Signed in" badge. The option isn't offered for the Files page.
- The user opens the address and sees only that page in the app's menu, with its data.
- Other pages, the Files page and Production's app say not found.
- Setting the page back to Everyone in the project makes the address not found for them.
- [ ] Pass
- [ ] Fail

**Response:**

### 6.11 A form viewers can submit
**Steps:** On a page, add a Form in Create mode with a text input and a file input, and turn on
**Viewers can submit**. As a Viewer (or someone given the app), fill it in, attach a file and
submit.
**Expected:**
- The record is created with the text and the file.
- The same form without **Viewers can submit** refuses them with "can be submitted by Editors and
  up only".
- They still can't edit or delete records, or upload into the Files page.
- [ ] Pass
- [ ] Fail

**Response:**

---

## 7. License

### 7.1 License page
**Steps:** Open License.
**Expected:** It shows the edition, organization, valid-until date, last check-in, and usage
meters for projects, builder seats, editor seats and viewers. A "Dev licensing stub" note is
shown.
- [ ] Pass
- [ ] Fail

**Response:**

### 7.2 Check in now
**Steps:** **Check in now**.
**Expected:** "Last check-in" updates to now, without errors.
- [ ] Pass
- [ ] Fail

**Response:**

### 7.3 Apply a license file
**Steps:** **Apply license file** with a valid file for a different edition (for example
Enterprise).
**Expected:** The edition and limits change at once; for example, a second project is now
allowed.
- [ ] Pass
- [ ] Fail

**Response:**

### 7.4 Expired or tampered license
**Steps:** Apply an expired license file, then one with a changed character.
**Expected:** The tampered one is refused. The expired one shows "The license has expired" and
the instance turns read-only for new projects and seats, while existing work keeps running.
- [ ] Pass
- [ ] Fail

**Response:**

---

## 8. Model builder: categories and models

### 8.1 Empty model
**Steps:** Open a new project's Model builder.
**Expected:** "No categories yet", with a prompt to start with a category such as "Online Shop".
- [ ] Pass
- [ ] Fail

**Response:**

### 8.2 Add a category
**Steps:** **New category** → name it "Online Shop".
**Expected:** It's listed. Invalid names (empty, starting with a digit, or a duplicate) are
refused.
- [ ] Pass
- [ ] Fail

**Response:**

### 8.3 Add a model
**Steps:** In the category, **New model** → "Product", with a description.
**Expected:** The model opens with "No properties yet". A duplicate model name in the project is
refused.
- [ ] Pass
- [ ] Fail

**Response:**

### 8.4 Search models
**Steps:** With several models, type in "Search models…".
**Expected:** The list narrows to matching models.
- [ ] Pass
- [ ] Fail

**Response:**

### 8.5 Unsaved drafts survive a reload
**Steps:** Make a change without saving, then reload the page.
**Expected:** A note says your unsaved changes are back; **Discard** drops them.
- [ ] Pass
- [ ] Fail

**Response:**

---

## 9. Model builder: properties

For each test, add the property to Product, select it to open its settings, then save (section
10). Checking the generated code in the Code section is a bonus.

### 9.1 String with max length
**Steps:** Add `Name`: type String, Required, Max length 200.
**Expected:** The list shows it with a red `*`. Generated code has `[Required, MaxLength(200)]`.
- [ ] Pass
- [ ] Fail

**Response:**

### 9.2 Presence: Required, Not null and Optional
**Steps:** On one property, switch presence between Required, Not null and Optional.
**Expected:** Only Required shows the `*`. Optional makes the property nullable.
- [ ] Pass
- [ ] Fail

**Response:**

### 9.3 Whole numbers (Int and Long)
**Steps:** Add `Stock` (Int) and `Views` (Long). For Stock, try the default values `abc`, `1.5`
and `3000000000`, then `0`.
**Expected:** The bad values are refused with a message; `3000000000` is out of range for Int,
but fine for Long.
- [ ] Pass
- [ ] Fail

**Response:**

### 9.4 Decimal with precision and scale
**Steps:** Add `Price`: Decimal, precision 18, scale 2, display format Currency.
**Expected:** The precision hint ("18 and 2 fit money") shows. A scale greater than the precision
is refused.
- [ ] Pass
- [ ] Fail

**Response:**

### 9.5 Double
**Steps:** Add `Weight`: Double, default `1.5`.
**Expected:** Saved and generated as `double`.
- [ ] Pass
- [ ] Fail

**Response:**

### 9.6 Bool
**Steps:** Add `Active`: Bool, default true.
**Expected:** The default is a true/false switch, not a text box.
- [ ] Pass
- [ ] Fail

**Response:**

### 9.7 Dates and times
**Steps:** Add `CreatedAt` (DateTime), `ReleaseDate` (Date) and `OpensAt` (Time). Give each a
valid default and an invalid one.
**Expected:** Each input shows a sample format; invalid values are refused.
- [ ] Pass
- [ ] Fail

**Response:**

### 9.8 Guid
**Steps:** Add `ExternalId`: Guid. Try the defaults `not-a-guid` and a real Guid.
**Expected:** Only the real Guid is accepted.
- [ ] Pass
- [ ] Fail

**Response:**

### 9.9 Label, description and display format
**Steps:** On a property, set Label ("Unit price"), Description, and a display format.
**Expected:** The label shows in the property list instead of the name, and all three are kept
after saving.
- [ ] Pass
- [ ] Fail

**Response:**

### 9.10 Indexed and Unique
**Steps:** Mark `Name` Indexed, then Unique.
**Expected:** The list shows "· unique". The migration creates an index (a unique one).
- [ ] Pass
- [ ] Fail

**Response:**

### 9.11 Invalid property names
**Steps:** Try the names `1st`, `class`, `Id`, a name already used in the model, and an empty name.
**Expected:** Each is refused with a message next to the field.
- [ ] Pass
- [ ] Fail

**Response:**

### 9.12 Rename a property
**Steps:** On a saved property with data, **Rename** it (for example `Name` → `Title`) and save.
**Expected:** The change is shown as a rename, not a drop and add. Existing rows keep their
values.
- [ ] Pass
- [ ] Fail

**Response:**

### 9.13 Remove a property
**Steps:** **Remove property** on a saved property and save.
**Expected:** The review marks it as destructive and needs the "I understand…" confirmation.
- [ ] Pass
- [ ] Fail

**Response:**

---

## 10. Model builder: relations

Add a second model, `OrderLine`, in the same category.

### 10.1 Has-one relation
**Steps:** On OrderLine, add a relation `Product`: kind has one, target Product.
**Expected:** It's saved. The generated code has a `Product` navigation and a `ProductId` key.
- [ ] Pass
- [ ] Fail

**Response:**

### 10.2 Has-many with the other side
**Steps:** On Product, add `OrderLines`: has many, target OrderLine, and for "Other side" choose
the existing `OrderLine.Product`.
**Expected:** Both sides are linked; the other side updates to match.
- [ ] Pass
- [ ] Fail

**Response:**

### 10.3 Create the other side automatically
**Steps:** Add a relation and pick a "New: …" item under "Other side".
**Expected:** The matching relation is added to the target model.
- [ ] Pass
- [ ] Fail

**Response:**

### 10.4 Turn a property into a relation, and back
**Steps:** On a property, choose **Make it a relation**; then on a relation, **Make it a value
property**.
**Expected:** It moves to the other tab with its name.
- [ ] Pass
- [ ] Fail

**Response:**

### 10.5 Relations follow the provider
**Steps:** In a MongoDB or LiteDB project, add a relation.
**Expected:** Only what the provider supports is offered (for example, no many-to-many without
navigations), with an explanation.
- [ ] Pass
- [ ] Fail

**Response:**

---

## 11. Saving and building

### 11.1 Review changes
**Steps:** After the edits above, **Save and build** (or **Save, build and migrate**).
**Expected:** "Review changes" lists each change with its risk: Safe, Risky or Destructive. Safe
changes need no confirmation.
- [ ] Pass
- [ ] Fail

**Response:**

### 11.2 Validation errors block saving
**Steps:** Leave a property name empty and try to save.
**Expected:** "Fix these before saving:" lists the issue, linked to the field. Nothing is saved.
- [ ] Pass
- [ ] Fail

**Response:**

### 11.3 Risky changes need confirmation
**Steps:** Make a destructive change (9.13). Try to save without ticking the confirmation, then
with it.
**Expected:** It can't save until "I understand these changes affect existing data" is ticked.
- [ ] Pass
- [ ] Fail

**Response:**

### 11.4 Commit message
**Steps:** Enter a commit message in the review and save.
**Expected:** History shows the commit with your message and your name.
- [ ] Pass
- [ ] Fail

**Response:**

### 11.5 Build log
**Steps:** Watch the build after saving.
**Expected:** The build shows "Building…" with a live log, then succeeds. On a relational database,
a migration is created and applied to Development.
- [ ] Pass
- [ ] Fail

**Response:**

### 11.6 A failed build is reported
**Steps:** Stop the database server (PostgreSQL/SQL Server/MySQL projects) or otherwise force a
failure, then save.
**Expected:** The build is marked Failed, with the reason in the log. The model isn't left half
saved.
- [ ] Pass
- [ ] Fail

**Response:**

### 11.7 Someone else saved first
**Steps:** Open the Model builder in two windows. Save a change in one, then try to save a
different change in the other.
**Expected:** The second save is refused because the model changed; reloading shows the first
change.
- [ ] Pass
- [ ] Fail

**Response:**

### 11.8 Read-only roles
**Steps:** As an Editor or Viewer, open the Model builder.
**Expected:** Everything is visible but can't be changed or saved.
- [ ] Pass
- [ ] Fail

**Response:**
