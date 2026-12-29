# Running Gears in Docker

Gears needs a database: PostgreSQL, SQL Server, MySQL or SQLite. There's a compose file for each,
and one that adds OpenSearch or Elasticsearch. All of them take their settings from one `.env`.

## Start

From the repository's folder:

```
cp .env.example .env          # then change GEARS_DB_PASSWORD
docker compose up -d
docker compose logs gears     # the first start prints the setup link
```

Open http://localhost:8080. The setup link's code (`/setup?code=…`) makes the first admin. If the
link in the log starts with `http://[::]:8080`, use `http://localhost:8080` in its place.

`docker-compose.yaml` runs the provider `GEARS_DB_PROVIDER` names, PostgreSQL when it isn't set.

## The compose files

| Database | Gears and its database | With OpenSearch | With Elasticsearch |
|---|---|---|---|
| PostgreSQL 17 | `PgSql/docker-compose.yaml` | `PgSql/docker-compose-pgsql-opensearch.yaml` | `PgSql/docker-compose-pgsql-elasticsearch.yaml` |
| SQL Server 2022 | `MsSql/docker-compose.yaml` | `MsSql/docker-compose-mssql-opensearch.yaml` | `MsSql/docker-compose-mssql-elasticsearch.yaml` |
| MySQL 8.4 | `MySql/docker-compose.yaml` | `MySql/docker-compose-mysql-opensearch.yaml` | `MySql/docker-compose-mysql-elasticsearch.yaml` |
| SQLite | `Sqlite/docker-compose.yaml` | `Sqlite/docker-compose-sqlite-opensearch.yaml` | `Sqlite/docker-compose-sqlite-elasticsearch.yaml` |

To run one of them, name it and `.env`:

```
docker compose --env-file .env -f docker/MsSql/docker-compose-mssql-opensearch.yaml up -d
```

- **Don't leave out `--env-file .env`.** With `-f`, Compose looks for `.env` beside the compose
  file, doesn't find it, and uses the defaults without saying so.
- **Use the same `-f` for every command** (`logs`, `down`, …).
- **The file decides the provider**, whatever `GEARS_DB_PROVIDER` says.
- **To run Gears without this repository**, copy a provider's `docker-compose.yaml` and your `.env`
  into a folder and run `docker compose up -d` there. The search files need the others beside them.

`docker/docker-compose.yaml` is something else: the search engines alone, for a Gears that runs
outside Docker.

## Settings

| Setting | Default | What |
|---|---|---|
| `GEARS_HOST` | none | The host name people use, `gears.domain.com`. See [The address](#the-address). |
| `GEARS_SCHEME` | `https` | `http` when nothing in front of Gears ends TLS. |
| `GEARS_DB_PROVIDER` | `PgSql` | `PgSql`, `MsSql`, `MySql` or `Sqlite`, spelled so. |
| `GEARS_DB_NAME` | `gears` | The database. For SQLite, the file, without `.db`. |
| `GEARS_DB_HOST` | the file's own database | The database server. For SQLite, the folder in the container (`/app/data`). |
| `GEARS_DB_USER` | `gears`; `sa` for SQL Server | The user. Not for SQLite. |
| `GEARS_DB_PASSWORD` | `change-me`; `Change-me-1` for SQL Server | The password. Not for SQLite. |
| `DB_ARGS` | none; `TrustServerCertificate=True` for SQL Server | More for the connection string, separated by `;`. Setting it replaces the default. |
| `GEARS_DB_PUBLISH_PORT` | 5432, 1433 or 3306 | The port on this machine the database answers at. |
| `BIND_ADDRESS` | `127.0.0.1` | Where the database and search ports listen. `0.0.0.0` opens them to your network. |
| `GEARS_PORT` | `8080` | The port on this machine Gears answers at. |
| `GEARS_DATA_PATH` | a volume, `gears-data` | A folder for Gears' files. A relative one starts from the compose file's folder. |
| `GEARS_IMAGE` | `jacobdahlke114/gears:beta` | The image. |
| `GEARS_LICENSING_MODE` | `Dev` | `Dev` or `Platform`. |
| `GEARS_DEV_EDITION` | `Enterprise` | The edition `Dev` licenses: `Community`, `Department` or `Enterprise`. |
| `MSSQL_PID` | `Express` | SQL Server's edition. `Developer` isn't licensed for production. |
| `OPENSEARCH_PORT`, `DASHBOARDS_PORT`, `ELASTICSEARCH_PORT` | 9200, 5601, 9201 | The search engines' ports on this machine. |

The compose files make the connection string from the `GEARS_DB_*` parts, and give the same name,
user and password to the database container.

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
(`BIND_ADDRESS`).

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
- Also uncomment `Gears__TrustedProxies__0` in the compose file and set it to the proxy's address or
  network. Without it, everyone seems to come from the proxy and shares one sign-in rate limit.
- With an HTTPS address, sign-in cookies are sent over HTTPS only, so signing in at
  `http://{another name}:8080` no longer works.
- On a network without TLS: `GEARS_SCHEME=http` and `GEARS_HOST=nas.local:8080`.

Leave `GEARS_HOST` unset to try Gears on this machine: it then uses each request's own address.

## OpenSearch and Elasticsearch

The search files start the engine; a project uses it through a credential in its environment's
Vault:

1. Add an **OpenSearch** or **Elasticsearch** credential with the address
   `http://host.docker.internal:9200`, and no user, password or API key.
2. Use Automation's **Set up search** template with it.

- **Why that address:** Gears takes plain HTTP only to its own machine or to `host.docker.internal`,
  so `http://opensearch:9200` is refused. In these files, `host.docker.internal` is the search
  container. Gears therefore can't use that name for something running on your computer; give that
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
docker compose up -d --no-deps gears
```

A port other than the usual one goes in `DB_ARGS` for PostgreSQL and MySQL (`DB_ARGS=Port=5433`), and
in the host for SQL Server (`GEARS_DB_HOST=db.domain.com,1434`). For a SQL Server with a trusted
certificate, set `DB_ARGS=Encrypt=True`, so its certificate is checked.

## Everyday commands

```
docker compose logs -f gears                 # follow the log
docker compose pull && docker compose up -d  # update
docker compose down                          # stop; the data is kept
docker compose down -v                       # stop, and delete every volume: all the data
docker compose exec gears gears-entrypoint dotnet Gears.Server.dll reset-admin you@example.com
```

**Back up** the database and Gears' files (`gears-data`, or `GEARS_DATA_PATH`) together: the files
hold the keys that decrypt the secrets in the database, and the projects' repositories.

**Changing provider** starts with an empty database; nothing is moved. Through `docker-compose.yaml`,
all providers also share one `gears-data` volume, so run `docker compose down -v` before changing
`GEARS_DB_PROVIDER` if you don't need what's there. The files under `docker/MsSql`, `docker/MySql` and
`docker/Sqlite` each have volumes of their own.
