# Infrastructure Design: Order Processing System

| Version | Status | Approved on | Author and project owner |
|---|---|---|---|
| 3 | Approved | 01/01/2027 | Dhivakar Sathiyamoorthi |

Only a local setup is built. There is no cloud, no server on the internet and no cost.

## Workload

Real numbers are unknown. Assumed: 100,000 stored orders and 20 callers at once (NFR-001). One computer is enough for that; the measured values are in `TEST_RESULTS.md`, "Speed".

## Environments

| Environment | Application | Database | Data |
|---|---|---|---|
| Assessor, demonstration | Container, port 8080 of the own computer | Container without a port to the outside | Volume; samples only |
| Development | `dotnet run` | Container `order-processing-dev-db`, port 5433 of the own computer | Volume; invented data |
| Automatic tests | Started by the tests | Any PostgreSQL 18 named by a setting; with Compose the service `test-db` | New database for each test class, removed afterwards |

## Parts

```mermaid
flowchart LR
  U[Own computer] -->|127.0.0.1:8080| W[app: ASP.NET Core 10, not root]
  W -->|network of Compose, account order_app| D[(db: PostgreSQL 18)]
  D --- V1[(volume: data)]
  W --- V2[(volume: system log)]
  T[Tests] -.->|127.0.0.1:5434, only with the profile tests| X[(test-db: PostgreSQL 18)]
```

| Part | Setting | Reason |
|---|---|---|
| `app` | Built from `mcr.microsoft.com/dotnet/sdk:10.0`, runs on `mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled` as user `app`; read-only file system except the log; 512 MB | Small image without a shell, no administrator rights |
| `db` | `postgres:18.7`, 512 MB. Ready check: `pg_isready -h 127.0.0.1 -U order_app -d order_processing` | Official image with a fixed version. The check goes over the network address: during the first setup the database answers only inside the container, so a check without `-h` says "ready" too early |
| `db`, `test-db` and the development container; an own PostgreSQL as the guide says | Started with `log_error_verbosity=terse` and `log_min_error_statement=panic` | Otherwise PostgreSQL writes user names and password hashes of refused rows into its log (SEC-017) |
| `test-db` | Same image, no volume, only with `--profile tests`; its password is also `DB_PASSWORD` from `.env` | Tests never touch the demonstration data, and no password stands in a file of the repository |
| `app`, stopping | `stop_grace_period: 30s`; the application waits at most 20 seconds for the job | The open batch can end (`SOFTWARE_DESIGN.md`, "Background jobs") |

The volume of the database is mounted at `/var/lib/postgresql`, the place that the image of version 18 uses.

**Accounts of the database**: the image needs a password for the administrator `postgres` at its first start, so Compose hands it `DB_PASSWORD`. A script
in `/docker-entrypoint-initdb.d` (`docker/db/01_order_app.sh`; `.gitattributes` keeps its line ends as LF, because it would not run with the ones of Windows) then runs once: it creates `order_app` with this password, which owns only the database of this project and is no
administrator, and as its last step it removes the password of `postgres` (`ALTER ROLE postgres PASSWORD NULL`). After that nobody can sign in as
administrator over the network. `POSTGRES_HOST_AUTH_METHOD=trust` is never used. A test checks that
`order_app` can work and that the administrator is refused over the network (TC-081). The test database uses its
administrator, because tests create and remove databases.

## Configuration and secrets

`.env.example` is in the repository, without values for secrets. The person copies it to `.env`, which Git ignores, and fills in three values:

| Value | Without it, or if it is left empty |
|---|---|
| `CurrencyCode`. There is no default. The guide asks the person to choose, for example SGD or INR, before the first start | The application stops and names the setting, with INR and SGD as examples |
| `AdminPassword`, 12 to 128 characters, in single quotes, so that Compose does not change a `$` | It runs without an Admin; nobody can ship an order or change a product |
| `DB_PASSWORD`, a new random one of letters and digits, because it becomes part of a connection string | Compose stops before anything starts and names the value |

Four technical settings belong to the computer and not to the business. Compose sets them; with `dotnet run` the person does:

| Setting | Meaning |
|---|---|
| `ConnectionStrings__Database` | Address, account and password of the database |
| `LogFolder` | Folder of the system log |
| `ASPNETCORE_ENVIRONMENT` | `Development` adds the Swagger page (D-017). Compose and the program use `Production` if it is not set |
| `ConnectionStrings__TestDatabase` | Only for the tests: the database server on which they create their databases |

All other settings of the requirements can be added with their names; without them the defaults count. In real use the secrets come from a secret store, for example
Azure Key Vault with a managed identity, not from a file.

## Start, update and way back

1. `docker compose up --build`. Compose waits until the database answers, then starts the application.
2. The application checks its settings, brings the tables up to date, creates what is missing, and then opens its port.
3. New version: the same command. Way back: check out the earlier version and start it again; migrations only add. This way was never tried. It works only if the earlier version can live with the new tables: a new column must be allowed to be empty or have a default. The migrations at the start cannot be switched off.
4. `docker compose down` keeps the data. `docker compose down --volumes` deletes them for good; the guide warns about it.

## Observability

- System log: JSON lines in the volume `logs`, one file for each hour, removed after `LogRetentionDays`. The guide shows how to read it.
- What is worth looking at: `job_finished` in each interval, `request_failed`, `audit_entry_not_written`.
- `docker compose logs` shows only start and stop messages, so that nothing with an account ID is kept there for longer than allowed.
- No measuring service and no alarms, because no requirement asks for them.

## Failure and recovery

| What fails | What a caller sees | How it comes back |
|---|---|---|
| Application | No connection | Compose starts it again (`restart: on-failure`, at most 5 times, so that a wrong setting does not repeat for ever) |
| Database | 503 | The application connects again by itself |
| One instance is frozen but not ended, for example a paused container, in the middle of a run | Only who cancels an order of the open batch gets 503 `try_again`. The other instances write `job_skipped`, "another run works" | Its connection stays open and keeps the lock of the job. The run goes on when the instance does; if it does not, a person ends it, which frees the lock |
| Computer | Nothing | `docker compose up`; the data are on the volume |
| Volume lost | Empty system | No backup exists. Before real use: a daily backup and a tried restore |

## Before real use

Not planned now: TLS in front of the application together with the rule for forwarded addresses (`SECURITY_DESIGN.md`, "Limits and later"), a short TCP keepalive, so
that the lock of the job also becomes free when a whole computer disappears from the network, a time limit for idle connections of the job, so that a frozen instance cannot keep this lock, a secret store, migrations as a separate step, backup, a private network for the database, a database account for the application that does not own the tables, and the PDPA compliance
review. Any deployment, network rule or key for a live system needs a review by a person first.
