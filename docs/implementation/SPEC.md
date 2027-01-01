# System reference

A short map for developers and AI agents who change this system. It describes the implementation. If it differs from an approved document, the approved document counts:
[requirements](../requirements/BUSINESS_REQUIREMENTS.md), [software design](../design/SOFTWARE_DESIGN.md), [decisions](../design/DECISIONS.md).

## In one paragraph

One ASP.NET Core process serves a JSON API and runs a background job. One PostgreSQL database holds all state. Every change is one transaction. A change of a status or a product, a sign-up and a sign-in
also write their audit entry in it. The guarantees for operations at the same moment come from the database: conditional updates, row locks in a fixed order, unique rules and an advisory lock for the job. Further advisory locks keep the queue for a product fair.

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

All in `src/OrderProcessing/`. The records and tables of a module are used only in that module; `tests/Unit/ModuleRulesTests.cs` checks it in the compiled code and in the source.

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
3. Take the shared queue locks of the products (`pg_advisory_xact_lock_shared`, 128 numbers, in their order), then lock the products with `FOR SHARE`, in the order of their IDs.
4. Unknown, inactive, or another price: refuse. Before that, look once more for the key.
5. Save order and lines, without an audit entry: the order is the record. If the unique rule for the key is hit, start once more at 1.

**Change a product** (`Products/ProductCatalog.cs`): take the exclusive queue lock of the product, then the row with `FOR UPDATE`. The queue lock only makes the queue fair: a change waits for the orders that were being saved when it asked, and later orders wait behind it. The row lock is the guarantee.

**Cancel and change the status**: `UPDATE ... WHERE id = ... AND status = <expected>`. If no row was changed, a second reading finds the reason: 404 or 409.

**Audit log** (`Audit/AuditEntry.cs`, SEC-006): changes of a status, products created or changed, sign-ups, sign-ins, the first Admin, refused sign-ins, refused access, and the first request of a minute above the request limit.
A change and its entry are saved together. A refusal stands even if its entry cannot be written; the system log then has `audit_entry_not_written`.

**Background job**: wait until the next start is due, open a connection without the pool, take the advisory lock, claim the start in `job_state`, then move batches of 1,000 orders,
each in its own transaction. Only orders that existed at the start are moved, so a run always ends. At a stop it finishes the open batch.

**Failures** (`Platform/Database/TransactionRunner.cs`): only a deadlock is repeated, at most 3 times. A lost answer to a commit is never repeated, because the work may be saved.

## Rules for changes

- Take the time from `TimeProvider`, never from `DateTime.UtcNow`. The tests move the clock.
- Lock several rows always in the order of their IDs.
- Write a change of a status, a product or an account and its audit entry in the same transaction. Placing an order has no entry.
- A refusal is a normal result (`Refusal`) and not an exception. Its status stands only in `Refusal.cs`.
- A log entry has fixed fields (`Platform/Logging/SystemLog.cs`). Never log a body, name, address, token or the text of a failure.
- A new function names its permission. Without one it is closed for everybody.
- A new function needs a `.Describe(...)` with its answers and refusals. Do not use `.Accepts<T>()`: it changes the routing, so a wrong body would be refused before the sign-in is checked.
- A new setting goes into `AppSettings.cs`, `compose.yaml`, `.env.example` and [CONFIGURATION.md](CONFIGURATION.md).
- Warnings are errors, except the ones about weaknesses in packages (`NU1900` to `NU1904`). `dotnet format` must find nothing.

## Constraints

- PostgreSQL 18, no other database. Read committed, 5 seconds for a lock, 30 for a statement.
- Request and sign-in limits live in the memory of one instance; everything else may run several times on one database.
- The requests of one instance use at most 80 connections, if the connection string names no other number.
- Times are kept in microseconds, as PostgreSQL does.

## Tables

`accounts`, `sessions`, `products`, `orders`, `order_lines`, `audit_entries`, `job_state` (last start of the job) and `system_state` (currency and signing key, one row). Details: [DATABASE_DESIGN.md](../design/DATABASE_DESIGN.md).

## Where a requirement is proved

[TEST_PLAN.md](../testing/TEST_PLAN.md) links each requirement to its cases. The ID of a case is in the name of its test, for example `TC_034_...`. Results: [TEST_RESULTS.md](TEST_RESULTS.md).
