# The Studio's sidebar and a project dashboard: a plan (2026-11-29, decided)

The Studio's sidebar should keep Gears' own menus apart from the project's. Selecting a project
should land on a dashboard: a short summary of the project, not a control center.

## What there is today

- **The sidebar** (App.vue, TShell from Gears UI) lists the project's menu groups, then
  Administration, all in one list. Its footer (Account, the signed-in user) already sits at the
  bottom.
- **Opening a project** goes to its first section, Models.
- **What a dashboard needs mostly exists already:**
  - The app: its status, commit, start and stop (`/environments/{kind}/app`, `/app/start`, `/app/stop`).
  - The Workers: each one's status, commit, and its own start and stop (`/worker`, `/workers/{id}/start|stop`).
  - What's saved and not built yet (`/build`, BuildPreview).
  - Saves (`/commits`), builds (`/builds`), and an environment's releases (`/releases`), which are
    its builds and promotions.
  - Gears' version (LicenseService.GearsVersion), and the Ternary.Data version this Gears ships
    and the project pins (Directory.Packages.props).
- **Missing:** an endpoint that puts the versions side by side.

## Decisions (the user, 2026-11-29)

1. **The sidebar has two containers.** Without a project, the Gears container (Administration)
   is at the top. With one, the project's container is at the top and the Gears container moves
   to the bottom, above the footer.
2. **The project entry** heads the project's container: the project's name, linking to its dashboard.
   Opening a project lands there.
3. **The dashboard is about the top bar's environment,** like every other page. Switching there
   switches the dashboard.
4. **The versions box flags what's behind, and each flag offers one fix right there:** Build, Restart
   or Update packages, with the same confirmations as elsewhere.
5. **Workers get a row each:** the count and how many are running in the heading, then each
   Worker's status with its own play and stop.
6. **The change log holds the last 10 saves, builds and promotions,** merged by time. App and
   Worker starts and stops aren't recorded, so they're left out.

## The dashboard

- **Heading:** the environment's name, large, with its description and its commit
  (applied when, release number).
- **App card** (projects with an Application):
  - Its status (Running, Stopped, Starting, Failed and its message) and since when.
  - Play or stop, for Builders.
  - Open the app.
- **Workers card** (projects with a Worker): "3 Workers, 2 running", then one row per Worker
  (its id, who runs it, its status, its commit) with play or stop, for Builders.
- **Versions card**, one row per part, each with its version or commit and a flag when behind:

  | Part | Shown | Behind when | Fix |
  |---|---|---|---|
  | Gears | the server's version | (never) | — |
  | Gears UI | the version the Studio was built with | (never) | — |
  | Ternary.Data | the version the project pins | it's older than this Gears ships | Update packages (Development) |
  | Saved changes | saves since the last build | any aren't built (Development) | Build |
  | Database | the environment's commit | Development's head is newer and isn't promoted (other environments) | link to Promote |
  | App | the commit it runs | it's older than the environment's commit | Restart |
  | Each Worker | the commit it runs | it's older than the environment's commit | Restart |

- **Change log:** the last 10 saves, builds and promotions. Each shows its time, who did it and
  what it was; builds also show how they ended. A link goes to History for more.

## Steps

1. **Sidebar split.**
   - Studio: build two NavItem lists. With a project open, Administration moves into the footer
     container, above Account.
   - Gears UI: TShell gains no props. If the footer needs a divider, it's CSS in the Studio.
   - Add a project entry (its name, the dashboard link) at the top of the project's list.
   - Playwright: the order of the sidebar's items, with and without a project.
2. **Dashboard route and shell.**
   - An `overview` section that's the project's default (`/projects/{id}` lands there).
   - The project entry and the project switcher go to it.
   - Heading with the environment's name. App card with start and stop.
3. **Workers card:** per-Worker rows, with start and stop.
4. **Versions endpoint and card:**
   - `GET /projects/{id}/environments/{kind}/versions`: Gears, Ternary.Data shipped and pinned,
     the environment's commit, Development's head, the app's and Workers' commits.
   - The card's flags and fixes.
   - Server tests for the endpoint.
5. **Change log:** merge commits, builds and releases (last 10). Then the e2e tests for the
   dashboard (mocked API), and checks in light and dark.
