# Database Design: Order Processing System

| Version | Status | Approved on | Author and project owner |
|---|---|---|---|
| 3 | Approved | 01/01/2027 | Dhivakar Sathiyamoorthi |

The database holds most guarantees, the program gives the good messages.

| Guarded by | Rules |
|---|---|
| Constraints of the tables | What may exist only once, allowed statuses and ranges, every order has its customer and every line its product |
| Statements and locks of the program inside one transaction | Legal moves of a status (BR-002), prices and active state of one moment (BR-014), a change together with its audit entry (BR-016) |
| The program alone | The total is the sum of the lines (BR-006), and no function changes or deletes an audit entry (SEC-006) |

So SQL that somebody runs by hand can break the rules of the last two rows: `order_app` owns the tables (`SECURITY_DESIGN.md`, "Limits and later").

## Model

```mermaid
erDiagram
  accounts ||--o{ sessions : has
  accounts ||--o{ orders : places
  orders ||--|{ order_lines : contains
  products ||--o{ order_lines : "is ordered in"
  accounts {
    uuid id PK
    varchar user_name
    varchar user_name_key UK "small letters"
    varchar password_hash
    varchar role "Admin or Customer, one Admin at most"
    timestamptz created_at
  }
  sessions {
    bytea number_hash PK
    uuid account_id FK
    timestamptz created_at
    timestamptz last_request_at
  }
  products {
    uuid id PK
    varchar name
    numeric price
    boolean is_active
    timestamptz created_at
  }
  orders {
    uuid id PK
    uuid customer_id FK "unique together with request_key"
    varchar status
    numeric total
    varchar request_key "may be null"
    timestamptz created_at
    timestamptz updated_at
  }
  order_lines {
    uuid order_id PK, FK
    uuid product_id PK, FK
    integer position
    integer quantity
    numeric unit_price
  }
  audit_entries {
    bigint id PK
    timestamptz at
    varchar kind
    varchar actor
    char reference_number
    uuid account_id "may be null, no foreign key"
    uuid order_id "may be null, no foreign key"
    uuid product_id "may be null, no foreign key"
    varchar old_status "may be null"
    varchar new_status "may be null"
    numeric old_price "may be null"
    numeric new_price "may be null"
  }
  system_state {
    smallint id PK "always 1"
    char currency_code
    bytea signing_key
    integer session_idle_seconds
    integer session_max_seconds
    timestamptz created_at
  }
  job_state {
    varchar name PK
    timestamptz last_started_at "may be null"
  }
```

- The unit price is copied into the order line on purpose: it stays as it was (BR-005). The product name is not copied, because a name never changes (A-020).
- The total is stored with the order, because lists show it. No function changes a line after the order was saved, so it stays right.
- `audit_entries` has no foreign keys: an entry must also be possible for a refused request, and it must not lock other rows.

## Tables

All times are `timestamptz` in UTC. All IDs of accounts, products and orders are `uuid` (version 7, made by the program). Every column is `NOT NULL` unless
"may be null" is written. Every foreign key is `ON DELETE RESTRICT`: nothing that others point to can be deleted, and no function deletes an account, a product or an
order. EF Core would otherwise choose to delete the dependent rows too.

### Accounts and sessions

| Table | Column, type, null | Key, constraint | Index and the query it serves |
|---|---|---|---|
| `accounts` | `id uuid`; `user_name varchar(50)`; `user_name_key varchar(50)`; `password_hash varchar(200)`; `role varchar(10)`; `created_at` | Primary key `id`; unique `user_name_key`; check: `user_name_key = lower(user_name)`, `user_name ~ '^[A-Za-z0-9._-]{3,50}$'`, role is `Admin` or `Customer`; unique partial index: at most one row with role `Admin` | `user_name_key`: sign-in |
| `sessions` | `number_hash bytea`; `account_id uuid`; `created_at`; `last_request_at` | Primary key `number_hash`; foreign key to `accounts` | Primary key: each request. `account_id`: removing old ones at sign-in |

### Products

| Table | Column, type, null | Key, constraint | Index and the query it serves |
|---|---|---|---|
| `products` | `id uuid`; `name varchar(100)`; `price numeric(7,2)`; `is_active boolean`; `created_at` | Primary key `id`; check: name not empty, price from 0.01 to 99,999.99 | `(name, id)`: the sorted list |

### Orders

| Table | Column, type, null | Key, constraint | Index and the query it serves |
|---|---|---|---|
| `orders` | `id uuid`; `customer_id uuid`; `status varchar(10)`; `total numeric(16,2)`; `request_key varchar(100)`, may be null; `created_at`; `updated_at` | Primary key `id`; foreign key to `accounts`; check: one of the five statuses, total above 0; unique `(customer_id, request_key)` where the key is not null | `(customer_id, created_at desc, id desc)`: own list. `(created_at desc, id desc)`: list of the Admin. `(status, created_at, id)`: list with a filter, and the job |
| `order_lines` | `order_id uuid`; `product_id uuid`; `position integer`; `quantity integer`; `unit_price numeric(7,2)` | Primary key `(order_id, product_id)`, so a product appears once; foreign keys to `orders` and `products`; check: quantity from 1 to 100,000, price from 0.01 | Primary key: lines of an order |

The highest possible total is 4,999,999,500,000.00 (AC-001.24). `numeric(16,2)` holds up to 99,999,999,999,999.99. The check of the quantity uses the
highest value that the setting allows; the setting itself is checked by the program. Known gap: PostgreSQL counts `NaN` as larger than every number, so by direct SQL `NaN` passes
the checks of `total` and `unit_price`. The application cannot write it, because `decimal` has no such value.

### Audit entries

| Table | Column, type, null | Key, constraint | Index and the query it serves |
|---|---|---|---|
| `audit_entries` | `id bigint`, counted by the database; `at`; `kind varchar(40)`; `actor varchar(10)`: `account`, `job`, `system` or `unknown`; `reference_number char(32)`; and, all may be null: `account_id uuid`, `order_id uuid`, `product_id uuid`, `old_status`, `new_status varchar(10)`, `old_price`, `new_price numeric(7,2)` | Primary key `id`; check: `kind` is a known one, `actor = 'account'` needs an `account_id` | None besides the key: no function reads it (A-019) |

Kinds: `order_status_changed`, `product_created`, `product_price_changed`, `product_deactivated`, `product_reactivated`, `signed_up`, `signed_in`,
`sign_in_refused`, `sign_in_limit_began`, `request_limit_reached`, `access_refused`, `admin_created`. A new order is no change of a status; its own row holds
customer and time. The setup writes `admin_created` for the first Admin and `product_created` for each sample product, with the actor `system`.

The time of an entry is taken **after** the row was locked. Entries about one record are read in the order of their `id`.

### System and job

| Table | Column, type, null | Key, constraint | Index and the query it serves |
|---|---|---|---|
| `system_state` | `id smallint`; `currency_code char(3)`; `signing_key bytea`; `session_idle_seconds integer`; `session_max_seconds integer`, both as they were at the last start; `created_at` | Primary key `id`; check `id = 1`, so there is one row; key has 32 bytes | None |
| `job_state` | `name varchar(40)`; `last_started_at`, may be null | Primary key `name` | None |

## Transactions

Isolation level: READ COMMITTED, the default of PostgreSQL. Each attempt to get a lock waits at most 5 seconds. This is part of the connection string
(`Options=-c lock_timeout=5000`), because a `SET` is lost when the connection goes back to the pool. A statement can need several locks, so one request can wait
longer in total; the command ends after 30 seconds. The setup uses its own connection with 60 seconds for a lock and 120 for a command. The application adds
these options, and `Pooling=false` for the job, **itself** to the connection string of the setting, so nobody can forget them.

The pool for the requests has at most 80 connections, if the connection string names no other number (`Maximum Pool Size`). PostgreSQL allows 100 by default, so the job, a start and
an administrator still get one. A request that finds no free connection waits up to 15 seconds, the default of Npgsql, then gets 503 `database_not_available`. Two or more
instances on one database need a smaller number for each, or a higher `max_connections`.

| Use case | Together in one transaction | Locks, in this order |
|---|---|---|
| Create an order | Look up the key, lock the products, look up the key again before a refusal, insert order and lines | Queue locks of the products, shared, sorted by their number; products `FOR SHARE`, sorted by ID; unique rule of the key |
| Cancel, ship, deliver | Conditional update, audit entry | The order row |
| Job batch | Move up to 1,000 orders; insert one audit entry for each returned ID through `AuditWriter` | Order rows, sorted by time and ID |
| Product change | Lock, change of one column, audit entry | Queue lock of the product, exclusive; the product row `FOR UPDATE` |
| Sign-up | Account, audit entry | Unique rule of the name |
| Sign-in | Remove old sessions of the account, new session, audit entry | Old sessions of this account, sorted by `number_hash` |
| Setup at the start, **after** the migrations (the row of `job_state` comes with the first migration) | State row, sessions that have ended, Admin, sample products and their audit entries | Setup lock (`pg_advisory_xact_lock`); ended sessions, sorted by `number_hash` |

The statements that carry the rules:

```sql
-- Before the rows of products are locked: the queue lock, in a statement of its own, for a fair queue only.
-- An order, for each product in the order of the number:  pg_advisory_xact_lock_shared(...)
-- A change of a product:                                  pg_advisory_xact_lock(...)

-- Create an order: the prices and the active state cannot change until COMMIT
SELECT id, name, price, is_active FROM products WHERE id = ANY(@ids) ORDER BY id FOR SHARE;

-- Cancel. Ship and deliver look the same with another expected status and without the customer
UPDATE orders SET status = 'CANCELLED', updated_at = @now
WHERE id = @id AND customer_id = @customer AND status = 'PENDING';

-- One batch of the job. The time limit is fixed at the start of the run, so the run ends
WITH due AS (
  SELECT id FROM orders WHERE status = 'PENDING' AND created_at <= @latest
  ORDER BY created_at, id LIMIT 1000 FOR UPDATE
)
UPDATE orders o SET status = 'PROCESSING', updated_at = @now FROM due WHERE o.id = due.id RETURNING o.id;

-- Claim the interval, while the job lock is held. @known: the stored start that this instance has known, unchanged, for
-- a whole interval by its stopwatch, else null. It helps when the clock was set back
UPDATE job_state SET last_started_at = @started
WHERE name = 'pending-orders' AND (last_started_at IS NULL OR last_started_at <= @started - @interval
  OR last_started_at = @known);

-- Extend a session, only if it is still open. A late older request never moves the time back
UPDATE sessions s SET last_request_at = GREATEST(s.last_request_at, @now) FROM accounts a
WHERE s.number_hash = @hash AND a.id = s.account_id AND a.id = @account
  AND s.last_request_at > @now - @idle AND s.created_at > @now - @max
RETURNING a.role;

-- At the start, with the times that were stored at the start before: what has ended stays ended
-- The rows are locked in the order of their key (BR-018). A sign-in uses the same form with
-- "account_id = @account AND created_at <= @now - 8 hours" as its condition
WITH ended AS (
  SELECT number_hash FROM sessions
  WHERE last_request_at <= @now - @stored_idle OR created_at <= @now - @stored_max
  ORDER BY number_hash FOR UPDATE
)
DELETE FROM sessions s USING ended WHERE s.number_hash = ended.number_hash;
```

**Why this is safe.** At READ COMMITTED a statement that waited for a row checks its condition again on the new version of the row. A cancelled order
is therefore skipped by the job. `ORDER BY` together with a lock can return rows in a wrong order only if the sorted column changes; ID and time of
creation never change. `FOR SHARE` lets several orders hold the same product, and lets a change of this product wait.

**Two locks for a product, with separate purposes** (D-002). The row lock is the guarantee for price and availability, also against a change that somebody makes with SQL outside the
application. It is not fair: a new `FOR SHARE` passes a waiting `FOR UPDATE`, so under a steady stream of orders for one product a change could wait until its command ended, and got 503.
The queue lock only makes the queue fair. It is an advisory lock that ends with the transaction; its number is made from the ID of the product. An order takes it shared, a change exclusive, and
PostgreSQL lets nobody pass a waiting one. So a change waits only for orders that were being saved when it asked, and orders that arrive later wait behind it. There are
128 numbers, so that large orders of many callers cannot fill the lock table of PostgreSQL. Two products can have the same one; then they wait for each other a little more often. Everybody takes the queue locks before the row locks, each kind in a fixed order, so nobody waits in a circle. The cost is one more
statement for each order.

**Unique rule hit** (SQLSTATE 23505): the transaction is rolled back. For a user name the answer is 409. For a request key the operation runs once
more and then finds the first order. Together with the second look-up before a refusal, both of two equal requests always show the first order
(`SOFTWARE_DESIGN.md`, "Business rules").

**Deadlock** (40P01): the whole operation is repeated at most 3 times, then 503 `try_again`. **Lock not free after 5 seconds** (55P03) or **command
ended after 30 seconds**: 503 `try_again` at once. This counts for queue locks and row locks alike. The numbers of A-016 are a constant.

**No answer to the commit** (connection lost, or the 30 seconds end): nobody knows if the transaction was saved, so it is not repeated. What the caller does is in `SOFTWARE_DESIGN.md`,
"Transactions and concurrency".

## Migrations

- EF Core migrations, kept in the repository. The generated SQL is read before it is committed.
- The first one creates all tables. Migrations only add; a change of the table design later is a new one.
- They run at the start of the application (D-011), before the setup and **not inside its transaction**: EF Core 9 and later refuse that, because they take
  an own lock for migrations. For use in production a script is made with `dotnet ef migrations script --idempotent`.
  The migrations at the start cannot be switched off by a setting.
- Undo in development: remove the volume and start again. No live data exists.

## Sample data

Five products with invented names and prices are created together with the state row, so exactly once and in the currency of that moment (BR-013,
BR-017). No accounts except the Admin, no orders, no data of persons.

## Personal data

| Column | Why it is there | Question for the PDPA compliance review |
|---|---|---|
| `accounts.user_name`, `user_name_key` | Sign-in | How long accounts are kept (A-002) |
| `orders.customer_id` | Owner of the order | How long orders are kept (A-004) |
| `audit_entries.account_id` | Explains who did what | How long the audit log is kept (A-010) |
| `sessions.account_id` and its times | End of a session | Removed at the next start of the application, or at the next sign-in of this account after 8 hours |

No table holds a name of a person, an address, an e-mail address, a phone number or a network address.

## Performance

Assumed volume: 100,000 orders. The three indexes of `orders` serve the lists and the job. The total number of a list is counted each time; for this
volume it is fast enough on the development computer (`TEST_RESULTS.md`, "Speed"). How it is measured, and how each index is proved or removed: `SOFTWARE_DESIGN.md`, "How speed
is measured". `order_lines.product_id` has no index on purpose: no query searches by it, and products are never deleted.
