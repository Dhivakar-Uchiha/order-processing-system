# Order Processing System

Backend of an online shop. Customers place, follow and cancel orders, a background job moves them forward, and an Admin ships them.
The aim: no order is lost, placed twice, charged at a price that the customer did not see, or cancelled after work on it has begun.

**.NET 10 · ASP.NET Core · Entity Framework Core · PostgreSQL 18 · Docker**

| At a glance | |
|---|---|
| Scope | All five functions of the assignment, with accounts, roles, products and an audit log around them |
| Design | One application in modules, one database, 12 endpoints |
| Tests | 304 of 304 automatic tests passed, 0 skipped. With the load program they cover 129 of 133 planned cases; 4 manual cases are open |
| Response time (p95) | At most 122 ms to place, read, list or cancel an order; limit 300 ms |
| Background job | 10,000 orders in 4.95 s; limit 60 s |
| Start | One command with Docker, after three values are filled in: [Quick start](#quick-start) |

**Contents**: [Features](#features) · [Architecture](#architecture) · [Key decisions](#key-decisions) · [Quick start](#quick-start) · [Swagger](#swagger) · [Try it](#try-it) · [API](#api) · [Security](#security) · [Tests](#tests) · [Performance](#performance) · [AI workflow](#ai-assisted-engineering-workflow) · [Structure](#project-structure) · [Documents](#documents) · [Known limits](#known-limits-and-next-steps)

## Features

| Function of the assignment | Request | Code | Tests, for example |
|---|---|---|---|
| Create an order with several products | `POST /api/orders` | [CreateOrder.cs](src/OrderProcessing/Orders/CreateOrder.cs) | `OrderCreateTests`, `OrderRuleTests` |
| Read an order by its ID | `GET /api/orders/{id}` | [OrderQueries.cs](src/OrderProcessing/Orders/OrderQueries.cs) | `OrderReadingTests` |
| Update the status | `PUT /api/orders/{id}/status` | [ChangeStatus.cs](src/OrderProcessing/Orders/ChangeStatus.cs) | `OrderStatusChangeTests` |
| Move PENDING orders to PROCESSING every 5 minutes | none, background job | [JobRun.cs](src/OrderProcessing/Orders/Job/JobRun.cs) | `JobRunTests`, `JobScheduleTests` |
| List orders, with a filter by status | `GET /api/orders?status=PENDING` | [OrderQueries.cs](src/OrderProcessing/Orders/OrderQueries.cs) | `OrderReadingTests` |
| Cancel an order while it is PENDING | `POST /api/orders/{id}/cancel` | [CancelOrder.cs](src/OrderProcessing/Orders/CancelOrder.cs) | `OrderStatusChangeTests`, `JobRunTests` |

**Added by the approved requirements**: accounts, sessions and two roles; products and their administration; protection against double orders and changed prices; request limits; audit log and system log; settings for currency, job and limits; a Swagger page in Development.

**Short on time?** Read [CreateOrder.cs](src/OrderProcessing/Orders/CreateOrder.cs), [CancelOrder.cs](src/OrderProcessing/Orders/CancelOrder.cs), [JobRun.cs](src/OrderProcessing/Orders/Job/JobRun.cs), and [JobRunTests.cs](tests/Integration/JobRunTests.cs) with the race between a cancellation and the job.

## Architecture

One application with clear borders between its modules, and one database. An order with its lines and prices, or a change with its audit entry, is one transaction. That is why this is not a set of services.

```mermaid
flowchart LR
    caller["Customer or Admin"] -->|"HTTP, JSON, token"| checks
    subgraph app["Application, ASP.NET Core"]
        checks["Checks of each request:<br/>limits, session, role, size"] --> orders["Orders"]
        checks --> products["Products"]
        checks --> accounts["Accounts"]
        timer["Background job"] --> orders
        orders --> products
        orders --> audit["Audit log"]
        products --> audit
        accounts --> audit
    end
    audit --> db[("PostgreSQL 18")]
    orders --> db
    products --> db
    accounts --> db
    app --> log["System log,<br/>JSON lines"]
```

**Life of an order**

```mermaid
stateDiagram-v2
    [*] --> PENDING: customer places the order
    PENDING --> PROCESSING: background job
    PENDING --> CANCELLED: customer cancels
    PROCESSING --> SHIPPED: Admin
    SHIPPED --> DELIVERED: Admin
    CANCELLED --> [*]
    DELIVERED --> [*]
```

| Technology | Why |
|---|---|
| ASP.NET Core minimal APIs on .NET 10 | Long-term support, one process for API and job, little code around each function |
| PostgreSQL 18 | Row locks, conditional updates, partial unique indexes and advisory locks carry the guarantees |
| Entity Framework Core with Npgsql | Typed model, migrations and conditional updates; locks and the job batch are plain SQL with parameters |
| Argon2id from NSec | Slow password hash that needs memory; ASP.NET Core Identity would bring far more than is needed |
| Serilog | One JSON line for each entry, one file for each hour |
| xUnit with a real PostgreSQL | Locks and races cannot be tested with a database in memory |

More diagrams: [ARCHITECTURE.md](docs/design/ARCHITECTURE.md). Short technical reference: [SPEC.md](docs/implementation/SPEC.md).

## Key decisions

| Decision | Benefit | Cost |
|---|---|---|
| Status changes are one conditional `UPDATE`, with the expected status in it | A cancellation and the job can never both win | Each write has to be thought through |
| An order locks its products with `FOR SHARE`, in the order of their IDs | Price and availability cannot change before the order is saved, and the fixed sequence prevents deadlocks | A price change waits for the orders that were being saved when it asked |
| The customer sends the expected price | Nobody pays a price that was not shown | The caller has to handle 409 |
| `Idempotency-Key` with a unique rule in the database | A repeated request never creates a second order | The key is optional, so the caller must use it |
| The job takes an advisory lock and stores its start | One run in each interval, without a further service | The lock needs a connection of its own |
| A lost answer to a commit is never repeated by the system | The work may already be saved. The caller gets 503 and a safe way to repeat | The caller must look or use the key |
| Token plus a session in the database | Sessions end at once after 5 idle minutes | One more statement for each request |

All 18 decisions with their options: [DECISIONS.md](docs/design/DECISIONS.md).

## Quick start

You need [Docker](https://docs.docker.com/get-docker/) with Compose, and Git.

1. Clone the repository, go into its folder, and copy the example of the settings. An existing `.env` stays as it is.

   ```powershell
   if (-not (Test-Path .env)) { Copy-Item .env.example .env }   # PowerShell
   ```

   ```bash
   [ -e .env ] || cp .env.example .env                          # bash
   ```

2. Open `.env` and fill in the three values that have no default. Git ignores this file; never commit it.

   | Name | Value |
   |---|---|
   | `CurrencyCode` | Currency of all prices, for example `INR` or `SGD`. It is fixed with the first start |
   | `AdminPassword` | 12 to 128 characters between single quotes: `AdminPassword='...'`. Without the quotes `$` or ` #` inside changes the value. The user name is `admin` |
   | `DB_PASSWORD` | Only letters and digits, for example 32 of them. It counts only while the database volume is new |

3. Start the application and its database:

   ```bash
   docker compose up --build --detach
   ```

The API listens on <http://127.0.0.1:8080>, on this computer only. The first start creates the tables, the Admin and five sample products.
If port 8080 is taken, add for example `APP_PORT=8090` to `.env`, and use this port in all addresses below, also in the first line of each walkthrough.

```bash
docker compose down             # stops the application and its database, and keeps the data
docker compose down --volumes   # also DELETES all data and logs for good
```

Without Docker: [SETUP.md](docs/implementation/SETUP.md). Something does not work: [TROUBLESHOOTING.md](docs/implementation/TROUBLESHOOTING.md).

## Swagger

The page shows all 12 endpoints and can send requests. It exists only in Development; in Production it is switched off.

1. Add `ASPNETCORE_ENVIRONMENT=Development` to `.env` and run `docker compose up --detach`. A variable of the same name in your terminal wins over `.env`.
2. Open <http://127.0.0.1:8080/swagger>.
3. Create an account with `POST /api/accounts`, sign in with `POST /api/sessions`, and copy the `accessToken` of the answer.
4. Choose **Authorize**, paste the token without the word Bearer, and try the other endpoints.

Every step with examples, also for the Admin: [API.md](docs/implementation/API.md#try-it-in-the-browser-with-swagger).

## Try it

The same from a terminal: sign up, place an order, repeat the request, cancel it, place a second order, wait for the job, and ship it as the Admin. Each run uses a new customer, so you can repeat it.

The wait is at most 5 minutes. For a demonstration add `JobIntervalSeconds=10` and `MinimumOrderAgeSeconds=20` to `.env` and run `docker compose up --detach`: each order then stays PENDING for at least 20 seconds and moves soon after. Take both lines out again afterwards.

<details>
<summary><b>PowerShell</b></summary>

First the Admin password from `.env`; the input stays hidden. Then the walkthrough.

```powershell
$adminPassword = Read-Host "AdminPassword" -AsSecureString
```

```powershell
$api = "http://127.0.0.1:8080/api"
$json = @{ ContentType = "application/json; charset=utf-8" }

# 1. A new customer with a name of its own
$account = @{ userName = "sample.$(Get-Random)"; password = "invented-pass-1" } | ConvertTo-Json
Invoke-RestMethod "$api/accounts" -Method Post @json -Body $account
$session = Invoke-RestMethod "$api/sessions" -Method Post @json -Body $account
$customer = @{ Authorization = "Bearer $($session.accessToken)" }

# 2. The products
$products = (Invoke-RestMethod "$api/products" -Headers $customer).items
$products | Format-Table

# 3. An order with two products. Save one key for each order that you want, before you send it
$order = @{ lines = @(
    @{ productId = $products[0].id; quantity = 2; expectedPrice = $products[0].price },
    @{ productId = $products[1].id; quantity = 1; expectedPrice = $products[1].price }
) } | ConvertTo-Json -Depth 3
$firstKey = @{ "Idempotency-Key" = "$(New-Guid)" }
$first = Invoke-RestMethod "$api/orders" -Method Post @json -Headers ($customer + $firstKey) -Body $order
$first | Format-List

# 4. The same request with the same key, as after a lost answer: 200 and the same ID, no second order
$again = Invoke-WebRequest "$api/orders" -Method Post @json -Headers ($customer + $firstKey) -Body $order -UseBasicParsing
"Repeated: $($again.StatusCode), same ID: $(($again.Content | ConvertFrom-Json).id -eq $first.id)"

# 5. Cancel it at once, while it is PENDING
(Invoke-RestMethod "$api/orders/$($first.id)/cancel" -Method Post -Headers $customer).status

# 6. A second order is a new intention, so it gets a new key
$secondKey = @{ "Idempotency-Key" = "$(New-Guid)" }
$second = Invoke-RestMethod "$api/orders" -Method Post @json -Headers ($customer + $secondKey) -Body $order
(Invoke-RestMethod "$api/orders?status=PENDING" -Headers $customer).items | Format-Table id, status, total

# 7. The Admin signs in and waits for the job, at most 6 minutes
$signIn = @{ userName = "admin"; password = [Net.NetworkCredential]::new("", $adminPassword).Password } | ConvertTo-Json
$session = Invoke-RestMethod "$api/sessions" -Method Post @json -Body $signIn
$admin = @{ Authorization = "Bearer $($session.accessToken)" }
foreach ($try in 1..72) {
    $status = (Invoke-RestMethod "$api/orders/$($second.id)" -Headers $admin).status
    if ($status -ne "PENDING") { break }
    Start-Sleep -Seconds 5
}
"After the wait: $status"

# 8. Ship it
(Invoke-RestMethod "$api/orders/$($second.id)/status" -Method Put @json -Headers $admin -Body '{"status":"SHIPPED"}').status
```

</details>

<details>
<summary><b>bash</b></summary>

First the Admin password from `.env`; the input stays hidden. Then the walkthrough.

```bash
printf 'AdminPassword: '; IFS= read -rs adminPassword; echo
```

```bash
api=http://127.0.0.1:8080/api
json='Content-Type: application/json'
field() { sed -E "s/.*\"$1\":\"([^\"]+)\".*/\1/"; }                  # reads one text field of an answer
escaped() { printf '%s' "$1" | sed 's/\\/\\\\/g; s/"/\\"/g'; }          # backslash and quote for JSON

# 1. A new customer with a name of its own
account="{\"userName\":\"sample.$RANDOM$RANDOM\",\"password\":\"invented-pass-1\"}"
curl -s $api/accounts -H "$json" -d "$account"; echo
customer="Authorization: Bearer $(curl -s $api/sessions -H "$json" -d "$account" | field accessToken)"

# 2. The products. The first one is ordered below
products=$(curl -s $api/products -H "$customer"); echo "$products"
product=$(echo "$products" | cut -d '}' -f 1 | field id)
price=$(echo "$products" | cut -d '}' -f 1 | sed -E 's/.*"price":([0-9.]+).*/\1/')

# 3. An order. Save one key for each order that you want, before you send it
lines="{\"lines\":[{\"productId\":\"$product\",\"quantity\":2,\"expectedPrice\":$price}]}"
firstKey="order-$(date +%s)-$RANDOM"
placed=$(curl -s $api/orders -H "$customer" -H "$json" -H "Idempotency-Key: $firstKey" -d "$lines"); echo "$placed"
first=$(echo "$placed" | field id)

# 4. The same request with the same key, as after a lost answer: 200 and the same ID, no second order
curl -s -w ' %{http_code}\n' $api/orders -H "$customer" -H "$json" -H "Idempotency-Key: $firstKey" -d "$lines"

# 5. Cancel it at once, while it is PENDING
curl -s -X POST $api/orders/$first/cancel -H "$customer"; echo

# 6. A second order is a new intention, so it gets a new key
secondKey="order-$(date +%s)-$RANDOM"
second=$(curl -s $api/orders -H "$customer" -H "$json" -H "Idempotency-Key: $secondKey" -d "$lines" | field id)
curl -s "$api/orders?status=PENDING" -H "$customer"; echo

# 7. The Admin signs in and waits for the job, at most 6 minutes
admin="Authorization: Bearer $(printf '{"userName":"admin","password":"%s"}' "$(escaped "$adminPassword")" \
  | curl -s $api/sessions -H "$json" --data-binary @- | field accessToken)"
for try in {1..72}; do
  status=$(curl -s $api/orders/$second -H "$admin" | field status)
  [ "$status" = PENDING ] || break
  sleep 5
done
echo "After the wait: $status"

# 8. Ship it
curl -s -X PUT $api/orders/$second/status -H "$admin" -H "$json" -d '{"status":"SHIPPED"}'; echo
```

</details>

**409 `wrong_status`** is no failure: the order is not in the status that the step needs, and `currentStatus` names the present one. At step 5 the job was faster: place a new order and cancel it at once. At step 8 the order is still PENDING: wait for the next run.

**A session ends after 5 minutes without a request**, and at the latest after 60 minutes. Then every function answers 401, and you sign in again.

## API

| Endpoint | Who |
|---|---|
| `POST /api/accounts`, `POST /api/sessions` | everybody |
| `GET /api/products`, `GET /api/orders`, `GET /api/orders/{id}` | signed in |
| `POST /api/orders`, `POST /api/orders/{id}/cancel` | Customer |
| `PUT /api/orders/{id}/status` | Admin |
| `POST /api/products`, `PUT /api/products/{id}/price`, `POST /api/products/{id}/deactivate`, `POST /api/products/{id}/reactivate` | Admin |

```http
POST /api/orders
Authorization: Bearer <accessToken>
Idempotency-Key: order-0001
Content-Type: application/json

{ "lines": [{ "productId": "01a2d092-864c-7008-b8a7-4a7c4b315f50", "quantity": 2, "expectedPrice": 24.90 }] }
```

201 with the order and its address in `Location`. If the price has changed meanwhile, 409 `price_changed` names the new one. Each refusal has the form of Problem Details (RFC 9457) with a `code`.

**After a 503 `database_not_available` the result can be unknown.** Repeat an order with the same `Idempotency-Key`; for every other change read the record first.

Every endpoint with requests, answers and codes: [API.md](docs/implementation/API.md).

## Security

- **Sign-in**: signed token (HS256) plus a session record. Passwords are stored as Argon2id hashes. The Admin comes from a secret setting and has no default password.
- **Access**: closed by default. A customer gets the same 404 for an order of somebody else as for an unknown one.
- **Limits**: 120 requests in a minute for each account; failed sign-ins, successful sign-ins and sign-ups are limited too. Bodies above 256 KB are refused.
- **Audit log**: an entry for each change of a status or a product, each sign-up and sign-in, and for refused sign-ins and refused access. A change and its entry are saved together or not at all. Placing an order has no entry; the order itself is the record.
- **Logs**: no password, token, typed name or body. Each answer has a reference number that the logs also hold.
- **Container**: no root, read-only file system, no capabilities. Only the API has a port, and only on 127.0.0.1.

The approved rules and threats are in [SECURITY_DESIGN.md](docs/design/SECURITY_DESIGN.md).

## Tests

| Verified result | |
|---|---|
| Unit tests | 91 of 91 passed |
| Integration tests over HTTP with a real PostgreSQL | 208 of 208 passed |
| Container tests | 5 of 5 passed |
| Build | 0 warnings; no package with a known vulnerability |
| Manual cases TC-082 to TC-085 | open, they belong to the project owner |

Two operations at the same moment are forced with real locks and never left to luck. For each important protection it was also shown that the test **fails** when the protection is taken out. Details: [TEST_RESULTS.md](docs/implementation/TEST_RESULTS.md).

### Run them


You need the [.NET SDK 10](https://dotnet.microsoft.com/download) (10.0.200 or later), Docker and Git. Use a clone and not a ZIP file: one test searches the history of the repository for secrets.

1. Start the PostgreSQL of the tests. It keeps its data only in memory. If port 5434 is taken, add for example `TEST_DB_PORT=5435` to `.env` and use the same port in step 2.

   ```bash
   docker compose --profile tests up --detach --wait test-db
   ```

2. Name it. The command asks for the value of `DB_PASSWORD` and does not show it.

   ```powershell
   # PowerShell
   $env:ConnectionStrings__TestDatabase = "Host=127.0.0.1;Port=5434;Username=postgres;Password=" + [Net.NetworkCredential]::new("", (Read-Host "DB_PASSWORD" -AsSecureString)).Password
   ```

   ```bash
   # bash
   printf 'DB_PASSWORD: '; IFS= read -rs secret; echo; export ConnectionStrings__TestDatabase="Host=127.0.0.1;Port=5434;Username=postgres;Password=$secret"
   ```

3. Run all tests: 91 unit tests, 208 integration tests and 5 container tests, together in about 5 minutes. None may fail or be skipped. Run nothing else beside them: if a race test fails by its time limit on a busy computer, run it alone.

   ```bash
   dotnet test tests/Unit
   dotnet test tests/Integration --filter "Category!=Container"
   dotnet test tests/Integration --filter "Category=Container"
   ```

4. Stop the test database. This stops the application too; its data stay.

   ```bash
   docker compose --profile tests down
   ```

One case alone: `dotnet test tests/Integration --filter "FullyQualifiedName~TC_034"`.

## Performance

100,000 stored orders, 20 callers at the same time, 120 seconds, 0 unexpected answers. Limit: 300 ms.

| Operation | p95 |
|---|---|
| Place an order | 112.7 ms |
| Read an order | 58.3 ms |
| List of a customer | 59.4 ms |
| Cancel an order | 121.5 ms |
| List of the Admin, without and with a filter | 78.0 ms, 75.3 ms |
| Background job, 10,000 orders in one run | 4.95 s (limit 60 s) |

This is one run on one developer computer and no promise for another one. Conditions and all values: [TEST_RESULTS.md](docs/implementation/TEST_RESULTS.md#speed).
To measure it yourself, start the test database as above. It takes about 5 minutes and needs a computer that does nothing else.

```bash
dotnet run --project tests/Load --configuration Release
```

## AI-Assisted Engineering Workflow

The project followed a fixed lifecycle: specify, approve, build, verify. AI wrote the documents, the code and the tests. The project owner made the business decisions and approved every specification before the code was written.

```mermaid
flowchart TB
    S1(["1 · Assignment analysis<br/>and clarification"])
    S13{{"13 · Final verification<br/>and release approval"}}
    S12{{"12 · Manual API checks<br/>and human validation"}}
    S11["11 · Multi-AI audits<br/>and corrections"]
    S10[["10 · Automated tests<br/>and performance"]]
    S9["9 · Independent code<br/>and security review"]
    S2["2 · Requirements and<br/>acceptance criteria"]
    S3{{"3 · Human approval<br/>of the requirements"}}
    S4["4 · Architecture, HLD, LLD,<br/>database, security"]
    S5{{"5 · Independent review<br/>and human approval"}}
    S6["6 · Test design<br/>and traceability"]
    S7{{"7 · Implementation plan<br/>and human approval"}}
    S8["8 · Coding with<br/>Claude Code"]

    S1 ~~~ S13 ~~~ S12 ~~~ S11 ~~~ S10 ~~~ S9 ~~~ S8
    S1 ==> S2 ==> S3 ==> S4 ==> S5 ==> S6 ==> S7 ==> S8
    S8 ==> S9 ==> S10 ==> S11 ==> S12 ==> S13
    S13 -. "new requirement" .-> S1

    S3 -. "rejected" .-> S2
    S5 -. "sent back" .-> S4
    S7 -. "rejected" .-> S6
    S9 -. "defect" .-> S8
    S11 -. "test again" .-> S10
    S12 -. "defect" .-> S11

    classDef spec fill:#dbeafe,stroke:#1d4ed8,color:#0b1f4d
    classDef build fill:#ede9fe,stroke:#6d28d9,color:#2e1065
    classDef auto fill:#dcfce7,stroke:#15803d,color:#052e16
    classDef human fill:#fef3c7,stroke:#b45309,color:#451a03,stroke-width:2px
    classDef open fill:#fff7ed,stroke:#b45309,color:#451a03,stroke-width:2px,stroke-dasharray:6 4
    class S1,S2,S4,S6 spec
    class S8,S9,S11 build
    class S10 auto
    class S3,S5,S7 human
    class S12,S13 open
```

| Colour | Meaning |
|---|---|
| Blue | **Specification**, guided by an orchestrator: a workflow for AI agents that leads through fixed phases, has each document reviewed by another agent, and does not go on without the written approval of the project owner |
| Violet | **Direct implementation** with Claude Code against the approved specifications, without the orchestrator |
| Green | **Automatic verification**: programs decide, not AI |
| Yellow | **Decision of the project owner**, given |
| Dashed | **Pending** |

Dotted arrows show the way back after a rejection or a defect. Steps 9 to 11 were repeated several times.

| Phase | AI contribution | Project owner | Quality check | Deliverable |
|---|---|---|---|---|
| 1 Analysis | Found gaps in the assignment and asked questions | Answered them, with ChatGPT as a help | Every assumption is marked | [Requirements](docs/requirements/BUSINESS_REQUIREMENTS.md), sections 10 and 11 |
| 2, 3 Requirements | Wrote rules and acceptance criteria | Declined a default currency; **approved** version 11 | AI review of the versions | [Requirements](docs/requirements/BUSINESS_REQUIREMENTS.md) |
| 4, 5 Design | Proposed the design with options and cost | Sent it back twice, then **approved** it | Independent AI review | [Architecture (HLD)](docs/design/ARCHITECTURE.md), [software (LLD)](docs/design/SOFTWARE_DESIGN.md), [database](docs/design/DATABASE_DESIGN.md), [security](docs/design/SECURITY_DESIGN.md), [decisions](docs/design/DECISIONS.md) |
| 6 Test design | Derived the cases from the criteria, not from code | **Approved** together with phase 7 | AI review; a script compares criteria and cases | [Test plan](docs/testing/TEST_PLAN.md) |
| 7 Planning | Split the work into 20 tasks | **Approved** the plan, then ordered the direct implementation | AI review | Internal plan, not in this repository |
| 8 Coding | Wrote application, migration and tests | Set scope and limits in writing | Compiler, code style, package audit | [src](src/OrderProcessing), [tests](tests) |
| 9 Review | Agents that had not written the code reviewed correctness and security | None for single findings | Each finding was checked in the code | [Findings](AI_USAGE.md#reviews-by-ai-that-did-not-write-the-code) |
| 10 Verification | Wrote and ran the tests; removed protections to see the tests fail | None; a passed test is no approval | **304 of 304 passed**, load program, secret scan | [Test results](docs/implementation/TEST_RESULTS.md) |
| 11 Audits | Claude Code and ChatGPT each audited the whole repository; Claude Code corrected the confirmed findings | Ordered the audits and authorized the corrections | All tests again | [Corrections](AI_USAGE.md#reviews-by-ai-that-did-not-write-the-code) |
| 12 Validation | Prepared 15 API scenarios | Tried 7 by hand, all passed, before the last corrections; 8 were not run. **Pending**: TC-082 to TC-085 | None | [Test plan](docs/testing/TEST_PLAN.md), section 6 |
| 13 Release | Prepared the repository | **Pending** | None | This repository |

Later wishes took the same way: the owner approved the Swagger page (D-017) and the limit for successful sign-ins (D-018) before they were built.

**From requirement to evidence**: every requirement has a number that leads through design, test, code and result.

| Requirement | Design | Test case | Implementation | Evidence |
|---|---|---|---|---|
| BR-003: a cancellation and the job never both win | D-002, conditional update | TC-034, both orders forced | [CancelOrder.cs](src/OrderProcessing/Orders/CancelOrder.cs), [JobRun.cs](src/OrderProcessing/Orders/Job/JobRun.cs) | Passed; fails without the protection |
| BR-019: nobody pays a price that was not shown | D-002, row lock and expected price | TC-066 | [CreateOrder.cs](src/OrderProcessing/Orders/CreateOrder.cs) | Passed; fails without the protection |
| NFR-001: 300 ms for 95 of 100 requests | Indexes and short transactions | TC-075 | [tests/Load](tests/Load) | At most 122 ms |

Mistakes of AI, their corrections and the limits of this way of working: [AI_USAGE.md](AI_USAGE.md).

## Project structure

```text
src/OrderProcessing/
  Orders/       place, read, list, cancel, change the status; Job/ is the background job
  Products/     products and their prices
  Accounts/     sign-up, sign-in, sessions and limits
  Audit/        the audit log
  Platform/     settings, database, log and answers, used by all modules
  Start/        start of the system, and the checks of each request
tests/
  Unit/         rules without a database, and the borders between the modules
  Integration/  the real application over HTTP with a real PostgreSQL, and the containers
  Load/         the speed
docs/           see below
```

## Documents

**Before development: approved specifications**

| Document | Content |
|---|---|
| [BUSINESS_REQUIREMENTS.md](docs/requirements/BUSINESS_REQUIREMENTS.md) | Requirements, rules and acceptance criteria |
| [ARCHITECTURE.md](docs/design/ARCHITECTURE.md) | Overview, diagrams, mapping of the requirements |
| [SOFTWARE_DESIGN.md](docs/design/SOFTWARE_DESIGN.md) | Modules, contracts, transactions, job |
| [DATABASE_DESIGN.md](docs/design/DATABASE_DESIGN.md) | Tables, rules and indexes |
| [SECURITY_DESIGN.md](docs/design/SECURITY_DESIGN.md) | Threats and protections |
| [INFRASTRUCTURE_DESIGN.md](docs/design/INFRASTRUCTURE_DESIGN.md) | Containers and operation |
| [PATTERN_DECISIONS.md](docs/design/PATTERN_DECISIONS.md) | Design patterns that are used, and those that are not |
| [DECISIONS.md](docs/design/DECISIONS.md) | Decisions with options and cost |
| [TEST_PLAN.md](docs/testing/TEST_PLAN.md) | 133 test cases |

**After development: implementation and operation**

| Document | Content |
|---|---|
| [SPEC.md](docs/implementation/SPEC.md) | Short technical reference for developers and AI agents |
| [SETUP.md](docs/implementation/SETUP.md) | Installation with and without Docker, migrations, operation |
| [DEPENDENCIES.md](docs/implementation/DEPENDENCIES.md) | Tools and packages with versions |
| [CONFIGURATION.md](docs/implementation/CONFIGURATION.md) | Every setting, its limits and the handling of secrets |
| [API.md](docs/implementation/API.md) | Every function with examples |
| [TEST_RESULTS.md](docs/implementation/TEST_RESULTS.md) | What was run and what came out |
| [TROUBLESHOOTING.md](docs/implementation/TROUBLESHOOTING.md) | Messages, causes and solutions |
| [AI_USAGE.md](AI_USAGE.md) | How AI was used, its mistakes and their correction |

## Known limits and next steps

**Not built, on purpose**: recovery or change of a password, a second factor (MFA), payment, stock, delivery addresses and messages to customers.

| Limit today | Next step |
|---|---|
| No TLS and no backup; secrets stand in `.env` | TLS in front, a secret store such as Azure Key Vault, daily backup with a tried restore |
| Request limits are in the memory of each instance | A shared counter, when several instances run |
| The total number of a list is counted each time | Estimated or cached totals, when there are millions of orders |
| No CI pipeline; the tests ran on one computer | A pipeline that builds and tests each change |
| One instance writes the tables at its start | Migrations as a step of their own |
| Personal data have no rule for deletion | PDPA compliance review before real use |

Several instances can already share one database: the tests run two of them against each other.
