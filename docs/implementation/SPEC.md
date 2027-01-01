# System reference

A short map for developers and AI agents who change this system. It describes the implementation. If it differs from an approved document, the approved document counts:
[requirements](../requirements/BUSINESS_REQUIREMENTS.md), [software design](../design/SOFTWARE_DESIGN.md), [decisions](../design/DECISIONS.md).

## In one paragraph

One ASP.NET Core process serves a JSON API and runs a background job. One PostgreSQL database holds all state. Every change is one transaction that also writes its audit entry.
The guarantees for operations at the same moment come from the database: conditional updates, row locks in a fixed order, unique rules and one advisory lock.

## Business behaviour

| From | To | Who | Condition |
|---|---|---|---|
| none | PENDING | Customer | Products active, prices as expected |
| PENDING | PROCESSING | Background job | Old enough (`MinimumOrderAgeSeconds`) |
| PENDING | CANCELLED | Customer | Own order |
| PROCESSING | SHIPPED | Admin | |
| SHIPPED | DELIVERED | Admin | |

No other move exists. An order keeps the price of the moment when it was placed. The currency is fixed for the whole system.

## Modules

All in `src/OrderProcessing/`. Types and tables of a module are used only in that module; `tests/Unit/ModuleRulesTests.cs` reads the source and checks it.

| Module | Responsible for | Uses | Look first at |
|---|---|---|---|
| `Orders` | Orders and their statuses | Products, Audit, Platform | `CreateOrder.cs`, `CancelOrder.cs`, `ChangeStatus.cs`, `OrderQueries.cs` |
| `Orders/Job` | PENDING to PROCESSING | Orders, Audit, Platform | `JobTimer.cs` (when), `PendingOrdersJob.cs` (may it start), `JobRun.cs` (the work) |
| `Products` | Products and prices | Audit, Platform | `ProductCatalog.cs` |
| `Accounts` | Sign-up, sign-in, sessions, limits | Audit, Platform | `SessionGate.cs`, `SignIn.cs`, `SignInLimiter.cs`, `RequestLimiter.cs` |
| `Audit` | Audit log | Platform | `AuditWriter.cs` |
| `Platform` | Settings, database, log, answers | no module | `AppSettings.cs`, `Refusal.cs`, `Database/TransactionRunner.cs` |
| `Start` | Start of the system, checks of each request | all; nobody uses it | `SystemSetup.cs`, `RequestPipeline.cs`, `Access.cs`, `InterfaceDescription.cs` |

Exceptions: the migrations, and `Orders/OrderTables.cs`, which names accounts and products for the foreign keys.

## Important workflows

**Every request** (`Start/RequestPipeline.cs`): reference number, failure handling, token, place in the request limit, session, role, whole body up to its limit, then the function. The role comes from the database at each request, not from the token.

**Sign in** (`Accounts/SignIn.cs`, `SignInLimiter.cs`): first the limits for the name and the address, then the password, then the session. A running check takes a place in each limit, so many requests at once cannot pass.
Failures and successes of a name are counted apart.

**Swagger page** (`Start/InterfaceDescription.cs`): registered only in the environment Development. It reads the `FunctionDescription` of each function.

**Place an order** (`Orders/CreateOrder.cs`), in one transaction:

1. Look for an order with the same request key. An equal one is the answer; a different one is refused.
2. Check the limits from the settings.
3. Lock the products with `FOR SHARE`, in the order of their IDs.
4. Unknown, inactive, or another price: refuse. Before that, look once more for the key.
5. Save order and lines. If the unique rule for the key is hit, start once more at 1.

**Cancel and change the status**: `UPDATE ... WHERE id = ... AND status = <expected>`. If no row was changed, a second reading finds the reason: 404 or 409.

**Background job**: wait until the next start is due, open a connection without the pool, take the advisory lock, claim the start in `job_state`, then move batches of 1,000 orders,
each in its own transaction. Only orders that existed at the start are moved, so a run always ends. At a stop it finishes the open batch.

**Failures** (`Platform/Database/TransactionRunner.cs`): only a deadlock is repeated, at most 3 times. A lost answer to a commit is never repeated, because the work may be saved.

## Rules for changes

- Take the time from `TimeProvider`, never from `DateTime.UtcNow`. The tests move the clock.
- Lock several rows always in the order of their IDs.
- Write a change and its audit entry in the same transaction.
- A refusal is a normal result (`Refusal`) and not an exception. Its status stands only in `Refusal.cs`.
- A log entry has fixed fields (`Platform/Logging/SystemLog.cs`). Never log a body, name, address, token or the text of a failure.
- A new function names its permission. Without one it is closed for everybody.
- A new function needs a `.Describe(...)` with its answers and refusals. Do not use `.Accepts<T>()`: it changes the routing, so a wrong body would be refused before the sign-in is checked.
- A new setting goes into `AppSettings.cs`, `compose.yaml`, `.env.example` and [CONFIGURATION.md](CONFIGURATION.md).
- Warnings are errors. `dotnet format` must find nothing.

## Constraints

- PostgreSQL 18, no other database. Read committed, 5 seconds for a lock, 30 for a statement.
- Request and sign-in limits live in the memory of one instance; everything else may run several times on one database.
- Times are kept in microseconds, as PostgreSQL does.

## Tables

`accounts`, `sessions`, `products`, `orders`, `order_lines`, `audit_entries`, `job_state` (last start of the job) and `system_state` (currency and signing key, one row). Details: [DATABASE_DESIGN.md](../design/DATABASE_DESIGN.md).

## Where a requirement is proved

[TEST_PLAN.md](../testing/TEST_PLAN.md) links each requirement to its cases. The ID of a case is in the name of its test, for example `TC_034_...`. Results: [TEST_RESULTS.md](TEST_RESULTS.md).
