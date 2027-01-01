# Architecture Decisions: Order Processing System

| Version | Status | Approved on | Author and project owner |
|---|---|---|---|
| 3 | Approved | 01/01/2027 | Dhivakar Sathiyamoorthi |

## D-001 One application, divided into modules
- Status: ACCEPTED on 01/01/2027
- Requirements: BR-014, BR-016, R-013
- Problem: accounts, products and orders have their own rules, but an order needs products and an audit entry in one transaction.
- Options: A) simple layers. B) one project with a folder for each module and a test for the rules. C) separate services.
- Decision and reason: B. It keeps one transaction and one start, and still shows clear borders. One project, because folders and a test are enough.
- Cost and disadvantages: the compiler does not enforce the borders; the test must.
- Look at it again when: two teams work on it, or one part must scale alone.
- Decided by: recommended by AI, accepted by the project owner on 01/01/2027

## D-002 Conditional updates and short row locks
- Status: ACCEPTED on 01/01/2027
- Requirements: BR-003, BR-014 to BR-019
- Problem: several callers change the same rows at the same moment.
- Options: A) isolation level SERIALIZABLE and repeat on each conflict. B) a version number on each row. C) READ COMMITTED with conditional updates, and row locks where several rows must stay the same.
- Decision and reason: C. A status change is one statement that names the expected status. An order locks its products for reading, in the order of their ID. In PostgreSQL a waiting update checks its condition again on the new row.
- Cost and disadvantages: each write must be thought through; the table in `ARCHITECTURE.md`, section 9, is the proof. A price change waits for orders that are being saved, normally for milliseconds.
- Look at it again when: a rule spans many rows that cannot be locked.
- Decided by: approach asked for by the project owner on 01/01/2027; details recommended by AI

## D-003 The job is a timer inside the application, with a lock in the database
- Status: ACCEPTED on 01/01/2027
- Requirements: FR-004, BR-012, NFR-004, NFR-009
- Problem: one run at a time and one start in each interval, also with several instances and after a crash.
- Options: A) timer only. B) timer, `pg_try_advisory_lock` and the time of the last start in the database. C) a job library such as Hangfire or Quartz. D) a separate worker process.
- Decision and reason: B. A fails with two instances. The lock ends by itself when the connection ends, so a crash blocks nobody. The stored time keeps the interval for the whole system. Three details matter: the run has its own connection without the pool, because a connection of the pool stays open after a failure and keeps the lock; the next due time is calculated after the claim, with the stored time; and a stopwatch measures the interval too, because a clock that is set back would delay the next run by the same time.
- Cost and disadvantages: about 150 lines of own code with tests. Clocks of the instances must agree.
- Look at it again when: there are several kinds of jobs, or a run needs minutes.
- Decided by: recommended by AI, accepted by the project owner on 01/01/2027

## D-004 Signed token together with a session record
- Status: ACCEPTED on 01/01/2027
- Requirements: SEC-001, SEC-012, SEC-016
- Problem: the requirements ask for a signed token, for 5 minutes without activity and for the stored role. A token alone cannot know the last request.
- Options: A) signed token only. B) random session number without a signed token, the simplest that could work. C) signed token that carries the session number; the session record decides.
- Decision and reason: C. A cannot meet SEC-012. B would be enough technically, but SEC-001 asks for a signed token. The signature also refuses invented tokens before the database is asked.
- Cost and disadvantages: one short write to the database for each request. The database also keeps the two session times of the last start, so that longer times do not open ended sessions again.
- Look at it again when: the session write shows up in the load measurement.
- Decided by: token and times by the project owner; combination recommended by AI

## D-005 The system creates its own signing key
- Status: ACCEPTED on 01/01/2027
- Requirements: SEC-001, SEC-007, SEC-012, NFR-011
- Problem: the key must be secret, the same for all instances, and survive a restart.
- Options: A) one more secret setting. B) the system creates 32 random bytes at the first start and stores them in the database.
- Decision and reason: B. Nobody has to invent a key, and a weak one is impossible.
- Cost and disadvantages: who can read the database can read the key. It does not help to sign in: a token also needs a random session number, and the database holds only its hash. A known key is replaced by hand, and everybody signs in again (`SECURITY_DESIGN.md`, "Sessions and tokens"). Automatic change of keys would be more than this system needs.
- Look at it again when: a secret store such as Azure Key Vault is available, or keys must be changed regularly.
- Decided by: recommended by AI, accepted by the project owner on 01/01/2027

## D-006 Passwords with Argon2id from the library NSec
- Status: ACCEPTED on 01/01/2027
- Requirements: SEC-011
- Problem: a recommended slow hash from a maintained library.
- Options: A) PBKDF2 of ASP.NET Core Identity, without a new package. B) Argon2id from `NSec.Cryptography`. C) Argon2id from `Konscious` or `Isopoh`.
- Decision and reason: B. OWASP names Argon2id first and PBKDF2 when FIPS-140 is required, which is not the case. NSec 26.4.0 is of 30/04/2026 (MIT). The last versions of Konscious and Isopoh are of 19/06/2024 and 17/08/2023. Parameters: 19 MiB, 2 rounds, 1 lane, the minimum of OWASP.
- Cost and disadvantages: one package with a native part, and a few lines to store salt and parameters. If the native part does not run in the container, A with 220,000 rounds of HMAC-SHA512 is the way back.
- Look at it again when: the first task shows a problem, or one hash is faster than 20 ms or slower than 500 ms on this computer.
- Decided by: recommended by AI, accepted by the project owner on 01/01/2027

## D-007 System log as JSON lines in hourly files with Serilog
- Status: ACCEPTED on 01/01/2027
- Requirements: NFR-008, NFR-009, NFR-010, SEC-005
- Problem: separate fields, deletion after `LogRetentionDays`, and entries also when the database is down.
- Options: A) only the console; Docker keeps it, but not by age. B) a table in the database; it is silent when the database fails. C) files with an own writer. D) files with Serilog.
- Decision and reason: D. A new file each hour; Serilog removes files older than the setting whenever it opens one, so at the start and then every hour while the job writes entries. The limit by number of files is switched off. The console shows only start and stop messages without account IDs, because Docker would keep them longer.
- Difference: the earlier technology selection names "the log of the framework". The code still uses the log interface of the framework; only the writing to files comes from Serilog, because the framework has no file log. This decision replaces that line.
- If the log cannot be written, for example because the disk is full: Serilog does not pass the failure on to the request, and the application also starts. The failure is written to the console, without the content of the entry. A test uses a folder that cannot be written.
- Cost and disadvantages: two packages, `Serilog.AspNetCore` 11.0.1 and `Serilog.Sinks.File` 8.0.0 (both of 04/12/2026, Apache-2.0). That they work with .NET 10, and that a failure stays away from requests, is proved in the first task.
- Look at it again when: several computers run the system and one place for all logs is needed.
- Decided by: recommended by AI, accepted by the project owner on 01/01/2027

## D-008 Limits counted in memory with small own classes
- Status: ACCEPTED on 01/01/2027
- Requirements: SEC-008, SEC-014, A-014
- Problem: the minute starts with the first request of a user, and sign-in has its own rules with 5, 20 and 30.
- Options: A) the rate limiter of ASP.NET Core. B) two small classes with the test clock. C) counters in the database.
- Decision and reason: B. The windows of A do not start with the first request, and it does not know the sign-in rules. C is not needed, because the project owner accepted counting for each instance.
- Cost and disadvantages: about 150 lines with tests. After a restart the counters are empty.
- Look at it again when: several instances run in real use.
- Decided by: counting for each instance by the project owner; classes recommended by AI

## D-009 A repeated request is compared with the stored order
- Status: ACCEPTED on 01/01/2027
- Requirements: FR-008, BR-011, AC-008.2, AC-008.8, AC-001.22
- Problem: the same key with other lines must be refused, the same request must return the first order, also after a price change or with a lower limit.
- Options: A) store a hash of the request. B) compare product, quantity and expected price with the stored lines.
- Decision and reason: B. An order is saved only if the expected price is the current one, so the stored price is the expected price of the first request. No further column is needed. The order of the lines does not count. The key is looked up before the limits and the prices are checked, and once more before a refusal because of a product; otherwise the second of two equal requests could be refused although the first was saved.
- Cost and disadvantages: one more short query, only before a refusal and only with a key.
- Look at it again when: an order gets fields that can change later.
- Decided by: recommended by AI, accepted by the project owner on 01/01/2027. Changed product, quantity or expected price is refused

## D-010 Lists with page numbers
- Status: ACCEPTED on 01/01/2027
- Requirements: BR-010, AC-005.4, AC-005.6, AC-005.9
- Problem: page numbers from 1 and the total number are required.
- Options: A) page number and OFFSET. B) continue after the last seen order.
- Decision and reason: A, because BR-010 asks for page numbers. Time and ID give a fixed order.
- Cost and disadvantages: late pages of very long lists are slower, and a new order can move an old one to the next page while somebody turns pages.
- Look at it again when: lists have millions of rows.
- Decided by: recommended by AI, accepted by the project owner on 01/01/2027

## D-011 The application updates its tables at the start
- Status: ACCEPTED on 01/01/2027
- Requirements: NFR-011, BR-017
- Problem: the assessor should not need a second step.
- Options: A) a separate step with a script. B) `MigrateAsync` at the start; since EF Core 9 it takes a lock for the whole database.
- Decision and reason: B for this assignment. It runs first and alone; the setup with its own transaction follows, because EF Core refuses a migration inside another transaction.
- Cost and disadvantages: the database account may change tables. Microsoft advises to think carefully before using it in production; there, A is the right way.
- Look at it again when: the system is to run in production.
- Decided by: recommended by AI, accepted by the project owner on 01/01/2027

## D-012 Compose starts the application and the database
- Status: ACCEPTED on 01/01/2027
- Requirements: NFR-011, SEC-007
- Problem: easy start on every computer without installing .NET. The earlier technology selection planned one container, only the database.
- Options: A) database only, application with `dotnet run`. B) both. A stays possible.
- Decision and reason: B, because the project owner asked for an easy setup with Docker Compose. A further database for tests is started only on request. This decision replaces that plan.
- Cost and disadvantages: one Dockerfile. The person who starts it fills in three values instead of the two of NFR-011: currency, Admin password and a password for the database. A database password in the repository would break SEC-007.
- Look at it again when: a secret store is available.
- Decided by: Compose by the project owner; two containers recommended by AI

## D-013 One function sets the status
- Status: ACCEPTED on 01/01/2027
- Requirements: FR-003, AC-003.3 to AC-003.10
- Problem: the criteria describe an Admin who "sets" a status, also wrong and unknown ones.
- Options: A) `PUT /status` that accepts only SHIPPED and DELIVERED. B) two functions, `ship` and `deliver`.
- Decision and reason: A, because it follows the words of the criteria. Which moves are legal is decided in one table.
- Cost and disadvantages: the name promises more than is allowed; the refusal names the allowed values.
- Look at it again when: shipping needs its own data, such as a parcel number.
- Decided by: recommended by AI, accepted by the project owner on 01/01/2027

## D-014 Tools for load and secrets
- Status: ACCEPTED on 01/01/2027
- Requirements: NFR-001, NFR-002, SEC-007
- Problem: the technology page named no tool for these two checks.
- Options: A) a load tool such as k6, and an own search for secrets. B) a small program in `tests/Load`, and gitleaks as a container.
- Decision and reason: B. The load program needs no new tool and can fill the database. Gitleaks 8.30.1 gets only security corrections from now on, which is enough. The author used it once on 01/01/2027, without an evidence ID; the recorded scan belongs to the verification.
- Cost and disadvantages: the load program is simple and measures only this computer.
- Look at it again when: a real environment is to be measured.
- Decided by: recommended by AI, accepted by the project owner on 01/01/2027

## D-015 Accounts without ASP.NET Core Identity
- Status: ACCEPTED on 01/01/2027
- Requirements: SEC-010 to SEC-016
- Problem: Microsoft offers a ready system for accounts. The assignment needs sign-up, sign-in, two fixed roles, and its own rules for sessions and attempts.
- Options: A) ASP.NET Core Identity with its tables. B) two own tables, the token check of the framework and a maintained library for passwords.
- Decision and reason: B. Identity locks an account after failures, but SEC-014 slows down a name, limits a source and blocks no account. It has no end after 5 minutes without a request that is kept in the database, and it brings roles that can change, e-mail and recovery, which SEC-009 and SEC-016 exclude. Most of it would be switched off, and the special rules would still be own code. Nothing cryptographic is written here: the signature comes from the framework, the hash from NSec.
- Cost and disadvantages: sign-in, sessions and limits are own code and need careful tests and a security review.
- Look at it again when: recovery, MFA or sign-in with an external service is wanted. Then an external service such as Microsoft Entra External ID, or Identity, is the better way.
- Decided by: recommended by AI, accepted by the project owner on 01/01/2027

## D-016 No Swagger page
- Status: REPLACED by D-017 on 01/01/2027. Accepted before on the same day
- Requirements: SEC-001, NFR-006, NFR-011
- Problem: an assessor wants to see and try the functions quickly.
- Options: A) an open page with the description of all functions. B) a description file that is made during the build. C) one ready request for each function in `README.md`, and the contract in `SOFTWARE_DESIGN.md`. No file of its own, because NFR-006 has a closed list of files.
- Decision and reason: C. A would be a further function without a token, against SEC-001. B starts the program during the build, so the start would need an exception for it, and no requirement asks for the file.
- Cost and disadvantages: no machine can read the contract.
- Look at it again when: another team writes a client. Then B is the next step.
- Changed in version 2 (documentation only, decision of the project owner on 01/01/2027): NFR-006 now also allows supporting documents. `API.md` describes each function with a ready request, and `README.md` keeps the requests for the main way through the system. There is still no Swagger page, and the contract stays in `SOFTWARE_DESIGN.md`.
- Decided by: recommended by AI, accepted by the project owner on 01/01/2027

## D-017 Swagger page only in the environment Development
- Status: ACCEPTED on 01/01/2027
- Requirements: NFR-012, SEC-001
- Problem: a reviewer wants to see and try all functions in the browser. D-016 left the page out, because it is open without a token.
- Options: A) as before, no page. B) the page in every environment, behind a sign-in. C) the page and the description only in Development, made by the running application.
- Decision and reason: C. A browser cannot send a token while it opens a page, so B would need a second way to sign in. In every other environment nothing of it is registered, so there is no address that could be left open by mistake. `Microsoft.AspNetCore.OpenApi` comes from the maker of the framework; of Swashbuckle only the page is used.
- How it is described: each function carries a passive `FunctionDescription`. The usual metadata for a body (`Accepts`) is not used, because it changes the routing: a wrong kind of body would be refused before the sign-in is checked. Limits come from the same settings as the checks, codes from the same `Refusal`.
- Cost and disadvantages: two packages more in the program, also where they are not used; a new function needs a description, and a test fails if it has none.
- Look at it again when: another team needs the description outside Development. Then it is saved as a file during the release.
- Decided by: the project owner on 01/01/2027; details recommended by AI

## D-018 Limit for successful sign-ins
- Status: ACCEPTED on 01/01/2027
- Requirements: SEC-014, BR-021
- Problem: only failures were limited. Whoever knows one right password could sign in without end. Each time the slow hash is calculated, and a session and an audit entry are saved.
- Options: A) no limit. B) count all attempts of a user name together. C) count the successful ones on their own, in the same place as the failures.
- Decision and reason: C. With B wrong passwords of somebody else would use up the number, so a stranger could shut a user out. With C only right passwords count. The limit is asked before the password is checked, because the hash is the expensive part.
- Number: 10 in 15 minutes. A session ends after 5 minutes without a request, so one device needs at most about 3 sign-ins in this time.
- Cost and disadvantages: while the limit holds, a wrong password for this name gets 429 and not 401. So a stranger can see that this name exists and is used often. Sign-up already shows taken names (R-008).
- Look at it again when: several instances run (A-014), or one account is used by many devices.
- Decided by: the project owner on 01/01/2027; number and details recommended by AI
