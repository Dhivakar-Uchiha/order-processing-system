# Software Design: Order Processing System

| Version | Status | Approved on | Author and project owner |
|---|---|---|---|
| 4 | Approved | 01/01/2027 | Dhivakar Sathiyamoorthi |

Fixed: names of the modules, public methods, statuses, error codes, SQL rules. Free: private methods and the split into files inside a module.

## Project structure

```
src/OrderProcessing/            the application, one project
  Program.cs                    start: settings, setup, pipeline
  Start/                        SystemSetup, request pipeline, permissions, InterfaceDescription; may use all modules, no module uses it
  Accounts/                     sign-up, sign-in, FirstAdmin, SessionGate, SignInLimiter, RequestLimiter, PasswordHasher
  Products/                     endpoints, ProductCatalog
  Orders/                       endpoints, CreateOrder, CancelOrder, ChangeStatus, OrderQueries, OrderStatus
  Orders/Job/                   PendingOrdersJob, JobTimer
  Audit/                        AuditEntry, AuditWriter
  Platform/                     AppSettings, Currencies, SigningKey, Permissions, Refusal, RequestInfo, RequestReader, Database/, Logging/; uses no module
tests/Unit/                     rules without a database, and the test of the module rules
tests/Integration/              the application on a real port with a real PostgreSQL 18
tests/Load/                     small program for NFR-001 and NFR-002
docker/db/01_order_app.sh       creates the account of the application in the database, once
Dockerfile  compose.yaml  .env.example  .gitattributes  global.json  Directory.Packages.props
```

One database context, `AppDbContext`, in `Platform/Database/`. It names no table: each module has a mapping class for its own tables, which the context
finds by itself, and uses `db.Set<Order>()`. The test of the module rules reads the compiled code, and the source files for what the compiler leaves out: the types and table names of `Orders/` are used only
in `Orders/`, and so on, and nobody uses `Start/`. Two exceptions, both named in the test: the generated migrations, and the mapping classes, which name the
type of another module only to declare a foreign key. Three things that cross a border have one fixed way:

| Needed | Way |
|---|---|
| Orders shows the name of a product | `ProductCatalog.GetNamesAsync` |
| The job writes audit entries | The batch returns the IDs of the moved orders; `AuditWriter.Add` writes the entries in the same transaction |
| Accounts and the token check need the signing key | `SigningKey` in Platform. `SystemSetup` fills it before the port opens; the key is never read from the table by a module |

Tests read the settings and the database address like the application does.

Packages: `Npgsql.EntityFrameworkCore.PostgreSQL` 10.0.4, `Microsoft.AspNetCore.Authentication.JwtBearer` 10.0.16, `NSec.Cryptography` 26.4.0,
`Serilog.AspNetCore` 11.0.1, `Serilog.Sinks.File` 8.0.0; for the Swagger page `Microsoft.AspNetCore.OpenApi` 10.0.16 and `Swashbuckle.AspNetCore.SwaggerUI` 11.0.1. Tests: `xunit.v3` 4.0.4, `Microsoft.AspNetCore.Mvc.Testing` 10.0.16,
`Microsoft.Extensions.TimeProvider.Testing` 10.11.1, `Microsoft.NET.Test.Sdk` 18.13.0, `xunit.runner.visualstudio` 4.0.2. Only for
writing migrations, not part of the running application: `Microsoft.EntityFrameworkCore.Design` and the tool `dotnet-ef`, both 10.0.16. All versions stand in
`Directory.Packages.props`, also those of indirect packages that are raised because of known weaknesses.

## Types and methods

| Type | Kind | Responsibility | Public methods with parameters and result | Used by |
|---|---|---|---|---|
| `AppSettings` | record | All settings, checked | `Read(IConfiguration)` gives the settings, or a list of all problems | Program, all modules |
| `Currencies` | static class | The allowed currency codes: a fixed list in the code of the ISO 4217 codes with two decimals, with source and date. Not the culture data of .NET, because the small container image does not have it | `IsAllowed(code)` | `AppSettings`, tests |
| `SigningKey` | class, one for the application | Holds the key of the tokens in memory (D-005) | `Set(bytes)`, once; `Value` | `SystemSetup` writes; `SessionGate` and the token check read |
| `Permissions` | static class | The names of the permissions. Which role has which one stands in `Start/` | Constants | Endpoints, pipeline |
| `RequestReader` | class | Reads body, query, header and ID of a request by one rule (section "Reading a request") | `ReadWholeBodyAsync(request, ct)`; `ReadBodyAsync<T>(request, ct)`; `ReadPage(request, errors, otherNames)`; `ReadQueryValue(request, name, errors)`; `ReadId(text)`: value or refusal | Endpoints, pipeline |
| `FunctionDescription` | record | What a function takes and gives, for the Swagger page only (D-017). It changes nothing in how a request is handled | `Describe(description)` at an endpoint | Endpoints write, `InterfaceDescription` reads |
| `InterfaceDescription` | static class | NFR-012: description and page, only in Development | `AddInterfaceDescription(settings)`; `UseInterfaceDescription()` | Program |
| `SystemSetup` | class | Two steps: migrations; then one transaction for everything else (section "Start") | `RunAsync(ct)`; fails with a message that names the setting | Program |
| `FirstAdmin` | class | SEC-013 | `CreateIfMissingAsync(db, password, referenceNumber, ct)` | `SystemSetup` |
| `TransactionRunner` | class | One transaction with repetition after a deadlock | `OpenAsync(ct)`: a context for reading; `RunAsync(work, ct)`: `work` gets a fresh `AppDbContext` for each attempt; `RunOnAsync(db, work, ct)`: the same on the connection of the job | All modules |
| `Refusal` | record | An expected refusal | `Code`, `Message`, `Details`; mapped to a status in one place | All use cases |
| `RequestInfo` | class, one for each request | Reference number, account ID, role | Properties | Pipeline, all use cases |
| `CreateOrder` | class | FR-001, FR-008 | `RunAsync(customerId, lines, requestKey, ct)`: order and "is new", or a refusal | Endpoint |
| `CancelOrder` | class | FR-006 | `RunAsync(customerId, orderId, ct)`: order or refusal | Endpoint |
| `ChangeStatus` | class | FR-003 | `RunAsync(accountId, orderId, target, ct)`: order or refusal | Endpoint |
| `OrderQueries` | class | FR-002, FR-005 | `GetAsync(orderId, owner, ct)`; `ListAsync(owner, status, page, ct)` with page and size in one `PageRequest`; `owner` is empty for an Admin. Gets the names of the products from `ProductCatalog` | Endpoints |
| `OrderStatus` | enum with a static table | The names, and the two moves that an Admin makes. The cancellation and the job each hold their one move in the condition of their own statement | `Before(target)`: the status that is expected, or none | `ChangeStatus`, tests |
| `PendingOrdersJob` | class | Lock and claim, then one run | `TryStartAsync(knownStart, ct)`: a started `JobRun` with its `startedAt`, or skipped with a reason and the stored start. `knownStart` is explained in "Background jobs". Closes the connection itself unless it returns a started run | `JobTimer`, tests |
| `JobRun` | class | Moves the orders and owns the connection with the lock | `RunAsync(ct)`: number of moved orders. Never throws; closes the connection in every case | `JobTimer`, tests |
| `JobTimer` | background service | Waits for the due time, starts a run, calculates the next due time | none | Host |
| `ProductCatalog` | class | FR-009 to FR-011 | `LockForOrderAsync(db, ids, ct)`; `GetNamesAsync(db, ids, ct)`; `ListAsync`; `CreateAsync`; `ChangePriceAsync`; `SetActiveAsync`; `AddSamplesAsync(db, referenceNumber, ct)` | Endpoints, `CreateOrder`, `OrderQueries`, `SystemSetup` |
| `AuditWriter` | class | SEC-006 | `Add(db, entry)` inside a transaction; `WriteRefusalAsync(entry)` alone, never cancelled; a failure goes to the system log | All modules |
| `SessionGate` | class | SEC-012 | `OpenAsync(db, accountId, ct)`: token; `EnterAsync(accountId, number, ct)`: role or none; `RemoveEndedAsync(db, idle, max, ct)` | Sign-in, pipeline, `SystemSetup` |
| `PasswordHasher` | class | SEC-011 | `HashAsync(password, ct)`; `CheckAsync(password, stored, ct)` | Accounts |
| `SignInLimiter` | class | SEC-014: failures of a name and of a source, successful sign-ins of a name, sign-ups of a source. Names are changed to small letters inside this class | `TryBegin(name, source)`: allowed, or time to wait; `End(name, source, outcome)` with `Success`, `Failure` or `NotChecked`: tells whether a limit has just begun; `TrySignUp(source)`; `RemoveOld()`, called by its own timer once a minute | Accounts |
| `RequestLimiter` | class | SEC-008 | `TryEnter(accountId)`: a place, or time to wait and "first refusal of this minute"; `Confirm(place)` when the session was accepted; `GiveBack(place)` when it was not, or could not be checked; `RemoveOld()` like above. Only `Confirm` counts and can start a minute | Pipeline |

No interfaces: there is one version of each type, and tests use the real ones. Time comes from `TimeProvider`, which the framework offers for this. The two
limiters measure their minutes with its stopwatch (`GetTimestamp`), so a clock that is set back cannot make a limit longer.

## Database schema

See `DATABASE_DESIGN.md`: tables, constraints, indexes, statements and migrations.

## API contracts

JSON with names in camelCase. Unknown fields and fields that appear twice are refused. Prices are numbers with two decimals. Times are ISO 8601 in
UTC. Every answer with a price or a total, refusals included, also has the `currency` (BR-013). Every answer of the application has the header `X-Reference-Number`; only a request that the web server
cannot read as HTTP is refused by the server itself, without this header and without the common form. The token is sent as `Authorization: Bearer`.

| Function | Request | Answer |
|---|---|---|
| `POST /api/accounts` | `userName` 3 to 50 characters, only the letters A to Z and a to z, digits, dot, hyphen and underscore; `password` 12 to 128 | `id`, `userName` |
| `POST /api/sessions` | `userName`, `password` | `accessToken`, `tokenType` "Bearer", `endsAt`, `idleSeconds` |
| `GET /api/products` | `page` from 1, default 1; `pageSize` | `items` (`id`, `name`, `price`, `currency`, `isActive`), `page`, `pageSize`, `total` |
| `POST /api/products` | `name` 1 to 100, `price` 0.01 to 99,999.99 | The product |
| `PUT /api/products/{id}/price` | `price` | The product |
| `POST /api/products/{id}/deactivate`, `/reactivate` | nothing | The product |
| `POST /api/orders` | `lines`: `productId`, `quantity`, `expectedPrice`. Header `Idempotency-Key`, 1 to 100 characters, may be missing | The order. 201 has the header `Location: /api/orders/{id}`; the 200 of a repeated request has none |
| `GET /api/orders/{id}` | nothing | The order |
| `GET /api/orders` | `status`, `page`, `pageSize`, each may be missing | `items` without lines, `page`, `pageSize`, `total` |
| `POST /api/orders/{id}/cancel` | nothing | The order |
| `PUT /api/orders/{id}/status` | `status`: SHIPPED or DELIVERED | The order |

The order:

```json
{ "id": "0198c0de-0000-7000-8000-000000000001", "status": "PENDING", "currency": "SGD", "total": 30.60,
  "createdAt": "2027-01-01T10:00:00Z", "updatedAt": "2027-01-01T10:00:00Z",
  "lines": [ { "productId": "0198c0de-0000-7000-8000-0000000000a1", "productName": "Sample product 1", "quantity": 2, "unitPrice": 10.50, "lineTotal": 21.00 },
             { "productId": "0198c0de-0000-7000-8000-0000000000a2", "productName": "Sample product 2", "quantity": 3, "unitPrice": 3.20, "lineTotal": 9.60 } ] }
```

An Admin also gets `customerId`, in the order and in the list. The lines keep the order in which they were sent.

A new product gets 201 without `Location`, because no function reads one single product.

**Lists**: the total number and the page are read one after the other, by two queries. If orders or products change at that moment, the two can differ: for example the job moves the last
PENDING order between them, and the answer shows the total 1 with an empty page. The next request shows the new state.

`endsAt` of a sign-in is the **latest end of the session**: sign-in plus `SessionMaxSeconds`. It ends earlier after `idleSeconds` without a request. The
own end of the token, 8 hours, is not shown, because it does not decide.

**Reading a request.** `RequestReader` does this in one place, after the permission was checked, so that every wrong value gets the same form of answer:

| Part | Rule | Refusal |
|---|---|---|
| ID in the address | Read as text. An ID that is not a UUID cannot exist | 404 `not_found` |
| Query value | Read as text, then checked. `page`: whole number from 1, 64 bits. An unknown name or a name that appears twice is refused, so that a typing mistake does not show the whole list | 400 `invalid_input` |
| Page after the last one | The total number is counted first. If the page is behind the end, the answer is an empty page, without a further query and without `(page - 1) * pageSize`, which could overflow | 200, empty |
| Size of the body | One rule for **every** function, GET included; it stands in the pipeline ("Login and access", step 6) | 413 `request_too_large` |
| Kind of the body | Only `application/json`, for functions that need a body | 415 `unsupported_media_type` |
| Body | Not JSON, unknown or double field, wrong type such as quantity 1.5: the field is named as far as the reader knows it, else `body` | 400 `invalid_input` |
| Missing field | Each field is read as "may be missing" and then checked, so a missing price never becomes 0 | 400 `invalid_input` |
| Text that the database cannot hold, such as the character U+0000 | Refused | 400 `invalid_input` |
| `Idempotency-Key` | Empty, longer than 100 characters or sent twice | 400 `invalid_input` |
| Address or method that does not exist | One catch-all function (`{*path}`, so that it also takes addresses with a dot) for signed-in users | 401 without a session, else 404 `not_found`. A wrong method for a known address gets 404 too, not 405, and `HEAD` is not supported |

A sign-up is counted (`TrySignUp`) before its body is read, because refused ones count too (SEC-014).

A refusal for wrong input names every field that failed a check. A body that cannot be read names only the first problem, for example a wrong type or an unknown field, because the
reading stops there. An order with more than 500 lines gets one error for `lines`, because thousands of errors would fill the
memory. A refusal never repeats the value that was sent:

```json
{ "type": "about:blank", "title": "The input is not valid", "status": 400, "code": "invalid_input", "referenceNumber": "4f0c2a7d9be14c0e8f5a6b7c8d9e0f12",
  "errors": [ { "field": "lines[0].quantity", "rule": "whole number from 1 to 1000" }, { "field": "lines[1].expectedPrice", "rule": "is missing" } ] }
```

A refusal for a changed price:

```json
{ "type": "about:blank", "title": "A price has changed", "status": 409, "code": "price_changed", "referenceNumber": "4f0c2a7d9be14c0e8f5a6b7c8d9e0f12",
  "products": [ { "productId": "0198c0de-0000-7000-8000-0000000000a1", "currentPrice": 12.00, "currency": "SGD" } ] }
```

`currency` is always the value of `CurrencyCode`; with INR there, the answers show INR.

| Status | Codes |
|---|---|
| 400 | `invalid_input` (names each field and its rule), `unknown_product` |
| 401 | `not_signed_in`, `sign_in_failed` |
| 403, 404 | `not_allowed`, `not_found` |
| 409 | `price_changed`, `product_not_active`, `request_key_reused`, `wrong_status` (with `currentStatus`), `user_name_taken` |
| 413, 415, 429 | `request_too_large`, `unsupported_media_type`, `too_many_requests` (with the header `Retry-After` in seconds) |
| 500, 503 | `unexpected_failure`, `try_again` (with `Retry-After: 1`), `database_not_available` |

`product_not_active` and `unknown_product` name the products like `price_changed` does, without a price. The framework's own answers for 401 and 403 are
replaced by this form, and the reason why a token was refused is not sent (`IncludeErrorDetails = false`).

## Business rules

| Rule | Requirement | Enforced in (type, method or constraint) | Refusal |
|---|---|---|---|
| Legal moves only | BR-001, BR-002 | Admin: `OrderStatus.Before`. All four moves: the condition of the update. Check of the column | 400 or 409 |
| Cancel only while PENDING | FR-006, BR-003 | Conditional update in `CancelOrder` | 409 `wrong_status` |
| Prices and active state of one moment | BR-005, BR-008, BR-014 | `ProductCatalog.LockForOrderAsync` | 409 |
| Expected price is only compared | BR-019 | `CreateOrder`; the unit price is taken from the locked row | 409 `price_changed` |
| Totals | BR-006 | `CreateOrder`, with `decimal` | none |
| Limits of lines and quantity | BR-007 | `CreateOrder`, settings; primary key of the lines | 400 |
| Names and prices of products | BR-009 | Input check; checks of the columns | 400 |
| Length and characters of a user name | SEC-015 | Input check; check of the column | 400 |
| Pages | BR-010 | Input check, settings | 400 |
| Request key | BR-011, BR-017 | `CreateOrder`; unique rule | 400, 409 |
| Currency fixed after the first start | BR-013 | `SystemSetup`, `system_state` | The start stops |
| Settings checked | BR-020 | `AppSettings.Read`. An empty value counts as missing: then the default is used, `CurrencyCode` stops the start, and without `AdminPassword` there is no new Admin | The start stops |
| One Admin, roles never change | SEC-013, SEC-016, A-009 | Partial unique index; no statement that changes a role | none |

**Order of the checks in `CreateOrder`**, because the answers depend on it: 1. form of the request: at least one line, whole quantity from 1, price
with at most two decimals, no product twice, length of the key. 2. A known key: compare the lines, answer with the first order or
`request_key_reused`. 3. `MaxOrderLines`, `MaxLineQuantity`. 4. Lock the products. 5. Unknown product. 6. Product not active. 7. Price differs, all of them named.
8. Save. Step 2 comes before step 3, so that a repeated request still works after a limit was lowered (AC-001.22). Step 1 holds only rules that are fixed
in the code. A saved order always met them, so they never refuse a repeated request.

**Before a refusal of step 5, 6 or 7, a request with a key looks up its key once more** in the same transaction. If the order now exists, step 2 answers.
Without this, the second of two equal requests could get 409 although the first one was saved:

```mermaid
sequenceDiagram
  participant A as First request, key K1
  participant D as Database
  participant B as Second request, key K1
  participant M as Admin
  A->>D: key K1? none
  A->>D: lock product, price 10.50
  M->>D: price 12.00 (waits for the first request, later orders wait behind it)
  B->>D: key K1? none, the first one is not saved yet
  A->>D: save order, COMMIT
  A-->>A: 201
  D-->>M: price 12.00 is saved
  B->>D: lock product, price 12.00, differs from 10.50
  B->>D: key K1 again? yes, the first order
  B-->>B: 200 with the first order, not 409
```

Why once is enough: the second request can see the new price only after the change was saved, and the change had to wait until the first request ended.
If nobody changes the product, both reach step 8. The second one hits the unique rule, is rolled back, and `CreateOrder` runs once more; then step 2 finds the order.

## Patterns

See `PATTERN_DECISIONS.md`: used are dependency injection, one class for each use case, result instead of exception, transition table, background worker,
idempotency key, conditional update, and a row lock with a fair queue. Rejected are repository, own unit of work, mediator, state classes and others.

## Login and access

Order of the pipeline in `Program.cs`:

1. Reference number and catching of all failures
2. `UseAuthentication`: check of the token. The role in the token does not exist, so it cannot be used
3. `RequestLimiter.TryEnter`: a place, or 429
4. `SessionGate.EnterAsync`: extends the session and sets the role, then `Confirm`. If the session has ended: `GiveBack` and 401. If the check itself failed: `GiveBack` and
   503 or 500, never 401, because nobody knows whether the session has ended
5. `UseAuthorization`: permission. The fallback rule refuses everybody, so a function without a rule is closed and not open
6. Size: **the body of every request is read before the function does anything.** A function that needs no body, GET and the catch-all included, reads it to its end and
   ignores it. The application refuses above 262,144 bytes. It reads up to 2 MB to the end and throws the rest away, because a caller who is still sending would otherwise
   see a broken connection and not the answer 413. Above 2 MB the web server refuses and closes the connection. It does this only while somebody reads, so this step is needed
7. The function. The owner filter is inside each query of `OrderQueries` and in the update of `CancelOrder`

Only in Development (D-017): the Swagger page stands before these steps; the description `/openapi/v1.json` goes through them like a function with `AllowAnonymous`.

So a request that is too large never changes an order, a product or an account, but it is counted like every other refused one (SEC-008; for sign-up SEC-014, because
`TrySignUp` comes before the reading). Steps 3 and 4 are left out for functions with `AllowAnonymous`. So an old token in the header never stops a new sign-in or sign-up. These two are the
only functions with `AllowAnonymous`; in Development the description of the interface is a third one. A test goes through all functions and **fails** for each one that has neither a named permission nor is one of these
two; the catch-all function for unknown addresses has the rule "signed in". Rules and reasons: `SECURITY_DESIGN.md`.

## Start

```mermaid
sequenceDiagram
  participant P as Program
  participant S as SystemSetup
  participant D as Database
  P->>P: read and check all settings (wrong: message, exit 1)
  P->>S: run
  S->>D: step 1: MigrateAsync, without an own transaction
  Note over S,D: EF Core takes its own lock and its own transactions. A second instance waits
  S->>D: step 2: BEGIN, setup lock
  alt no state row
    S->>D: currency, new signing key, sample products
  else state row exists
    S->>S: same currency? (else message with both, exit 1)
    S->>D: delete the sessions that ended under the stored times
  end
  S->>D: store the session times of now
  S->>D: create the Admin if none exists and the secret is there
  S->>D: COMMIT
  S->>P: signing key in memory
  P->>P: open the port, start the JobTimer
```

`MigrateAsync` must not run inside an own transaction: since EF Core 9 it refuses that, because it could not take its lock. If the start breaks off between the
two steps, the next start does the second one. The setup uses its own connection that waits up to 60 seconds for a lock, because another instance may
be migrating. All entries of one start share one reference number.

## Errors and logging

- **503 or 500**, one rule for all functions, the sign-in and the check of a session included. 503 `database_not_available`: no connection to the database. 503 `try_again`:
  a lock, a deadlock or the time of a command (section "Transactions and concurrency"). 500 `unexpected_failure`: every other failure, for example an audit entry that the
  database refuses. Nothing is saved, with one exception: the commit gets no answer (section "Transactions and concurrency").
- Expected refusals are returned as `Refusal`. Exceptions are for the unexpected; the first step of the pipeline catches them, and `JobTimer` and `JobRun` catch those of the job.
- After 0 changed rows, `CancelOrder` and `ChangeStatus` read the order again to give the right answer: 404 or 409 with the present status.
  If `ChangeStatus` then finds the status that it expected, because the job has just moved the order, it repeats the update once.
- A customer who asks for an order of somebody else gets 404. A second short query finds out whether the order exists; only then the audit entry is written.

| Entry of the system log | Level | Fields besides time, level, event and reference number |
|---|---|---|
| `request_finished` | Information | method, route pattern, status, duration, account ID if known |
| `request_failed` | Error | the same, type of the failure and stack; never the message of the database with values |
| `system_started`, `no_admin` | Information, Warning | version, settings in use without secrets |
| `job_started` | Information | none |
| `job_finished` | Information | duration, number of moved orders, also if it is 0 |
| `job_skipped` | Information | reason |
| `job_failed` | Error | reason, duration, number of orders moved before the failure |
| `audit_entry_not_written` | Error | kind of the entry |

Not logged: path with values, query, headers, bodies, user names, addresses, secrets. The own logs of ASP.NET Core and EF Core start at level Warning, and
values of database commands stay switched off. If the log files cannot be written, requests and the job go on; the console shows the failure without the entry (D-007). A failed start writes its reason to the console, too, without the wrong value of a secret.

## Transactions and concurrency

| Operation | Transaction boundary and isolation | Protection | What the loser sees |
|---|---|---|---|
| `CreateOrder` | One, READ COMMITTED | Queue locks (shared), then `FOR SHARE`; unique key | 409, the first order, or 503 |
| `CancelOrder`, `ChangeStatus` | One, READ COMMITTED | Conditional update, number of rows | 409 with the present status |
| `JobRun` | One for each batch, on the connection that holds the job lock | Job lock, conditional statement | Skipped run |
| `ProductCatalog` changes | One, READ COMMITTED | Queue lock (exclusive), then `FOR UPDATE`; one column | Waits only for orders that were being saved when it asked, then succeeds. 503 `try_again` if one lock takes more than 5 seconds or the command more than 30 |
| Sign-up | One, READ COMMITTED | Unique name | 409 |
| `SessionGate.EnterAsync` | One statement | Condition on both times | 401 if the session has ended; 503 or 500 if the statement failed |

`TransactionRunner` repeats after SQLSTATE 40P01. `CreateOrder` itself repeats once after 23505 on the request key. The work must therefore change nothing
outside the database. The row lock is the guarantee, the queue lock only keeps the queue fair (`DATABASE_DESIGN.md`, "Transactions"). A lock that is not free (55P03) and a command before the commit that takes longer than 30 seconds both give 503 `try_again`.

**The commit gets no answer**, because the connection breaks or the 30 seconds end. PostgreSQL may have saved the operation, and only its answer is lost. The application
cannot know this. It answers 503 `database_not_available`, never `try_again`, and does **not** repeat the operation by itself, because that could save it twice. The operation
is complete or not there at all, never half.

| Operation | What the caller does after this 503 |
|---|---|
| Order with a request key | Sends the same request with the same key again: 200 with the first order if it was saved, otherwise it is handled as a new one. Never two orders |
| Order without a key | Looks at the own list first, because a second request would be a second order |
| Cancel, change of a status or a price, deactivate, reactivate | Reads the record, then decides |
| Create a product; sign-up | Looks at the list of products; tries to sign in |
| Sign-in | Signs in again. A session may have been saved, but nobody received its token, so it cannot be used and ends by itself |
| Batch of the job | Nobody has to act. The run ends with `job_failed`, and the next run takes only what is still PENDING. The number in `job_failed` can be one batch too low |

## Background jobs

```mermaid
sequenceDiagram
  participant T as JobTimer
  participant J as PendingOrdersJob
  participant D as Database
  T->>T: wait until due, by the clock or by the stopwatch
  T->>J: TryStart
  J->>D: own connection, try the job lock
  J->>J: the lock is held, now take the time: startedAt
  J->>D: claim with startedAt
  J-->>T: started, or skipped with a reason
  Note over T: Only now the next due time is calculated
  T->>T: next due time
  T->>J: run, without waiting for its end
  loop until a batch is empty or the application stops
    J->>D: move up to 1,000 orders, audit entries, COMMIT
  end
  J->>D: close the connection, in every case. This frees the lock
```

**Next due time.** `startedAt` is one value, in whole milliseconds, taken **after** the lock is held; otherwise a slow connection could make it older than the start
of another instance. It is written into the database and used here, so both always agree. A waiting time can end a little too early, so the timer
checks again and waits for the rest:

| Result of `TryStartAsync` | Next due time |
|---|---|
| Started | `startedAt` + interval |
| Skipped, "started already in this interval" | Stored start + interval; at once if that is past |
| Skipped, "another run works" | One interval after this attempt, by the stopwatch |
| Failed, for example no database | After the interval, but at most 60 seconds later, by the stopwatch; entry `job_failed` |
| First look after the start of the application | Stored start + interval; at once if that is past or the job never ran |

**When the clock is set back**, also in the middle of a run, a due time by the clock alone could be hours away. So `JobTimer` also uses a stopwatch
(`TimeProvider.GetTimestamp`), which a change of the clock does not touch. It remembers the stored start that it saw last and since when. If the
stopwatch shows one whole interval and the clock has not reached the due time, the job is due all the same, and the timer passes this start as `knownStart`. The claim
accepts it only if exactly this start is still stored: then nobody has started since, and the interval has really passed. So there are never two starts in
one interval for this reason, also with two instances. Example with 300 seconds: start at 10:00:00, one minute later the clock goes back by 2 hours.
The next run starts 300 seconds after the first one, at 08:05:00 of the new clock, and not at 10:05:00.

After a restart the stopwatch begins again. If the stored start lies in the future, the job runs at the latest one interval after the start of the application.

Limit: an order that was placed before the clock was set back has a time in the future. It is not lost. A run takes it as soon as the clock has reached this time plus
`MinimumOrderAgeSeconds`; its real age is not known before. A clock that is set forward can make a run start early after a restart or on another instance.

**The run.** The latest time of creation is fixed as `startedAt` minus `MinimumOrderAgeSeconds`, so the run ends. Lock, claim and batches use one connection that belongs
to this run alone and is opened **without the pool** (`Pooling=false`). A connection of the pool would stay open after a failure and keep the lock. So the lock is
free after success, failure, a refused claim, a stop and a crash. An instance that is frozen but not ended keeps it (`INFRASTRUCTURE_DESIGN.md`, "Failure and recovery"). `JobTimer` catches a failure of `TryStartAsync`, `JobRun` catches its own.

**When the application stops**, the run is told at once, finishes the batch it is in and takes no further one. `JobTimer` waits for that. The web server and the job are told at the same
moment and share 20 seconds (`ServicesStopConcurrently`), so an open request cannot use up the time of the job; the container gets 30. A batch that is cut off is rolled back. A run that stops early writes `job_failed` with the reason "application stops"; the rest waits for the next run. This entry has the level Error although nothing is wrong.

**A held order stops the run.** If something outside the application holds the row of a due order for more than 5 seconds, the batch fails, and the run ends with `job_failed` and the
reason `try_again`. Each later run ends in the same way while the row is held. Nothing is lost, and the next run after that takes the rest (D-002).

**The number in `job_failed`** counts the orders of the batches that were saved before the failure. They stay in PROCESSING, so the entry must show them. If the
run never started, the number is 0.

## Testability

- **Clock**: `FakeTimeProvider` for sessions, limits, ages and the timer. No test waits for minutes. Its stopwatch is the same value as its clock, so it
  cannot show a clock that is set back. For that the tests have a small class of their own on top of it, which moves only the clock.
- **Database**: a real PostgreSQL 18, a new database for each test class. The tests check the version of the server first.
- **Conflicts**: the test holds a row with its own connection, starts the request, waits until the database shows it as waiting (`pg_stat_activity`), then lets go. So
  the order is forced, and the application has no code only for tests.
- **Forced deadlock** (AC-001.20) and a failing audit entry: a command interceptor of EF Core that only the tests register, or a trigger that only the test creates.
- **Two instances**: the application is started twice in the test with the same database.
- **Protection removed** (NFR-007): the protection is taken out in a copy, and the test must then fail (`TEST_PLAN.md`, section 4).
- Test data come from small builder methods with invented values, never from real persons.

### How speed is measured

| Point | NFR-001 | NFR-002 |
|---|---|---|
| Data | Written directly into a fresh database by `tests/Load`: 1,000 accounts, 100,000 orders in the four statuses after PENDING, then `ANALYZE` | The same, and 10,000 PENDING orders |
| Load | 19 customers and 1 Admin at once, each signed in with an own account. Customers in turn: create, read, list, cancel the order just created. The Admin lists with and without a filter. Each caller sends at most 150 requests in a second, so that nobody reaches the request limit | One run of the job |
| Time | After the first job run: 20 seconds to warm up, then 2 minutes. This ends before the next job run | The duration in `job_finished` |
| Result | 95 of 100 within 300 ms, **for each of the four operations**, and no unexpected answer | Within 60 seconds, 10,000 moved |
| Settings | Only `RequestsPerMinute` is raised, to 10,000 | Defaults |

`EXPLAIN (ANALYZE, BUFFERS)` of the list queries, their counts and one job batch is saved with the result. An index that no plan uses is removed. One exception:
`(name, id)` of `products` stays although the trial did not use it, because the trial had only few products.

### Test scenarios beyond the usual cases

They are in the test plan with their numbers. Requirements stay the source; these are the cases that a normal test would miss.

| Scenario | Expected | Requirement |
|---|---|---|
| Two equal requests with one key; the price changes, or the product is deactivated, between them | One order, both answers show it | AC-008.4, AC-008.8 |
| One instance; the claim of the job is held back for 100 ms, then several intervals pass | A start in each interval, no `job_skipped` | FR-004, NFR-009 |
| The connection of instance A is held back for longer than the interval, and B runs meanwhile | A is skipped, and its lock is free afterwards | BR-012 |
| A body of 300 KB, once with and once without a named length: to each function, to GET functions, cancel, deactivate and reactivate too | 413 each time; orders, products and accounts are unchanged | SEC-004 |
| 119 normal requests and 1 with 300 KB in one minute, then one more; 10 sign-ups from one source, 3 of them with 300 KB, then one more | The last one gets 429 each time | SEC-008, SEC-014 |
| Admin sets SHIPPED on a PENDING order, and the job moves it between the update and the second reading | 200 with SHIPPED, not 409 with PROCESSING | FR-003, BR-003 |
| A request with an ended session at 10:00:00, a new sign-in, the first accepted request at 10:00:30, then 120 accepted requests in total | The minute starts at 10:00:30: request 121 is refused until 10:01:30. The request of 10:00:00 counts nowhere | SEC-008 |
| 120 accepted requests in one minute, with 50 requests of an ended session of the same account between them, one after the other | All 120 are accepted | SEC-008 |
| The clock goes back by 2 hours, once during a run and once between two runs, interval 300 | The open run ends; the next one starts 300 seconds after the one before, by the stopwatch | FR-004, AC-004.2 |
| The same with two instances | One start in each interval, each order moved once | BR-012, NFR-004 |
| The check of the session fails: no database, then another failure | 503, then 500, never 401; the count is unchanged | SEC-012, BR-018 |
| The third batch of a run fails | `job_failed` with reason, duration and the number 2,000 | NFR-009 |
| Connection string without further options, then `SHOW lock_timeout` | 5 seconds | BR-018 |
| A batch fails; the next run is due on another instance | It works, the lock is free | BR-012, AC-004.5 |
| The stored start of the job lies one day ahead when the application starts | The job runs at the latest one interval later | FR-004, AC-004.4 |
| The application stops during a run | The open batch ends or is rolled back, the next run takes the rest | AC-004.13 |
| Two instances start together with an empty database | Both run; one Admin, each sample product once | BR-017, SEC-013 |
| Session ended at 10:05, restart at 10:07 with longer times, request at 10:08 | 401 | SEC-012 |
| Last request at 10:00, restart at 10:02 with longer times, request at 10:08 | Accepted | SEC-012, A-019 |
| Two requests of one session, the older one is saved last | The stored time does not go back | SEC-012 |
| Sign-in with the token of an ended session in the header | 200 | SEC-001 |
| 20 sign-ins while the database is down, then the right password | 200 | SEC-014 |
| Failures for `sample.user`, `Sample.User` and `SAMPLE.USER`, 5 in total | Attempt 6 is refused | SEC-014, SEC-015 |
| 21 right sign-ins at the same moment from one address | None starts the limit of 15 minutes | SEC-014 |
| A function without a permission is added in a test | The test of the functions fails; the function answers 403 | SEC-002 |
| A query for products is put into `Orders/` in a test | The test of the module rules fails | D-001 |
| `page=abc`, page 9223372036854775807, `statsu=PENDING`, ID `abc`, body as text, missing price, address `/x.json` with a session | 400, empty page, 400, 404, 415, 400, 404 | AC-005.9, AC-001.19 |
| A taken user name and a refused row, then the log of the database is read | Neither the name nor the hash | SEC-017 |
| The system log cannot be written | Requests are answered | NFR-008 |
| The signing key is replaced, then an old token is used | 401; a new sign-in works | SEC-001 |
