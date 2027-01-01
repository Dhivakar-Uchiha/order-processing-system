# Setup

Two ways: with Docker, or with your own PostgreSQL. **Take Docker if you can**: it brings a PostgreSQL for this project alone, with the right settings, and changes nothing else on the computer. Every setting is described in [CONFIGURATION.md](CONFIGURATION.md).

Tried on Windows 11 with Docker Desktop. The commands for macOS and Linux use the same tools but were not run there.

## With Docker

Follow the [quick start](../../README.md#quick-start). In short:

```powershell
if (-not (Test-Path .env)) { Copy-Item .env.example .env }   # PowerShell
```

```bash
[ -e .env ] || cp .env.example .env                          # bash
```

Fill in `CurrencyCode`, `AdminPassword` and `DB_PASSWORD` in `.env`, then:

```bash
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

**1. Create the account and the database.** As the administrator of PostgreSQL, in `psql -U postgres`:

```sql
CREATE ROLE order_app LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE;
\password order_app
CREATE DATABASE order_processing OWNER order_app;
REVOKE ALL ON DATABASE order_processing FROM PUBLIC;
```

`\password` asks for the password and does not show it. Type these lines one after the other. Use only letters and digits, because the password becomes a part of the connection string.

**2. Protect the log of PostgreSQL.** Otherwise it writes the values of refused rows, such as user names and password hashes, and no log may hold them (SEC-017). In the same `psql`:

```sql
ALTER DATABASE order_processing SET log_error_verbosity = 'terse';
ALTER DATABASE order_processing SET log_min_error_statement = 'panic';
```

This changes only the new connections to this one database. Other databases of the server keep their log. By default only a superuser may set these two values; `order_app` may not, although it owns the database.
On a shared server ask its administrator for the two lines. Do not use `ALTER SYSTEM` there: it takes the details out of the log of every program on the server.
Check it as `order_app`: `SHOW log_error_verbosity;` gives `terse`, and `SHOW log_min_error_statement;` gives `panic`.

**3. Set the values and start.** In the folder of the repository. The first two lines ask for the passwords and do not show them; run each of them alone.

```powershell
# PowerShell
$dbPassword = Read-Host "Password of order_app" -AsSecureString
$adminPassword = Read-Host "New password of the Admin" -AsSecureString
```

```powershell
$env:ConnectionStrings__Database = "Host=127.0.0.1;Port=5432;Database=order_processing;Username=order_app;Password=" + [Net.NetworkCredential]::new("", $dbPassword).Password
$env:AdminPassword = [Net.NetworkCredential]::new("", $adminPassword).Password
$env:CurrencyCode = "SGD"
$env:ASPNETCORE_URLS = "http://127.0.0.1:8080"
dotnet run --project src/OrderProcessing --configuration Release --no-launch-profile
```

```bash
# bash
printf 'Password of order_app: '; IFS= read -rs dbPassword; echo
printf 'New password of the Admin: '; IFS= read -rs AdminPassword; echo
```

```bash
export ConnectionStrings__Database="Host=127.0.0.1;Port=5432;Database=order_processing;Username=order_app;Password=$dbPassword"
export AdminPassword CurrencyCode=SGD ASPNETCORE_URLS=http://127.0.0.1:8080
dotnet run --project src/OrderProcessing --configuration Release --no-launch-profile
```

The variables live as long as this terminal. Close it afterwards: they would also win over `.env` at a later start with Docker.

The system log is written to `src/OrderProcessing/logs`, because `dotnet run` starts the program in the folder of the project. `LogFolder` names another folder. Git ignores this folder.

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
dotnet ef migrations script --idempotent --project src/OrderProcessing     # shows the SQL for the review
```

## Operation

**New version**: `docker compose up --build --detach`. The data stay. The migrations at the start cannot be switched off.
To go back, check out the earlier version and start it in the same way. This was never tried. It works only while each column that a migration has added may be empty or has a default, because the earlier version does not fill it.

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
