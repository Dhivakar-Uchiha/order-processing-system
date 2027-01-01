# Business Requirements: Order Processing System

| Version | Status | Approved on | Author and project owner |
|---|---|---|---|
| 14 | Approved | 01/01/2027 | Dhivakar Sathiyamoorthi |

`CONFIRMED` rows come from the assignment or from a decision of the project owner. `ASSUMED` rows were derived or proposed during the
analysis and are shown to the project owner at the approval. No question is open.

## 1. Source

Copied word for word from the assignment text. Headings and bullet signs are left out.

| ID | Original statement (word for word) |
|---|---|
| S-01 | Post completion of the coding assignment we will schedule a Coding walkthrough + Design Pattern Round. |
| S-02 | Take-Home Assignment: Building an Order Processing System |
| S-03 | The goal of this assignment is to assess your ability to design, implement, and test a backend system in any language (Java, .NET etc) that handles order processing efficiently. |
| S-04 | You have been hired to build the backend for an E-commerce Order Processing System. |
| S-05 | The system should allow customers to place orders, track their status, and support basic order operations. |
| S-06 | Create an order: Customers should be able to place an order with multiple items. |
| S-07 | Retrieve order details: The system should allow fetching order details by order ID. |
| S-08 | Update order status: The order should have statuses like PENDING, PROCESSING, SHIPPED, and DELIVERED. |
| S-09 | A background job should automatically update PENDING orders to PROCESSING every 5 minutes. |
| S-10 | List all orders: Retrieve all orders, optionally filtered by status. |
| S-11 | Cancel an order: Customers should be able to cancel an order, but only if it’s still in PENDING status. |
| S-12 | Extensive use of Cursor AI, ChatGPT for every aspect of the coding assignment is encouraged. |
| S-13 | Candidate needs to explain what they used it for, what were the issues found, how they corrected it. |

S-12 encourages the use of AI tools and names two examples. It is not a function of the system. This project uses
Claude Code and ChatGPT; `AI_USAGE.md` says for what.
S-01, S-02 and S-04 describe the occasion and the setting; no function follows from them. Because code and patterns are looked at
(S-01), the design records the reasons for its choices.

## 2. Goal and scope

**Goal**: customers can place an order, follow it and cancel it in time, and every order moves through its statuses reliably.

**In scope, from the original**: create, read, list, cancel, status change, the background job, and the record of AI use.

**In scope, beyond the original**: chosen by the project owner on 01/01/2027, and to be named as additions in every document for the assessor.

| Addition | Requirements | Why it is there |
|---|---|---|
| Currency as a setting | BR-013 | The assignment names no currency. The project owner asked for the setting. It has no default, because a wrong currency cannot be corrected later (Q-016) |
| Job interval and minimum order age as settings | FR-004 | S-09 can be read in two ways; short values make local tests fast |
| Limits for orders, pages and sessions as settings | BR-021 | They change without a change of the code |
| Structured system log with a reference number, job log, retention | NFR-008 to NFR-010, SEC-017 | Failures can be found and explained |
| Protection against duplicate orders | FR-008 | A repeated request must not order twice |
| Refusal of an order when a price has changed | BR-019 | No customer pays a price that was not shown before |
| Products: view, create, change price, deactivate, reactivate | FR-009 to FR-011 | An order needs products and prices |
| Sign-up, sign-in, sessions, two fixed roles | SEC-001 to SEC-003, SEC-010 to SEC-013, SEC-015, SEC-016 | Orders belong to customers |
| Safeguards: input limits, safe errors, audit log, secrets, limits on requests, sign-in and sign-up | SEC-004 to SEC-008, SEC-014, SEC-017 | Protection of the system and its records |

**Out of scope**: web pages, payment, stock, delivery addresses, shipping cost, tax, discounts, invoices, refunds, notifications,
changing the items of a placed order, and managing customers by an Admin. The source names none of them.

**Success measure**: every criterion of a MUST requirement in section 9 and of a `CONFIRMED` security requirement in section 8 has an automated
test that passes on the delivered version. The one exception is AC-007.1: a person reads `AI_USAGE.md` and records the result.

```mermaid
stateDiagram-v2
    [*] --> PENDING: customer places an order
    PENDING --> PROCESSING: background job, every 5 minutes, if old enough
    PENDING --> CANCELLED: customer cancels
    PROCESSING --> SHIPPED: Admin
    SHIPPED --> DELIVERED: Admin
    CANCELLED --> [*]
    DELIVERED --> [*]
```

## 3. Actors

| Actor | May do | May not do |
|---|---|---|
| Visitor (not signed in) | Sign up as a customer; sign in | Anything else |
| Customer | View active products; place an order; read, list and cancel own orders | See or cancel orders of others; change products; change a status in another way |
| Admin (staff) | Read and list all orders; move an order to SHIPPED and DELIVERED; create products, change prices, deactivate and reactivate products | Place or cancel an order for a customer; skip or reverse a status |
| Background job | Move PENDING orders to PROCESSING | Any other change |

## 4. Glossary

| Term | Meaning (no technical details) | Do not call it |
|---|---|---|
| Order | What one customer asked to buy, at one moment | Cart, purchase |
| Order line | One product with its quantity and unit price inside an order | Item row |
| Expected price | The unit price that the customer saw and sends with an order line | Price of the order |
| Product | Something that can be ordered, with a name and a current price | Article, SKU |
| Status | Where the order stands: PENDING, PROCESSING, SHIPPED, DELIVERED, CANCELLED | State, stage |
| Final status | DELIVERED or CANCELLED. The order does not change any more | Closed |
| Admin | A member of staff who handles orders and products | Operator, manager |
| Job run | One execution of the background job | Batch |
| Job interval | The time from the start of one job run to the start of the next, counted once for the whole system and not for each instance. The setting is named `JobIntervalSeconds` | Waiting time |
| Minimum order age | How many seconds ago an order must have been placed before a job run moves it. The setting is named `MinimumOrderAgeSeconds`; it does not change how often the job runs | Interval, waiting time |
| Cancellation window | The time in which a customer can cancel an order: from placing it until a job run moves it | Grace period |
| Audit log | The record of who changed or tried what, and when. It also holds the security events; there is no separate security log | History |
| System log | The technical record of what the system did, for finding failures | Audit log |
| Reference number | The number that the system gives to one request or one job run, to find everything that belongs to it | Order ID |
| Source | The network address that a request comes from | Client, device |
| Active product | A product that can be ordered. A deactivated one cannot | Enabled |
| Session | The time from signing in until the access ends | Login |

## 5. Functional requirements

| ID | Requirement | Type (explicit / derived / assumption) | Source | Priority | Status |
|---|---|---|---|---|---|
| FR-001 | A customer places an order with one or more order lines, each with product, quantity and expected price (BR-019). The new order is PENDING and gets a unique order ID | explicit; PENDING as first status is derived from S-08 and S-09, the order ID from S-07; the expected price is an addition by the project owner | S-05, S-06, S-07, S-08, S-09 | MUST | CONFIRMED 01/01/2027 |
| FR-002 | An order is read by its order ID, with lines, prices, total, status and times. Each line shows ID and name of the product; an Admin also sees the account ID of the customer (A-020) | explicit: read by order ID, and the status; derived: lines from S-06; addition: prices, total and times | S-05, S-06, S-07, Q-004 | MUST | CONFIRMED 01/01/2027 |
| FR-003 | An Admin moves an order from PROCESSING to SHIPPED and from SHIPPED to DELIVERED | derived: S-08 asks for status updates, and the job covers only the first one | S-08, Q-003 | MUST | CONFIRMED 01/01/2027 |
| FR-004 | A background job runs by itself every 5 minutes and moves PENDING orders to PROCESSING. Two settings, changed without a change of the code: `JobIntervalSeconds`, default 300 (5 minutes), a whole number from 1 to 3,600; `MinimumOrderAgeSeconds`, default 0, a whole number from 0 to 86,400. With age 0 every PENDING order moves; with a higher number only orders that were placed at least that many seconds ago. With any other value the system does not start (limits: A-011) | explicit; the settings are an addition by the project owner | S-09, Q-002, Q-014 | MUST | CONFIRMED 01/01/2027 |
| FR-005 | Orders are listed, optionally only those with one given status | explicit | S-10 | MUST | CONFIRMED 01/01/2027 |
| FR-006 | A customer cancels an order while it is PENDING. In every other status the request is refused | explicit | S-11 | MUST | CONFIRMED 01/01/2027 |
| FR-007 | The file `AI_USAGE.md` in the submission repository explains what AI was used for, which issues were found, how they were corrected and how the result was verified | explicit | S-13 | MUST | CONFIRMED 01/01/2027 |
| FR-008 | Sending the same order request twice with the same request key creates one order. The key is optional | addition by the project owner | Q-005 | MUST | CONFIRMED 01/01/2027 |
| FR-009 | A signed-in user views the products with name and current price. Customers see active products, an Admin sees all. A few sample products are loaded at the first start (A-007) | addition by the project owner | Q-004 | MUST | CONFIRMED 01/01/2027 |
| FR-010 | An Admin creates a product with name and price, and changes the price of a product | addition by the project owner | Q-004 | MUST | CONFIRMED 01/01/2027 |
| FR-011 | An Admin deactivates and reactivates a product | addition by the project owner | Q-004 | MUST | CONFIRMED 01/01/2027 |

## 6. Business rules and invariants

| ID | Rule that must always hold | Source | Priority | Status |
|---|---|---|---|---|
| BR-001 | An order has exactly one status at any time: PENDING, PROCESSING, SHIPPED, DELIVERED or CANCELLED | S-08, S-11; the fifth name is derived from "cancel" | MUST | ASSUMED |
| BR-002 | Only these moves exist: PENDING to PROCESSING, PENDING to CANCELLED, PROCESSING to SHIPPED, SHIPPED to DELIVERED | S-08, S-09, S-11, Q-003 | MUST | ASSUMED |
| BR-003 | The check of a status and its change are one inseparable step in the stored data. If a cancellation and a job run meet on the same order, exactly one succeeds, and the order never changes again because of the other | derived from S-09 and S-11; confirmed by the project owner | MUST | CONFIRMED 01/01/2027 |
| BR-004 | An order is saved completely with all its lines, or not at all | derived from S-06 | MUST | ASSUMED |
| BR-005 | The unit price comes from the system, never from the caller (the expected price is only compared, BR-019), and stays as it was when the order was placed | Q-004 | MUST | ASSUMED |
| BR-006 | Line total = quantity x unit price. Order total = sum of line totals. Two decimals, in the currency of BR-013 | Q-004, A-001 | MUST | ASSUMED |
| BR-007 | An order has at least 1 and at most `MaxOrderLines` lines (default 100), each quantity is a whole number from 1 to `MaxLineQuantity` (default 1,000), and a product appears once in an order | Q-007 | MUST | ASSUMED |
| BR-008 | A deactivated product cannot be ordered. Orders that were placed before keep their lines, prices and course. Products are never deleted | Q-004 | MUST | ASSUMED |
| BR-009 | A price is from 0.01 to 99,999.99 with at most two decimals. A product name has 1 to 100 characters and may appear twice (A-020) | Q-004 | MUST | ASSUMED |
| BR-010 | Lists of orders and of products come in pages of `DefaultPageSize` (default 20) unless the caller asks for a size from 1 to `MaxPageSize` (default 100). Pages are counted from 1; a page after the last one is empty. Orders are sorted by time, newest first, products by name; equal ones by ID | Q-008 | MUST | ASSUMED |
| BR-011 | A request key has 1 to 100 characters, belongs to one customer and is remembered as long as its order exists | Q-005 | MUST | ASSUMED |
| BR-012 | At most one job run works at any time, and at most one starts in each job interval, also with several instances of the system. A run that is due while another one works is skipped, not queued. A run that breaks off does not hold up the next one (one interval for the whole system: A-013) | derived from S-09; confirmed by the project owner, Q-014 | MUST | CONFIRMED 01/01/2027 |
| BR-013 | The whole system uses one currency. The setting `CurrencyCode` names it by three capital letters. It has no default and must be set before the first start; without it the system does not start. Only a currency with two decimals is allowed, for example INR, SGD, USD or EUR. The code is shown with every price and total. The currency is fixed when the first product is created, sample products included. If the setting names another one later, the system does not start, so an amount is never shown in a wrong currency | A-001, Q-016 | MUST | ASSUMED |
| BR-014 | An order uses the prices and the active state of all its products as they are at one moment, when it is saved. A price change or a deactivation counts completely before or completely after this moment. Once a deactivation is confirmed, no order with this product is saved any more | derived from BR-005 and BR-008; confirmed by the project owner | MUST | CONFIRMED 01/01/2027 |
| BR-015 | Two changes of the same product at the same moment never undo a value that they did not mean to change. For the same value the later one wins (A-006) | derived from FR-010 and FR-011; confirmed by the project owner | MUST | CONFIRMED 01/01/2027 |
| BR-016 | A change of an order or a product and its entry in the audit log are saved together, or neither of them. A sign-up or a sign-in whose entry cannot be written is refused: no account and no session exists. If the entry of a refusal cannot be written, the refusal stands and the failure is in the system log | derived from SEC-006; confirmed by the project owner | MUST | CONFIRMED 01/01/2027 |
| BR-017 | What may exist only once is created only once, also by requests or instances at the same moment: a user name, the Admin, each sample product, the order of a request key | derived from SEC-013, SEC-015, FR-008; confirmed by the project owner | MUST | CONFIRMED 01/01/2027 |
| BR-018 | If operations at the same moment hinder each other, each caller gets a complete result or a refusal that says to try again. Nothing is half saved. Locks in the database are short and always taken in the same order; after a deadlock the system repeats the operation at most 3 times (number: A-016) before it refuses | derived from BR-004; decision of the project owner | MUST | CONFIRMED 01/01/2027 |
| BR-019 | Each order line carries the unit price that the customer expects. It is only compared with the current price in the database and never used in a calculation. If one of them differs, the whole order is refused as a conflict (HTTP 409), and the answer names each product that differs with its current price. The customer confirms by sending the order again with the new price | decision of the project owner, Q-015 | MUST | CONFIRMED 01/01/2027 |
| BR-020 | Every setting is checked at the start. With a value that is not allowed the system does not start, and the message names the setting and the allowed values. The values are listed under "Settings" | derived from FR-004; numbers: A-008 | MUST | ASSUMED |
| BR-021 | Limits that a business changes are settings, see "Settings". A changed value counts from the next start and only for new requests: saved orders stay valid, and a repeated request key still returns its order. Rules that keep the system correct are never settings. The limits of SEC-008, SEC-012 and SEC-014 can be changed only inside their allowed range and never switched off | decision of the project owner; numbers: A-017 | MUST | CONFIRMED 01/01/2027 |

### Settings

Each one is read and checked at the start (BR-020). Whole numbers, if nothing else is said.

| Setting | Default | Allowed | Belongs to |
|---|---|---|---|
| `JobIntervalSeconds` | 300 | 1 to 3,600 | FR-004 |
| `MinimumOrderAgeSeconds` | 0 | 0 to 86,400 | FR-004 |
| `CurrencyCode` | none, must be set | a currency with two decimals | BR-013 |
| `MaxOrderLines` | 100 | 1 to 500 | BR-007 |
| `MaxLineQuantity` | 1,000 | 1 to 100,000 | BR-007 |
| `DefaultPageSize` | 20 | 1 to 500, not above `MaxPageSize` | BR-010 |
| `MaxPageSize` | 100 | 1 to 500 | BR-010 |
| `SessionIdleSeconds` | 300 | 10 to 3,600, not above `SessionMaxSeconds` | SEC-012 |
| `SessionMaxSeconds` | 3,600 | 60 to 28,800 | SEC-012 |
| `RequestsPerMinute` | 120 | 1 to 10,000 | SEC-008 |
| `SignInFailuresPerUserName` | 5 | 1 to 100 | SEC-014 |
| `SignInFailuresPerSource` | 20 | 1 to 100 | SEC-014 |
| `SignInsPerUserName`, successful ones | 10 | 1 to 100 | SEC-014 |
| `SignUpsPerSource` | 10 | 1 to 100 | SEC-014 |
| `LogRetentionDays` | 30 | 1 to 365 | NFR-010 |
| Password of the Admin, a secret | none | SEC-011 | SEC-013 |

**Fixed in the code on purpose**: the statuses and their moves, at least one line and quantity 1, one line for each product, prices from
the database, two decimals, the range of a price, the roles, the name `admin`, the rules for passwords and user names, the size of a
request, the waiting times of SEC-014, the lengths of names and keys, and everything about saving completely or not at all.

### Cancellation window

A customer can cancel until a job run moves the order. The table uses `JobIntervalSeconds` = 300; a run "at 10:05" is an example.

| `MinimumOrderAgeSeconds` | Shortest window | Longest window | Example |
|---|---|---|---|
| 0 (default) | Almost none | Almost 5 minutes, plus the time of the run | Placed at 10:04:59: moved at 10:05. Placed at 10:00:01: moved at 10:05 |
| 300 | 5 minutes | Almost 10 minutes, plus the time of the run | Placed at 10:04:59: moved at 10:10. Placed at 10:00:01: moved at 10:10 |

In general the shortest window is the minimum order age, and the longest is that age plus one job interval. With the defaults, a
customer who orders just before a run has practically no time to cancel. This is accepted, because it is what S-09 says. If the
business wants a guaranteed time, only the setting changes. While the system is off, the window stays open.

**Short values are for local tests.** The delivered version uses the defaults, because S-09 asks for 5 minutes.

## 7. Non-functional requirements

| ID | Requirement with a number and how it is measured | Source | Priority | Status |
|---|---|---|---|---|
| NFR-001 | Create, read, list and cancel answer within 300 ms for 95 of 100 requests, with 100,000 stored orders and 20 callers at once, measured by a load run on the development computer. The request limit of SEC-008 is raised for this run only | S-03 "efficiently", Q-010 | SHOULD | ASSUMED |
| NFR-002 | One job run moves 10,000 PENDING orders within 60 seconds, measured by a test run | S-03, S-09, Q-010 | SHOULD | ASSUMED |
| NFR-003 | A saved order is still there after the system restarts, checked by a test | derived from S-05 | MUST | ASSUMED |
| NFR-004 | With two instances of the system running, at most one job run works at a time and each order moves to PROCESSING exactly once, checked by a test | derived from S-09, Q-009, Q-014 | MUST | ASSUMED |
| NFR-005 | Every criterion of a MUST requirement and of a `CONFIRMED` security requirement has at least one automated test, except AC-007.1, which a person checks. The proof: section 3 of `TEST_PLAN.md` names the criteria of each case, and `TEST_RESULTS.md` holds the results | S-03 | MUST | ASSUMED |
| NFR-006 | The submission repository holds only the code, the tests, the final approved documents, `README.md`, `AI_USAGE.md`, the seven supporting documents `SPEC.md`, `SETUP.md`, `DEPENDENCIES.md`, `CONFIGURATION.md`, `API.md`, `TEST_RESULTS.md` and `TROUBLESHOOTING.md`, and the files that Git, the build and a local start need, such as `.gitignore` and settings without secrets. Its files and its whole history hold no earlier drafts, impact pages, workflow records, review reports, paths of a personal computer, credentials, references to an organisation or company e-mail addresses. Meant are private employers and clients; the makers of tools and technologies may be named. The author of the commits is Dhivakar Sathiyamoorthi. Checked before each push with a list of the tracked files and a search through the history | decision of the project owner, 01/01/2027; supporting documents added in version 12 | MUST | CONFIRMED 01/01/2027 |
| NFR-007 | Each rule for operations at the same moment (BR-003, BR-012, BR-014 to BR-019) has at least one test on the real database, in which the test itself brings about the conflicting moment by controlled steps, so that a few repetitions are enough. For BR-003, BR-012, BR-014 and BR-019 the test also fails when the protection is taken out | S-03, decision of the project owner | MUST | CONFIRMED 01/01/2027 |
| NFR-008 | Each entry of the system log has separate fields: time in UTC, level, kind of event and reference number. The system makes a new reference number for each request, sends it with every answer and writes it into each log and audit entry of the request; a number sent by the caller is not used. If the system log cannot be written, requests are still answered. Checked by tests that read the entries | decision of the project owner | MUST | CONFIRMED 01/01/2027 |
| NFR-009 | Each job run has its own reference number and leaves entries in the system log for start and end, with the time it took and the number of moved orders, also if it is 0. A skipped and a failed run leave one entry with the reason. Checked by tests | decision of the project owner, S-09 | MUST | CONFIRMED 01/01/2027 |
| NFR-010 | Entries of the system log that are older than `LogRetentionDays` (default 30) are deleted by themselves, at each start and then at least every 24 hours. The audit log is not deleted (A-010). Checked by a test with older entries | decision of the project owner; number: A-018 | MUST | CONFIRMED 01/01/2027 |
| NFR-011 | With `README.md` alone, a person who does not know the project can start the system on a computer with the named tools, sign in as Admin and as a customer, place an order and run all tests. It names the values that must be set before the first start: `CurrencyCode` and the password of the Admin. Checked by following the steps in an empty folder | derived from S-01 and S-03 | MUST | ASSUMED |
| NFR-012 | In the environment Development, and only there, the system describes its interface in a form that programs can read (OpenAPI) and shows it on a page (Swagger UI): all functions, roles, fields with their rules, answers and codes. The page can send requests with an access token. In every other environment, also if none is named, both addresses are answered like an unknown one. They show no stored data | decision of the project owner, 01/01/2027 | SHOULD | CONFIRMED 01/01/2027 |

## 8. Security Requirements and Scope Extensions

**User login**: needed, because orders belong to customers, and only staff may change statuses and products.

These capabilities were not explicitly requested in the original business requirements. They are proposed as safeguards.
Implementation is subject to project owner approval.

| ID | Requirement | Scope | Source | Reason | Risk | Impact | Status |
|---|---|---|---|---|---|---|---|
| SEC-001 | A user signs in with user name and password and gets a signed access token. Every function except sign-up and sign-in needs a valid one. Only in the environment Development the description of the interface is open too (NFR-012) | ADDITION | none, Q-001 | The system must know who asks | Anybody could read and cancel every order | Medium | CONFIRMED 01/01/2027 |
| SEC-002 | Two roles, Admin and Customer. Only an Admin changes products and moves an order to SHIPPED or DELIVERED | INFERRED | S-05, S-08, S-11 | The source gives customers only some actions | A customer could mark an order as delivered | Small | CONFIRMED 01/01/2027 |
| SEC-003 | A customer reads, lists and cancels only own orders. An order of somebody else is answered like an unknown one. An Admin reads and lists all orders and cancels none | SAFEGUARD | S-10, S-11, Q-012 | Orders are private to their customer | Order data of others is exposed | Small | CONFIRMED 01/01/2027 |
| SEC-004 | Requests larger than 256 KB (number: A-008), and input outside the limits of BR-007, BR-009, BR-010 and BR-011, are refused before anything is saved | SAFEGUARD | none, Q-006 | Broken or hostile input | Wrong data, exhausted system | Small | CONFIRMED 01/01/2027 |
| SEC-005 | Error answers name the problem and the reference number of the request, never internal details. An unexpected failure in a request or a job run is caught, written to the system log with its cause, and does not stop the system | SAFEGUARD | none, Q-006 | Internal details help an attacker | Information leak | Small | CONFIRMED 01/01/2027 |
| SEC-006 | The audit log holds each status change, product change, sign-up, sign-in, refused sign-in and refused access, with time, kind of event, reference number, account ID if known, and order or product ID. A caller who reaches the limit of SEC-008 gives one entry for each minute. No function of the system shows, changes or deletes an entry (A-019). Sign-ins that are refused without a check give one entry when the limit begins, not one for each attempt. Refused access means: no right for the function, or an order of another customer. It never holds passwords, tokens or typed user names | SAFEGUARD | none, Q-006, Q-013 | Disputes and incidents can be explained | Nobody can tell who changed an order | Small | CONFIRMED 01/01/2027 |
| SEC-007 | No secret or credential is in the code or the repository | ADDITION | none, instruction of the project owner of 01/01/2027 | The repository is shared for review | Leaked credentials | Small | CONFIRMED 01/01/2027 |
| SEC-008 | A signed-in user may send at most `RequestsPerMinute` requests in one minute, 120 by default (number: A-008, start of the minute: A-013, several instances: A-014), refused ones included. The minute starts with the first request of the user; the next one starts with the first request after it is over. More requests are refused until the minute is over. The account is never blocked. | SAFEGUARD | none, Q-013 | Attempts to misuse rights, and overload, are slowed down | One caller disturbs all others | Small to medium | CONFIRMED 01/01/2027 |
| SEC-009 | Password recovery, change of password and MFA are not built | EXCLUDED | none, Q-012 | Recovery needs an e-mail address, which is personal data | A customer who forgets the password must sign up again | No work; the limit is named in the guide | OUT_OF_SCOPE |
| SEC-010 | A visitor signs up with user name and password. The new account always has the role Customer | ADDITION | none, Q-001 | Customers need an account | Without it, only prepared accounts could order | Small | CONFIRMED 01/01/2027 |
| SEC-011 | Passwords have 12 to 128 characters and are stored only as a salted, slow hash that is recommended at the time of design, made by a maintained library | SAFEGUARD | none, Q-012 | Stolen data must not reveal passwords | Passwords of customers become known | Small | CONFIRMED 01/01/2027 |
| SEC-012 | A session ends after `SessionIdleSeconds` without a request (default 5 minutes) and at the latest `SessionMaxSeconds` after signing in (default 60 minutes). A request that is refused by the limit of SEC-008 does not extend the session. An account may have several sessions at the same time. A session stays valid after a restart and on each instance; after a restart with other times, the new times count for it too (A-019) | ADDITION | none, Q-011 | A stolen or forgotten token is useful only for a short time | The system must remember each session | Medium | CONFIRMED 01/01/2027 |
| SEC-013 | At each start, if no Admin exists and the secret setting holds a password that fits SEC-011, the Admin account is created with the fixed user name `admin`. Nobody can sign up with this name, whether the Admin exists or not. If an Admin exists, nothing changes. Without the setting the system runs without an Admin; a password that does not fit SEC-011 is a wrong setting, and the system does not start (BR-020), also if an Admin exists. There is no default password, and sign-up never creates an Admin | SAFEGUARD | none, Q-012; the name is A-013 | Somebody must be the first Admin | A known default password opens everything | Small | CONFIRMED 01/01/2027 |
| SEC-014 | Sign-in and sign-up are limited (numbers: A-008, several instances: A-014). The counts 5, 20, 10 and 10 are the defaults of settings, the times are fixed. A failure is a sign-in that was checked and had a wrong password or an unknown user name; an attempt that is refused without a check does not count. After 5 failures for one user name within 15 minutes, only one attempt every 30 seconds is checked for this name, until 15 minutes pass without a failure or a sign-in succeeds. After 20 failures from one source within 15 minutes, sign-in from this source is refused for 15 minutes; a success does not reset this count. After 10 successful sign-ins for one user name within 15 minutes, further sign-ins for this name are refused without a check, until the first of them is 15 minutes old; refused attempts do not make this longer, and open sessions go on. One source may send at most 10 sign-up requests within 15 minutes, refused ones included. No account is blocked | SAFEGUARD | none, Q-006, Q-013 | Passwords must not be guessed at full speed, and accounts not created without end | An account is taken over; the system is flooded | Small to medium | CONFIRMED 01/01/2027 |
| SEC-015 | A user name has 3 to 50 characters: letters A to Z, digits, dot, hyphen, underscore. It is unique without regard to capital letters. At sign-in, a wrong password and an unknown user name get the same answer; the one exception is a user name that has reached its limit for successful sign-ins (SEC-014) | SAFEGUARD | none, Q-012; the characters are A-011 | `sample.user` and `Sample.User` must not be two people; a sign-in must not reveal who has an account | Mistaken identity; lists of users can be collected | Small | CONFIRMED 01/01/2027 |
| SEC-016 | The role of an account never changes. No function changes a role, and the system uses the stored role, never one that the caller sends. An Admin cannot sign up | ADDITION | none, decision of the project owner of 01/01/2027 (section 14) | A customer must never become an Admin | A customer takes over products and orders | Small | CONFIRMED 01/01/2027 |
| SEC-017 | No log holds passwords, tokens, secret settings, typed user names, contents of requests or network addresses | SAFEGUARD | none, decision of the project owner of 01/01/2027 (section 14) | Logs are read by more people than the data | Accounts are taken over with data from a log | Small | CONFIRMED 01/01/2027 |

Values of the login:

| Topic | Decision (the rule itself, with numbers) | Requirements | Proposal it differs from, and why |
|---|---|---|---|
| Sign-in | User name and password, checked by this system. No MFA | SEC-001, SEC-009, SEC-011, SEC-015 | MFA for Admins is recommended but not built, because the assignment does not ask for it |
| Recovery | None. A customer who forgets the password signs up again | SEC-010; excluded: SEC-009 | A single-use link needs an e-mail address, which is personal data |
| Session times | Ends after 5 minutes without a request, and at the latest 60 minutes after signing in. No renewal without a new sign-in | SEC-012 | 60 minutes in total instead of 8 hours: the project owner chose a token of 60 minutes without renewal |
| Roles | Admin and Customer. Sign-up gives Customer only, and a role never changes | SEC-002, SEC-010, SEC-016 | None |
| Data ownership | A customer sees and cancels only own orders. An Admin reads all orders and cancels none | SEC-003 | None |
| Privileged accounts | The Admin is created at the start from a secret setting, with the reserved name `admin` and without a default password | SEC-013 | None |

### SEC-001 Sign in
- Given customer `[Customer A]` with the right password, when signing in, then an access token is returned.
- Given a wrong password, when signing in, then it is refused and no token is returned.
- Given no token, or one with a wrong signature, when any other function is called, then it is refused as not signed in and nothing changes.
- Given the environment Development, when somebody opens the description of the interface, then it names every function with its role, fields and codes, and every function except sign-up and sign-in still needs a token.
- Given any other environment, or none, when somebody asks for the description or its page, then the answer is the same as for an unknown address.

### SEC-002 Roles
- Given a customer, when the customer moves a PROCESSING order to SHIPPED, then it is refused as not allowed and the order stays PROCESSING.
- Given a customer, when the customer changes a price, deactivates or reactivates a product, then it is refused as not allowed and the product is unchanged.
- Given a customer, when the customer creates a product, then it is refused as not allowed, no product exists, the audit log holds the attempt, and the customer can still use the own orders.
- Given an Admin, when the Admin places or cancels an order, then it is refused as not allowed.

### SEC-003 Own orders only
- Given an order of customer A, when customer B reads or cancels it, then the answer is the same as for an unknown order ID and the order is unchanged.
- Given 3 orders of customer A and 2 of customer B, when customer A lists orders, then exactly the 3 own orders are shown.
- Given the same orders, when an Admin lists orders, then all 5 are shown.
- Given an order of customer A, when an Admin reads it by its order ID, then all its details are shown.
- Given customer A with 1 PENDING and 2 SHIPPED orders and customer B with 2 PENDING ones, when customer A lists with the filter PENDING, then exactly the 1 own order is shown and the total number is 1.

### SEC-004 Input limits
- Given a request of 300 KB, when it is sent, then it is refused and nothing is saved.
- Given a request that cannot be read as a valid order, when it is sent, then it is refused with the reason and nothing is saved.

### SEC-005 Safe errors
- Given an unexpected failure, when the caller gets the answer, then it holds a reference number and no internal text, and the system log holds the same number with the cause.
- Given an unexpected failure in one request, when the next request comes, then it is answered as usual.
- Given a request that brings its own reference number, when it is answered, then the answer holds a new number of the system.

### SEC-006 Audit log
- Given an Admin who moves an order to SHIPPED, when it succeeds, then the audit log holds one entry with time, order ID, PROCESSING, SHIPPED and the account ID of the Admin.
- Given a job run that moves 3 orders, when it ends, then the audit log holds 3 entries that name the background job.
- Given a customer who cancels an order, when it succeeds, then the audit log holds one entry with order ID, PENDING, CANCELLED and the account ID.
- Given an Admin who changes a price from 10.50 to 12.00, when it succeeds, then the audit log holds one entry with product ID, both prices and the account ID. Creating, deactivating and reactivating a product give one entry each.
- Given a visitor who signs up and then signs in, when both succeed, then the audit log holds one entry for each, with the account ID.
- Given a refused sign-in, when the audit log is read, then it holds the event without the typed user name and without the password.
- Given customer B who tries to read an order of customer A, when it is answered with "not found", then the audit log holds a refused access with the order ID and the account ID of customer B. An order ID that does not exist gives no entry.
- Given an entry that cannot be written to the audit log, when an Admin changes a price, then the change is refused and the price is unchanged.
- Given a user name whose limit begins with the 5th failure, when 10 more attempts are refused without a check, then the audit log holds one entry for them.
- Given a price change with reference number N, when the audit log and the system log are read, then the entries of this request hold N.
- Given an audit log that cannot be written, when a visitor signs up or a customer signs in with the right password, then it is refused, and no account and no session exists.
- Given an audit log that cannot be written, when a customer calls an Admin function, then it is still refused and the system log holds the failure.
- Given a customer who sends 200 requests in one minute, when the audit log is read, then it holds one entry for reaching the limit.

### SEC-007 Secrets
- Given the complete repository with its history, when it is scanned for secrets, then none is found.

### SEC-008 Request limit
- Given a customer whose minute started at 10:00:20 and who sent 120 requests, when request 121 comes at 10:01:00, then it is refused with a time to wait of 20 seconds, and nothing changes.
- Given the same customer, when a request comes at 10:01:20, then it is accepted and a new minute starts.
- Given a limit of 0, 10,001 or "abc" in the settings, when the system starts, then it stops with a message that names the setting.
- Given a customer who reached the limit, when another customer sends a request, then it is accepted.

### SEC-009 No recovery and no MFA
- Given the finished system, when its functions are listed, then there is none for recovery, change of password or MFA, and the guide names this limit.

### SEC-010 Sign up
- Given a free user name and a password of 12 characters, when a visitor signs up, then the account exists with the role Customer and can sign in.
- Given a user name that is taken, when a visitor signs up with it, then it is refused.
- Given two sign-ups with `sample.user` and `Sample.User` at the same moment, when both end, then one account exists and the other request is refused.

### SEC-011 Passwords
- Given a password of 11 or of 129 characters, when a visitor signs up, then it is refused with the reason and no account exists.
- Given two accounts with the same password, when the stored data is read, then the password is not visible and the two stored values differ.

### SEC-012 End of a session
- Given a last request 4 minutes 59 seconds ago, when the next request comes, then it is accepted and the 5 minutes start again.
- Given a last request 5 minutes 1 second ago, when the next request comes, then it is refused as not signed in.
- Given a request every minute, when 60 minutes have passed since signing in, then the next request is refused as not signed in.
- Given a customer with one session, whose minute (SEC-008) started at 10:00:20 and whose request 120 was accepted at 10:01:00, when request 121 is refused by the limit at 10:01:10 and the next one comes at 10:06:05, then it is refused as not signed in, because the last accepted request is more than 5 minutes ago.
- Given `SessionIdleSeconds` 10, when a request comes 11 seconds after the last one, then it is refused as not signed in.
- Given `SessionIdleSeconds` 3,600 and `SessionMaxSeconds` 1,800, when the system starts, then it stops with a message that names both settings.
- Given an open session, when the system starts again within 5 minutes or the next request goes to another instance, then the request is accepted.
- Given a session whose last request was 60 seconds ago, when the system starts again with `SessionIdleSeconds` 30, then the next request is refused as not signed in.
- Given an order that was placed in a session that has ended, when the job runs, then the order is processed as usual.

### SEC-013 First Admin
- Given no Admin and a secret setting with a password of 12 characters, when the system starts, then one Admin exists and can sign in as `admin` with it.
- Given no Admin and no secret setting, when the system starts, then it runs, no Admin is created and the system log says so.
- Given no Admin, when a visitor signs up as `admin` or `Admin`, then it is refused and no account exists.
- Given an empty system and two instances that start at the same moment, when both run, then one Admin exists and each sample product exists once.
- Given a system that ran without an Admin because the secret setting was missing, when the setting is added and the system starts again, then the Admin is created.
- Given an Admin, when the system starts with another password in the secret setting, then the Admin and the password are unchanged.
- Given a password of 11 characters in the secret setting, when the system starts, then it stops with a message that names the setting and the rule, not the password, and no Admin is created.

### SEC-014 Sign-in attempts
- Given 5 failed sign-ins for one user name within 15 minutes, when attempt 6 comes 1 second later, then it is refused without checking the password, even if the password is right.
- Given the same user name, when an attempt with the right password comes 30 seconds after the last checked one, then the user is signed in.
- Given the same user name with an open session, when the limit is reached, then the open session still works.
- Given 20 failed sign-ins from one source within 15 minutes, when it tries any user name, then it is refused for 15 minutes.
- Given an unknown user name, when 6 attempts are made, then the answers are the same as for a known one.
- Given 4 failures and then a successful sign-in, when the next wrong password comes, then it counts as the first failure for this user name.
- Given 19 failures from one source, then a successful sign-in, then one more failure within 15 minutes, when the next sign-in comes from this source, then it is refused.
- Given `SignInFailuresPerUserName` of 0, 101 or "abc", when the system starts, then it stops with a message that names the setting and the allowed values.
- Given 10 sign-up requests from one source within 15 minutes, 3 of them refused, when the next one comes from it, then it is refused and no account is created.
- Given 10 successful sign-ins for one user name within 15 minutes, when sign-in 11 comes, then it is refused without a session, the open sessions still work, and other user names can sign in.
- Given the same user name, when the first of the 10 is 15 minutes old, then the user is signed in, also if attempts were refused meanwhile.
- Given wrong passwords or sign-ins that could not be finished, when they are counted, then they never count as successful ones.

### SEC-015 User names
- Given the account `sample.user`, when a visitor signs up as `Sample.User`, then it is refused.
- Given a user name of 2 or 51 characters, or one with a space, when a visitor signs up with it, then it is refused with the reason.
- Given an unknown user name and a known one with a wrong password, when both try to sign in, then both get the same answer.

### SEC-016 Fixed role
- Given a signed-in customer, when any request carries the role Admin, then the stored role stays Customer and no Admin function is allowed.
- Given a token whose role was changed by the caller, when it is used, then it is refused as not signed in and nothing changes.
- Given a sign-up request that asks for the role Admin, when it is sent, then it is refused and no account is created.

### SEC-017 Nothing sensitive in the logs
- Given a sign-up, a sign-in, a wrong password, an order and an unexpected failure, when both logs are searched for the password, the token, the typed user name, the Admin secret and the network address that were used, then none is found.

## 9. User stories and acceptance criteria

"Age 0" and "age 300" mean the value of `MinimumOrderAgeSeconds`; the job interval is 300 seconds unless a criterion names another (FR-004).

### FR-001 Create an order
As a customer, I want to order several products at once, so that I need only one order.
- AC-001.1 Given product P1 at 10.50 and product P2 at 3.20, when the customer orders 2 x P1 and 3 x P2 with these expected prices, then the order is PENDING, has an order ID and two lines, and the total is 30.60.
- AC-001.2 Given an order without lines, when it is sent, then it is refused with the reason and no order exists.
- AC-001.3 Given a quantity of 0, -1, 1.5 or 1,001, when it is sent, then it is refused with the reason and no order exists.
- AC-001.4 Given one known and one unknown product, when it is sent, then the whole order is refused and no part of it exists.
- AC-001.5 Given the same product in two lines, when it is sent, then it is refused with the reason.
- AC-001.6 Given an order at 10.50 for P1, when the price of P1 becomes 12.00, then the order still shows 10.50.
- AC-001.10 Given `CurrencyCode` INR, set before the first product, when an order is read, then each price and the total are shown with INR and two decimals, without a change of the code.
- AC-001.11 Given no value for `CurrencyCode`, when the system starts, then it stops with a message that names the setting and gives INR and SGD as examples, and no product is created.
- AC-001.12 Given `CurrencyCode` "inr", "XX", "ABC", which is no currency, or JPY, which has no decimals, when the system starts, then it stops with a message that names the setting.
- AC-001.13 Given products and orders in INR, when `CurrencyCode` is changed to USD and the system starts, then it stops with a message that names both currencies, and no stored amount is changed.
- AC-001.14 Given P1 at 10.50 and an order of 2 x P1 with the expected price 10.50, when the Admin sets 12.00 at the same moment, then the order is either saved with 10.50 and the total 21.00, or refused with 409 and the current price 12.00. It is never saved with 12.00.
- AC-001.15 Given an active product, when an order with it and its deactivation happen at the same moment, then either the order is saved and stays valid, or it is refused with the product named and no part of it exists. The deactivation succeeds in both cases.
- AC-001.16 Given two customers who order P1 and P2 at the same moment, one with P1 first and one with P2 first, when both end, then both orders are saved completely.
- AC-001.17 Given P1 at 12.00 and P2 at 3.20, when an order expects 10.50 for P1 and 3.20 for P2, then it is refused with 409, P1 is named with 12.00, and no part of the order exists.
- AC-001.18 Given the case before, when the order is sent again with 12.00 for P1, then it is saved with 12.00.
- AC-001.19 Given a line without an expected price, when the order is sent, then it is refused with the reason and no order exists.
- AC-001.20 Given an operation that still meets a deadlock after 3 repetitions, when it ends, then the caller is told to try again, and nothing of it is saved.
- AC-001.21 Given `MaxOrderLines` 5 and `MaxLineQuantity` 10, when an order with 6 lines or with quantity 11 is sent, then it is refused, the limit is named, and no order exists.
- AC-001.22 Given a saved order with 10 lines and its request key, when the system starts again with `MaxOrderLines` 5, then the order can be read, processed and shipped, and the same request with its key returns it.
- AC-001.23 Given `MaxOrderLines` of 0, 501 or "abc", when the system starts, then it stops with a message that names the setting and the allowed values.
- AC-001.24 Given `MaxOrderLines` 500 and `MaxLineQuantity` 100,000, when an order has 500 products at 99,999.99, each with quantity 100,000, then it is saved and the total is exactly 4,999,999,500,000.00.
- AC-001.7 Given P1 at 10.50, when an order expects 0.01 for P1, then it is refused with 409 and no order exists.
- AC-001.9 Given an order with 100 lines and one with 101 lines, when both are sent, then the first is saved, and the second is refused with the reason and does not exist.
- AC-001.8 Given one active and one deactivated product, when it is sent, then the whole order is refused, the product is named, and no part of the order exists.

### FR-002 Read an order
As a customer, I want to see my order, so that I know its status.
- AC-002.1 Given a saved order, when it is read by its order ID, then its lines with ID and name of the product, quantity, unit price and line total, and the total, status, time of creation and time of the last change are shown.
- AC-002.3 Given an order of customer A, when an Admin reads it or finds it in the list, then the account ID of customer A is shown.
- AC-002.2 Given an unknown order ID, when it is read, then the answer is "not found".

### FR-003 Move an order forward
As an Admin, I want to record shipping and delivery, so that the customer can follow the order.
- AC-003.1 Given a PROCESSING order, when the Admin sets SHIPPED, then the order is SHIPPED.
- AC-003.2 Given a SHIPPED order, when the Admin sets DELIVERED, then the order is DELIVERED.
- AC-003.3 Given a PROCESSING order, when the Admin sets DELIVERED, then it is refused and the order stays PROCESSING.
- AC-003.4 Given a DELIVERED or CANCELLED order, when any status is set, then it is refused and the order is unchanged.
- AC-003.6 Given a PENDING order, when the Admin sets PROCESSING, SHIPPED or DELIVERED, then it is refused and the order stays PENDING.
- AC-003.7 Given an unknown order ID, when the Admin sets SHIPPED, then the answer is "not found".
- AC-003.10 Given a PENDING order, when the Admin sets CANCELLED or an unknown status, then it is refused, the allowed values are named and the order stays PENDING.
- AC-003.8 Given a SHIPPED order, when the Admin sets SHIPPED again, PROCESSING or PENDING, then it is refused and the order stays SHIPPED.
- AC-003.9 Given a PROCESSING order, when the Admin sets PROCESSING or PENDING, then it is refused and the order stays PROCESSING.
- AC-003.5 Given a PROCESSING order and two requests of the Admin that set SHIPPED at the same moment, when both requests end, then one succeeded and one was refused.

### FR-004 Background job
As the business, I want waiting orders to start by themselves, so that no order is forgotten.
- AC-004.1 Given age 0 and 3 PENDING orders, 1 CANCELLED and 1 SHIPPED, when a job run ends, then the 3 are PROCESSING and the other 2 are unchanged.
- AC-004.2 Given a running system, when 300 seconds have passed since the last run started, then the next run starts without a user action.
- AC-004.3 Given age 0 and an order that was placed 10 seconds before a run, when the run ends, then the order is PROCESSING.
- AC-004.4 Given age 0 and a system that was off for 1 hour with 4 PENDING orders, when it starts again, then the 4 are PROCESSING after the first run, which starts at the latest 300 seconds after the start.
- AC-004.5 Given a run that fails, when the next run comes, then it takes the orders that are still PENDING, and the failure is in the system log.
- AC-004.6 Given age 0, two running instances and 100 PENDING orders, when both are due at the same time, then one run works, the other is skipped, and each order moved exactly once.
- AC-004.7 Given age 300 and one order placed 299 seconds and one placed 300 seconds before a run, when the run ends, then the first is still PENDING and the second is PROCESSING.
- AC-004.8 Given `MinimumOrderAgeSeconds` of -1, 1.5, 86,401 or "abc", when the system starts, then it stops with a message that names the setting and the allowed values.
- AC-004.15 Given 3 PENDING orders and a job run, when it ends, then the system log holds its start and its end with the same reference number, the time it took and the number 3; a run without orders shows 0.
- AC-004.9 Given a run that still works when the next one is due, when that moment comes, then no second run starts, the skipped run is in the system log, and the run after it works as usual.
- AC-004.10 Given no value for both settings, when the system runs, then it works with 300 and 0.
- AC-004.11 Given `JobIntervalSeconds` of 0, -1, 1.5, 3,601 or "abc", when the system starts, then it stops with a message that names the setting and the allowed values.
- AC-004.12 Given `JobIntervalSeconds` of 5 and age 0, when an order is placed, then it is PROCESSING at the latest 5 seconds plus the time of one run later, without a change of the code.
- AC-004.13 Given an instance that breaks off in the middle of a run, when the next run is due on another instance, then that run works and no order is lost or moved twice.
- AC-004.14 Given two instances that were started 120 seconds apart, when 900 seconds have passed since the first run started, then at most 4 runs have started in total, each at least 300 seconds after the one before.

### FR-005 List orders
As an Admin, I want to list orders by status, so that I see what has to be done. As a customer, I want to list my own orders, so that I
find one again without its ID (own orders only: SEC-003).
- AC-005.1 Given 2 PENDING and 3 SHIPPED orders, when the Admin lists without a filter, then all 5 are shown, newest first.
- AC-005.2 Given the same orders, when the filter is SHIPPED, then exactly the 3 SHIPPED ones are shown.
- AC-005.3 Given a filter with an unknown status, when the list is requested, then it is refused and the allowed values are named.
- AC-005.4 Given 45 orders, when the Admin requests the first page without a size, then 20 orders and the total number 45 are shown.
- AC-005.5 Given no matching order, when the list is requested, then an empty list is shown, not an error.
- AC-005.8 Given `DefaultPageSize` 50 and `MaxPageSize` 20, when the system starts, then it stops with a message that names both settings.
- AC-005.9 Given 45 orders, when page 0, -1 or "abc" is requested, then it is refused with the reason; when page 4 is requested, then an empty list and the total number 45 are shown.
- AC-005.7 Given a page size of 0 or 101, when the list is requested, then it is refused and the allowed values are named.
- AC-005.6 Given 25 orders with the same time of creation, when both pages are read, then each order is shown exactly once.

### FR-006 Cancel an order
As a customer, I want to cancel an order before it is processed, so that I do not get what I no longer want.
- AC-006.1 Given an own PENDING order, when the customer cancels it, then it is CANCELLED.
- AC-006.2 Given an own order that is PROCESSING, SHIPPED, DELIVERED or CANCELLED, when the customer cancels it, then it is refused, the current status is named, and the order is unchanged.
- AC-006.3 Given a PENDING order, when a cancellation and a job run happen at the same moment, then the order ends either CANCELLED with a confirmed cancellation, or PROCESSING with a refused one.
- AC-006.4 Given a CANCELLED order, when later job runs end, then it is still CANCELLED.
- AC-006.5 Given age 0 and an order placed at 10:04:59, when a run moved it at 10:05:00 and the customer cancels at 10:05:01, then it is refused and PROCESSING is named.
- AC-006.6 Given age 300 and an order placed at 10:01:00, when a run came at 10:05:00 and the customer cancels at 10:06:00, then it is CANCELLED.

### FR-007 Record of AI use
As the assessor, I want to know how AI was used, so that I can judge the work of the candidate.
- AC-007.1 Given the submission repository, when the assessor opens `AI_USAGE.md`, then it names the tools, and for each phase what AI was used for, the issues found, how each was corrected and how the result was verified. Nothing in it is invented.

### FR-008 Repeated request
As a customer, I want a retry to be safe, so that a bad connection does not order twice.
- AC-008.1 Given an order that was created with request key K1, when the same customer sends the same request with K1 again, then the first order is returned and no second one exists.
- AC-008.2 Given request key K1 was used, when the same customer sends different lines with K1, then it is refused.
- AC-008.3 Given two requests without a key, when both are sent, then two orders exist.
- AC-008.4 Given two identical requests with K1 at the same moment, when both end, then one order exists and both answers show it.
- AC-008.5 Given customers A and B who both use K1, when both send an order, then each has one own order.
- AC-008.7 Given a request key of 101 characters, when the order is sent, then it is refused with the reason and no order exists.
- AC-008.8 Given an order that was created with K1 at 10.50, when the price is 12.00 and the same request is sent again with K1, then the first order is returned, not a conflict.
- AC-008.6 Given a request with K1 that was refused, when the corrected request is sent with K1, then the order is created.

### FR-009 View products
As a customer, I want to see products and prices, so that I know what I can order.
- AC-009.1 Given 3 active products and 1 deactivated one, when a customer views the products, then exactly the 3 active ones are shown with ID, name and price.
- AC-009.2 Given the same products, when an Admin views them, then all 4 are shown and the deactivated one is marked.
- AC-009.4 Given a page size of 0 or 101, when the products are requested, then it is refused and the allowed values are named.
- AC-009.3 Given 25 active products, when a customer reads both pages without a size, then 20 and 5 are shown, sorted by name, each exactly once.

### FR-010 Create a product and change its price
As an Admin, I want to maintain products and prices, so that customers order at the right price.
- AC-010.1 Given name "Sample product" and price 10.50, when the Admin creates it, then it exists, is active and has an ID.
- AC-010.2 Given a price of 0, -1, 10.555 or 100,000, when it is sent, then it is refused with the reason and nothing changes.
- AC-010.4 Given an empty name or one of 101 characters, when the Admin creates a product, then it is refused with the reason and no product exists.
- AC-010.5 Given an unknown product ID, when the Admin changes its price, then the answer is "not found".
- AC-010.6 Given a product at 10.50 and two Admin requests at the same moment, one with 11.00 and one with 12.00, when both end, then the price is one of the two, and the audit log holds two entries, where the old price of the second is the new price of the first.
- AC-010.7 Given an active product at 10.50, when one request sets 12.00 and another deactivates it at the same moment, then the product is deactivated and costs 12.00.
- AC-010.3 Given a product at 10.50, when the Admin sets 12.00, then new orders use 12.00 and earlier orders still show 10.50.

### FR-011 Deactivate and reactivate a product
As an Admin, I want to stop the sale of a product, so that nobody orders what is no longer offered.
- AC-011.1 Given an active product, when the Admin deactivates it, then customers no longer see it and cannot order it.
- AC-011.2 Given a PENDING order with a product that is deactivated afterwards, when the job runs, then the order is processed as usual.
- AC-011.3 Given a deactivated product, when the Admin reactivates it, then it can be ordered at its current price.
- AC-011.5 Given an unknown product ID, when the Admin deactivates or reactivates it, then the answer is "not found".
- AC-011.6 Given a deactivation that was confirmed on one instance, when an order with this product is sent to another instance afterwards, then it is refused.
- AC-011.7 Given an active product, when the Admin reactivates it, then it stays active and no error is shown.
- AC-011.4 Given a deactivated product, when the Admin deactivates it again, then it stays deactivated and no error is shown.

## 10. Open questions

| ID | Question | Recommended default | Blocking | Status |
|---|---|---|---|---|
| Q-001 | Must callers sign in, and who may see and do what? | B: tokens of an external sign-in service, roles Customer and Admin | YES | CONFIRMED |
| Q-002 | Both job options are supported by one setting. Which minimum order age is the default? | 0 minutes: every PENDING order at each run | YES | CONFIRMED |
| Q-003 | Who sets SHIPPED and DELIVERED, and which moves are allowed? | A: an Admin, one step forward only | YES | CONFIRMED |
| Q-004 | Where does the price of an order line come from? | A: a small fixed product list in the system | YES | CONFIRMED |
| Q-005 | Should a repeated create request be recognised? | A: yes, with an optional request key | YES | CONFIRMED |
| Q-006 | Are the safeguards SEC-004 to SEC-007 and SEC-014 accepted? | Yes, all | YES | CONFIRMED |
| Q-007 | Which limits apply to an order? | 1 to 100 lines, quantity 1 to 1,000, each product once | NO | ASSUMED |
| Q-008 | How are long lists shown? | Pages of 20, at most 100, newest first | NO | ASSUMED |
| Q-009 | What happens after downtime, a failed run, or with two instances? | The next run takes everything that is still PENDING; each order moves once | NO | ASSUMED |
| Q-010 | Which volume and speed are expected? | The numbers in NFR-001 and NFR-002 | NO | ASSUMED |
| Q-011 | Does a session end without activity? | No, only after 60 minutes | YES | CONFIRMED |
| Q-012 | Are the details of the login accepted: SEC-003, SEC-009, SEC-011, SEC-013, SEC-015? | Yes, all five | YES | CONFIRMED |
| Q-013 | What happens to a customer who tries to use Admin rights? | A: the request is refused, the account stays usable | YES | CONFIRMED |
| Q-014 | Can the job settings be changed for faster tests, and may runs overlap? | Two settings in seconds, defaults 300 and 0; no overlap | YES | CONFIRMED |
| Q-015 | What happens if a price changes between looking at a product and ordering it? | The order gets the current price, shown in the answer | YES | CONFIRMED |
| Q-016 | Which currency is used? | No default: `CurrencyCode` must be set before the first start | NO | CONFIRMED 01/01/2027 |

### Q-001 Must callers sign in, and who may see and do what?
- **Why it matters**: the source speaks of "customers" but names no login. S-10 says "retrieve all orders": without a rule, every customer sees the orders of all others.
- **Options**: A) no login, everybody may do everything. B) every request needs a token from an external sign-in service; customers see own orders, Admins see all. C) this system has its own registration, passwords and recovery.
- **Recommended**: B, because it protects the orders without storing any password, and gives each caller only the rights that are needed.
- **Consequences**: technical: B adds a token check, ownership rules and tests, and test tokens for the demonstration; C is the largest amount of work. / business: with A anybody who reaches the system can read and cancel any order; A is the smallest and closest to the bare text.
- **Human confirmation**: required
- **Answer**: C, in a small form: sign-in with Admin and Customer, and a sign-up for customers, 01/01/2027

### Q-002 Which PENDING orders does the job move?
- **Why it matters**: it decides how long a customer can cancel. S-09 can be read in both ways.
- **Options**: A) every PENDING order at each run. B) only orders that are PENDING for at least 5 minutes.
- **Recommended**: A, because it is what the sentence says.
- **Consequences**: technical: almost the same work. / business: with A an order placed 10 seconds before a run can be cancelled for only 10 seconds. With B every customer has at least 5 minutes, and an order waits up to 10 minutes.
- **Human confirmation**: required
- **Answer**: both, by the setting `MinimumOrderAgeSeconds` with the default 0, 01/01/2027

### Q-003 Who sets SHIPPED and DELIVERED, and which moves are allowed?
- **Why it matters**: S-08 names the statuses but not who changes them. Free changes would allow DELIVERED to go back to PENDING.
- **Options**: A) an Admin, one step forward only; the first step belongs to the job; cancelled orders get the fifth status CANCELLED. B) like A, and an Admin may also move PENDING to PROCESSING by hand. C) any change to any status.
- **Recommended**: A, because each move then has one owner and the cancel rule cannot be avoided.
- **Consequences**: technical: a small fixed table of moves. / business: a wrong SHIPPED cannot be taken back in the system.
- **Human confirmation**: required
- **Answer**: 01/01/2027: the Admin updates the status. That only one step forward is possible, and that CANCELLED is the fifth status, follows the recommendation; BR-001 and BR-002 stay `ASSUMED` and are shown at the approval

### Q-004 Where does the price of an order line come from?
- **Why it matters**: it changes the data model and decides about money. The source mentions items but no products or prices.
- **Options**: A) a small product list is loaded at setup; the caller sends product and quantity, and the system fixes the price in the order. B) the caller sends product name and price. C) orders have no prices.
- **Recommended**: A, because with B a customer could order for 0.01.
- **Consequences**: technical: one more small table with sample products; no functions to maintain products and no stock. / business: prices are in one currency (BR-013) without tax, shipping cost or discount.
- **Human confirmation**: required
- **Answer**: another choice: the Admin manages products and prices in the system, 01/01/2027

### Q-005 Should a repeated create request be recognised?
- **Why it matters**: after a lost connection the caller sends the order again, and the customer gets it twice. The source does not mention it, so this is an addition.
- **Options**: A) the caller may send a request key; the same key gives the same order. B) no protection; list it as future scope.
- **Recommended**: A, because double orders cost money and the key is hard to add later.
- **Consequences**: technical: one stored key for each order and a few tests. / business: callers that send no key are not protected.
- **Human confirmation**: required
- **Answer**: A, 01/01/2027

### Q-006 Are the safeguards SEC-004 to SEC-007 accepted?
- **Why it matters**: they are not in the source, so they need your approval: input limits, safe error messages, a log of changes and refusals, and secrets outside the code.
- **Options**: A) all four. B) name the ones to leave out; each becomes a recorded risk.
- **Recommended**: A, because each is small and expected from a backend.
- **Consequences**: technical: small. / business: without SEC-006 nobody can say who changed an order.
- **Human confirmation**: required
- **Answer**: all accepted, 01/01/2027, with limits on sign-in attempts (SEC-014)

### Q-007 Which limits apply to an order?
- **Why it matters**: without limits one request can hold any amount of data.
- **Options**: A) 1 to 100 lines, quantity 1 to 1,000, each product once. B) other numbers. C) add up a product that appears twice.
- **Recommended**: A, because it is generous for a shop and simple to explain.
- **Consequences**: technical: small. / business: larger orders must be split.
- **Human confirmation**: not required
- **Answer**: default used, 01/01/2027

### Q-008 How are long lists shown?
- **Why it matters**: "all orders" in one answer becomes slow as the number grows.
- **Options**: A) pages of 20, at most 100, newest first. B) everything at once.
- **Recommended**: A, because all orders remain reachable and each answer stays small.
- **Consequences**: technical: small. / business: callers read page by page.
- **Human confirmation**: not required
- **Answer**: default used, 01/01/2027

### Q-009 What happens after downtime, a failed run, or with two instances?
- **Why it matters**: otherwise orders are forgotten or moved twice.
- **Options**: A) missed runs are not repeated; the next run takes everything that is PENDING; each order moves once, also with two instances. B) one instance only.
- **Recommended**: A, because nothing is lost and it can grow.
- **Consequences**: technical: the move must be safe when two run at once. / business: a delay of at most 5 minutes after a start.
- **Human confirmation**: not required
- **Answer**: default used, 01/01/2027

### Q-010 Which volume and speed are expected?
- **Why it matters**: S-03 says "efficiently" without a number, so nobody could test it.
- **Options**: A) the numbers in NFR-001 and NFR-002. B) your own numbers.
- **Recommended**: A, because it can be measured on one computer.
- **Consequences**: technical: a short load run. / business: the result says nothing about a production environment.
- **Human confirmation**: not required
- **Answer**: default used, 01/01/2027

### Q-011 Does a session end without activity?
- **Why it matters**: it decides how long a stolen or forgotten token is useful, and whether the system must remember sessions.
- **Options**: A) no, only after 60 minutes. B) yes, after 5 minutes without a request.
- **Recommended**: A, because it is simpler and easier to test by hand.
- **Consequences**: technical: B needs a stored session that is checked at each request. / business: with B a user signs in again after each pause of 5 minutes.
- **Human confirmation**: required
- **Answer**: B, 01/01/2027

### Q-012 Are the details of the login accepted?
- **Why it matters**: the login was chosen, and these rules decide whether it is safe: own orders only, stored passwords, the first Admin, user names, and no recovery.
- **Options**: A) all five. B) name the ones to leave out or change.
- **Recommended**: A, because without them the login protects little.
- **Consequences**: technical: small. / business: a customer who forgets the password must sign up again and does not see the earlier orders.
- **Human confirmation**: required
- **Answer**: A, all five, 01/01/2027

### Q-013 What happens to a customer who tries to use Admin rights?
- **Why it matters**: the project owner asked whether to block the customer for safety. A block needs a way back, which is a new function.
- **Options**: A) the request is refused, and nothing else happens to the account. B) like A, and the account is blocked after 5 refused Admin requests within 15 minutes; an Admin can unblock it. C) the account is blocked at the first attempt; an Admin can unblock it.
- **Recommended**: A, because the refusal already protects the system, and a mistake in an app would otherwise lock out honest customers.
- **Consequences**: technical: B and C need a blocked state, an unblock function for the Admin and tests. A token that was changed is never a reason to block, because it does not prove who sent it. / business: with B and C somebody must handle blocked customers.
- **Human confirmation**: required
- **Answer**: A, 01/01/2027. The attempt is logged (SEC-006) and requests are limited (SEC-008); accounts are not blocked

### Q-014 Can the job settings be changed for faster tests, and may runs overlap?
- **Why it matters**: waiting 5 minutes for each manual test is slow, and with a short interval a run can still work when the next one is due.
- **Options**: A) two settings in seconds, checked at the start, and at most one run at a time. B) a fixed interval of 5 minutes.
- **Recommended**: A, because the delivered behaviour stays the same and tests take seconds.
- **Consequences**: technical: a check of the values and a rule for one run at a time. / business: a wrong value in real use would shorten the cancellation window; the defaults follow the original.
- **Human confirmation**: required
- **Answer**: A, 01/01/2027: `JobIntervalSeconds` = 300, `MinimumOrderAgeSeconds` = 0

### Q-015 What happens if a price changes between looking at a product and ordering it?
- **Why it matters**: the customer could pay a price that was never shown, and with the default minimum order age there may be no time to cancel.
- **Options**: A) the order gets the current price, and the answer shows it. B) the customer sends the expected price, and the order is refused if it differs.
- **Recommended**: A, because the request stays smaller.
- **Consequences**: technical: B adds one value to each order line and one comparison. / business: with B a price change means that the customer has to confirm.
- **Human confirmation**: required
- **Answer**: B, 01/01/2027, with HTTP 409; the expected price is never used in a calculation

### Q-016 Which currency is used?
- **Why it matters**: every price and total is shown in it, and it cannot change once products exist (BR-013). The assignment names none.
- **Options**: A) INR as the default. B) SGD as the default. C) no default; the setting must be filled in.
- **Recommended**: C. The reason since version 14: a wrong currency cannot be corrected later, so the person who installs the system chooses it on purpose. It replaces the reason that earlier versions gave.
- **Consequences**: technical: one check at the start. / business: whoever installs the system chooses the currency once; for INR, `CurrencyCode` is set to INR.
- **Human confirmation**: required
- **Answer**: C, 01/01/2027. The project owner first asked for INR as the default and declined SGD. The result, which the project owner keeps with version 14, is no default: `CurrencyCode` must be set before the first start and cannot change afterwards

## 11. Assumptions

| ID | Assumption | If it is wrong | Linked question | Status |
|---|---|---|---|---|
| A-001 | The assignment names no currency. One currency is used, chosen with `CurrencyCode` before the first start (BR-013), with two decimals, without tax, shipping cost or discount. No conversion and no second currency at the same time. That there is no default is decided (Q-016) | Several currencies at once change totals and the data model | Q-004, Q-016 | ASSUMED |
| A-002 | An account holds only user name, stored password and role; no name, address, e-mail or phone number is asked for. A user name can still identify a person: how long accounts are kept needs a PDPA compliance review before real use | More personal data, and the review comes before the design | Q-001 | ASSUMED |
| A-003 | Times are stored in UTC and shown with their offset; documents use DD/MM/YYYY | Wrong times in reports | none | ASSUMED |
| A-004 | Orders are kept without a time limit; nothing deletes them. Each order points to a customer account, so how long orders are kept needs a PDPA compliance review before real use | A retention rule is needed | none | ASSUMED |
| A-005 | An Admin does not cancel orders, because S-11 names only customers | A further rule and tests | Q-003 | ASSUMED |
| A-006 | If two requests of the Admin change the same price at the same moment, the later one wins | A rule against overwriting is needed | Q-004 | ASSUMED |
| A-007 | A few sample products are loaded at setup, so that the system can be tried at once | The Admin creates them by hand | Q-004 | ASSUMED |
| A-008 | The numbers in SEC-004, SEC-008 and SEC-014 are proposals of this analysis: 256 KB, 120 requests, 5 and 20 failures, 30 seconds, 15 minutes, 10 sign-up requests, 10 successful sign-ins. The project owner accepted the limits, not each number | Only the numbers change | Q-006, Q-013 | ASSUMED |
| A-009 | One Admin account is enough. There is no way to create a second one | A function to create Admins is needed, against SEC-016 | Q-012 | ASSUMED |
| A-011 | These limits are proposals of this analysis: 1 to 3,600 and 0 to 86,400 seconds for the job settings; length and characters of user names; length of request keys | Only the numbers change | Q-014, Q-005, Q-012 | ASSUMED |
| A-012 | A source is used only to count attempts, is forgotten at the latest 30 minutes after its last attempt, and is not written to the audit log, because a network address can be personal data | It belongs to the PDPA compliance review | Q-006 | ASSUMED |
| A-013 | Three details were added after a review and are not yet confirmed one by one: the reserved name `admin` (SEC-013), one job interval for the whole system (BR-012), and the start of the minute (SEC-008) | Only the detail changes | Q-012, Q-013, Q-014 | ASSUMED |
| A-014 | The limits of SEC-008 and SEC-014 are counted by each running instance on its own and are lost at a restart. With two instances a caller can get up to twice the number. Accepted for this assignment | A shared count for all instances is needed (section 13) | Q-013 | CONFIRMED 01/01/2027 |
| A-017 | The defaults and allowed ranges under "Settings" are proposals of this analysis. The project owner decided which kinds of limits are settings, not each number | Only the numbers change | none | ASSUMED |
| A-018 | The system log is kept for 30 days. It holds account IDs, which point to persons, so the time needs a PDPA compliance review before real use | Only the number changes | none | ASSUMED |
| A-019 | Details proposed by this analysis: sessions stay valid over a restart, old log entries go within 24 hours, and the audit log is read directly in the database by somebody with rights to it, not through a function | Only the detail changes; a function to read the audit log is an addition | none | ASSUMED |
| A-020 | A product is identified by its ID, so two products may have the same name. A wrong name is corrected by deactivating the product and creating a new one. An Admin sees whose order it is by the account ID | A rule for unique names, or a function to change a name, is needed | Q-004 | ASSUMED |
| A-016 | A deadlock is repeated at most 3 times | Only the number changes | Q-015 | ASSUMED |
| A-010 | The audit log has no automatic deletion. How long it is kept needs a PDPA compliance review before real use, because account IDs point to persons | A retention rule is needed | Q-006 | ASSUMED |

## 12. Risks

| ID | Risk | Likelihood | Impact | Response | Owner |
|---|---|---|---|---|---|
| R-001 | A cancellation and the job change the same order at the same moment | High | High | BR-003, AC-006.3, tests with real parallel requests | Design |
| R-002 | The assessor expects the other reading of S-09 | Medium | Low | One setting supports both; the reason for the default 0 is written down | Project owner |
| R-003 | Login and product management make the solution larger than the assignment asks, and the order logic gets less attention | High | Medium | Order functions are built and verified first; additions are marked as such | Project owner |
| R-004 | Testing by hand is interrupted by the session end after 5 minutes | High | Low | The guide says so and shows how to sign in again quickly | Design |
| R-005 | More personal data enters the system through a later wish | Low | High | A-002; PDPA compliance review before any such change | Project owner |
| R-006 | Somebody keeps the sign-in of a customer busy with wrong passwords, so that the customer has to wait | Low | Medium | One attempt every 30 seconds stays possible, the source is limited, open sessions still work | Design |
| R-007 | A customer who orders just before a job run cannot cancel | High | Low | Accepted with the default 0; the setting can give 5 minutes; described under "Cancellation window" | Project owner |
| R-008 | Sign-up shows that a user name is taken, so names can be collected | Medium | Low | Accepted: a taken name has to be refused; at most 10 sign-up requests for each source within 15 minutes | Project owner |
| R-009 | Customers behind one shared network address are refused together after 20 failures | Low | Medium | It ends after 15 minutes; the number is a setting; open sessions still work | Design |
| R-011 | The Admin password is lost or becomes known, and no function replaces it | Low | High | Accepted for the assignment; the password is kept as a secret (SEC-007). Before real use, a way to replace it is needed | Project owner |
| R-012 | With several instances the limits on requests and sign-in are weaker than their numbers | Low | Low | Accepted (A-014); one instance is enough for the assignment; a shared count is future scope | Project owner |
| R-013 | The additions take more time than is planned until the submission | High | High | The functions of the assignment are built and verified first; an addition that is not finished is named as such | Project owner |
| R-010 | Short test values reach real use, and customers cannot cancel in time | Low | Medium | The defaults are delivered; the values in use are written to the system log at the start | Design |

## 13. Recommended enhancements and future scope (not approved, not planned)

| Idea | Benefit | Cost | Why not now |
|---|---|---|---|
| Limits on requests and sign-in that are shared by all instances | The numbers hold with several instances | Medium | One instance is enough here; it needs a shared store (A-014) |
| Status history that customers can read | Better tracking | Small | S-05 needs only the current status |
| Stock | No order for something that is sold out | Large | Not in the source; an order can be accepted for a product that is not in stock |
| Management of customers by an Admin | Blocking of accounts | Medium | Not in the source, and no order function needs it |
| Change of password, for customers and the Admin | A password that became known can be replaced | Small to medium | Not in the source; needed before real use (R-011) |
| Health check for operation | A monitoring tool sees whether the system works | Small | Not in the source; the system log shows failures |
| Sign out | A session can be ended at once | Small | Not in the source; a session ends by itself after 5 minutes |
| Notifications on status changes | Fewer questions from customers | Medium | Personal data and a further service |
| Retention rule for old orders | PDPA, smaller database | Small | Needs a business decision |

## 14. Changes

| Version | Date | Change | Reason |
|---|---|---|---|
| 1 to 4 | 01/01/2027 | Drafts: sign-in with two fixed roles that never change, products, duplicate protection, safeguards, job settings in seconds, missing edge cases | Decisions of the project owner and independent reviews |
| 5 | 01/01/2027 | Author; currency as a setting (BR-013); `AI_USAGE.md` and content of the submission repository (NFR-006); refused access defined; further refusal criteria | Decisions of the project owner and an independent review |
| 6 | 01/01/2027 | The currency cannot change once products exist; confirmed rows point to their assumed details; further refusal criteria | An independent review |
| 7 | 01/01/2027 | Rules and criteria for operations at the same moment (BR-014 to BR-018, NFR-007); refusal of an order when a price has changed (BR-019); check of all settings (BR-020); limits for each instance; the wish for INR as the default is written down (Q-016) | Decisions of the project owner and an independent review |
| 8 | 01/01/2027 | A wrong Admin password stops the start; one criterion of SEC-012 and one of SEC-013 made exact | An independent review |
| 9 | 01/01/2027 | No default currency; `CurrencyCode` must be set before the first start (BR-013, Q-016) | The assignment names no currency, and the project owner declined SGD as the default. Q-016 is closed in version 14 |
| 10 | 01/01/2027 | Limits for orders, pages and sessions as settings (BR-021); structured system log, job log, retention and protection of the logs (NFR-008 to NFR-010, SEC-017); further refusal criteria | Decisions of the project owner and an independent review |
| 11 | 01/01/2027 | Sign-up and sign-in without an audit entry are refused; sessions after a restart; time of log deletion; content of an order line; start with `README.md` alone (NFR-011); exact totals at the highest limits; risk of the planned time (R-013) | An independent review and a check from the view of each role |
| 12 | 01/01/2027 | Documentation only: NFR-006 also allows the seven supporting documents `SPEC.md`, `SETUP.md`, `DEPENDENCIES.md`, `CONFIGURATION.md`, `API.md`, `TEST_RESULTS.md` and `TROUBLESHOOTING.md`. No function, rule or acceptance criterion has changed | Decision of the project owner |
| 13 | 01/01/2027 | Two additions: the description of the interface with Swagger UI, only in the environment Development (NFR-012, exception in SEC-001), and a limit for successful sign-ins of one user name (SEC-014, setting `SignInsPerUserName`) with criteria for both | Decisions of the project owner: a reviewer can try the functions in the browser; somebody with a right password could sign in without a limit |
| 14 | 01/01/2027 | Q-016 is decided: no default currency. Texts made exact: the AI tools that were used, the place of the proof (NFR-005), which organisations are meant (NFR-006), the one exception of the same answer at sign-in (SEC-015). No function, rule or acceptance criterion has changed | Decision of the project owner |
