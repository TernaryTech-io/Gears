# Running Gears in Docker

Gears is two images: the **server** (`ghcr.io/ternarytech-io/gears.server`), which is the API, and the
**Studio** (`ghcr.io/ternarytech-io/gears.studio`), which is what people open. `docker-compose.yaml` runs both
with a database, and a search engine if you want one. All settings are in `.env`.

## Start

From the repository's folder:

```
cp .env.example .env          # then change GEARS_DB_PASSWORD
docker compose up -d
docker compose logs server    # the first start prints the setup link
```

Open http://localhost:8080. The setup link's code (`/setup?code=…`) makes the first admin. If the
link in the log starts with `http://[::]:8080`, use `http://localhost:8080` in its place.

## Database and search engine

Two settings in `.env` pick what runs beside Gears:

| `GEARS_DB_PROVIDER` | Database |
|---|---|
| `PgSql` (the default) | PostgreSQL 17 |
| `MsSql` | SQL Server 2022 |
| `MySql` | MySQL 8.4 |
| `Sqlite` | SQLite: a file with Gears' data, and no database container |

| `GEARS_SEARCH_PROVIDER` | Search engine |
|---|---|
| unset | None |
| `opensearch` | OpenSearch 3, and OpenSearch Dashboards |
| `elasticsearch` | Elasticsearch 9 |

The server image is the same for every database: it has all the providers in it.

The files behind this are `docker/{database}/compose.yaml`, `opensearch.yaml` and `elasticsearch.yaml`,
with what they share in `docker/gears.yaml` and `docker/search/`. Always run `docker-compose.yaml`,
not those: their paths start from the repository's folder. To run Gears on a server, copy
`docker-compose.yaml`, `docker/` and `.env` there.

## Settings

| Setting | Default | What |
|---|---|---|
| `GEARS_HOST` | none | The host name people use, `gears.domain.com`. See [The address](#the-address). |
| `GEARS_SCHEME` | `https` | `http` when nothing in front of Gears ends TLS. |
| `GEARS_TRUSTED_PROXY` | none | The address or network of the reverse proxy in front of Gears. |
| `GEARS_DB_PROVIDER` | `PgSql` | `PgSql`, `MsSql`, `MySql` or `Sqlite`, spelled so. |
| `GEARS_DB_NAME` | `gears` | The database. For SQLite, the file, without `.db`. |
| `GEARS_DB_HOST` | the database container | The database server. For SQLite, the folder in the container (`/app/data`). |
| `GEARS_DB_USER` | `gears`; `sa` for SQL Server | The user. Leave it unset for the SQL Server container, which has only `sa`. Not for SQLite. |
| `GEARS_DB_PASSWORD` | `change-me`; `Change-me-1` for SQL Server | The password. Not for SQLite. |
| `DB_ARGS` | none; `TrustServerCertificate=True` for SQL Server | More for the connection string, separated by `;`. Setting it replaces the default. |
| `GEARS_DB_PUBLISH_PORT` | 5432, 1433 or 3306 | The port on this machine the database answers at. |
| `GEARS_SEARCH_PROVIDER` | none | `opensearch` or `elasticsearch`. |
| `OPENSEARCH_PORT`, `DASHBOARDS_PORT`, `ELASTICSEARCH_PORT` | 9200, 5601, 9201 | The search engines' ports on this machine. |
| `BIND_ADDRESS` | `127.0.0.1` | Where the database and search ports listen. `0.0.0.0` opens them to your network. |
| `GEARS_PORT` | `8080` | The port on this machine Gears answers at. |
| `GEARS_SERVER_VERSION`, `GEARS_STUDIO_VERSION` | `latest` | The images' versions. |
| `GEARS_DATA_PATH` | a volume, `gears-data` | A folder for Gears' files, `./gears-data`. |
| `GEARS_LICENSING_MODE` | `Dev` | `Dev` or `Platform`. |
| `GEARS_DEV_EDITION` | `Enterprise` | The edition `Dev` licenses: `Community`, `Department` or `Enterprise`. |
| `MSSQL_PID` | `Express` | SQL Server's edition. `Developer` isn't licensed for production. |

The connection string is made from the `GEARS_DB_*` parts, and the database container gets the same
name, user and password.

**Passwords:**
- Put one with a `$`, a `#` or a space in single quotes: `GEARS_DB_PASSWORD='pa$$ #1'`.
- It can't have a double quote (`"`) in it.
- SQL Server wants 8 characters or more, of three kinds: upper case, lower case, digit, symbol.
  With a weaker one its container stops, and Gears never starts.
- The database takes its password when its volume is first made. Changing `.env` afterwards doesn't
  change it there, and Gears can't sign in until you change it in the database too.

**From an older `.env`:** `GEARS_DB_CONNECTION_STRING` and `POSTGRES_DB`, `POSTGRES_USER` and
`POSTGRES_PASSWORD` are no longer read. Put their values in `GEARS_DB_NAME`, `GEARS_DB_USER` and
`GEARS_DB_PASSWORD`; PostgreSQL's data stays where it is. Its port now listens on this machine only
(`BIND_ADDRESS`). `GEARS_IMAGE` isn't read either: the one image is now two. The first time, run
`docker compose up -d --remove-orphans`, which removes the old `gears` container (not its data).

## The address

Identity providers send people back only to the exact address registered with them, so Gears has to
know its own:

```
GEARS_HOST=gears.domain.com
```

That makes Gears' public address `https://gears.domain.com`, and Settings › Sign-in shows the
redirect addresses to register, such as
`https://gears.domain.com/api/auth/sso/{provider}/callback`. The first start's setup link uses it too.

- Include the port when it isn't the usual one: `GEARS_HOST=gears.domain.com:8443`.
- Gears doesn't do TLS itself: put a reverse proxy (Caddy, nginx, Traefik) in front, sending
  `gears.domain.com` to `GEARS_PORT`.
- Also set `GEARS_TRUSTED_PROXY` to the proxy's address or network: `172.16.0.0/12` for one on this
  machine or in another container. Without it, everyone seems to come from the proxy and shares one
  sign-in rate limit.
- With an HTTPS address, sign-in cookies are sent over HTTPS only, so signing in at
  `http://{another name}:8080` no longer works.
- On a network without TLS: `GEARS_SCHEME=http` and `GEARS_HOST=nas.local:8080`.

Leave `GEARS_HOST` unset to try Gears on this machine: it then uses each request's own address.

## OpenSearch and Elasticsearch

`GEARS_SEARCH_PROVIDER` starts the engine. A project uses it through a credential in its environment's
Vault:

1. Add an **OpenSearch** or **Elasticsearch** credential with the address
   `http://host.docker.internal:9200`, and no user, password or API key.
2. Use Automation's **Set up search** template with it.

- **Why that address:** Gears takes plain HTTP only to its own machine or to `host.docker.internal`,
  so `http://opensearch:9200` is refused. With a search engine running here, `host.docker.internal` is
  its container. Gears therefore can't use that name for something running on your computer; give that
  its network address.
- **Security is off** in these engines: no TLS and no users. They're for trying search out, or for a
  machine only you can reach. In production, use a cluster with HTTPS and a user, and put its
  address in the credential.
- **On Linux** they need `sudo sysctl -w vm.max_map_count=262144`.
- **Memory:** 512 MB of heap each by default (`OPENSEARCH_JAVA_OPTS`, `ELASTICSEARCH_JAVA_OPTS`).
- OpenSearch Dashboards is at http://localhost:5601.

## Your own database server

Set `GEARS_DB_HOST`, and the name, user and password, then start only Gears:

```
docker compose up -d --no-deps server studio
```

A port other than the usual one goes in `DB_ARGS` for PostgreSQL and MySQL (`DB_ARGS=Port=5433`), and
in the host for SQL Server (`GEARS_DB_HOST=db.domain.com,1434`). For a SQL Server with a trusted
certificate, set `DB_ARGS=Encrypt=True`, so its certificate is checked.

## Everyday commands

```
docker compose logs -f server                # follow the log
docker compose pull && docker compose up -d  # update to the latest versions
docker compose down                          # stop; the data is kept
docker compose down -v                       # stop, and delete every volume: all the data
docker compose exec server gears-entrypoint dotnet Gears.Server.dll reset-admin you@example.com
```

**Back up** the database and Gears' files (`gears-data`, or `GEARS_DATA_PATH`) together: the files
hold the keys that decrypt the secrets in the database, and the projects' repositories.

**Changing the database** starts with an empty one; nothing is moved. Gears' files stay in
`gears-data`, so if you don't need what's there, run `docker compose down -v` before changing
`GEARS_DB_PROVIDER`. After changing either provider, `docker compose up -d --remove-orphans` stops the
containers no longer used.

## Images

To run your own changes, build both images from the submodules, `src/Server` and `src/Studio`:

```
git submodule update --init
docker compose up -d --build
```

`docker compose pull` goes back to the published ones.

**How they're published:** every merge to main in Gears.Server or Gears.Studio releases that image
alone.

1. Gitea builds main, then tags the commit with the next version: the patch after the highest tag
   (`v0.1.0`, then `v0.1.1`). See `eng/release.sh` in each repository.
2. GitHub gets the tag with the mirror, and its workflow (`.github/workflows/publish.yml`) publishes
   the image to GitHub Packages: `ghcr.io/ternarytech-io/gears.server:0.1.1` (or `gears.studio`), and
   `latest`.

For a new minor or major version, raise `VersionPrefix` in the server's `Directory.Build.props`, or
`version` in the Studio's `package.json`.

The workflow signs in with GitHub's own token, so it needs no secret. GitHub makes a new package
private: after each image's first release, open it under the organization's Packages, then
**Package settings › Change visibility › Public**. While it's private, pulling it takes a
`docker login ghcr.io` with a token that has `read:packages`.

The two have versions of their own. When a change needs both, merge the server's first, so the Studio
never calls an API that isn't there yet.

**A new address on the server** outside `/api`, `/apps`, `/hooks`, `/scim` and `/docs` also needs a line in
the Studio's `docker/nginx.conf.template`, or the Studio answers it with its own page.
