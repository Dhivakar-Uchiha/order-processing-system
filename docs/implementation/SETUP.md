# Setup

Two ways: with Docker, which is recommended, or with your own PostgreSQL. Every setting is described in [CONFIGURATION.md](CONFIGURATION.md).

Tried on Windows 11 with Docker Desktop. The commands for macOS and Linux use the same tools but were not run there.

## With Docker

Follow the [quick start](../../README.md#quick-start). In short:

```bash
cp .env.example .env          # then fill in CurrencyCode, AdminPassword and DB_PASSWORD
docker compose up --build --detach
docker compose ps             # app is "Up", db is "healthy"
```

| | Windows | macOS | Linux |
|---|---|---|---|
| Docker | Docker Desktop with WSL 2 | Docker Desktop | Docker Engine with the Compose plugin |

Compose creates two containers (`app`, `db`), a network for them alone, and two volumes: `data` for the database and `logs` for the system log. Only `app` has a port.
The database account of the application, `order_app`, owns only its own database and is no administrator.

## Without Docker

You need the .NET SDK 10 (10.0.200 or later) and PostgreSQL 18.

| | Windows | macOS | Linux |
|---|---|---|---|
| .NET SDK | `winget install Microsoft.DotNet.SDK.10` | Installer from [dotnet.microsoft.com](https://dotnet.microsoft.com/download) | [Packages or script](https://learn.microsoft.com/dotnet/core/install/linux) |
| PostgreSQL 18 | [Installer](https://www.postgresql.org/download/windows/) | [Installer](https://www.postgresql.org/download/macosx/) | [Packages](https://www.postgresql.org/download/linux/) |

**1. Create the account and the database.** As the administrator of PostgreSQL, for example with `psql -U postgres`:

```sql
CREATE ROLE order_app LOGIN PASSWORD 'YOUR-DB-PASSWORD' NOSUPERUSER NOCREATEDB NOCREATEROLE;
CREATE DATABASE order_processing OWNER order_app;
REVOKE ALL ON DATABASE order_processing FROM PUBLIC;
```

**2. Protect the log of PostgreSQL.** Otherwise it writes the values of refused rows, such as user names and password hashes:

```sql
ALTER SYSTEM SET log_error_verbosity = 'terse';
ALTER SYSTEM SET log_min_error_statement = 'panic';
SELECT pg_reload_conf();
```

**3. Set the values and start.** In the folder of the repository:

```powershell
# PowerShell
$env:ConnectionStrings__Database = "Host=127.0.0.1;Port=5432;Database=order_processing;Username=order_app;Password=YOUR-DB-PASSWORD"
$env:CurrencyCode = "INR"
$env:AdminPassword = "YOUR-ADMIN-PASSWORD"
$env:ASPNETCORE_URLS = "http://127.0.0.1:8080"
dotnet run --project src/OrderProcessing --configuration Release --no-launch-profile
```

```bash
# bash
export ConnectionStrings__Database="Host=127.0.0.1;Port=5432;Database=order_processing;Username=order_app;Password=YOUR-DB-PASSWORD"
export CurrencyCode=INR AdminPassword=YOUR-ADMIN-PASSWORD ASPNETCORE_URLS=http://127.0.0.1:8080
dotnet run --project src/OrderProcessing --configuration Release --no-launch-profile
```

The system log is written to the folder `logs`, or to the folder in `LogFolder`.

**With Visual Studio 2026**: set the same variables in PowerShell and start it from there, so that it knows them: `start OrderProcessing.slnx`. `OrderProcessing` is the startup project; press Ctrl+F5, or F5 for the debugger.
Visual Studio then writes `Properties/launchSettings.json` with an address of its own and the environment Development, so the [Swagger page](API.md#try-it-in-the-browser-with-swagger) is there.
It may ask whether to trust two certificates. They are only for the `https` address: you can answer No and use the `http` address.
Git ignores `launchSettings.json`, and `--no-launch-profile` in the commands above keeps it away from a start in the terminal.

## The first start

It happens once, and two instances that start together do not disturb each other:

1. All settings are checked.
2. The migrations bring the tables up to date.
3. The currency and a new signing key are saved.
4. Five sample products are created, and the Admin with the user name `admin`.
5. The port opens, and the background job starts.

## Migrations

The application applies them itself at each start. There is nothing to run by hand. Only after a change of the model a developer writes a new one:

```bash
dotnet tool restore
dotnet ef migrations add NameOfTheChange --project src/OrderProcessing --output-dir Platform/Database/Migrations
dotnet ef migrations script --project src/OrderProcessing     # shows the SQL for the review
```

## Operation

**New version**: `docker compose up --build --detach`. The data stay. To go back, check out the earlier version and start it in the same way; migrations only add.

**Read the system log**: one file for each hour, one JSON entry in each line.

```bash
docker compose cp app:/logs ./logs
```

Worth looking at: `job_finished` in each interval, `request_failed` and `audit_entry_not_written`. `docker compose logs app` shows only start and stop.

### Replace the signing key

If the key has become known: stop the application, replace the key, start again. All old tokens then count no more. On a live system a person must review this change first.

```bash
docker compose stop app
docker compose exec db psql -U postgres -d order_processing -c "UPDATE system_state SET signing_key = sha256((gen_random_uuid()::text || gen_random_uuid()::text)::bytea)"
docker compose start app
```

### Remove everything

```bash
docker compose --profile tests down --volumes   # DELETES all data and logs of this project for good
```

## Before real use

TLS in front of the application, a secret store, a backup with a tried restore, migrations as a step of their own, and the PDPA compliance review.
[INFRASTRUCTURE_DESIGN.md](../design/INFRASTRUCTURE_DESIGN.md) names the details. A person must review every key and every network rule of a live system.
