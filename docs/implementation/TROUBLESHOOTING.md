# Troubleshooting

First look at the console, then at the system log:

```bash
docker compose ps --all
docker compose logs app
docker compose cp app:/logs ./logs
```

Each answer has the header `X-Reference-Number`. Search the system log for this number to find every entry of that request.

## The application does not start

The console names the cause. If it is none of the known ones, the types of the failure and the places in the code follow, without the messages, because those could repeat a secret.

| Message | Cause | Solution |
|---|---|---|
| `Set DB_PASSWORD in the file .env` | `.env` is missing or the value is empty | Copy `.env.example` to `.env` and fill in the value |
| `CurrencyCode: is missing and has no default` | Required setting | Set for example `CurrencyCode=INR` |
| `CurrencyCode: three capital letters of a currency with two decimals are allowed` | Small letters, an unknown code, or a currency without two decimals such as JPY | Use another code |
| `CurrencyCode: is SGD, but the stored amounts are in INR` | The currency is fixed with the first start | Set the old value again. Only for a trial: `docker compose down --volumes` deletes everything |
| `AdminPassword: 12 to 128 characters are allowed` | Too short or too long. In `.env` also a longer password with `$` or ` #`, because Compose changes it | Put it between single quotes: `AdminPassword='...'` |
| `...: a whole number from 1 to 3600 is allowed` | Value outside its range, or written with a comma or a unit | See [CONFIGURATION.md](CONFIGURATION.md) |
| `DefaultPageSize (20) must not be above MaxPageSize (10)` | Two settings do not fit together | Change one of them |
| `the database cannot be reached (network: ConnectionRefused)` | PostgreSQL does not run, or the address is wrong | Start it; check host and port |
| `the database cannot be reached (PostgreSQL answered with the code 28P01)` | Wrong password | See the next section |
| `Failed to bind to address ... address already in use` | Only without Docker: another program uses the port | Set another port in `ASPNETCORE_URLS` |

After the first start and five failed repetitions Compose stops trying. Correct the value and run `docker compose up --detach` again.

## Docker and database

| Problem | Cause | Solution |
|---|---|---|
| `port is already allocated` | Another program uses 8080 or 5434 | Set `APP_PORT` or `TEST_DB_PORT` in `.env`, and use the same port in the addresses and in the connection string of the tests |
| 28P01 after `DB_PASSWORD` was changed | The password counts only while the volume is new | Set the old value again, or change it in the database as well: `docker compose exec db psql -U postgres -c "\password order_app"` |
| A changed setting has no effect | A variable of the same name in the terminal wins over `.env` | Remove it, then `docker compose up --detach` |
| The old code still runs | The image was not built again | `docker compose up --build --detach` |
| `The system log cannot be written` | The folder is missing, full, not writable, or used by a second instance | Check `LogFolder`. Requests are answered all the same |

## Sign-in and requests

| Answer | Cause | Solution |
|---|---|---|
| 401 `not_signed_in` after some minutes | The session has ended: 5 minutes without a request, or 60 minutes in total | Sign in again |
| 401 `sign_in_failed` for `admin` | `AdminPassword` counts only until the Admin exists. A later change in `.env` has no effect. Or the first value had a `$` without single quotes, so another password was saved | Use the first password. There is no function to change it |
| 403 `not_allowed` | The role does not fit: only customers place and cancel orders, only the Admin ships them | Use the other account |
| 404 `not_found` for an existing order | It belongs to another customer | This is on purpose |
| 409 `user_name_taken` when a walkthrough is repeated | The customer of the last run still exists | Use another user name |
| 409 `wrong_status` when cancelling | The job has already moved the order | Place a new order and cancel it at once. `MinimumOrderAgeSeconds` keeps orders PENDING for longer |
| 409 `wrong_status` when shipping | The order is still PENDING; the job has not moved it yet | Wait for the next run, or lower `JobIntervalSeconds` |
| 409 `price_changed` | The price was changed after the customer saw it | Read the price in the answer, ask the customer, send again |
| 400 `invalid_input` | `errors` names each field and its rule. An unknown field is refused too | Correct the request |
| 415 | The header `Content-Type: application/json` is missing | Add it |
| Visual Studio halts at a `JsonException` and the request gets no answer | The debugger shows an exception that the application handles itself, for a wrong number in a request | Press Continue, or start with Ctrl+F5 |
| `/swagger` answers 401 or 404 | The page exists only in Development, and a variable in the terminal wins over `.env` | Set `ASPNETCORE_ENVIRONMENT=Development` and start again ([API.md](API.md#try-it-in-the-browser-with-swagger)) |
| Every function in Swagger answers 401 | No token, or the session has ended | Sign in, then **Authorize** with the new token, without the word Bearer |
| 429 at a sign-in with the right password | 10 successful sign-ins in 15 minutes, or earlier failures | Wait as `Retry-After` says, or go on with an open session. `SignInsPerUserName` changes the number |
| 429 for everybody at the sign-in or the sign-up | Docker can show all callers with one address, so the limits for an address count them together | Wait as `Retry-After` says. Open sessions go on. See [CONFIGURATION.md](CONFIGURATION.md#sessions-and-protection) |
| 429 | A limit is reached | Wait as many seconds as `Retry-After` says |
| 503 `try_again` | Another operation holds the same row for too long. Nothing was changed | Repeat after `Retry-After` |
| 503 `database_not_available` | No connection. **The result can be unknown** | Repeat an order with the same `Idempotency-Key`; otherwise read the record first |
| 500 `unexpected_failure` | A defect | Search the system log for the reference number |

## The background job

| Problem | Explanation |
|---|---|
| An order stays PENDING | The job runs every `JobIntervalSeconds`, and only for orders older than `MinimumOrderAgeSeconds`. Look for `job_finished` |
| `job_failed` with the reason `try_again` in every interval, and orders stay PENDING | Another program holds the row of one order for more than 5 seconds, for example an open transaction in `psql`. Each run stops at this row, and the orders behind it wait. Nothing is lost. Find the program: `docker compose exec db psql -U postgres -d order_processing -c "SELECT pid, usename, state, now() - xact_start AS since FROM pg_stat_activity WHERE xact_start < now() - interval '10 seconds'"`. End its transaction; the next run goes on |
| `job_skipped` | Another instance works, or has already started in this interval. This is normal |
| `job_failed` | The entry names the reason and how many orders were moved before. The next run continues |
| A restart does not start the job at once | The time counts from the last start, also over a restart |

## Tests

| Problem | Solution |
|---|---|
| `ConnectionStrings__TestDatabase is not set` | Set it as in the [README](../../README.md#tests), in the same terminal |
| `The PostgreSQL server ... cannot be reached` | `docker compose --profile tests up --detach --wait test-db` |
| `Test execution timed out`, or a race test fails by its time limit | The computer is busy. Run nothing else beside the tests, and run the failed case alone. If it then passes, the program is right |
| The container tests fail | Docker must run. Run this group alone, and not beside the others |
| `TC_127` fails in a folder from a ZIP file | The test searches the history of the repository. Use a clone made with Git |
| The test database still runs afterwards | `docker compose --profile tests down` |
