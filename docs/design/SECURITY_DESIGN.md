# Security Design: Order Processing System

| Version | Status | Approved on | Author and project owner |
|---|---|---|---|
| 4 | Approved | 01/01/2027 | Dhivakar Sathiyamoorthi |

The approved values stand in the requirements. This page says how they are kept.

## Scope

| ID | Class | In one line | Where in this design |
|---|---|---|---|
| SEC-001 | ADDITION | Sign-in gives a signed token; every other function needs it. Exception in Development: the description of the interface | Sign-in, Sessions and tokens; Roles and permissions |
| SEC-002 | INFERRED | Two roles | Roles and permissions |
| SEC-003 | SAFEGUARD | Own orders only | Data ownership |
| SEC-004 | SAFEGUARD | 256 KB and limits of the input | Threats; checked before anything is saved. Size: `SOFTWARE_DESIGN.md`, "Login and access" |
| SEC-005 | SAFEGUARD | Errors without internal details | Threats; `SOFTWARE_DESIGN.md`, "Errors and logging" |
| SEC-006 | SAFEGUARD | Audit log | `DATABASE_DESIGN.md`, "Audit entries" |
| SEC-007 | ADDITION | No secrets in the repository | Threats; `INFRASTRUCTURE_DESIGN.md`, "Configuration and secrets" |
| SEC-008 | SAFEGUARD | 120 requests in a minute | Sessions and tokens, steps 2 and 3 |
| SEC-009 | EXCLUDED | No recovery, no change of password, no MFA | Limits and later |
| SEC-010 | ADDITION | Sign-up as Customer | Sign-in |
| SEC-011 | SAFEGUARD | Slow, salted hash | Passwords |
| SEC-012 | ADDITION | End of a session | Sessions and tokens |
| SEC-013 | SAFEGUARD | First Admin | Roles and permissions |
| SEC-014 | SAFEGUARD | Limits for sign-in and sign-up | Sign-in |
| SEC-015 | SAFEGUARD | User names, one answer for each failure | Sign-in |
| SEC-016 | ADDITION | The role never changes | Roles and permissions |
| SEC-017 | SAFEGUARD | Nothing sensitive in the logs | Threats |

## Sign-in

- **Sign-up**: user name (3 to 50 characters: letters A to Z, large or small, digits, dot, hyphen, underscore) and password (12 to 128). The name is stored as typed and in small letters; the second one is unique.
  `admin` is refused like a taken name. A field for a role is unknown, so the request is refused (400). Account and audit entry are one transaction.
- **Sign-in**: the limits are asked first. Then the password is checked, for an unknown name against a fixed dummy hash, so that both take the
  same time. Every failure gets 401 `sign_in_failed` with the same text. Session and audit entry are one transaction.
- **Limits** (SEC-014) are counted by the user name **in small letters** and by the source. Each attempt ends with one of three results:

  | Result | When | Effect on the counts |
  |---|---|---|
  | Success | The session is saved | The failures of the name are forgotten, and one more success is counted for it; the count of the source stays |
  | Failure | The password was checked and is wrong, or the name is unknown | Counts for both, also if the audit entry cannot be written |
  | Not checked | The database failed, or the session could not be saved | None. The caller gets 503 if the database is not available or busy, 500 for another failure (BR-016: no session exists). Only if the commit gets no answer, a session may exist; nobody received its token (`SOFTWARE_DESIGN.md`, "Transactions and concurrency") |

  Checks that are still running take a free place, so many requests at the same moment cannot all pass. If only running checks fill the places, a
  further attempt gets 429 with 1 second to wait, but **no limit begins**: only real failures start one. This short wait is an **addition** to SEC-014, which speaks only
  of failures; without it, many guesses at the same moment would pass. Each attempt gets its result even if the caller
  breaks the connection, so nobody can avoid the count in this way. One audit entry is written when a limit begins.
- **Successful sign-ins** (SEC-014, D-018): at most `SignInsPerUserName`, 10 by default, for one user name in the last 15 minutes. Then 429 before the password is checked, with the
  time until the oldest one is 15 minutes old. Wrong passwords never count here, so nobody can shut out somebody else; refused attempts do not make the limit longer; open
  sessions go on. Checks that are still running take a place here too. While this limit holds, a wrong password gets 429 as well, unlike for an unknown name. This shows
  that the name exists, which sign-up shows anyway (R-008), and that it was used often (D-018).
- **An old token in the header** is not looked at during sign-in and sign-up.
- **Source**: the network address of the connection; a header that names another one is ignored. Of an IPv6 address only the network counts (the first 64 bits), because one caller can use all addresses of it. It stays in memory only.
- **Removal**: a timer runs once a minute, also when nobody calls. It removes every address and every typed name whose last attempt is 15 minutes
  old, because no rule of SEC-014 looks back further. So an address is gone at the latest about 16 minutes after its last attempt, well inside the
  30 minutes of A-012. The limit for each source keeps the number of names small.
- There is no sign out, because it is not approved. A session ends by itself.

```mermaid
sequenceDiagram
  participant V as Visitor
  participant A as Accounts
  participant D as Database
  V->>A: user name and password
  A->>A: limit for the name and the source (else 429, no check)
  A->>D: read the account by the name in small letters
  A->>A: check the password, or a dummy hash if the name is unknown
  alt wrong
    A->>D: audit entry "refused sign-in", without the typed name
    A-->>V: 401, the same answer for both causes
  else right
    A->>D: one transaction: session (hash of its number) and audit entry
    A-->>V: 200 with the signed token
  end
```

## Passwords

- Argon2id, version 19: 19 MiB, 2 rounds, 1 lane, 16 random bytes of salt, 32 bytes of hash (D-006). The password goes in as UTF-16, as the library takes a text. That changes nothing for the protection; another program would have to do the same to check these hashes.
- Stored as one text that names algorithm, parameters, salt and hash. Compared in constant time.
- At most 4 hashes run at once, so at most about 76 MiB. Further ones wait. Time for one hash: `TEST_RESULTS.md`, "Speed".
- Parameters rise later by writing new accounts with the new ones; the stored text says which ones to use for a check.
- The password is in memory only for the request. It is in no log, no error and no message.

## Sessions and tokens

Chosen: a signed token (JWT, HMAC-SHA256) together with a session record (D-004). Rejected: a token alone, because it cannot know the last request.

- The token holds the account ID, the session number, issuer, audience and an end after 8 hours. It does **not** hold the role.
- The session number is 32 random bytes. The database holds only its SHA-256 hash.
- The end of 8 hours is only an outer border, the highest allowed `SessionMaxSeconds`. The session record decides, so that changed settings also
  count for open sessions after a restart (A-019).
- **Ended sessions stay ended** when somebody sets longer times. The database keeps the times of the last start. At the next start, sessions that had
  ended under those times are deleted first; then the new times count. All instances must use the same settings.
- **Signing key**: 32 random bytes, made at the first start (D-005). Only the database account of the application and the administrator of the database can read
  it. `SystemSetup` gives it to the program through `SigningKey` before the port opens.
- **If the key has become known**: stop the application, replace only the value `signing_key` by 32 new random bytes, start again. All old tokens then get 401, and
  everybody signs in again. The row itself must not be deleted, because it also holds the currency. On a live system a person reviews this first. A key that
  changes by itself, several valid keys at once and key numbers are not built: one application and sessions of at most 8 hours do not need them.

Checks at each request except sign-in and sign-up, in this order:

1. Signature, only the algorithm HS256, issuer, audience, end. Else 401.
2. Take a place in the minute of this account (SEC-008). Over the limit: 429 with the time to wait, and the session is not extended. One audit entry
   for each minute.
3. One statement extends the session if the last request is less than `SessionIdleSeconds` ago and the sign-in less than `SessionMaxSeconds`
   ago, and returns the stored role. No row: 401. It cannot revive an ended session, and a late older request never moves the stored time back. If the statement
   itself fails, the answer is 503 or 500, never 401.

   **Only now the request counts.** If the session was accepted, the place is confirmed. The first confirmed request starts the minute, at the moment it came in. A request that came in
   during a minute that is over when it is confirmed belongs to that minute, so it uses up no place of the next one. If the
   session has ended or could not be checked, the place is given back and leaves no trace: no count and no start of a minute, because SEC-008 speaks of a signed-in
   user. Places that are not confirmed yet are taken, so many requests at once cannot pass the limit. If such places alone fill the limit, a further
   request gets 429 with 1 second to wait and no audit entry; this too is an **addition**, to SEC-008. When the owner has used up the minute, a request with an ended session gets 429 instead of 401; it
   changes no count.
4. Permission of the role. Else 403 and an audit entry.
5. Owner of the record, in the query.

Every accepted request counts as activity, also one that is refused later for its content. There is no renewal.

```mermaid
stateDiagram-v2
  [*] --> Open: sign-in
  Open --> Open: accepted request before both limits
  Open --> Ended: no request for SessionIdleSeconds
  Open --> Ended: SessionMaxSeconds after the sign-in
  Ended --> [*]
```

Nothing has to run when a session ends: an old record is simply no longer accepted. At a sign-in, records of this account that are older than
8 hours are deleted.

## Roles and permissions

The code asks for a permission, never for the name of a role. One table maps them. Everything is refused unless a rule allows it: a function for which
somebody forgot the rule is closed for everybody (401 without a session, else 403), and a test fails for it. Without a token only sign-up and sign-in answer, and
in the environment Development the description of the interface with its page (D-017). It shows functions and rules but no stored data, and the functions themselves stay closed. An unknown address gets 401 without a
session, else 404.

| Permission | Admin | Customer | Filter on the data |
|---|---|---|---|
| `products.read` | yes | yes | Customer: active ones only |
| `products.manage` | yes | no | none |
| `orders.place` | no | yes | the order belongs to the caller |
| `orders.read` | yes | yes | Customer: own orders. Admin: all |
| `orders.cancel` | no | yes | own orders |
| `orders.move` | yes | no | none |

- **First Admin** (SEC-013): at the start, inside the lock of the setup, if none exists and the secret `AdminPassword` is there. A database rule allows
  one Admin only (A-009). Without the secret the system runs without an Admin and says so in the system log. The audit entry `admin_created` has the
  actor `system`.
- **Fixed role** (SEC-016): there is no function and no statement that changes a role. It is read from the database at each request.
- A new role would be one more column in this table.

## Data ownership

| Record | Owner comes from | Rule for others | Enforced in |
|---|---|---|---|
| Order | Account ID of the session | Same 404 as for an unknown ID, and an audit entry with the order ID | `WHERE id = ? AND customer_id = ?` for read and cancel |
| List of orders and its total number | Account ID of the session | Not shown, not counted | The same condition before counting and paging |
| Request key | Account ID of the session | Another customer can use the same key | Unique rule for customer and key |
| Product | Nobody | Only an Admin changes it; a customer does not see inactive ones | Permission and query |
| Audit entry | Nobody | No function shows it (A-019) | There is no such function |

## Threats

| What is attacked | How | Protection | Test case |
|---|---|---|---|
| Passwords | Guessing, many names, many requests at once | Limits with counting before the check, slow hash | Criteria of SEC-014 and SEC-011 |
| List of users | Different answers or times at sign-in | Same answer, dummy hash. Exceptions: sign-up shows a taken name (R-008), and so does the limit for successful sign-ins while it holds (D-018) | Criteria of SEC-015 |
| Session | Invented, changed or old token | Signature, one algorithm, hashed session number, session record | Criteria of SEC-001, SEC-012, SEC-016 |
| Orders of others | Another order ID | Owner in the query, same 404 | Criteria of SEC-003 |
| Admin rights | Calling an Admin function, sending a role | Permission for each function, unknown fields are refused, stored role | Criteria of SEC-002 and SEC-016 |
| Price | Sending a lower price | Only compared, never used (BR-019) | AC-001.7 |
| Database | SQL inside a value | Parameters only, no text put together | Input with SQL signs is stored as text |
| Availability | Large or many requests | 256 KB, limits of lines and pages, 120 requests in a minute, waiting at most 5 seconds for each lock and 30 for a command, then 503 `try_again`; a fair queue, so that many orders cannot hold up a price change or a deactivation (D-002) | Criteria of SEC-004 and SEC-008 |
| Internals | Provoked errors | One place for errors, reference number only | Criteria of SEC-005 |
| Logs | Reading secrets or persons in them | Fixed list of fields; no bodies, queries or addresses; details of database errors are off | Criteria of SEC-017 |
| Log of the database itself | PostgreSQL writes the values of a refused row, for example a taken user name or a password hash | Every database of this project runs with `log_error_verbosity=terse` and `log_min_error_statement=panic`; the guide names both for an own PostgreSQL, because the application has no right to set them | Cause both errors, then search the log of the database |
| Repository | Secrets in files or in the history | Values only in `.env`, which Git ignores; gitleaks before each push | Criterion of SEC-007 |
| Knowledge of the interface | Reading the Swagger page | Registered only in Development; else unknown address. The delivered `compose.yaml` names Production if nothing else is set | Criteria of SEC-001 |
| Forged request from a web page | A browser sends a cookie by itself | Not possible here: there are no cookies, the token is in a header. Requests from other web pages (CORS) stay off | Not needed, because no cookie is used |

SEC-017 and SEC-006 fit together: the audit log holds the old and the new price of a product as its own fields. It never holds a whole request.

## Decisions

D-004 token with session record, D-005 signing key, D-006 passwords, D-008 limits in memory, D-012 database password, D-015 no
ASP.NET Core Identity, D-017 Swagger page only in Development, D-018 limit for successful sign-ins. The approved values that
differ from the usual proposal (no MFA, no recovery, 60 minutes) are in the requirements, section 8.

## Limits and later

- **No encryption on the way**: the local setup uses HTTP and is reachable only from the own computer. Before real use a server with TLS must stand in front.
- **The time of an answer** can differ between an order of somebody else and an unknown one, because only the first writes an audit entry (SEC-006). Text and status are the same. Nobody can guess
  an order ID, so this helps only somebody who already has one.
- **Behind a server in front** (proxy) all callers would share its address, and the limits for a source would hit everybody. Then the application must read the
  forwarded address (`X-Forwarded-For`), but only from the address of this one known server; else every caller could invent an address. Locally there is none,
  so such headers are ignored.
- **A stolen token** works until the session ends, because there is no sign out.
- **A lost or known Admin password** cannot be replaced (R-011, SEC-009).
- **Sign-in of any account can be slowed down**, the one of the Admin and of each customer, by somebody who enters wrong passwords for its user name: then one attempt in 30 seconds is checked. Whoever
  goes on can take this attempt each time, so the account can be kept out for as long as the attack lasts. From one address it ends earlier, because of the limit for a source. An open session goes
  on. For the Admin the project owner accepted this on 01/01/2027 for the local assignment; for customers it is the risk R-006.
- **Whoever has the password of `order_app`** can change every row, audit entries too, because this account owns the tables. Before real use the migrations need an account of
  their own, and the application gets only the rights that it needs, for the audit log without `UPDATE` and `DELETE`.
- **Leaked passwords** are not looked up in a list, and there is no MFA.
- **If the clock of the computer is set back**, open sessions can last longer by this time. The limits are not affected, because they use a stopwatch.
- **With several instances** the limits are weaker (A-014). In Docker on Windows all callers can seem to come from one address (R-009).
- **PDPA compliance review before real use**: how long accounts (A-002), orders (A-004), the audit log (A-010) and the system log (A-018) are
  kept, and the use of network addresses in memory (A-012). No data goes to another country or to another company.
