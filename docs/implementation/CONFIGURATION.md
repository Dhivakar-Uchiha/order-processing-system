# Configuration

Settings are environment variables. With Docker they stand in the file `.env`, which Compose reads. They are read and checked once, at the start.

- **A variable of the same name in the terminal wins over `.env`**, for example a forgotten `ASPNETCORE_ENVIRONMENT`. Remove it with `Remove-Item env:ASPNETCORE_ENVIRONMENT` in PowerShell or
  `unset ASPNETCORE_ENVIRONMENT` in bash.
- In `.env` put a value with `$`, `#`, a quote or a space between single quotes: `AdminPassword='...'`. Write a single quote inside it as `\'`. Without them Compose replaces `$name` and cuts the value at ` #`.
- An empty value means the default.
- A wrong value stops the start with exit code 1. The message names **every** wrong setting and its rule, and never shows the value of a secret.
- Write numbers with digits only: `1000`, not `1,000`.

## Required

| Name | Allowed | Meaning |
|---|---|---|
| `CurrencyCode` | Three capital letters of a currency with two decimals, such as `INR` or `SGD` | Currency of all prices. It is saved at the first start, and another value later stops the application |
| `ConnectionStrings__Database` | Connection string of PostgreSQL with a `Host` | Compose builds it from `DB_PASSWORD`. Set it yourself only without Docker. See [Connections](#connections) |
| `AdminPassword` | 12 to 128 characters | Used only while there is no Admin. The start also works without it, but then nobody can ship an order or change a product; the system log warns with `no_admin` |

## Business limits

| Name | Default | Allowed | Meaning |
|---|---|---|---|
| `JobIntervalSeconds` | 300 | 1 to 3600 | Time between two starts of the background job |
| `MinimumOrderAgeSeconds` | 0 | 0 to 86400 | The job moves only orders that are at least this old |
| `MaxOrderLines` | 100 | 1 to 500 | Products in one order |
| `MaxLineQuantity` | 1000 | 1 to 100000 | Quantity of one product in an order |
| `DefaultPageSize` | 20 | 1 to 500 | Entries of a page if the caller names no size. Not above `MaxPageSize` |
| `MaxPageSize` | 100 | 1 to 500 | Largest page that a caller can ask for |

A lower limit counts for new orders only. Saved orders stay valid.

## Sessions and protection

| Name | Default | Allowed | Meaning |
|---|---|---|---|
| `SessionIdleSeconds` | 300 | 10 to 3600 | A session ends after this time without a request. Not above `SessionMaxSeconds` |
| `SessionMaxSeconds` | 3600 | 60 to 28800 | A session ends at the latest after this time |
| `RequestsPerMinute` | 120 | 1 to 10000 | Requests of one account |
| `SignInFailuresPerUserName` | 5 | 1 to 100 | Failures in 15 minutes. Then one attempt every 30 seconds is checked |
| `SignInFailuresPerSource` | 20 | 1 to 100 | Failures in 15 minutes for one address. Then the address waits 15 minutes |
| `SignInsPerUserName` | 10 | 1 to 100 | Successful sign-ins in 15 minutes. Then the name waits until the oldest one is 15 minutes old. Open sessions go on |
| `SignUpsPerSource` | 10 | 1 to 100 | Sign-ups in 15 minutes for one address |
| `LogRetentionDays` | 30 | 1 to 365 | Older files of the system log are deleted |

These counts are kept in the memory of each instance and start again with it.

**Addresses behind Docker**: Docker can show all callers with one address. Then `SignInFailuresPerSource` and `SignUpsPerSource` count all of them together, and 20 wrong passwords of one caller stop
the sign-in of everybody for 15 minutes. Open sessions go on. This matters as soon as others than you use the system.

**Which number for `SignInsPerUserName`?** One device needs at most about 3 sign-ins in 15 minutes, because a session ends only after 5 minutes without a request. If you lower `SessionIdleSeconds`, raise this number. The default of 10 is enough for several devices. Raise it if programs
share one account, or let them keep their token.

## Places and ports

| Name | Default | Meaning |
|---|---|---|
| `LogFolder` | `/logs` in the container; with `dotnet run` `src/OrderProcessing/logs` | Folder of the system log. Each instance needs its own |
| `ASPNETCORE_URLS` | none; the container listens on 8080 | Address of the API without Docker, for example `http://127.0.0.1:8080` |
| `ASPNETCORE_ENVIRONMENT` | `Production` | `Development` adds the [Swagger page](API.md#try-it-in-the-browser-with-swagger). A variable in the terminal wins over `.env`. It opens no function. Never use it for a system that others can reach |
| `DB_PASSWORD` | none, required by Compose | Password of the database account. It counts only while the volume `data` is new |
| `APP_PORT` | 8080 | Port of the API on this computer |
| `TEST_DB_PORT` | 5434 | Port of the database of the tests |
| `ConnectionStrings__TestDatabase` | none | Only for the tests: the PostgreSQL on which they create their databases |

## Connections

The requests use at most 80 connections to PostgreSQL. PostgreSQL allows 100 by default, so the background job, the start of an instance and an administrator still get one.
`Maximum Pool Size=...` in `ConnectionStrings__Database` sets another number. Several instances share the 100: give each a smaller number, or raise `max_connections` of PostgreSQL.

## Fixed on purpose

Body of at most 262,144 bytes, 5 seconds for a database lock, 30 seconds for a statement, batches of 1,000 orders, prices from 0.01 to 99,999.99, passwords of 12 to 128 characters.

## Secrets

`AdminPassword`, `DB_PASSWORD` and the password in the connection string are secrets.

- With Docker they stand only in `.env`, which Git and the image ignore. Never commit it. Never write them into a command: the history of the terminal keeps it. [SETUP.md](SETUP.md#without-docker) and the
  [README](../../README.md#try-it) ask for them with a hidden input.
- The system log writes all settings at the start, but no secret.
- The key that signs the tokens is not a setting. The application creates it at the first start and keeps it in the database. [SETUP.md](SETUP.md#replace-the-signing-key) shows how to replace it.
- In real use secrets belong in a secret store, for example Azure Key Vault with a managed identity, and not in a file.

Source: `src/OrderProcessing/Platform/AppSettings.cs`. The approved values stand in [BUSINESS_REQUIREMENTS.md](../requirements/BUSINESS_REQUIREMENTS.md).
