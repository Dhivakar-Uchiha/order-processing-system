# Architecture: Order Processing System

| Version | Status | Approved on | Author and project owner |
|---|---|---|---|
| 3 | Approved | 01/01/2027 | Dhivakar Sathiyamoorthi |

## 1. Summary

The system is one ASP.NET Core application with one PostgreSQL database. Inside, it is divided into four areas: accounts, products, orders
and the audit log. The hardest problem is that a customer, an Admin and the background job can touch the same data at the same moment.
It is solved in the database: every change of a status names the status it expects, and an order holds its products still while it is
saved. There is no message broker, no cache and no separate lock service, because one database transaction can do all of it.

## 2. Forces and constraints

| Force | Source ID | Effect on the design |
|---|---|---|
| A cancellation and the job meet on one order | BR-003, S-09, S-11 | Conditional update in the database, not a check in the program |
| A price change or a deactivation during an order | BR-014, BR-019 | Product rows are locked for reading until the order is saved. A queue lock before it lets a waiting change have its turn (D-002) |
| One job run at a time, one start in each interval, several instances | BR-012, NFR-004 | A lock and the time of the last start are in the database |
| A change and its audit entry belong together | BR-016 | Same transaction |
| The token is signed, but the session can end after 5 minutes | SEC-001, SEC-012 | A session record is checked at each request |
| The assessor starts it with the README alone | NFR-011 | Compose file with application and database |
| Time until the submission | R-013 | Few parts, order functions first |

Workload: 100,000 orders, 20 callers at once and 10,000 orders for one run are **assumed** (NFR-001, NFR-002). The real numbers are unknown.

## 3. Architecture style

| Option | What it costs | Judgement |
|---|---|---|
| Simple layers for the whole application | Rules of accounts, products and orders mix | Works, but later changes get harder |
| **Modular monolith** | One test must watch the rules between the areas | **Chosen (D-001)**: one deployment, one transaction, clear areas |
| Services for orders, products and accounts | Network, partial failures, no common transaction for BR-014 and BR-016 | Rejected: no requirement asks for separate scaling or teams |

```mermaid
flowchart LR
  C[Customer] -->|HTTP, JSON| A
  D[Admin] -->|HTTP, JSON| A
  subgraph Computer
    A[Application: web interface and background job] -->|SQL| P[(PostgreSQL 18)]
    A -->|JSON lines| L[/System log files/]
  end
```

```mermaid
flowchart TD
  Start --> Orders
  Start --> Accounts
  Start --> Products
  Start --> Audit
  Start --> Platform
  Orders --> Products
  Orders --> Audit
  Products --> Audit
  Accounts --> Audit
  Orders --> Platform
  Products --> Platform
  Accounts --> Platform
  Audit --> Platform
```

## 4. Modules and dependency rules

| Module | Responsibility | Public interface | Owns data | May depend on |
|---|---|---|---|---|
| Orders | Create, read, list, cancel, ship, deliver; the job | HTTP endpoints, `PendingOrdersJob` | orders, order lines, job state | Products, Audit, Platform |
| Products | View, create, price, deactivate, reactivate; sample products | HTTP endpoints, `ProductCatalog` (lock for an order, names) | products | Audit, Platform |
| Accounts | Sign-up, sign-in, sessions, first Admin, limits for attempts and requests | HTTP endpoints, `SessionGate`, `RequestLimiter` | accounts, sessions | Audit, Platform |
| Audit | Writes audit entries; never reads or changes them | `AuditWriter`, the only way to write one | audit entries | Platform |
| Platform | Settings, signing key in memory, names of the permissions, reading of requests, database connection and transactions, errors, reference number, system log, time | used by all | none | nothing |
| Start | Puts the parts together: `Program.cs`, setup at the start, order of the request pipeline, which role has which permission | none | system state | all; nothing depends on it |

**Rule**: a module writes only its own tables. Orders gets products only through `ProductCatalog`. The current user comes from the
request as an account ID and a role; Orders does not know the Accounts module. The setup does not write into tables of a module either: it asks
Accounts for the first Admin and Products for the sample products. The database context is in Platform and names no table; each module
registers its own. **Foreign keys** between modules are allowed: the database must refuse an order without its customer or product, and only the mapping classes name
the other type for this. **Check**: a unit test reads the compiled code and the source files, and fails if a table of another module or a forbidden namespace is used.

Folder structure: `SOFTWARE_DESIGN.md`, section "Project structure".

## 5. Data and integration flows

There are no other systems. If the database is down, each request gets 503 and the system log holds the cause; nothing is half saved.

**Every request** except sign-up and sign-in, which skip the token, the count and the session, and have their own limits (`SECURITY_DESIGN.md`)

```mermaid
sequenceDiagram
  participant U as Caller
  participant H as Request pipeline
  participant D as Database
  U->>H: request
  H->>H: new reference number
  H->>H: check the signature of the token (else 401)
  H->>H: take a place in the minute (over the limit: 429, session not extended)
  H->>D: extend the session if it is still open, read the stored role
  D-->>H: 1 row: the request counts. 0 rows: 401, the place is given back
  H->>H: permission of the role (else 403 and an audit entry)
  H->>H: read the body, at most 256 KB (else 413), before the function starts
  H-->>U: answer with the reference number
```

**Create an order, with a price change at the same moment**

```mermaid
sequenceDiagram
  participant C as Customer
  participant O as Orders
  participant D as Database
  participant A as Admin
  C->>O: lines with expected prices, optional request key
  O->>D: BEGIN, then: is there an order with this key?
  alt key known
    O-->>C: same lines: 200 with the first order. Other lines: 409
  else new
    O->>O: limits of the settings
    O->>D: shared queue lock for each product
    O->>D: read the products FOR SHARE, in the order of their ID
    A->>D: new price for one of them (waits, and later orders wait behind it)
    O->>O: known? active? expected price = current price?
    alt a price differs
      O->>D: with a key: has the same request been saved meanwhile? then 200 with that order
      O-->>C: else ROLLBACK, 409 with the current prices
    else all right
      O->>D: insert order and lines, COMMIT
      O-->>C: 201 with the order
    end
    D-->>A: the price change continues, for later orders only
  end
```

**Cancel while the job runs**

```mermaid
sequenceDiagram
  participant C as Customer
  participant D as Database
  participant J as Job
  C->>D: UPDATE to CANCELLED WHERE status = PENDING (locks the row)
  J->>D: UPDATE to PROCESSING WHERE status = PENDING (waits)
  C->>D: audit entry, COMMIT
  D-->>J: the condition is checked again: not PENDING, row is skipped
  Note over C,J: In the other order the customer changes 0 rows and gets 409 with PROCESSING
```

**Job run with two instances**

```mermaid
sequenceDiagram
  participant A as Instance A
  participant D as Database
  participant B as Instance B
  A->>D: try the job lock: yes
  B->>D: try the job lock: no
  B->>B: log "skipped, another run works"
  A->>D: interval over since the last start? then set it (1 row)
  loop until no order is left
    A->>D: move up to 1,000 orders with their audit entries, COMMIT
  end
  A->>D: close the own connection, also after a failure. This releases the lock (a crash does it too)
```

Three more diagrams are in `SOFTWARE_DESIGN.md`: the start, two equal requests with a price change between them, and the timer of the job. Sign-in is in
`SECURITY_DESIGN.md`, all tables with their keys are in `DATABASE_DESIGN.md`.

## 6. States

| From \ Event | Customer cancels | Job run | Admin sets SHIPPED | Admin sets DELIVERED | Admin sets PENDING, PROCESSING or CANCELLED |
|---|---|---|---|---|---|
| PENDING | CANCELLED | PROCESSING, if old enough | 409, stays | 409, stays | 400, stays |
| PROCESSING | 409, stays | Not touched | SHIPPED | 409, stays | 400, stays |
| SHIPPED | 409, stays | Not touched | 409, stays | DELIVERED | 400, stays |
| DELIVERED | 409, stays | Not touched | 409, stays | 409, stays | 400, stays |
| CANCELLED | 409, stays | Not touched | 409, stays | 409, stays | 400, stays |

Each 409 names the current status. Each 400 names the allowed values SHIPPED and DELIVERED.

## 7. Data design

See `DATABASE_DESIGN.md`: eight tables, their constraints, indexes, transactions and migrations.

## 8. API contract

Fields, types and examples: `SOFTWARE_DESIGN.md`, section "API contracts". Every function can also answer 400 for a request that cannot be read, 413 above
256 KB, 415 for a body that is not JSON by its type, 503 if the database is not available or the operation should be tried again, and 500 with a reference
number. Every function except the first two can also answer 401 and 429. An ID that is not a UUID is answered like an unknown one: 404. So is a known address with another method, for example `DELETE` or `HEAD`: 404, not 405. How each wrong value is
refused: `SOFTWARE_DESIGN.md`, "Reading a request".

| Operation | Caller | Success | Refusals (status, code) | Repeated |
|---|---|---|---|---|
| `POST /api/accounts` sign up | Visitor | 201 | 400 `invalid_input`; 409 `user_name_taken`; 429 `too_many_requests` | 409 |
| `POST /api/sessions` sign in | Visitor | 200 with the token | 400 `invalid_input`; 401 `sign_in_failed`; 429 `too_many_requests` | A further session |
| `GET /api/products` | Customer, Admin | 200, a page | 400 `invalid_input` | Same answer |
| `POST /api/products` | Admin | 201 | 400 `invalid_input`; 403 `not_allowed` | A second product (A-020) |
| `PUT /api/products/{id}/price` | Admin | 200 | 400 `invalid_input`; 403 `not_allowed`; 404 `not_found` | No change, no second audit entry |
| `POST /api/products/{id}/deactivate`, `/reactivate` | Admin | 200 | 403 `not_allowed`; 404 `not_found` | No change, no error |
| `POST /api/orders` | Customer | 201 with the header `Location`; 200 without it for a repeated key | 400 `invalid_input`, `unknown_product`; 403 `not_allowed`; 409 `product_not_active`, `price_changed`, `request_key_reused` | With a key: the first order. Without: a second one |
| `GET /api/orders/{id}` | Customer (own), Admin | 200 | 404 `not_found`, also for an order of somebody else | Same answer |
| `GET /api/orders?status=&page=&pageSize=` | Customer (own), Admin (all) | 200, a page with the total number | 400 `invalid_input` | Same answer |
| `POST /api/orders/{id}/cancel` | Customer (own) | 200 | 403 `not_allowed` (Admin); 404 `not_found`; 409 `wrong_status` | 409 `wrong_status` with CANCELLED |
| `PUT /api/orders/{id}/status` | Admin | 200 | 400 `invalid_input`; 403 `not_allowed`; 404 `not_found`; 409 `wrong_status` | 409 `wrong_status` |

In the environment Development two more addresses answer without a token: `/openapi/v1.json` and the page `/swagger` (NFR-012, D-017). Everywhere else they are unknown.

One split everywhere: 400 means that the request itself is wrong, 409 that it does not fit the present state. Error format: Problem Details
(RFC 9457) with `code` and `referenceNumber`.

## 9. Concurrency and background work

| Invariant | Threat (exact interleaving) | Enforced by | Seen by the caller | Test |
|---|---|---|---|---|
| BR-003 one change wins | The job reads PENDING, the customer cancels, the job writes PROCESSING | `UPDATE ... WHERE status = 'PENDING'` and the number of changed rows | Loser: 409 with the present status; the job skips the order | Cancellation held open while the job runs, and the other way round |
| BR-003 two Admin requests | Both read PROCESSING, both write SHIPPED | The same conditional update | One 200, one 409 | Two held requests |
| BR-014, BR-019 prices of one moment | The price is read, the Admin changes it, the order is saved | `SELECT ... FOR SHARE` until the commit; an update waits | Order with the old price, or 409 with the new one | Price change between lock and commit |
| BR-014 no order after a confirmed deactivation | Active is read, the deactivation is confirmed, the order is saved | The same lock | Order saved before, or 409 `product_not_active` | Deactivation held open |
| BR-015 no lost change | Price and active state are changed at once, the later one writes the whole old row | `SELECT ... FOR UPDATE`, only the changed column is written | Both succeed | AC-010.6, AC-010.7 |
| BR-016 change with audit entry | The change is saved, the entry fails | One transaction | 503, or 500 for another failure, and nothing changed | Audit table refuses the insert |
| BR-017 only once | Two requests create the same name, key, Admin or sample product | Unique rules; a lock for the setup at the start | 409, or the first order | Two held inserts, two instances that start together |
| FR-008 the same request gets the same order | The second request finds no key, the first is saved, the price changes or the product is deactivated, the second sees the new state | The key is looked up once more before such a refusal | Both show the first order | Price change between two equal requests |
| BR-012 one run, one start in each interval | Two instances reach the due time together | Job lock (`pg_try_advisory_lock`) and `last_started_at` in the database | Skipped run in the system log | Two instances, one database |
| BR-012 a failed run holds up nobody | A batch fails, and the connection goes back to the pool with the lock | Own connection without the pool, closed in every case | The next run works | Failed batch, then a run on another instance |
| BR-018 complete or refused | Two operations wait for each other | Locks in a fixed order (queue locks by their number, then rows by their ID), short transactions, at most 5 seconds for each lock and 30 for a command, at most 3 repetitions after a deadlock | 503 `try_again` | Forced failure on each attempt |
| BR-018 a change of a product gets its turn | Orders for one product arrive without a pause, and each new share lock passes the waiting change, until its command ends after 30 seconds | A queue lock before the row lock: shared for an order, exclusive for a change. It is only for the fair queue; the row lock stays the guarantee | The change waits only for orders that were being saved when it asked; later orders wait behind it | An order held open, a change that waits, then a second order |
| SEC-012 an ended session stays ended | A late request extends a session that has just ended; or the times are made longer and the application starts again | `UPDATE sessions ... WHERE` still inside both times; at the start, sessions that ended under the old times are deleted | 401 | Request at the limit; restart with longer times |
| SEC-012 a session does not end too early | Two requests of one session, the older one is saved last | The later time is kept (`GREATEST`) | Nothing | Older request released last |

**Pairs that write the same data**: cancel and job; ship and deliver; order and price change; order and deactivation; two product changes; two
sign-ups; two orders with one key; two job runs; two starts; two requests of one session. Each has a row above. Two sign-ins
of one account, or a sign-in and a start, can delete the same old sessions: both lock them in the order of their key, so nobody waits in a circle. Job and ship: the Admin
gets 409 with PENDING before the job, or SHIPPED after it. Cancel and ship never fit the same status.

**Background work**

| Question | Answer |
|---|---|
| Trigger | Each instance waits until `last_started_at` plus the interval, then tries. The next due time is calculated only after the claim has ended, with the same time that was stored, so no interval is lost |
| After a stop or on the first start | Overdue or never run: it starts at once. Missed runs are not repeated; one run takes everything that is due |
| A run takes longer than the interval | The timer does not wait for the run. The due run cannot get the lock, is logged as skipped, and the next one is due one interval later |
| The process breaks off | The connection ends and frees the lock. Finished batches stay, the open one is rolled back, the next run takes the rest |
| Several instances | One gets the lock; the other finds the lock taken or the last start too young, and logs a skipped run |
| A run fails | Entry with the reason and the number of orders already moved in the system log. The connection is closed, so the lock is free. The timer goes on |
| The application is stopped | The open batch may finish, at most 20 seconds; the rest waits for the next run |
| The clock is set back, also during a run | A stopwatch measures the interval too. If the stored start has not changed for a whole interval, the next run may start, whatever the clock shows |

## 10. Cross-cutting

- **Errors**: one place catches everything. Expected refusals are results, not exceptions. An unexpected failure gives 500 with the reference number.
- **Logging**: audit log in the database (SEC-006), system log as JSON lines in hourly files (NFR-008 to NFR-010, D-007). Neither holds
  passwords, tokens, typed user names, bodies or network addresses (SEC-017). If the system log cannot be written, the application starts and answers as
  usual; the failure is shown on the console without the entry (NFR-008).
- **Configuration and secrets**: environment variables, checked once at the start (BR-020). Secrets are never in the repository (SEC-007).
- **Health**: no function, because the requirements leave it for later. Compose asks the database itself whether it is ready.
- **Testing seams**: the clock (`TimeProvider`) and the address of the database. For forced failures the tests register an interceptor of EF Core; the
  application itself has no code for tests.

## Security

Login and access: `SECURITY_DESIGN.md`, with a place for SEC-001 to SEC-017. Trust boundaries: between the caller and the application
(everything from outside is checked), and between the application and the database (own account without administrator rights).

## Deployment

Locally: `docker compose up` starts two containers, the application and the database (D-012). Without Docker, `dotnet run` with any PostgreSQL 18
works, because the connection is a setting. The application brings its tables up to date at the start (D-011). Going back: start the
earlier version; migrations only add in this project. This way back was not tried. Details: `INFRASTRUCTURE_DESIGN.md`. There is no deployment to the internet or to a cloud.

## Scalability and reliability

- **First limit**: probably the database, because each request also writes the time of the last request into the session. This is an assumption; only the times of the answers were measured (`TEST_RESULTS.md`).
- **Several instances** work for orders, products, sessions and the job. Only the limits on requests and sign-in count for each instance (A-014).
  Each instance has its own pool of at most 80 connections (`DATABASE_DESIGN.md`, "Transactions").
- **Clocks**: instances compare times with the database rows, so their clocks must agree. On one computer they do.
- **Crash**: a transaction is complete or gone. Saved orders survive a restart (NFR-003); the data is on a volume.
- **Backup**: not part of the assignment. Before real use a backup and a tried restore are needed.

## 11. Requirement coverage

| Requirement | Where it is realised |
|---|---|
| FR-001, BR-004 to BR-007, BR-019 | Orders, `CreateOrder`; constraints of orders and order lines |
| FR-002, FR-005, BR-010 | Orders, `OrderQueries` |
| FR-003, BR-001, BR-002 | Orders, `ChangeStatus`; section 6 |
| FR-004, BR-012, NFR-009 | Orders, `PendingOrdersJob` and `JobTimer` |
| FR-006, BR-003 | Orders, `CancelOrder` |
| FR-007, NFR-006, NFR-011 | Files of the repository: `AI_USAGE.md`, `README.md` |
| FR-008, BR-011 | Orders, `CreateOrder`; unique rule for customer and key |
| FR-009 to FR-011, BR-008, BR-009, BR-015 | Products |
| BR-013, BR-020, BR-021 | Platform, `AppSettings` and `Currencies`; Start, `SystemSetup` |
| BR-014, BR-016 to BR-018 | Section 9; Platform, `TransactionRunner` |
| NFR-001, NFR-002 | Indexes in `DATABASE_DESIGN.md`; measured with the load program (D-014) |
| NFR-003, NFR-004 | Database volume; section 9 |
| NFR-005, NFR-007 | Test plan; tests on the real database |
| NFR-008, NFR-010 | Platform, system log (D-007) |
| NFR-012 | Start, `InterfaceDescription` (D-017) |
| SEC-001 to SEC-017 | `SECURITY_DESIGN.md`, section "Scope" |

## 12. Not built, and why

| Part | Why not |
|---|---|
| Message broker, outbox | Nobody outside the database needs to hear of a change |
| Cache | No measured need; a stale price would break BR-014 |
| Job library | One timer and one lock are enough (D-003) |
| Generic repository, mediator, own unit of work | EF Core already does this; see `PATTERN_DECISIONS.md` |
| Page with the interface description (Swagger) outside Development | SEC-001 asks for a token at every other function. In Development it exists (D-017) |
| Health check, sign out, stock and the other ideas of requirements section 13 | Not approved |

## 13. Evolution (future, not planned)

| Signal | Change |
|---|---|
| Several instances in real use | Shared counters for the limits, for example in the database |
| One job run comes near to the length of the interval | Smaller scope for each run, or a worker process of its own |
| Lists become slow with millions of orders | Paging by the last seen order instead of page numbers |
| Another system must hear of status changes | Outbox table and a sender |

## 14. Risks and unverified points

- The values for NFR-001, NFR-002 and the time of one password hash are in `TEST_RESULTS.md`, "Speed". They were measured on one computer and promise nothing for another one.
- The rules of section 9 are tested on a real PostgreSQL 18, where the test itself brings about the conflicting moment (NFR-007). Which case fails without which
  protection: `TEST_PLAN.md`, section 4.
- Docker on Windows can show all callers with one network address; this was not checked. The limits for a source then count all of them together (R-009).
  `TROUBLESHOOTING.md` and `CONFIGURATION.md` say so.
- Three values must be filled in before the first start with Compose: the two of NFR-011 and a password for the database (D-012).
- Only Windows 11 with Docker Desktop was tried.
