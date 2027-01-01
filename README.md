# Order Processing System

A backend for an online shop. Customers place orders with several products, follow them, list them and cancel them while they are still
PENDING. A background job moves PENDING orders to PROCESSING every 5 minutes. An Admin ships and delivers orders and looks after the products.

Built with .NET 10, ASP.NET Core, Entity Framework Core and PostgreSQL 18. One application, one database, both in containers.

- [Start](#start)
- [Try it](#try-it)
- [All functions](#all-functions)
- [Refusals](#refusals)
- [Settings](#settings)
- [Tests](#tests)
- [Operation](#operation)
- [Structure and design](#structure-and-design)
- [Additions and limits](#additions-and-limits)

## Start

You need [Docker](https://docs.docker.com/get-docker/) with Compose, and Git. The [.NET SDK 10](https://dotnet.microsoft.com/download) is only needed for the tests.

1. Get the code and go into its folder.

2. Copy the example of the settings.

   ```bash
   cp .env.example .env
   ```

   This works in PowerShell and in bash. Git ignores the file `.env`. Never commit it.

3. Open `.env` and fill in the three values that have no default:

   | Name | Value |
   |---|---|
   | `CurrencyCode` | The currency of all prices, for example `INR` or `SGD`. It is fixed with the first start |
   | `AdminPassword` | The password of the Admin, 12 to 128 characters. The user name is `admin` |
   | `DB_PASSWORD` | The password of the database. Use only letters and digits, for example 32 of them |

   `DB_PASSWORD` counts only when the volume of the database is new. A later change in `.env` does not change the password in the database.

4. Start the application and its database.

   ```bash
   docker compose up --build --detach
   ```

5. The application listens on <http://127.0.0.1:8080>, and only on this computer. If port 8080 is taken, add another one to `.env`, for example
   `APP_PORT=8090`, and use it in the requests below.

The first start makes the tables, the Admin and five sample products.

```bash
docker compose down             # stops everything and keeps the data
docker compose down --volumes   # also DELETES all data and logs for good
```

## Try it

The same steps for PowerShell and for bash. They sign in as a customer and as the Admin, place an order and watch the job move it.

### PowerShell

```powershell
$api = "http://127.0.0.1:8080/api"
$json = @{ ContentType = "application/json" }

# 1. A new customer
Invoke-RestMethod "$api/accounts" -Method Post @json -Body '{"userName":"sample.user","password":"invented-pass-1"}'
$session = Invoke-RestMethod "$api/sessions" -Method Post @json -Body '{"userName":"sample.user","password":"invented-pass-1"}'
$customer = @{ Authorization = "Bearer $($session.accessToken)" }

# 2. The products
$products = Invoke-RestMethod "$api/products" -Headers $customer
$products.items | Format-Table

# 3. An order with two products. The request key makes a repetition safe
$order = @{ lines = @(
    @{ productId = $products.items[0].id; quantity = 2; expectedPrice = $products.items[0].price },
    @{ productId = $products.items[1].id; quantity = 1; expectedPrice = $products.items[1].price }
) } | ConvertTo-Json -Depth 3
$placed = Invoke-RestMethod "$api/orders" -Method Post @json -Headers ($customer + @{ "Idempotency-Key" = "$(New-Guid)" }) -Body $order
$placed

# 4. Read it, list it, and cancel it while it is PENDING
Invoke-RestMethod "$api/orders/$($placed.id)" -Headers $customer
Invoke-RestMethod "$api/orders?status=PENDING" -Headers $customer
# Invoke-RestMethod "$api/orders/$($placed.id)/cancel" -Method Post -Headers $customer

# 5. The Admin. Write the password from .env between the quotes
$session = Invoke-RestMethod "$api/sessions" -Method Post @json -Body (@{ userName = "admin"; password = "" } | ConvertTo-Json)
$admin = @{ Authorization = "Bearer $($session.accessToken)" }

# 6. At most 5 minutes later the job has moved the order to PROCESSING. Then the Admin can ship it
Invoke-RestMethod "$api/orders/$($placed.id)" -Headers $admin
Invoke-RestMethod "$api/orders/$($placed.id)/status" -Method Put @json -Headers $admin -Body '{"status":"SHIPPED"}'
```

### bash

```bash
api=http://127.0.0.1:8080/api
json='Content-Type: application/json'
token() { sed -E 's/.*"accessToken":"([^"]+)".*/\1/'; }

# 1. A new customer
curl -s $api/accounts -H "$json" -d '{"userName":"sample.user","password":"invented-pass-1"}'; echo
customer="Authorization: Bearer $(curl -s $api/sessions -H "$json" -d '{"userName":"sample.user","password":"invented-pass-1"}' | token)"

# 2. The products
products=$(curl -s $api/products -H "$customer"); echo "$products"
product=$(echo "$products" | sed -E 's/.*"items":\[\{"id":"([^"]+)".*/\1/')
price=$(echo "$products" | sed -E 's/^\{"items":\[\{[^}]*"price":([0-9.]+).*/\1/')

# 3. An order. The request key makes a repetition safe
placed=$(curl -s $api/orders -H "$customer" -H "$json" -H "Idempotency-Key: my-first-order" \
  -d "{\"lines\":[{\"productId\":\"$product\",\"quantity\":2,\"expectedPrice\":$price}]}"); echo "$placed"
order=$(echo "$placed" | sed -E 's/^\{"id":"([^"]+)".*/\1/')

# 4. Read it, list it, and cancel it while it is PENDING
curl -s $api/orders/$order -H "$customer"; echo
curl -s "$api/orders?status=PENDING" -H "$customer"; echo
# curl -s -X POST $api/orders/$order/cancel -H "$customer"; echo

# 5. The Admin. Write the password from .env in the place of YOUR-ADMIN-PASSWORD
admin="Authorization: Bearer $(curl -s $api/sessions -H "$json" -d '{"userName":"admin","password":"YOUR-ADMIN-PASSWORD"}' | token)"

# 6. At most 5 minutes later the job has moved the order to PROCESSING. Then the Admin can ship it
curl -s $api/orders/$order -H "$admin"; echo
curl -s -X PUT $api/orders/$order/status -H "$admin" -H "$json" -d '{"status":"SHIPPED"}'; echo
```

To see the job sooner, set `JobIntervalSeconds=10` in `.env` and run `docker compose up --detach` again.

**A session ends after 5 minutes without a request**, and at the latest after 60 minutes. Every function then answers 401 `not_signed_in`. Sign in again.

## All functions

Bodies are JSON and need `Content-Type: application/json`. Every function except the first two needs `Authorization: Bearer <accessToken>`.

| Function | Who | Body or query | Answer |
|---|---|---|---|
| `POST /api/accounts` | everybody | `userName`, `password` | 201 `id`, `userName` |
| `POST /api/sessions` | everybody | `userName`, `password` | 200 `accessToken`, `tokenType`, `endsAt`, `idleSeconds` |
| `GET /api/products` | signed in | `page`, `pageSize` | 200 page of products. A customer sees the active ones, the Admin all |
| `POST /api/products` | Admin | `name`, `price` | 201 product |
| `PUT /api/products/{id}/price` | Admin | `price` | 200 product |
| `POST /api/products/{id}/deactivate` | Admin | none | 200 product. It cannot be ordered any more |
| `POST /api/products/{id}/reactivate` | Admin | none | 200 product |
| `POST /api/orders` | Customer | `lines` with `productId`, `quantity`, `expectedPrice`; header `Idempotency-Key` if wanted | 201 order, or 200 with the first order if the key was already used for the same order |
| `GET /api/orders/{id}` | signed in | none | 200 order. A customer reads only the own orders |
| `GET /api/orders` | signed in | `status`, `page`, `pageSize` | 200 page of orders, the newest first, without their lines |
| `POST /api/orders/{id}/cancel` | Customer | none | 200 order. Only the own order, and only while it is PENDING |
| `PUT /api/orders/{id}/status` | Admin | `status`: `SHIPPED` or `DELIVERED` | 200 order. PROCESSING to SHIPPED, SHIPPED to DELIVERED, no other move |

An **order** has `id`, `status`, `currency`, `total`, `createdAt`, `updatedAt` and `lines`; each line has `productId`, `productName`, `quantity`, `unitPrice`
and `lineTotal`. The Admin also gets `customerId`. A **product** has `id`, `name`, `price`, `currency` and `isActive`. A **page** has `items`, `page`, `pageSize` and `total`.
Times are in UTC.

- **Status**: `PENDING`, `PROCESSING`, `SHIPPED`, `DELIVERED`, `CANCELLED`.
- **Expected price**: the customer sends the price that was shown. If it has changed meanwhile, the order is refused and the answer names the new price.
- **Request key**: 1 to 100 characters, chosen by the caller, for example a new UUID for each order. The same key with the same order never makes a second order.

The complete contract is in [SOFTWARE_DESIGN.md](docs/design/SOFTWARE_DESIGN.md).

## Refusals

Every refusal has the form of Problem Details (RFC 9457) with a `code` for programs:

```json
{
  "type": "about:blank",
  "title": "A price has changed",
  "status": 409,
  "code": "price_changed",
  "referenceNumber": "0af7651916cd43dd8448eb211c80319c",
  "products": [{ "productId": "01a2d040-dcb6-7039-832a-39caa3cec7b1", "currentPrice": 12.50, "currency": "INR" }]
}
```

| Status | `code` | Meaning |
|---|---|---|
| 400 | `invalid_input` | `errors` names each wrong field and its rule |
| 400 | `unknown_product` | `products` names the products |
| 401 | `not_signed_in` | No session, or it has ended |
| 401 | `sign_in_failed` | User name or password is wrong. The answer does not say which |
| 403 | `not_allowed` | The role does not allow this function |
| 404 | `not_found` | Unknown, or it belongs to somebody else |
| 409 | `price_changed`, `product_not_active` | `products` names the products |
| 409 | `wrong_status` | `currentStatus` names the status of the order |
| 409 | `request_key_reused` | The key was used for another order |
| 409 | `user_name_taken` | Choose another user name |
| 413 | `request_too_large` | More than 262,144 bytes |
| 415 | `unsupported_media_type` | The body is not sent as `application/json` |
| 429 | `too_many_requests` | Wait as many seconds as `Retry-After` says |
| 503 | `try_again` | Nothing was changed. Repeat after `Retry-After` |
| 503 | `database_not_available` | See below |
| 500 | `unexpected_failure` | The system log has the reason under the reference number |

**After a 503 `database_not_available` the result can be unknown**: the connection can break after the database has carried out the work and before it has said so.
Repeat an order with the **same** `Idempotency-Key`: there will never be two. Without a key, and for every other change, read the record first and repeat only what is missing.

Every answer has the header `X-Reference-Number`. The system log and the audit log hold the same number.

## Settings

All settings go into `.env`. An empty value means the default. A wrong value stops the start, and the message names every wrong setting.

| Name | Default | Allowed | Meaning |
|---|---|---|---|
| `CurrencyCode` | none, required | currency with two decimals | Currency of all prices. Another value than that of the first start stops the application |
| `AdminPassword` | none | 12 to 128 characters | Used only while there is no Admin. Without it there is no Admin |
| `JobIntervalSeconds` | 300 | 1 to 3,600 | Time between two starts of the job |
| `MinimumOrderAgeSeconds` | 0 | 0 to 86,400 | The job moves only orders that are at least this old |
| `MaxOrderLines` | 100 | 1 to 500 | Products in one order |
| `MaxLineQuantity` | 1,000 | 1 to 100,000 | Quantity of one product |
| `DefaultPageSize`, `MaxPageSize` | 20, 100 | 1 to 500 | Entries of a page |
| `SessionIdleSeconds` | 300 | 10 to 3,600 | A session ends after this time without a request |
| `SessionMaxSeconds` | 3,600 | 60 to 28,800 | A session ends at the latest after this time |
| `RequestsPerMinute` | 120 | 1 to 10,000 | For each account |
| `SignInFailuresPerUserName` | 5 | 1 to 100 | In 15 minutes, then one attempt every 30 seconds |
| `SignInFailuresPerSource` | 20 | 1 to 100 | In 15 minutes, for each address |
| `SignUpsPerSource` | 10 | 1 to 100 | In 15 minutes, for each address |
| `LogRetentionDays` | 30 | 1 to 365 | Older files of the system log are deleted |

Write numbers without a comma. `APP_PORT` (8080), `TEST_DB_PORT` (5434) and `DB_PASSWORD` belong to the containers.

## Tests

The tests need the .NET SDK 10 and Docker. They use a PostgreSQL 18 of their own, which keeps its data only in memory.

1. Start the database of the tests.

   ```bash
   docker compose --profile tests up --detach --wait test-db
   ```

2. Name it. Write the value of `DB_PASSWORD` from `.env` in the place of `YOUR-DB-PASSWORD`.

   ```powershell
   $env:ConnectionStrings__TestDatabase = "Host=127.0.0.1;Port=5434;Username=postgres;Password=YOUR-DB-PASSWORD"   # PowerShell
   ```

   ```bash
   export ConnectionStrings__TestDatabase="Host=127.0.0.1;Port=5434;Username=postgres;Password=YOUR-DB-PASSWORD"    # bash
   ```

3. Run them.

   ```bash
   dotnet test tests/Unit
   dotnet test tests/Integration --filter "Category!=Container"
   dotnet test tests/Integration --filter "Category=Container"
   ```

   The last group builds the containers and starts them with a name, ports and volumes of its own. It also searches the repository for secrets. Run it alone.

4. Measure the speed, if you want to. It takes about 5 minutes, starts a database of its own, and is only reliable while the computer does nothing else.

   ```bash
   dotnet run --project tests/Load --configuration Release
   ```

The three commands run 34, 179 and 5 tests in about 6 minutes. None may fail, and none may be skipped. A case with several values counts as several tests.

Each test has the number of its case in [TEST_PLAN.md](docs/testing/TEST_PLAN.md) in its name. One case alone: `dotnet test tests/Integration --filter "FullyQualifiedName~TC_034"`.

## Operation

**Read the system log.** One file for each hour, one JSON entry in each line, in the volume `logs`:

```bash
docker compose cp app:/logs ./logs
```

Worth looking at: `job_finished` in each interval, `request_failed` and `audit_entry_not_written`. `docker compose logs app` shows only start and stop.

**The signing key has become known.** Stop the application, replace the key, start again. All old tokens then count no more, and everybody signs in again.
On a live system a person must review this change first.

```bash
docker compose stop app
docker compose exec db psql -U postgres -d order_processing -c "UPDATE system_state SET signing_key = sha256((gen_random_uuid()::text || gen_random_uuid()::text)::bytea)"
docker compose start app
```

**Your own PostgreSQL.** The application needs version 18, an empty database and an account that owns it and is no administrator. Set
`ConnectionStrings__Database`, `CurrencyCode`, `AdminPassword` and `LogFolder` as environment variables, then
`dotnet run --project src/OrderProcessing --configuration Release`. Set `log_error_verbosity = terse` and `log_min_error_statement = panic` in that PostgreSQL.
Otherwise it writes the values of refused rows, such as user names and password hashes, into its own log. The application has no right to set them.

**Before real use** it still needs: TLS in front of it, a secret store, a backup with a tried restore, migrations as a separate step, and a review of the personal data
(PDPA). [INFRASTRUCTURE_DESIGN.md](docs/design/INFRASTRUCTURE_DESIGN.md) has the details.

## Structure and design

```text
src/OrderProcessing/
  Orders/      place, read, list, cancel, change the status, and the background job
  Products/    the products and their prices
  Accounts/    sign-up, sign-in, sessions and limits
  Audit/       the audit log
  Platform/    settings, database, log and answers, used by all modules
  Start/       the start of the system and the order of the checks for each request
tests/
  Unit/        rules without a database, and the rules between the modules
  Integration/ the real application over HTTP with a real PostgreSQL, and the containers
  Load/        the speed
docs/          requirements, design and test plan
```

- **Two at the same moment**: every change of an order is one conditional statement in the database, so a cancellation and the job can never both win. The tests force
  these races with real locks.
- **The job** runs once in each interval for the whole system, even if several applications use one database.
- **Prices** are copied into the order, so a later change never touches it.
- **Access**: a customer gets the same 404 for an order of somebody else as for an unknown one.

The reasons are in [DECISIONS.md](docs/design/DECISIONS.md), the overview is in [ARCHITECTURE.md](docs/design/ARCHITECTURE.md). [AI_USAGE.md](AI_USAGE.md) says how AI was used.

## Additions and limits

**Beyond the assignment**: accounts, roles and sessions, the administration of products, the request key, the expected price, limits for requests, the audit log and the system
log. The approved requirements ask for them, and [BUSINESS_REQUIREMENTS.md](docs/requirements/BUSINESS_REQUIREMENTS.md) names the source of each one. None of them is unfinished.

**Not built, on purpose**:

- No recovery and no change of a password, and no second factor (MFA). A customer who forgets the password signs up again.
- No payment, stock, delivery address or message to the customer.
- No page that describes the interface. This guide has a ready request for the main functions.
- Limits for requests and sign-ins are kept in memory: each application counts on its own, and a restart begins again.
- No TLS and no backup, see [Operation](#operation).
