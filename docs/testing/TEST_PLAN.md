# Test Plan: Order Processing System

| Version | Status | Approved on | Author and project owner |
|---|---|---|---|
| 3 | Approved | 01/01/2027 | Dhivakar Sathiyamoorthi |

133 cases (2 UNIT, 43 INTEGRATION, 84 API, 4 MANUAL) cover all 171 acceptance criteria in scope. The only one without a case is that of SEC-009, which the approved requirements exclude. This page is the plan; the results are in `TEST_RESULTS.md`.

**Changed in version 2**, decisions of the project owner on 01/01/2027: TC-132 and TC-133 for the Swagger page (NFR-012), TC-134 for successful sign-ins (SEC-014). TC-088, TC-093 and TC-129 are stricter, so that
each of their protections is proved on its own. Section 4 has its results.

**Changed in version 3**, corrections after the final reviews: TC-001, TC-014, TC-025, TC-041, TC-049, TC-050, TC-053, TC-057, TC-069, TC-081, TC-088, TC-102, TC-110, TC-117 and TC-132 check more; the two locks of a product are proved one by one (section 4); the tests without a case number have a list
at the end of section 3. No case was removed or made weaker.

## 1. Strategy

| Level | Proves | Tool | Real parts | Replaced parts |
|---|---|---|---|---|
| UNIT | Rules without input and output: table of moves, settings | xUnit, `tests/Unit` | The type itself | Nothing |
| INTEGRATION | Job, start, restart, two instances, containers | xUnit, `tests/Integration` | The application, PostgreSQL 18 with the real migrations; where the text says so, the real program as a process, or the containers | The clock, if the case moves time; the timer of the job, see below |
| API | The functions as a caller sees them | `HttpClient` over a real port, `tests/Integration` | The same, with the real web server | The same |
| MANUAL | What only a person can judge | Checklist in section 6 | The delivered repository | Nothing |

**Rules for all cases**
- The case ID is in the name of the test, for example `TC_034_Cancellation_and_job_on_one_order`. A case with several values is one test with several rows; the case
  passes only if all of them pass.
- Expected values are derived from the requirements and written as fixed values. No test calculates them with the code that it tests.
- **Own database**: each test class gets a new database. Before the first test the version of the server is checked: it must be 18. No in-memory database and no mock of it. A
  case that counts rows, moves the clock or changes a setting is a class of its own, and each part (a, b, c ...) of a limit case starts its own application, clock and database.
- **Every test ends**: each test in `tests/Integration` has a limit of 60 real seconds (those in `tests/Unit` wait for nothing and have none), TC-080 120, the cases with containers 300. The speed program in `tests/Load` has limits of
  its own: TC-075 480 real seconds and TC-076 420, each from filling the database to removing it; the job run in TC-076 is stopped after 180. Its command has 1,200 for both and the build. These
  limits only stop a program that hangs. They are not the criteria of NFR-001 and NFR-002, which are measured on their own, without filling and removing. A test that reaches its limit has failed. This also holds for a copy without its protection, where a
  run could go on for ever.
- **Nothing is skipped.** A missing database, a wrong version or a missing Docker is a failed test with a clear message.
- **Sample products**: the test base deletes the 5 sample products right after the start, except in TC-065, TC-115 and the cases with the real program or the containers.
- **The timer of the job is off.** The tests remove `JobTimer` from the application, because its first run would move orders in the middle of other cases. It runs only in TC-036, TC-039,
  TC-040, TC-042, TC-043, TC-046 to TC-048, TC-050 to TC-054, and in the cases with the real program or the containers. All others call `PendingOrdersJob` themselves, check that the
  run was started, and move the clock by one interval before a further run.
- **After a refusal and after a change** the test reads the record again and not only the answer. One helper checks every answer: exactly the fields of the contract, and in a refusal
  the status and the reference number of the header.
- **Time is moved, not awaited.** `FakeTimeProvider` moves clock and stopwatch together. The cases with the timer, and the parts that set the clock back, use an own small test clock. It can
  move the clock alone, and it counts which timers have fired and which were created. It goes at most to the next due time in one step. If the timer of the job has fired, the test waits,
  at most 10 real seconds, until this attempt is written as finished, skipped or failed, or is seen waiting, and until the next timer exists. After a start the clock is moved only when the first run has ended, or is seen waiting, and the first timer exists. Start times are read from `job_state`, not
  from the log. If a case moves the clock by 300 seconds or more between two requests of one person, this person signs in again, unless the case tests the session.
- **Real waiting** only in TC-042 b) (4 seconds), TC-054 (1), TC-070 (5), TC-080 (at most 65) and TC-081 (at most 15), for the reason given there. Besides them, TC-095 sends its parts some milliseconds apart, the check of a stop with an open request waits less than 1 second, and the check of a caller who breaks off waits 0.3 seconds. At most 4 test classes run at once; TC-070, TC-080
  and TC-122 run alone.
- **Races are forced** (NFR-007): the test holds a row or a lock with its own connection, starts the request, waits until `pg_stat_activity` shows it as waiting, then lets go. Only connections to the database of this test class count, and `pg_blocking_pids` must
  name the connection that the case expects: that of the test, or that of the request before. Advisory locks are read for this database only. A test that
  does not see the waiting fails, so it can never pass by luck. Where an operation must stop between two statements or before its commit, an interceptor that only the tests register
  waits for a signal, also on the connection of the job. Every hold ends within 5 real seconds, because of `lock_timeout`; only TC-070 waits for this time on purpose, and the setup in TC-115 may wait longer. Two instances in one process have different values for
  `Application Name`, so they never share a connection, and each has its own `LogFolder` and its own logger, so the entries of A and B are never mixed.
- **Failures are forced** from outside: an interceptor of EF Core that only the tests register, a trigger that only the test creates, or a small TCP relay between the application and the
  database. The relay closed means: no connection.
- **Two sources** (A and B): the tests register a small filter that runs first and sets the address of the connection. So it works on every computer, and the application has no code for it.
- Sign-in and request limits would disturb other cases, so each test class has its own application. Only the limit cases use the default numbers. More accounts than the limit for
  sign-ups allows, orders in a given status and the first Admin, as long as the setup does not create one, are written directly into the database.
- Test data are invented: names such as `sample.user`, products such as "Sample product 1". No data of real persons.

**Commands**

| Part | Command |
|---|---|
| Rules | `dotnet test tests/Unit` |
| Application and database | `dotnet test tests/Integration --filter "Category!=Container"` |
| Containers and repository | `dotnet test tests/Integration --filter "Category=Container"`: TC-081, TC-126, TC-127. Needs Docker |
| Speed | the program in `tests/Load`: TC-075, TC-076 |

**Tools**: .NET SDK 10, Docker and PostgreSQL 18 are on this computer. The NuGet packages are fetched during the implementation. The image of gitleaks is fetched when TC-127 is
built. No tool is missing that would stop a case.

**Technical checks without a case number**, because no requirement asks for them: the rules between the modules (D-001), once with a forbidden use that the test adds itself;
build without warnings; format; known weaknesses in packages; and the rules of the tables. For these one test writes directly and expects
the database to refuse: a second Admin, the same customer and request key twice, the same product twice in an order, quantity 0 and 100,001, a product price 0.00, a total 0.00, a second
state row, and the deletion of a product or an account that an order points to.

## 2. Case index

| ID | Requirement | Scenario | Type | Priority | Level |
|---|---|---|---|---|---|
| TC-001 | FR-001, BR-006 | Order with two products | positive | P1 | API |
| TC-002 | FR-001, BR-004, BR-007, SEC-004 | Orders that are not valid | negative | P1 | API |
| TC-003 | BR-007 | 100 and 101 lines | boundary | P1 | API |
| TC-004 | BR-005, BR-019, FR-001 | Expected price differs | negative | P1 | API |
| TC-005 | BR-005, FR-010, FR-001 | A later price does not change an old order | positive | P1 | API |
| TC-006 | BR-008, BR-004, FR-011 | Deactivated product in an order | negative | P1 | API |
| TC-007 | BR-021, BR-007 | Own limits for lines and quantity | boundary | P1 | API |
| TC-008 | BR-021, FR-008, FR-003 | A lower limit leaves saved orders valid | recovery | P2 | API |
| TC-009 | BR-006 | Highest possible total | boundary | P2 | API |
| TC-010 | BR-013, FR-002 | The currency is shown everywhere | positive | P1 | API |
| TC-011 | BR-013, BR-020 | Missing or wrong currency | negative | P1 | INTEGRATION |
| TC-012 | BR-013 | Currency changed later | negative | P1 | INTEGRATION |
| TC-013 | SEC-004, FR-001 | Orders that cannot be read | negative | P1 | API |
| TC-014 | FR-008, BR-011 | Same key, same request | positive | P1 | API |
| TC-015 | FR-008, BR-011 | Same key, other lines | negative | P1 | API |
| TC-016 | FR-008, BR-011 | No key, and one key for two customers | positive | P1 | API |
| TC-017 | FR-008, BR-011, SEC-004 | Limits of the key, and a key after a refusal | boundary | P1 | API |
| TC-018 | FR-008, BR-017, NFR-007 | Two equal requests at the same moment | concurrency | P1 | API |
| TC-019 | FR-008, BR-014, NFR-007 | A price change or a deactivation between two equal requests | concurrency | P1 | API |
| TC-020 | FR-002, BR-006 | Read an order | positive | P1 | API |
| TC-021 | FR-002, SEC-003 | Unknown order ID | negative | P1 | API |
| TC-022 | FR-005 | List with and without a filter | positive | P1 | API |
| TC-023 | FR-005, BR-010 | Pages of orders | boundary | P1 | API |
| TC-024 | FR-005, BR-010, SEC-004 | Wrong values of the list | negative | P1 | API |
| TC-025 | FR-005, BR-010 | Equal times | boundary | P2 | API |
| TC-026 | FR-003, BR-001, BR-002 | Ship and deliver | positive | P1 | API |
| TC-027 | FR-003, BR-001, BR-002 | Every forbidden move | negative | P1 | API |
| TC-028 | FR-003 | Status of an unknown order | negative | P2 | API |
| TC-029 | FR-003, BR-003, NFR-007 | Two Admin requests at the same moment | concurrency | P1 | API |
| TC-030 | FR-003, BR-003, NFR-007 | SHIPPED while the job moves the order | concurrency | P2 | API |
| TC-031 | BR-002, FR-003 | Table of the moves | positive | P2 | UNIT |
| TC-032 | FR-006 | Cancel a PENDING order | positive | P1 | API |
| TC-033 | FR-006, BR-002 | Cancel in every other status | negative | P1 | API |
| TC-034 | FR-006, BR-003, NFR-007 | Cancellation and job on one order | concurrency | P1 | INTEGRATION |
| TC-035 | FR-006, BR-002 | CANCELLED stays | job | P2 | INTEGRATION |
| TC-036 | FR-006, FR-004 | Cancellation window | job | P2 | API |
| TC-037 | FR-004 | A run moves only PENDING orders | job | P1 | INTEGRATION |
| TC-038 | FR-004 | Exactly the minimum age | boundary | P1 | INTEGRATION |
| TC-039 | FR-004, BR-012 | The timer starts each run | job | P1 | INTEGRATION |
| TC-040 | FR-004 | After downtime | recovery | P1 | INTEGRATION |
| TC-041 | FR-004, NFR-009, SEC-005, BR-012 | A run fails in the middle | recovery | P1 | INTEGRATION |
| TC-042 | NFR-004, BR-012, BR-003, NFR-007 | Two instances are due together | concurrency | P1 | INTEGRATION |
| TC-043 | BR-012, FR-004, NFR-007 | A run takes longer than the interval | concurrency | P1 | INTEGRATION |
| TC-044 | BR-020, FR-004, BR-021, SEC-008, SEC-012, SEC-014, BR-010, BR-007 | Every setting: limits | boundary | P1 | UNIT |
| TC-045 | BR-020, FR-004 | A wrong setting stops the program | negative | P1 | INTEGRATION |
| TC-046 | FR-004 | Short interval | job | P2 | INTEGRATION |
| TC-047 | FR-004, BR-012, NFR-004 | An instance is killed during a run | recovery | P1 | INTEGRATION |
| TC-048 | BR-012, NFR-004 | Two instances, started 120 seconds apart | job | P1 | INTEGRATION |
| TC-049 | NFR-009, NFR-008 | Log of a run | positive | P1 | INTEGRATION |
| TC-050 | FR-004, BR-012 | The clock is set back | job | P1 | INTEGRATION |
| TC-051 | BR-012, NFR-004 | The clock is set back, two instances | concurrency | P1 | INTEGRATION |
| TC-052 | FR-004, BR-012 | Stored start in the future | recovery | P2 | INTEGRATION |
| TC-053 | BR-012, FR-004, NFR-007, NFR-009, SEC-005 | Slow or failed start of a run | concurrency | P2 | INTEGRATION |
| TC-054 | FR-004, NFR-003 | Normal stop during a run | recovery | P2 | INTEGRATION |
| TC-055 | FR-004, BR-016 | More than one batch, and orders that arrive during the run | boundary | P2 | INTEGRATION |
| TC-056 | FR-009 | Products for customer and Admin | positive | P1 | API |
| TC-057 | FR-009, BR-010 | Pages of products | boundary | P2 | API |
| TC-058 | FR-010, BR-009 | Create a product | positive | P1 | API |
| TC-059 | FR-010, BR-009, SEC-004 | Wrong price or name | negative | P1 | API |
| TC-060 | FR-010, FR-011 | Unknown product | negative | P2 | API |
| TC-061 | FR-011, FR-009 | Deactivate and reactivate, also twice | positive | P1 | API |
| TC-062 | BR-008, FR-011, FR-004 | An order until DELIVERED as the customer sees it, with a deactivated product | job | P2 | INTEGRATION |
| TC-063 | BR-015, BR-016, NFR-007 | Two price changes at the same moment | concurrency | P1 | API |
| TC-064 | BR-015, FR-011, NFR-007 | Price and deactivation at the same moment | concurrency | P1 | API |
| TC-065 | FR-009, BR-017, BR-013 | Sample products | positive | P2 | INTEGRATION |
| TC-066 | BR-014, BR-019, FR-001, NFR-007 | Order and price change | concurrency | P1 | API |
| TC-067 | BR-014, FR-011, NFR-007 | Order and deactivation | concurrency | P1 | API |
| TC-068 | BR-018, FR-001, NFR-007 | Two orders with the products in opposite order | concurrency | P1 | API |
| TC-069 | BR-018, BR-004, NFR-007 | Deadlock again and again | recovery | P1 | INTEGRATION |
| TC-070 | BR-018 | A lock that is not free | negative | P1 | API |
| TC-071 | BR-004, BR-016, SEC-005 | Failure while an order is saved | recovery | P1 | INTEGRATION |
| TC-072 | BR-016, SEC-006, FR-011, FR-003, FR-006 | Audit entry fails for a change | recovery | P1 | API |
| TC-073 | BR-016, SEC-006, SEC-010, SEC-001 | Audit entry fails for sign-up and sign-in | recovery | P1 | API |
| TC-074 | BR-016, SEC-006, SEC-002, SEC-003, SEC-008, SEC-014 | Audit entry fails for a refusal | recovery | P1 | API |
| TC-075 | NFR-001 | Speed of the four operations | performance | P2 | API |
| TC-076 | NFR-002 | 10,000 orders in one run | performance | P2 | INTEGRATION |
| TC-077 | NFR-003 | Restart | recovery | P1 | INTEGRATION |
| TC-078 | NFR-008, SEC-005, SEC-006 | Reference number and fields of the log | positive | P1 | API |
| TC-079 | NFR-008 | The system log cannot be written | recovery | P1 | INTEGRATION |
| TC-080 | NFR-010 | Old log files | job | P1 | INTEGRATION |
| TC-081 | NFR-008, NFR-011, NFR-009 | The containers work together | recovery | P1 | INTEGRATION |
| TC-087 | SEC-001 | Sign in | positive | P1 | API |
| TC-088 | SEC-001, SEC-016 | Every function without a valid token | authorization | P1 | API |
| TC-089 | SEC-001, SEC-012 | The signing key is replaced | recovery | P2 | INTEGRATION |
| TC-125 | SEC-001, SEC-012 | Old token at the sign-in | positive | P2 | API |
| TC-090 | SEC-002, SEC-006, FR-010, FR-011, FR-003 | Customer calls Admin functions | authorization | P1 | API |
| TC-091 | SEC-002, FR-001, FR-006, SEC-003 | Admin places or cancels an order | authorization | P1 | API |
| TC-092 | SEC-002, SEC-001, SEC-006 | Closed by default | authorization | P1 | INTEGRATION |
| TC-093 | SEC-003, SEC-006, FR-006, FR-002 | Order of somebody else | authorization | P1 | API |
| TC-094 | SEC-003, FR-005 | Own orders in the list | authorization | P1 | API |
| TC-095 | SEC-004 | Requests that are too large | boundary | P1 | API |
| TC-096 | SEC-008, SEC-014, SEC-004 | Too large requests are counted | boundary | P1 | API |
| TC-097 | SEC-005, BR-016 | Unexpected failure | negative | P1 | API |
| TC-098 | SEC-005, SEC-012, BR-018, SEC-008 | The database is away | recovery | P1 | API |
| TC-099 | SEC-006, BR-016, SEC-010, SEC-001 | Audit entries of successful actions | positive | P1 | API |
| TC-100 | SEC-006, SEC-017 | Audit entry of a refused sign-in | negative | P1 | API |
| TC-101 | SEC-008, SEC-006 | Request limit | boundary | P1 | API |
| TC-102 | SEC-008, SEC-012 | Ended sessions never count | boundary | P1 | API |
| TC-103 | SEC-010 | Sign up | positive | P1 | API |
| TC-104 | SEC-010, SEC-015, BR-017, NFR-007 | Two sign-ups with one name | concurrency | P1 | API |
| TC-105 | SEC-011, SEC-010 | Length of the password | boundary | P1 | API |
| TC-106 | SEC-011 | Stored passwords | positive | P1 | INTEGRATION |
| TC-107 | SEC-012 | End without a request | boundary | P1 | API |
| TC-108 | SEC-012 | End after 60 minutes | boundary | P1 | API |
| TC-109 | SEC-012, SEC-008 | A request refused by the limit does not extend | boundary | P1 | API |
| TC-110 | SEC-012 | Sessions, restart and a second instance | recovery | P1 | INTEGRATION |
| TC-111 | SEC-012, NFR-007 | Several sessions, and two requests of one session | concurrency | P2 | INTEGRATION |
| TC-112 | SEC-012, FR-004 | Order of an ended session | job | P2 | INTEGRATION |
| TC-113 | SEC-013 | First Admin | positive | P1 | INTEGRATION |
| TC-114 | SEC-013, SEC-016, SEC-010 | The name `admin` | negative | P1 | API |
| TC-115 | SEC-013, BR-017, NFR-007 | Two instances start with an empty database | concurrency | P1 | INTEGRATION |
| TC-116 | SEC-013, SEC-011, SEC-017, BR-020 | Secret that does not fit | negative | P1 | INTEGRATION |
| TC-117 | SEC-014, SEC-015 | Limit for a user name | boundary | P1 | API |
| TC-118 | SEC-014 | Success, and the limit for a source | boundary | P1 | API |
| TC-119 | SEC-014, SEC-010 | Sign-ups from one source | boundary | P1 | API |
| TC-120 | SEC-014, SEC-015, SEC-006, NFR-007 | What counts as a failure | concurrency | P1 | API |
| TC-121 | SEC-015, SEC-010 | User names | boundary | P1 | API |
| TC-122 | SEC-015 | Same answer for unknown name and wrong password | negative | P1 | API |
| TC-123 | SEC-016, SEC-002 | The role never comes from the caller | authorization | P1 | API |
| TC-124 | SEC-017, SEC-006 | Nothing sensitive in both logs | negative | P1 | API |
| TC-126 | SEC-017 | Nothing sensitive in the log of the database | negative | P2 | INTEGRATION |
| TC-127 | SEC-007 | No secrets in the repository | negative | P1 | INTEGRATION |
| TC-128 | SEC-014 | The limit for a user name goes on, and ends by itself | boundary | P1 | API |
| TC-129 | SEC-004, FR-010, FR-008, FR-005, SEC-015 | SQL inside a value is only text | negative | P1 | API |
| TC-130 | BR-021, BR-010, SEC-012, SEC-014 | Changed settings are really used | positive | P1 | API |
| TC-131 | FR-008, BR-018, FR-004, NFR-003 | The commit gets no answer | recovery | P1 | INTEGRATION |
| TC-132 | NFR-012, SEC-001 | Description of the interface in Development | positive | P2 | API |
| TC-133 | NFR-012, SEC-001 | No description outside Development | negative | P1 | API |
| TC-134 | SEC-014, SEC-006 | Limit for successful sign-ins | negative | P1 | API |
| TC-082 | NFR-011 | Start with the guide alone | manual | P1 | MANUAL |
| TC-083 | FR-007 | Record of AI use | manual | P1 | MANUAL |
| TC-084 | NFR-006 | Content of the submission repository | manual | P1 | MANUAL |
| TC-085 | NFR-005, NFR-007 | Every criterion has a passed test, and the race tests can fail | manual | P1 | MANUAL |

## 3. Case details

"SEC-003 no. 2" is the second criterion below the heading of SEC-003 in the requirements, section 8.

### Orders: create

#### TC-001 Order with two products
- Requirement and criterion: FR-001, BR-006; AC-001.1
- Given and steps: P1 10.50, P2 3.20. Customer orders 2 x P1 and 3 x P2 with these expected prices
- Expected: 201, PENDING, an ID, two lines with 21.00 and 9.60, total 30.60. `Location` names the address of this order. The same is read from the database
- Would fail if: the total is calculated with rounding errors or from one line only

#### TC-002 Orders that are not valid
- Requirement and criterion: FR-001, BR-004, BR-007, SEC-004; AC-001.2, AC-001.3, AC-001.4, AC-001.5, AC-001.19, SEC-004 no. 2
- Given and steps: One request each: no lines; quantity 0, -1, 1.5, 1,001; one known and one unknown product; one product in two lines; a line without expected price. Then two more: line 1 with quantity 0 and line 2 without expected price; P1 at 10.50 with the expected price 10.504
- Expected: 400 each time with the field and its rule, or `unknown_product` with the ID. Number of orders and of lines is still 0. The first of the two names exactly `lines[0].quantity` and `lines[1].expectedPrice`, the second exactly `lines[0].expectedPrice`, each with 400 `invalid_input`
- Would fail if: a missing price is read as 0, or the known line is saved; only the first wrong field is named, or the expected price is rounded

#### TC-003 100 and 101 lines
- Requirement and criterion: BR-007; AC-001.9
- Given and steps: 101 products. One order with 100 lines, one with 101, each quantity 1; one more with quantity 1,000
- Expected: 201, 400, 201. Two orders exist
- Would fail if: the limit is compared with "greater or equal"

#### TC-004 Expected price differs
- Requirement and criterion: BR-005, BR-019, FR-001; AC-001.7, AC-001.17, AC-001.18
- Given and steps: P1 12.00, P2 3.20, in this order of the lines. Expected prices: 10.50 and 3.20; 0.01 and 3.20; 12.00 and 3.00; 10.50 and 3.00; 13.00 and 3.20; 13.00 and 3.00; 12.00 and 3.20
- Expected: 409 `price_changed` six times, with exactly these products: P1 12.00; P1 12.00; P2 3.20; P1 12.00 and P2 3.20; P1 12.00; P1 12.00 and P2 3.20; each with the currency. Then 201 with 12.00 and 3.20. One order exists
- Would fail if: only the first line is compared, only a price that is too low for the customer is refused, or only the first difference is named. Which of two equal prices becomes the price of the line cannot be seen, because an order is saved only if they are equal

#### TC-005 A later price does not change an old order
- Requirement and criterion: BR-005, FR-010, FR-001; AC-001.6, AC-010.3
- Given and steps: Order P1 at 10.50. Admin sets 12.00. Read the first order, place a second one with 12.00
- Expected: First order shows 10.50 and its old total, second one 12.00
- Would fail if: the order reads the price from the product

#### TC-006 Deactivated product in an order
- Requirement and criterion: BR-008, BR-004, FR-011; AC-001.8
- Given and steps: P1 active, P2 deactivated, one order with both. Then the lines P1 (now 12.00, expected 10.50), P2 and P3 (deactivated), X and Y (unknown); the same without X and Y
- Expected: 409 `product_not_active` that names P2. No order, no line. 400 `unknown_product` with exactly X and Y. 409 `product_not_active` with exactly P2 and P3
- Would fail if: the active line is saved; the checks run in another order, or only the first product is named

#### TC-007 Own limits for lines and quantity
- Requirement and criterion: BR-021, BR-007; AC-001.21
- Given and steps: `MaxOrderLines` 5, `MaxLineQuantity` 10. Orders with 5 and 6 lines, quantity 10 and 11
- Expected: 201 for 5 and for 10. 400 for 6 and for 11, the limit 5 or 10 is named, nothing saved
- Would fail if: the limit is a constant

#### TC-008 A lower limit leaves saved orders valid
- Requirement and criterion: BR-021, FR-008, FR-003; AC-001.22
- Given and steps: Order with 10 lines and key K1. Start again with `MaxOrderLines` 5. Read, job run, ship, send K1 again
- Expected: 200, PROCESSING, SHIPPED; K1 gives 200 with the first order; one order exists
- Would fail if: the limits are checked before the key

#### TC-009 Highest possible total
- Requirement and criterion: BR-006; AC-001.24
- Given and steps: `MaxOrderLines` 500, `MaxLineQuantity` 100,000. 500 products at 99,999.99, each quantity 100,000
- Expected: 201, total exactly 4999999500000.00 in the answer and in the database
- Would fail if: 32-bit floating point, a whole number of 32 bits, or a column that is too small

#### TC-010 The currency is shown everywhere
- Requirement and criterion: BR-013, FR-002; AC-001.10
- Given and steps: Start with `CurrencyCode` INR. Products, order, list of orders, refusal for a changed price. One more start with EUR
- Expected: Each answer with a price or total has `currency` INR and two decimals. A second database with SGD shows SGD. EUR starts and is shown. The **text** of the order, of the list and of the refusal holds two decimals, for example `10.50`, compared as text
- Would fail if: the code is fixed in the program

#### TC-011 Missing or wrong currency
- Requirement and criterion: BR-013, BR-020; AC-001.11, AC-001.12
- Given and steps: Start with none, empty, "inr", "XX", "ABC", "JPY", "KWD", on an empty database
- Expected: The start ends with code 1. The message names `CurrencyCode`, and INR and SGD as examples. No product exists
- Would fail if: a default is used, or the culture data of the computer decide

#### TC-012 Currency changed later
- Requirement and criterion: BR-013; AC-001.13
- Given and steps: Products and one order in INR. Start with USD, then with INR
- Expected: First start ends with code 1 and names INR and USD; all amounts are unchanged. The second start works
- Would fail if: only the displayed code changes

#### TC-013 Orders that cannot be read
- Requirement and criterion: SEC-004, FR-001; SEC-004 no. 2
- Given and steps: a) An order: not JSON; unknown field; a field twice; quantity as text; `{"lines":[null]}`. b) For sign-up, sign-in, create a product, change a price and create an order: body `null`, body `{}`, each field `null`, each field left out, body as `text/plain`. c) Sign-in with the user name `ab\u0000c`
- Expected: 400 `invalid_input` each time, 415 for `text/plain`, never 500. A missing or `null` field is named. The answer never repeats the value that was sent. No order, no product, no account, no changed price
- Would fail if: an unknown field is ignored, a missing price becomes 0, or the answer is 500

### Orders: repeated request

#### TC-014 Same key, same request
- Requirement and criterion: FR-008, BR-011; AC-008.1, AC-008.8
- Given and steps: The clock shows more digits than PostgreSQL can store. Order with K1 at 10.50; send it again; Admin sets 12.00; send it again
- Expected: 201, then 200, 200 with the first order and 10.50, both without `Location`. One order
- Would fail if: the price is checked before the key

#### TC-015 Same key, other lines
- Requirement and criterion: FR-008, BR-011; AC-008.2
- Given and steps: K1 used for 2 x P1 and 3 x P2. Send K1 with another quantity, another product, another expected price, only the line of P1, a third line with P3, and the same lines in another order
- Expected: 409 `request_key_reused` for the first five, the first order unchanged. For the last one: 200, because the order of the lines does not count (decision D-009)
- Would fail if: only the lines that are found in both are compared, or the key alone decides

#### TC-016 No key, and one key for two customers
- Requirement and criterion: FR-008, BR-011; AC-008.3, AC-008.5
- Given and steps: The same order twice without a key. Customers A and B both use K1
- Expected: Two orders; one own order each, nobody sees the other
- Would fail if: the key is unique for all customers

#### TC-017 Limits of the key, and a key after a refusal
- Requirement and criterion: FR-008, BR-011, SEC-004; AC-008.6, AC-008.7
- Given and steps: Product at 12.00. Key with 1 and 100 characters; 101, empty, header sent twice (two header lines, written directly to a TCP connection, because `HttpClient` joins them into one). Then K2 with quantity 0, K2 with the expected price 10.50, K2 with 12.00
- Expected: 201, 201; 400 three times, no order; then 400, 409 `price_changed`, 201 with 12.00. One order has K2
- Would fail if: a refused request uses up its key, so the customer cannot confirm the new price

#### TC-018 Two equal requests at the same moment
- Requirement and criterion: FR-008, BR-017, NFR-007; AC-008.4
- Given and steps: The test holds the product row. Two equal requests with K1 both wait. Release the row. The same with K2, once with quantity 2 and once with 3
- Expected: 201 and 200, both with the same order ID. One order, one set of lines. With K2: 201 and 409 `request_key_reused`, one order
- Would fail if: no unique rule, or the second caller gets an error; the loser gets the first order without a comparison

#### TC-019 A price change or a deactivation between two equal requests
- Requirement and criterion: FR-008, BR-014, NFR-007; AC-008.4, AC-008.8
- Given and steps: The test holds the product row (10.50). Each of these starts only when the one before is seen waiting: request 1 with K1, the change of the Admin, request 2 with K1. Release. Once with the price 12.00, once with a deactivation
- Expected: Request 1: 201. Admin: 200. Request 2: 200 with the first order, never 409. One order
- Would fail if: the key is looked up only once: request 2 then reads the new price or the inactive product and gets 409

### Orders: read and list

#### TC-020 Read an order
- Requirement and criterion: FR-002, BR-006; AC-002.1, AC-002.3, SEC-003 no. 4
- Given and steps: Customer A orders 3 x "Sample B" at 3.20 first and 2 x "Sample A" at 10.50 second; the product of the second line has the smaller ID. Read the order as A and as Admin; also the list as both
- Expected: Lines in this order: B, 3, 3.20, 9.60 and A, 2, 10.50, 21.00; total 30.60; PENDING; both times are the time of the test clock in UTC. The Admin also sees `customerId`, and it is the account of A. The customer never sees this field, and no list shows lines
- Would fail if: names of two products are mixed up, the lines are sorted by ID, or `customerId` is the caller

#### TC-021 Unknown order ID
- Requirement and criterion: FR-002, SEC-003; AC-002.2
- Given and steps: A new UUID, the text `abc`, an empty UUID
- Expected: 404 `not_found` each time
- Would fail if: `abc` gives 400 or 500

#### TC-022 List with and without a filter
- Requirement and criterion: FR-005; AC-005.1, AC-005.2, AC-005.5
- Given and steps: a) Written directly: 2 PENDING and 3 SHIPPED orders with times from 10:00 to 10:04, the highest ID belongs to the oldest one. Admin: no filter, SHIPPED, CANCELLED. b) Then one order each in PROCESSING, DELIVERED and CANCELLED; no filter and each of the five statuses
- Expected: a) 10:04, 10:03, 10:02, 10:01, 10:00; exactly 3; empty list with total 0 and status 200. b) 8; PENDING 2, PROCESSING 1, SHIPPED 3, DELIVERED 1, CANCELLED 1, each with the same total
- Would fail if: the list is sorted by ID, or hides orders that are cancelled or finished

#### TC-023 Pages of orders
- Requirement and criterion: FR-005, BR-010; AC-005.4, AC-005.9
- Given and steps: 45 orders: the 20 newest are PENDING orders of customer B, the 25 older ones SHIPPED orders of customer A. Admin: page 1 without a size, pages 2, 3 and 4; size 1 and 100; page 9,223,372,036,854,775,807; filter SHIPPED, pages 1 and 2. Customer A: page 1
- Expected: 20, 20, 5 and 0 orders, total always 45, `page` and `pageSize` as used; 1 and 45; the last one is an empty page. Filter: 20 and 5, total 25. Customer A: 20, total 25
- Would fail if: the page is taken first and the filter or the owner afterwards, or the page number overflows

#### TC-024 Wrong values of the list
- Requirement and criterion: FR-005, BR-010, SEC-004; AC-005.3, AC-005.7, AC-005.9
- Given and steps: status `UNKNOWN`, `2` and `PENDING,SHIPPED`; page 0, -1, `abc`, 9,223,372,036,854,775,808; size 0, 101, `abc`; `statsu=PENDING`; `page` twice
- Expected: 400 `invalid_input` each time. For a wrong value the allowed ones are named, for the last two the field `statsu` and `page`
- Would fail if: the usual conversion of C# accepts a number or a list as a status, or an unknown name is ignored and the whole list is shown

#### TC-025 Equal times
- Requirement and criterion: FR-005, BR-010; AC-005.6
- Given and steps: 25 orders with the same time, written directly in mixed order of their IDs, then `ANALYZE orders`: without statistics PostgreSQL reads by an index that ends with the ID, and the order is right by luck. Read both pages
- Expected: Page 1 has the 20 highest IDs from high to low, page 2 the other 5 from high to low
- Would fail if: the second sort key is missing

### Orders: status and cancellation

#### TC-026 Ship and deliver
- Requirement and criterion: FR-003, BR-001, BR-002; AC-003.1, AC-003.2
- Given and steps: PROCESSING order. The clock goes on by 60 seconds before each step: SHIPPED, then DELIVERED, each read again afterwards. Then try to write a sixth status directly into the table
- Expected: 200 and 200 with the new status, also when it is read again; the time of change is 60 and 120 seconds later, the time of creation stays. The database refuses the sixth status
- Would fail if: the status is a free text

#### TC-027 Every forbidden move
- Requirement and criterion: FR-003, BR-001, BR-002; AC-003.3, AC-003.4, AC-003.6, AC-003.8, AC-003.9, AC-003.10
- Given and steps: One order in each of the 5 statuses; set each of the 5 statuses and `LOST`: all combinations except the two allowed ones. On the PROCESSING order also the number 2, the text `2`, `{}` and `{"status":null}`
- Expected: PENDING, PROCESSING, CANCELLED and `LOST` as target: 400 with SHIPPED and DELIVERED as allowed values. SHIPPED or DELIVERED from a wrong status: 409 with the present status. Status and time of change stay, no audit entry. The last four: 400 `invalid_input` with the field `status`
- Would fail if: one combination is forgotten; a number is accepted as a status

#### TC-028 Status of an unknown order
- Requirement and criterion: FR-003; AC-003.7
- Given and steps: Admin sets SHIPPED for an unknown ID
- Expected: 404 `not_found`
- Would fail if: 0 changed rows are answered with 409

#### TC-029 Two Admin requests at the same moment
- Requirement and criterion: FR-003, BR-003, NFR-007; AC-003.5
- Given and steps: PROCESSING order. The test holds its row, two requests set SHIPPED and wait. Release
- Expected: One 200, one 409 with SHIPPED. One audit entry
- Would fail if: read, check, write

#### TC-030 SHIPPED while the job moves the order
- Requirement and criterion: FR-003, BR-003, NFR-007; AC-003.6
- Given and steps: PENDING order. The job moves it after the update of the Admin found 0 rows and before the second reading
- Expected: 200 with SHIPPED; entries PENDING to PROCESSING and PROCESSING to SHIPPED. Never 409 with PROCESSING
- Would fail if: the answer contradicts itself

#### TC-031 Table of the moves
- Requirement and criterion: BR-002, FR-003; AC-003.3
- Given and steps: `OrderStatus.Before` for all five statuses
- Expected: SHIPPED gives PROCESSING, DELIVERED gives SHIPPED, the other three give none
- Would fail if: a wrong line in the table

#### TC-032 Cancel a PENDING order
- Requirement and criterion: FR-006; AC-006.1
- Given and steps: Own PENDING order. Clock on by 60 seconds, cancel, read again
- Expected: 200, CANCELLED; the time of change is the time of creation plus 60 seconds; the same when it is read again
- Would fail if: the answer is given before the commit

#### TC-033 Cancel in every other status
- Requirement and criterion: FR-006, BR-002; AC-006.2
- Given and steps: Own order in PROCESSING, SHIPPED, DELIVERED, CANCELLED
- Expected: 409 `wrong_status` with the present status each time, unchanged, no audit entry
- Would fail if: a second cancellation is accepted

#### TC-034 Cancellation and job on one order
- Requirement and criterion: FR-006, BR-003, NFR-007; AC-006.3
- Given and steps: Order 1: the cancellation has changed the row and is held before its commit; the job waits; release. Order 2: the other way round
- Expected: 1: 200 and CANCELLED, the job moves 0. 2: 409 with PROCESSING. One audit entry each
- Would fail if: the condition on the status is missing in one of the two updates

#### TC-035 CANCELLED stays
- Requirement and criterion: FR-006, BR-002; AC-006.4
- Given and steps: CANCELLED order. Three job runs, each 300 seconds after the one before; before each run one new PENDING order is written
- Expected: Each run moves exactly the new order. The other one is still CANCELLED, time of change as before
- Would fail if: the job looks only at the age

#### TC-036 Cancellation window
- Requirement and criterion: FR-006, FR-004; AC-006.5, AC-006.6
- Given and steps: Age 0: placed 10:04:59, run 10:05:00, cancel 10:05:01. Age 300: placed 10:01:00, run 10:05:00, read by the customer at 10:05:00, cancel 10:06:00
- Expected: 409 with PROCESSING; 200 with PENDING, then 200 with CANCELLED
- Would fail if: the age is not used

### Background job

#### TC-037 A run moves only PENDING orders
- Requirement and criterion: FR-004; AC-004.1, AC-004.3
- Given and steps: Age 0. 3 PENDING (one 10 seconds old), 1 CANCELLED, 1 SHIPPED. One run; a second run with nothing due
- Expected: 3 PROCESSING, 2 unchanged; the second run moves 0. The time of change of the 3 is the time of the run, their time of creation stays; both times of the other 2 stay
- Would fail if: all orders are updated; the job does not write the time of change

#### TC-038 Exactly the minimum age
- Requirement and criterion: FR-004; AC-004.7
- Given and steps: Age 300. Orders placed 299 and 300 seconds before the run
- Expected: PENDING and PROCESSING
- Would fail if: "less than" instead of "at most"

#### TC-039 The timer starts each run
- Requirement and criterion: FR-004, BR-012; AC-004.2, AC-004.10
- Given and steps: No job settings. First run at 10:00:00. Clock to 10:04:59, then 10:05:00, then three more intervals
- Expected: No run at 10:04:59, a run at 10:05:00 and at each interval after it, without a call from the test. No `job_skipped`
- Would fail if: the interval is fixed at another number, or the first run needs a call from outside

#### TC-040 After downtime
- Requirement and criterion: FR-004; AC-004.4
- Given and steps: 4 PENDING orders, last start 1 hour ago. Start the application; also with a job that never ran
- Expected: The run starts at once; the 4 are PROCESSING; one run, not 12
- Would fail if: missed runs are repeated, or the first run waits

#### TC-041 A run fails in the middle
- Requirement and criterion: FR-004, NFR-009, SEC-005, BR-012; AC-004.5
- Given and steps: 2,500 PENDING orders. The first batch takes 1,250 ms by the test clock. The database refuses the audit entry of the newest order. Then remove the cause; the next run is due on another instance, 300 seconds later
- Expected: First: 2,000 PROCESSING, 500 PENDING, one `job_failed` with reason, the duration 1,250 ms and 2,000, no `job_finished`. Before any other request `pg_locks` shows no advisory lock in this database (at most 5 real seconds). The application still answers. Next: 500 moved
- Would fail if: the connection with the lock goes back to the pool

#### TC-042 Two instances are due together
- Requirement and criterion: NFR-004, BR-012, BR-003, NFR-007; AC-004.6
- Given and steps: a) 100 PENDING orders, interval 300, both instances due at 10:00:00. A holds the job lock; its first batch waits for a row of the test. B tries at 10:00:00. Then both clocks go on by 300 seconds while A is still held, and B tries again. Release, all within 5 real seconds. b) Two instances of the real program, each a process of its own, `JobIntervalSeconds` 1, both running. The test locks the table `audit_entries` (`LOCK TABLE`), then writes 100 PENDING orders. The next run waits for the table; release 4 real seconds after it is seen waiting
- Expected: a) B: `job_skipped` twice, both with the reason `another run works`, 0 moved. While A is held `pg_locks` shows exactly one advisory lock in this database, held by a connection of A. Until the release there is one `job_started` and one stored start; A also writes one `job_skipped` at 10:05:00. A: 100. Exactly 100 audit entries, one for each order. b) While the run waits, neither log gets a further `job_started`, and the other process writes at least 2 `job_skipped` with `another run works`. After the release 100 audit entries, one for each order
- Would fail if: no lock, or a lock only inside one process, also one that both instances share: the condition on the last start alone would stop B at 10:00:00, but not at 10:05:00

#### TC-043 A run takes longer than the interval
- Requirement and criterion: BR-012, FR-004, NFR-007; AC-004.9
- Given and steps: Interval 300, one instance. The run that starts at 10:00:00 is held by a row of the test, while the test clock goes on by 310 seconds; then released. Clock on to 10:10:00
- Expected: No second run while the first works, one `job_skipped` with the reason. `job_finished` shows a duration of 310 seconds. Starts at 10:00:00 and 10:10:00, none between
- Would fail if: the due run is queued and starts right after, the interval starts at the end of a run, or the duration is always 0

#### TC-044 Every setting: limits
- Requirement and criterion: BR-020, FR-004, BR-021, SEC-008, SEC-012, SEC-014, BR-010, BR-007; AC-004.8, AC-004.11, AC-001.23, AC-005.8, SEC-008 no. 3, SEC-012 no. 6, SEC-014 no. 8
- Given and steps: For each whole-number setting: lowest and highest allowed value, one below, one above, 1.5, -1, `abc`, empty, missing. `DefaultPageSize` 50 with `MaxPageSize` 20; `SessionIdleSeconds` 3,600 with `SessionMaxSeconds` 1,800. For a pair the partner is set too: `DefaultPageSize` 1 and 500 with `MaxPageSize` 500; `MaxPageSize` 1 and 500 with `DefaultPageSize` 1; `SessionIdleSeconds` 10 and 3,600 with `SessionMaxSeconds` 3,600; `SessionMaxSeconds` 60 and 28,800 with `SessionIdleSeconds` 60. The numbers are copied by hand from the table "Settings" of the requirements
- Expected: Allowed ones are accepted; empty and missing give the default; the others give a message with name and allowed values, all problems in one list. The two pairs name both settings. Equal values of a pair are accepted
- Would fail if: one setting is not checked

#### TC-045 A wrong setting stops the program
- Requirement and criterion: BR-020, FR-004; AC-004.8, AC-004.11, AC-001.23, AC-005.8, SEC-008 no. 3, SEC-012 no. 6, SEC-014 no. 8
- Given and steps: Start the real program once with one wrong value for each of `JobIntervalSeconds`, `MinimumOrderAgeSeconds`, `MaxOrderLines`, `RequestsPerMinute`, `SignInFailuresPerUserName`, and with the two wrong pairs. Also without `ConnectionStrings__Database`, and with an address where nothing listens
- Expected: Ends with code 1, no port open, no table created. The console names the setting and its allowed values; for the two cases of the database it gives the reason without the password
- Would fail if: the check is written but not called

#### TC-046 Short interval
- Requirement and criterion: FR-004; AC-004.12
- Given and steps: `JobIntervalSeconds` 5, age 0. Order placed 1 second after a run. Clock on by 4 seconds
- Expected: PROCESSING after this run
- Would fail if: the interval is fixed in the code

#### TC-047 An instance is killed during a run
- Requirement and criterion: FR-004, BR-012, NFR-004; AC-004.13
- Given and steps: Instance A as a process of its own, 1,500 orders. Its second batch waits for a row of the test. Kill the process within 5 real seconds and release. Wait until its connection is gone from `pg_stat_activity` and `pg_locks` shows no advisory lock (at most 10 real seconds). Then start instance B with a test clock at the stored start plus 300 seconds
- Expected: After the kill 1,000 PROCESSING, 500 PENDING. B moves 500. 1,500 audit entries, none twice
- Would fail if: a lock in a table that nobody clears

#### TC-048 Two instances, started 120 seconds apart
- Requirement and criterion: BR-012, NFR-004; AC-004.14
- Given and steps: Interval 300. B is started 120 seconds after A. Each instance has its own test clock. Both go on in steps of 1 second for 900 seconds, A first: when A has started a run, the test waits until it has ended and its connection is gone, then it moves the clock of B to the same second
- Expected: Exactly 4 starts: 0, 300, 600, 900 seconds. B: `job_skipped` with the reason `started already in this interval` at 300, 600 and 900
- Would fail if: each instance counts its own interval, or the last start is not part of the claim: B would start right after the run of A

#### TC-049 Log of a run
- Requirement and criterion: NFR-009, NFR-008; AC-004.15
- Given and steps: 3 PENDING orders, one run that takes 1,250 ms by the test clock; one run without orders that takes 340 ms
- Expected: `job_started` and `job_finished` with the same reference number, exactly this duration, 3; then 0 with another number. The 3 audit entries hold the first number
- Would fail if: a run without orders is silent

#### TC-050 The clock is set back
- Requirement and criterion: FR-004, BR-012; AC-004.2
- Given and steps: Interval 300, test clock that moves only the clock. Run at 10:00:00, clock back by 2 hours once during the run and once after it; also back by 100 seconds, once with a clock that shows more digits than the stored start. Then 299 and 300 seconds on the stopwatch
- Expected: The open run ends. No start at 299, a start at 300 seconds. The next one 300 later
- Would fail if: the due time is only a time of the clock: the job stands still for 2 hours

#### TC-051 The clock is set back, two instances
- Requirement and criterion: BR-012, NFR-004; AC-004.14
- Given and steps: Interval 300, 50 PENDING orders, two instances, each with its own test clock. A runs at 10:00:00. B is started after this run has ended, still at 10:00:00, so that it has read the stored start. Both clocks go back by 2 hours, then on to 300 and 600 seconds of the stopwatch; A goes first, B follows when the run of A has ended
- Expected: A starts at 300 and 600 seconds, B is skipped each time with `started already in this interval`. One start in each interval, each order moved once
- Would fail if: an instance trusts its own stopwatch without a look at the stored start

#### TC-052 Stored start in the future
- Requirement and criterion: FR-004, BR-012; AC-004.4
- Given and steps: Last start one day ahead. Start the application, go 299, then 300 seconds
- Expected: No run before, a run at 300 seconds
- Would fail if: the job waits one day

#### TC-053 Slow or failed start of a run
- Requirement and criterion: BR-012, FR-004, NFR-007, NFR-009, SEC-005; AC-004.6, AC-004.14, AC-004.5
- Given and steps: a) One instance, interval 300: each claim waits for the row of `job_state` that the test holds, the clock goes on by 100 ms, release; 5 runs. b) Interval 5, last start 0: A is due at 5, its connection is held; B starts at 5 and at 10; A gets its connection at 12. c) As b) with A alone. d) Interval 300, last start 10:00:00, one PENDING order. The application reaches the database through a small TCP relay of the test. The relay is closed at 10:05:00; after the entry it is opened. Clock to 10:05:59, 10:06:00, 10:11:00. e) The first look at the stored start fails right after the start of the application
- Expected: a) Starts at exactly 0, 300, 600, 900 and 1,200 seconds, no `job_skipped`. b) A is skipped with `started already in this interval`, no advisory lock is left, next start at 15. c) Stored start 12, no start before 17, a start at 17. d) One `job_failed` with a reason and the number 0; while the relay is closed a request gets 503, so the application lives. No start at 10:05:59, a start at 10:06:00 that moves the order, the next one at 10:11:00. e) One `job_failed`, no start in the first 59 seconds, a start after 60
- Would fail if: the start time is taken before the lock, the next due time is counted from the end of the claim, or a failed start ends the timer or the whole application

#### TC-054 Normal stop during a run
- Requirement and criterion: FR-004, NFR-003; AC-004.13
- Given and steps: 2,500 orders. The application is stopped while batch 2 waits for a row of the test; release after 1 real second. Start again with the clock 300 seconds after the start before
- Expected: The stop has not ended after this second. It ends within 20 seconds after the release; 2,000 PROCESSING, `job_failed` with "application stops" and 2,000; the next run moves 500
- Would fail if: the stop does not wait for the open batch, waits for the whole run, or cuts a batch in half

#### TC-055 More than one batch, and orders that arrive during the run
- Requirement and criterion: FR-004, BR-016; AC-004.1
- Given and steps: 1,000, then 1,001, then 2,500 PENDING orders, one run for each. In the last run the test holds the order number 1,500 in the order of time, so batch 2 waits; the clock goes on by 1 second, 3 new orders are placed, release
- Expected: One run moves all 1,000, all 1,001 and all 2,500, one audit entry each. The 3 new orders stay PENDING, the run ends
- Would fail if: only the first batch is taken, or the time limit is calculated again for each batch, so a run may never end

### Products

#### TC-056 Products for customer and Admin
- Requirement and criterion: FR-009; AC-009.1, AC-009.2
- Given and steps: 3 active, 1 deactivated
- Expected: Customer: exactly 3 with ID, name, price. Admin: 4, one with `isActive` false
- Would fail if: the filter is missing

#### TC-057 Pages of products
- Requirement and criterion: FR-009, BR-010; AC-009.3, AC-009.4
- Given and steps: 25 active products `Item 01` to `Item 25`, but the 20th and the 21st have the same name `Item 20`; 5 deactivated ones `Item 00a` to `Item 00e`. The index on name and ID is removed first, because it would give the right order by luck. Customer and Admin: both pages; customer: size 0 and 101, page 0, -1 and `abc`
- Expected: Customer: 20 and 5, total 25, sorted by name; of the two equal names the lower ID is the last of page 1. Admin: 20 and 10, total 30. 400 with the allowed values
- Would fail if: the page is taken first and the deactivated products are left out afterwards, the total counts them, or equal names jump between the pages

#### TC-058 Create a product
- Requirement and criterion: FR-010, BR-009; AC-010.1
- Given and steps: "Sample product" at 10.50; the same name again; prices 0.01 and 99,999.99; names with 1 and 100 characters. One more price sent as `12`, then changed to 10.5
- Expected: 201 each time, active, own ID. A customer finds each product with its name and price. The **text** of the answers holds `12.00` and `10.50`, compared as text and not as a number
- Would fail if: names must be unique, or a limit is off by one; the price is shown as 12 or 10.5

#### TC-059 Wrong price or name
- Requirement and criterion: FR-010, BR-009, SEC-004; AC-010.2, AC-010.4
- Given and steps: Price 0, -1, 10.555, 100,000 when creating and when changing; name empty, 101 characters, `a\u0000b`
- Expected: 400 with the rule. No product, no changed price, no audit entry
- Would fail if: 10.555 is rounded

#### TC-060 Unknown product
- Requirement and criterion: FR-010, FR-011; AC-010.5, AC-011.5
- Given and steps: Price, deactivate, reactivate for an unknown ID and for `abc`
- Expected: 404 `not_found`
- Would fail if: 200 for 0 changed rows

#### TC-061 Deactivate and reactivate, also twice
- Requirement and criterion: FR-011, FR-009; AC-011.1, AC-011.3, AC-011.4, AC-011.7
- Given and steps: Deactivate, list and order as customer, deactivate again, set a new price twice, reactivate, reactivate again, order
- Expected: Not in the list, 409 for the order; 200 for each repetition without a second audit entry; order with the new price 201
- Would fail if: a repetition is an error

#### TC-062 An order until DELIVERED as the customer sees it, with a deactivated product
- Requirement and criterion: BR-008, FR-011, FR-004; AC-011.2
- Given and steps: 10:00 the customer orders; its product is deactivated; job run at 10:01, ship at 10:02, deliver at 10:03. After each step the customer reads the order and the own list
- Expected: PENDING, PROCESSING, SHIPPED, DELIVERED in both. The time of creation never changes, the time of change is that of the step. The lines are unchanged with the name
- Would fail if: a deactivated product stops its order, or the customer sees an old status

#### TC-063 Two price changes at the same moment
- Requirement and criterion: BR-015, BR-016, NFR-007; AC-010.6
- Given and steps: Price 10.50. The test holds the row, 11.00 and 12.00 wait. Release
- Expected: Both 200. The price is that of the second. Two entries; the old price of the second is the new price of the first
- Would fail if: the old price is read before the product is locked by either of its two locks (section 4)

#### TC-064 Price and deactivation at the same moment
- Requirement and criterion: BR-015, FR-011, NFR-007; AC-010.7
- Given and steps: Active at 10.50. Row held, 12.00 and a deactivation wait. Both orders
- Expected: Deactivated and 12.00 each time
- Would fail if: the whole row is written back

#### TC-065 Sample products
- Requirement and criterion: FR-009, BR-017, BR-013; AC-009.1
- Given and steps: Empty database, start; deactivate one; start again. Second database: the test applies the migrations, then a trigger refuses the audit entry of the third sample product; start; remove the trigger; start
- Expected: 5 products in the chosen currency; still 5, the one still deactivated. Each first start leaves 5 `product_created` entries with the actor `system`. Second database: the failed start ends with code 1 and leaves no state row, no product and no entry; the next start makes all 5
- Would fail if: samples are created at each start; the setup is not one transaction, so a broken first start loses sample products for good

### Operations at the same moment, and failures in the middle

#### TC-066 Order and price change
- Requirement and criterion: BR-014, BR-019, FR-001, NFR-007; AC-001.14
- Given and steps: P1 10.50, P2 3.20. a) Order of 2 x P1 and 1 x P2. The test holds the account row of the customer, so the order has read both products and waits at the insert of the order, before any line. The changes of P1 to 12.00 and of P2 to 4.00 start and must both be seen waiting too. Release. b) The price change is stopped before its commit, the order waits
- Expected: a) 201 with 10.50, 3.20 and the total 24.20, then the prices are 12.00 and 4.00. b) 409 with 12.00, no order
- Would fail if: the product is read without any lock, or the locks are gone before the order is saved (section 4)

#### TC-067 Order and deactivation
- Requirement and criterion: BR-014, FR-011, NFR-007; AC-001.15, AC-011.6
- Given and steps: As before with a deactivation; then an order on a second instance after the confirmed deactivation
- Expected: a) Order saved and valid. b) 409 that names P1, nothing saved. Deactivation 200 both times. Second instance: 409
- Would fail if: a cached product

#### TC-068 Two orders with the products in opposite order
- Requirement and criterion: BR-018, FR-001, NFR-007; AC-001.16
- Given and steps: P1 has the smaller ID. Both are written directly, P2 first, then `ANALYZE products`. The test holds P1. Order B with the lines P2, P1 waits. A second connection asks for P2 with `FOR UPDATE NOWAIT` and gives it back at once. Order A with the lines P1, P2 waits too. Release
- Expected: P2 is free while B waits for P1. Then both orders 201 with two lines each
- Would fail if: locks are taken in the order of the request or of the table: P2 is then not free

#### TC-069 Deadlock again and again
- Requirement and criterion: BR-018, BR-004, NFR-007; AC-001.20
- Given and steps: PostgreSQL itself reports a deadlock inside the transaction, so that it is really broken, a) at each attempt to save an order; only at the first three attempts b) to save an order, c) to lock its products, d) to cancel, e) to change a price, f) to save a batch of the job, at the insert of its audit entries
- Expected: a) Exactly 4 attempts, 503 `try_again` with `Retry-After: 1`, no order. b) and c) 201, one order. d) 200, CANCELLED, one audit entry. e) 200, one audit entry. f) Every order is moved once and has exactly one audit entry
- Would fail if: endless repetition, half an order stays, or only the order is repeated

#### TC-070 A lock that is not free
- Requirement and criterion: BR-018; AC-001.20
- Given and steps: The test holds the product row. Order; cancel with a held order row. The connection string of the setting has no options. This case waits 5 real seconds. Then an interceptor ends the statement of an order with the failure that Npgsql gives after the time of a command
- Expected: 503 `try_again` after 5 to 7 seconds, nothing saved. `SHOW lock_timeout` on a connection of the application gives `5s`. The last one: 503 `try_again`, nothing saved
- Would fail if: the request waits until the client gives up

#### TC-071 Failure while an order is saved
- Requirement and criterion: BR-004, BR-016, SEC-005; AC-001.4, SEC-005 no. 1
- Given and steps: The database refuses the second line of an order with an unexpected error
- Expected: 500 with a reference number. No order, no line, the key is free: the same request then gives 201
- Would fail if: order and lines are two transactions

#### TC-072 Audit entry fails for a change
- Requirement and criterion: BR-016, SEC-006, FR-011, FR-003, FR-006; SEC-006 no. 8
- Given and steps: The table refuses entries. Price change, create, deactivate, reactivate, cancel, ship, deliver, one job run
- Expected: 500 each time and nothing changed; the run moves 0 and logs `job_failed`. After the cause is gone everything works
- Would fail if: the entry is written after the commit

#### TC-073 Audit entry fails for sign-up and sign-in
- Requirement and criterion: BR-016, SEC-006, SEC-010, SEC-001; SEC-006 no. 11
- Given and steps: The table refuses entries. One sign-up, and 5 sign-ins with the right password of an existing account, one after the other. Remove the cause; one more sign-in at once
- Expected: 500 six times. No account, no session. Then 200 and not 429: none of the 5 counted as a failure
- Would fail if: a session exists although the caller got an error

#### TC-074 Audit entry fails for a refusal
- Requirement and criterion: BR-016, SEC-006, SEC-002, SEC-003, SEC-008, SEC-014; SEC-006 no. 12
- Given and steps: `RequestsPerMinute` 10. The table refuses entries. A customer calls an Admin function, reads and cancels the order of another customer, and sends requests until the limit and one more. 5 sign-ins with a wrong password, then the right one 1 second later
- Expected: 403; 404 twice, the order is unchanged; 429 for the request above the limit. 401 five times, then 429: they count although no entry was written. The 403, both 404, the first 429 of the request limit and each 401 leave `audit_entry_not_written` in the system log; the sign-in that gets 429 needs no entry of its own. None becomes 500
- Would fail if: the refusal becomes 500 or is let through, or failed sign-ins without an entry are not counted, so passwords can be guessed without a limit

### Quality

#### TC-075 Speed of the four operations
- Requirement and criterion: NFR-001
- Given and steps: Load program of `SOFTWARE_DESIGN.md`, "How speed is measured": 100,000 orders, 20 callers, 2 minutes, `RequestsPerMinute` 10,000
- Expected: 95 of 100 within 300 ms for create, read, list and cancel, each on its own: the times are sorted, and the one at place ceil(0.95 x n) counts; n is at least 100. No unexpected answer. The list of a customer and the list of the Admin with and without a filter are also shown each on its own, and one above 300 ms is reported. Release build. Computer, versions, n and the plans of the queries are saved
- Would fail if: one average hides a slow operation, or the program always reports a success

#### TC-076 10,000 orders in one run
- Requirement and criterion: NFR-002
- Given and steps: 100,000 orders and 10,000 PENDING ones, one run
- Expected: 10,000 moved within 60 seconds by `job_finished`
- Would fail if: one transaction for each order

#### TC-077 Restart
- Requirement and criterion: NFR-003
- Given and steps: Order placed in the real program, kill the program, start it again, sign in, read
- Expected: The same order with lines and prices
- Would fail if: the answer comes before the commit

#### TC-078 Reference number and fields of the log
- Requirement and criterion: NFR-008, SEC-005, SEC-006; SEC-005 no. 3, SEC-006 no. 10
- Given and steps: Price change; one answer each with 400, 401, 403, 404, 409, 413, 415, 429, 500 and 503; a request that sends its own `X-Reference-Number`
- Expected: Each answer has a new number of 32 characters, never the one that was sent. In each refusal the header and the body hold the same number, and the system log has an entry with this number and this status. The log entries of the request have time in UTC, level, event and this number; the audit entry has the same. Every line in the files, those of ASP.NET Core and EF Core too, has the four fields
- Would fail if: the number of the caller is used, or one kind of refusal leaves the pipeline without a number or without an entry

#### TC-079 The system log cannot be written
- Requirement and criterion: NFR-008
- Given and steps: `LogFolder` is a file and not a folder. Start, order, job run
- Expected: Everything works. The console shows the failure without the content of an entry
- Would fail if: the start or a request fails

#### TC-080 Old log files
- Requirement and criterion: NFR-010
- Given and steps: `LogRetentionDays` 10, not the default. Files whose **name** has a time 11 and 9 days ago, and 40 files of the 40 intervals before the start; audit entry 400 days old. Start. Then an older file is added and the next file begins. Serilog uses its own clock, so this case starts the application with files of one minute instead of one hour and waits for the next one, at most 65 real seconds
- Expected: The file of 11 days is gone at the start, the one of 9 days and all 40 stay, also after the next file began. The added one is gone with the next file. The audit entry stays
- Would fail if: files are removed only at the start, always after 30 days, or by number: Serilog keeps only 31 files if nobody changes this, and that is 31 hours

#### TC-081 The containers work together
- Requirement and criterion: NFR-008, NFR-011, NFR-009
- Given and steps: Group "Container": Compose with its own project name, port and invented values, empty volumes. First start with the files as delivered and only the three required values: place an order, place another one filled with spaces to 262,144 bytes, read the log file from the volume. Then `docker compose down` and `up` without `--volumes`, with `JobIntervalSeconds` 5 in `.env`; wait at most 15 real seconds. Once without `DB_PASSWORD` and once with an empty one
- Expected: The application runs as a user that is not root and has started without a second try. Its file system is read-only, which a real attempt to write shows too, and it has no capabilities. 201 twice. **The log file is in the volume**, its name ends with date and hour, and it holds `system_started` with 300 and 0 and no password. After the second start: 5 in `system_started`, both orders are still there and PROCESSING, `job_finished` is written. Only `app` has a port, and only on 127.0.0.1; `db` has none, and `test-db` does not run. With the profile `tests` its port is only on 127.0.0.1, too. `order_app` works and is no administrator (`rolsuper`, `rolcreatedb`, `rolcreaterole`, `rolreplication`, `rolbypassrls` are false) and owns only its own database, `postgres` is refused over the network. Without the value Compose stops and names it
- Would fail if: the log folder belongs to root, so the log is missing and nobody sees it; the data are not on the volume; or a setting in `.env` never reaches the application

### Sign-in and sessions

#### TC-087 Sign in
- Requirement and criterion: SEC-001; SEC-001 no. 1, SEC-001 no. 2
- Given and steps: Customer with the right and with a wrong password; use the token
- Expected: 200 with token, `endsAt` 60 minutes later and `idleSeconds` 300; 401 `sign_in_failed` without a token; the function answers 200
- Would fail if: a token is returned in every case

#### TC-088 Every function without a valid token
- Requirement and criterion: SEC-001, SEC-016; SEC-001 no. 3
- Given and steps: All functions except the two open ones and an unknown address, with: no token; text; and tokens made from the one of an **open** session that differ in exactly one point: first letter of the signature, another key, algorithm `none`, algorithm HS384, the second name of HS256 (`http://www.w3.org/2001/04/xmldsig-more#hmac-sha256`) with a right signature, other issuer, other audience, end 1 hour ago, unknown session number, the number of an open session that belongs to somebody else. The unchanged token before and after
- Expected: 401 `not_signed_in` each time, the same text, no reason. Nothing changes. The unchanged token works both times
- Would fail if: one of the checks is switched off: a forged token that is wrong in two points would hide it. Only the second name of HS256 shows that the list of allowed algorithms is missing

#### TC-089 The signing key is replaced
- Requirement and criterion: SEC-001, SEC-012; SEC-001 no. 3
- Given and steps: Sign in, stop, replace only the key as the guide says, start, old token, new sign-in
- Expected: 401, then 200. Orders and currency are unchanged
- Would fail if: the key is made again at each start

#### TC-125 Old token at the sign-in
- Requirement and criterion: SEC-001, SEC-012; SEC-001 no. 1
- Given and steps: First a normal function with the token of an ended session. Then sign-in and sign-up with this token in the header
- Expected: 401; then 200 and 201
- Would fail if: an old token in the header stops a new sign-in

#### TC-090 Customer calls Admin functions
- Requirement and criterion: SEC-002, SEC-006, FR-010, FR-011, FR-003; SEC-002 no. 1, SEC-002 no. 2, SEC-002 no. 3
- Given and steps: Ship and deliver, create a product, price, deactivate, reactivate; then read the own order
- Expected: 403 `not_allowed` each time, nothing changed, one `access_refused` entry each. The own order is still readable
- Would fail if: the check is only in one function

#### TC-091 Admin places or cancels an order
- Requirement and criterion: SEC-002, FR-001, FR-006, SEC-003; SEC-002 no. 4
- Given and steps: Both functions with the token of the Admin
- Expected: 403, no order, order unchanged. Two `access_refused` entries with the account ID of the Admin
- Would fail if: an Admin may do everything

#### TC-092 Closed by default
- Requirement and criterion: SEC-002, SEC-001, SEC-006; SEC-002 no. 3
- Given and steps: Go through all functions of the program. Add a function without a rule in the test. Unknown addresses `/x` and `/x.json`
- Expected: Each has a named permission or is one of the two open ones. The added one: the check reports it, and it answers 401 without and 403 with a session. Unknown: 401, 404. No function shows, changes or deletes audit entries. The one catch-all function has the rule "signed in", no other one has it. `DELETE` on an existing order: 401 without a session, 404 `not_found` with one, the order is unchanged
- Would fail if: a new function is open

#### TC-093 Order of somebody else
- Requirement and criterion: SEC-003, SEC-006, FR-006, FR-002; SEC-003 no. 1, SEC-006 no. 7
- Given and steps: Customer A has one PENDING and one PROCESSING order. Customer B reads and cancels both, then an ID that does not exist
- Expected: 404 six times with exactly the same body except the reference number. Both orders are unchanged, and PostgreSQL shows no transaction that touched them (`xmax`), not even one that was rolled back. 4 `access_refused` entries with order and account, none for the unknown ID
- Would fail if: 403 shows that the order exists

#### TC-094 Own orders in the list
- Requirement and criterion: SEC-003, FR-005; SEC-003 no. 2, SEC-003 no. 3, SEC-003 no. 5
- Given and steps: A: 3 orders, B: 2. Lists of A and Admin. Then A: 1 PENDING, 2 SHIPPED, B: 2 PENDING; A filters PENDING
- Expected: 3, 5; 1 with total 1
- Would fail if: the total counts the orders of others

### Limits and protection

#### TC-095 Requests that are too large
- Requirement and criterion: SEC-004; SEC-004 no. 1
- Given and steps: A valid order filled with spaces to 262,144 and 262,145 bytes. 300 KB to every function, GET, cancel, deactivate and reactivate too, once with and once without a named length
- Expected: 201 for 262,144. 413 `request_too_large` for all others; orders, products and accounts unchanged
- Would fail if: the web server checks only while somebody reads, and nobody reads

#### TC-096 Too large requests are counted
- Requirement and criterion: SEC-008, SEC-014, SEC-004; SEC-014 no. 9
- Given and steps: 119 normal requests and 1 with 300 KB in one minute, then one more. 10 sign-ups from one source, 3 with 300 KB, then one more
- Expected: The last one gets 429 each time, no account
- Would fail if: the size is checked before the count

#### TC-097 Unexpected failure
- Requirement and criterion: SEC-005, BR-016; SEC-005 no. 1, SEC-005 no. 2
- Given and steps: A statement fails with a text that holds an invented mark. Then a normal request
- Expected: 500 `unexpected_failure` with the reference number, without the mark, type or stack. The system log has the same number and the type of the failure. Next request 200
- Would fail if: the developer page is shown

#### TC-098 The database is away
- Requirement and criterion: SEC-005, SEC-012, BR-018, SEC-008; SEC-005 no. 2
- Given and steps: `RequestsPerMinute` 2, an open session, the database behind the TCP relay of TC-053. One after the other: 3 requests with the relay closed; relay open; 3 with another failure of the session check; 3 normal ones with the same token, all in one minute
- Expected: 503 `database_not_available` three times, 500 three times, never 401. Then 200, 200, 429: the failed ones were not counted
- Would fail if: a failed check signs everybody out, lets everybody in, or uses up the minute

#### TC-099 Audit entries of successful actions
- Requirement and criterion: SEC-006, BR-016, SEC-010, SEC-001; SEC-006 no. 1, SEC-006 no. 2, SEC-006 no. 3, SEC-006 no. 4, SEC-006 no. 5
- Given and steps: Ship; deliver; job run with 3 orders; cancel; price 10.50 to 12.00; create, deactivate, reactivate; sign-up and sign-in
- Expected: One entry each with time, kind, reference number, account and the named fields: old and new status (PROCESSING and SHIPPED, SHIPPED and DELIVERED, PENDING and PROCESSING, PENDING and CANCELLED), both prices. The 3 of the job have the actor `job` and no account. Each entry about an order holds its order ID, each entry about a product its product ID
- Would fail if: the old value is missing, or a delivery leaves no entry

#### TC-100 Audit entry of a refused sign-in
- Requirement and criterion: SEC-006, SEC-017; SEC-006 no. 6
- Given and steps: Wrong password for a known name, and an unknown name
- Expected: One `sign_in_refused` each. Name and password are in no column. The entry of the known name holds its account ID; the other one has none and the actor `unknown`
- Would fail if: the typed name is kept "for analysis"

#### TC-101 Request limit
- Requirement and criterion: SEC-008, SEC-006; SEC-008 no. 1, SEC-008 no. 2, SEC-008 no. 4, SEC-006 no. 13
- Given and steps: A customer with two open sessions sends all requests with both in turn, some refused with 400 and 403: 1 at 10:00:20, 119 at 10:00:50, an order with each session at 10:01:00; another customer at 10:01:00; 120 at 10:01:20 and one more; 1 at 10:02:50, 119 at 10:03:40, one more at 10:03:45. Own start, clock that moves alone: 120 requests, only the clock goes back by 100 seconds, one request 59 and one 60 seconds later by the stopwatch. Own start: 200 requests in one minute
- Expected: At 10:01:00 429 with `Retry-After: 20` for both sessions, no order; 200 for the other customer. 120 accepted, then 429 with 60. 120 accepted, then 429 with 5. One `request_limit_reached` with the account ID for each of these three minutes. Clock set back: 429 with 1 second, then 200. 200 requests: 80 times 429 and one entry
- Would fail if: fixed minutes of the clock, a sliding minute, a count for each session, or only successful requests count

#### TC-102 Ended sessions never count
- Requirement and criterion: SEC-008, SEC-012; SEC-008 no. 1
- Given and steps: a) Request with an ended session at 10:00:00, sign in again, first accepted one at 10:00:30, 120 in total, then 121. b) 120 accepted requests, between them 50 with an ended session of the same account, one after the other. c) Limit 2: two requests are held in the session check, a third comes; the clock goes on by 5 seconds before the release; then a fourth
- Expected: a) 121 is refused until 10:01:30. b) All 120 accepted. c) 429 with 1 second and no audit entry; after the release both 200; the fourth 429 with 55 seconds
- Would fail if: an ended session starts the minute or uses up a place

### Accounts

#### TC-103 Sign up
- Requirement and criterion: SEC-010; SEC-010 no. 1, SEC-010 no. 2
- Given and steps: Free name, password of 12 characters; sign in; the same name again
- Expected: 201, role Customer in the database, 200; 409 `user_name_taken`
- Would fail if: the second one replaces the account

#### TC-104 Two sign-ups with one name
- Requirement and criterion: SEC-010, SEC-015, BR-017, NFR-007; SEC-010 no. 3
- Given and steps: `sample.user` and `Sample.User`; the first is held before its commit, the second waits; release
- Expected: 201 and 409. One account
- Would fail if: check first, then insert

#### TC-105 Length of the password
- Requirement and criterion: SEC-011, SEC-010; SEC-011 no. 1
- Given and steps: 11, 12, 128 and 129 characters. The one with 128 also tries to sign in with another last character
- Expected: 400 with the rule, 201, 201, 400. Two accounts, and both can sign in. The last try: 401
- Would fail if: a long password is cut off; a long password is cut

#### TC-106 Stored passwords
- Requirement and criterion: SEC-011; SEC-011 no. 2
- Given and steps: Two accounts with the same password, read the table. Write directly: for the first account a session made 8:00:01 hours ago and one made 7:59:59 hours ago, for the second one a session made 8:00:01 hours ago. Sign in with the first account and read the table of the sessions
- Expected: Values differ. Each names Argon2id, version 19, 19 MiB, 2 rounds, 1 lane and 16 bytes of salt. The password is not in the table. The session is stored as the SHA-256 of its number, not as the number in the token. Only the session of 8:00:01 hours of the first account is gone
- Would fail if: no salt, or a fast hash, or old sessions of an account stay for ever

#### TC-107 End without a request
- Requirement and criterion: SEC-012; SEC-012 no. 1, SEC-012 no. 2, SEC-012 no. 5
- Given and steps: Request; 4:59 later; again 4:59 later; then 5:01 later. With `SessionIdleSeconds` 10: 9 and then 11 seconds. Separate session: 4:59 after the last request one that is refused for its content, and 4:59 later a valid one
- Expected: 200, 200, 200, 401. 200, 401. 400, 200: the refused one also keeps the session open
- Would fail if: the time starts at the sign-in only

#### TC-108 End after 60 minutes
- Requirement and criterion: SEC-012; SEC-012 no. 3
- Given and steps: Sign in at 10:00:00, one request every minute until 10:59:00, then 10:59:59 and 11:00:01
- Expected: All 200, the last one 401
- Would fail if: each request makes the session longer for ever

#### TC-109 A request refused by the limit does not extend
- Requirement and criterion: SEC-012, SEC-008; SEC-012 no. 4
- Given and steps: Minute from 10:00:20, request 120 at 10:01:00, request 121 at 10:01:10, next at 10:06:05
- Expected: 200, 429, 401
- Would fail if: the session is extended before the limit is checked

#### TC-110 Sessions, restart and a second instance
- Requirement and criterion: SEC-012; SEC-012 no. 7, SEC-012 no. 8
- Given and steps: a) Open session: restart, and the next request on another instance. b) Last request 60 seconds ago, restart with 30. c) Ended 10:05, restart 10:07 with 3,600, request 10:08. d) Last request 10:00, restart 10:02 with 3,600, request 10:08. e) Sign-in 10:00:00, a request every 4 minutes until 10:56:00 and one at 10:59:00, restart 11:01:00 with `SessionMaxSeconds` 28,800, request 11:02:00. f) Sign-in 10:00:00, a request every 4 minutes and the last one at 10:39:00, restart 10:40:00 with `SessionMaxSeconds` 1,800, request 10:41:00. g) Sign-in 10:00:00, a request every 4 minutes and the last one at 10:58:00, restart 10:59:00 with 28,800, requests 11:00:00 and 11:02:00. h) Sign-in 10:00:00, restart 10:00:10 with 60 seconds, second restart 10:01:40 with 3,600, request at once
- Expected: a) 200. b) 401. c) 401. d) 200. e) 401. f) 401. g) 200 and 200. h) 401
- Would fail if: longer times revive an ended session; the end is fixed at the sign-in or in the token, so a changed longest time does not count for an open session

#### TC-111 Several sessions, and two requests of one session
- Requirement and criterion: SEC-012, NFR-007; SEC-012 no. 1
- Given and steps: Sign in twice with one account. Only the **first** session sends a request every 4 minutes, three times; then one request with the second. Then two requests of the first session, 4 seconds apart; the older one is saved last
- Expected: 200 three times; 401. The stored time of the first session stays the later one
- Would fail if: the later time is overwritten, or a sign-in ends the first session

#### TC-112 Order of an ended session
- Requirement and criterion: SEC-012, FR-004; SEC-012 no. 9
- Given and steps: Place an order, let the session end, job run
- Expected: PROCESSING
- Would fail if: the job looks for an open session

#### TC-113 First Admin
- Requirement and criterion: SEC-013; SEC-013 no. 1, SEC-013 no. 2, SEC-013 no. 5, SEC-013 no. 6
- Given and steps: Start without the secret, and once with an empty one; start with a password of 12 characters; sign in as `admin`; start with another password
- Expected: Runs, `no_admin` in the log, no Admin; one Admin, 200, entry `admin_created`; the old password still works and the new one does not
- Would fail if: the password is set again at each start

#### TC-114 The name `admin`
- Requirement and criterion: SEC-013, SEC-016, SEC-010; SEC-013 no. 3
- Given and steps: Sign up as `admin`, `Admin`, `ADMIN`, without and with an Admin
- Expected: 409 like a taken name, no account
- Would fail if: it is refused only if the Admin exists

#### TC-115 Two instances start with an empty database
- Requirement and criterion: SEC-013, BR-017, NFR-007; SEC-013 no. 4
- Given and steps: The test holds the setup lock, starts both, waits until both wait, releases
- Expected: Both run. One Admin, 5 sample products, one state row, one set of audit entries. The entries hold 5 `product_created`
- Would fail if: check, then insert

#### TC-116 Secret that does not fit
- Requirement and criterion: SEC-013, SEC-011, SEC-017, BR-020; SEC-013 no. 7
- Given and steps: 11 and 129 characters, without and with an existing Admin
- Expected: Ends with code 1. The message names `AdminPassword` and the rule, never the value. No Admin is created, an existing one is unchanged
- Would fail if: the value is printed

### Sign-in limits and names

#### TC-117 Limit for a user name
- Requirement and criterion: SEC-014, SEC-015; SEC-014 no. 1, SEC-014 no. 2, SEC-014 no. 3, SEC-014 no. 5
- Given and steps: 5 wrong passwords, 3 from source A and 2 from source B. Right password half a second, 1 second and 30 seconds after the last checked one. Use an open session meanwhile. The same with an unknown name, 7 attempts
- Expected: 5 times 401; 429 with 30 and then with 29 seconds to wait; 200; the open session works. The unknown name gets the same 401 and 429
- Would fail if: the account is locked, unknown names are not counted, or name and source are counted only together

#### TC-118 Success, and the limit for a source
- Requirement and criterion: SEC-014; SEC-014 no. 4, SEC-014 no. 6, SEC-014 no. 7
- Given and steps: a) 4 failures, success, 4 failures, right password. b) 19 failures with different names, success, 1 failure, all from source A, each with another address in `X-Forwarded-For`. Then the right password of any name from A, from source B, and from A again 14:59 and 15:00 minutes after the last failure. c) Different names: 1 failure at 10:00:00, 18 at 10:14:00, 1 at 10:14:59; right password at 10:15:00, 10:29:58 and 10:29:59. d) Different names: 1 failure at 10:00:00, 18 at 10:14:00, 1 at 10:15:01, 1 at 10:15:02; right password at 10:15:03
- Expected: a) Signed in, because the count began again. b) 429 for A, 200 for B; 429 with 1 second; 200. 20 `sign_in_refused` and one `sign_in_limit_began`. c) 429 with 899 seconds, 429 with 1 second, 200. d) All 21 failures 401, then 429 with 899 seconds
- Would fail if: a success also clears the source, the header is trusted, all callers share one count, the 15 minutes are a fixed or a sliding window, or failures never grow old

#### TC-119 Sign-ups from one source
- Requirement and criterion: SEC-014, SEC-010; SEC-014 no. 9
- Given and steps: a) 10 sign-ups from source A, 3 of them refused (taken, short, not readable), each with another address in `X-Forwarded-For`; then a valid one from A and one from B; 15 minutes after the first one again from A. b) Own start, free names: 1 at 10:00:00, 8 at 10:14:00, 2 at 10:15:01, 1 at 10:15:02
- Expected: a) 7 accounts, 429 without an account, 201 for B, then 201. b) 201 eleven times, then 429
- Would fail if: only successful ones count, the header is trusted, or the 15 minutes are a fixed window

#### TC-120 What counts as a failure
- Requirement and criterion: SEC-014, SEC-015, SEC-006, NFR-007; SEC-006 no. 9, SEC-014 no. 1
- Given and steps: a) 20 sign-ins, one after the other, with the TCP relay of TC-053 closed; open it; the right password. b) 5 failures as `sample.user`, `Sample.User`, `SAMPLE.USER`. For c), d) and f) the test holds the table `accounts` (`LOCK TABLE`, released within 5 real seconds), so each allowed attempt waits while it reads the account. c) 21 right sign-ins of different names from one source. d) 30 wrong passwords for one name; 30 seconds later 10 more in the same way. e) After a limit began 10 more attempts. f) 5 wrong passwords wait, the caller breaks all 5 connections, release; wait for 5 `sign_in_refused`; the right password 1 and 30 seconds later
- Expected: a) 503, then 200. b) Attempt 6: 429. c) Exactly 20 are seen waiting, one gets 429 with 1 second; after the release 20 times 200, then 200 for this one too; no limit began. d) Exactly 5 wait and 25 get 429, then 5 times 401; later 1 waits and 9 get 429, then one 401. e) Exactly 5 `sign_in_refused` and one `sign_in_limit_began`. f) 429 with 29 seconds, 200
- Would fail if: the count is raised after the check, so many guesses at once pass; or a caller who breaks off is not counted

#### TC-121 User names
- Requirement and criterion: SEC-015, SEC-010; SEC-015 no. 1, SEC-015 no. 2
- Given and steps: 2, 3, 50, 51 characters; with a space; `sample.üser`; `a.b-c_9`; `Sample.User` when `sample.user` exists. Sign in as `SAMPLE.USER`. Sign up as `other.user` followed by a line end
- Expected: 400, 201, 201, 400, 400, 400, 201, 409; 200. The name with the line end: 400
- Would fail if: the names are compared with capital letters; the end of a text and the end of a line are mixed up

#### TC-122 Same answer for unknown name and wrong password
- Requirement and criterion: SEC-015; SEC-015 no. 3
- Given and steps: Both cases, 7 times each with different names
- Expected: Status, body and headers are equal except `Date` and the reference number. The middle time of the unknown name is at least half of the other one
- Would fail if: no hash is calculated for an unknown name

#### TC-123 The role never comes from the caller
- Requirement and criterion: SEC-016, SEC-002; SEC-016 no. 1, SEC-016 no. 2, SEC-016 no. 3
- Given and steps: Field `role` in an order and in a sign-up; header `X-Role`; token with a changed role; token with a **right** signature and an added claim `role` Admin on an Admin function
- Expected: 400, 400 without an account; header without effect; 401; 403. The stored role stays Customer
- Would fail if: the role is read from the token

#### TC-124 Nothing sensitive in both logs
- Requirement and criterion: SEC-017, SEC-006; SEC-017 no. 1
- Given and steps: Sign-up, sign-in, wrong password, order, unexpected failure, wrong secret setting, each with a unique invented mark. Search all log files, the console and the audit table. Marks also in a request key, a product name and a query value, each once in a request that fails unexpectedly. The requests come from the address 192.0.2.77
- Expected: No password, token, typed name, secret, mark of a request or 192.0.2.77 is found. The search finds a control mark that the test itself wrote
- Would fail if: bodies or addresses are logged; or the search looks in the wrong folder

#### TC-126 Nothing sensitive in the log of the database
- Requirement and criterion: SEC-017; SEC-017 no. 1
- Given and steps: Group "Container". Cause a taken user name and a refused row in the database of Compose, read its log
- Expected: Both errors are there, without the name and without the hash
- Would fail if: PostgreSQL writes the values of the row

#### TC-127 No secrets in the repository
- Requirement and criterion: SEC-007; SEC-007 no. 1
- Given and steps: Group "Container". gitleaks over a fresh full clone of the repository, all commits and all tracked files; once over a copy in which an invented key, put together from two parts, is added in one commit and removed in the next
- Expected: Nothing found apart from the three invented markers that `.gitleaksignore` names, and the number of scanned commits is above 0; the invented key is found
- Would fail if: the scan looks at nothing, or only at the last commit

#### TC-128 The limit for a user name goes on, and ends by itself
- Requirement and criterion: SEC-014; SEC-014 no. 1, SEC-014 no. 2
- Given and steps: a) 5 wrong passwords. 30 seconds after the last one a wrong password, 1 second later the right one, 30 seconds after the last checked one the right one, 1 second later a wrong one, 1 second later the right one. b) 5 wrong passwords, then nothing for 15 minutes and 1 second, then two wrong passwords 1 second apart. c) 4 failures at 10:00:00, the fifth at 10:14:59, 1 second later the right password. d) 1 failure at 10:00:00, 3 at 10:14:00, 1 at 10:15:01, 1 at 10:15:02, the right password at 10:15:03. e) 5 wrong passwords until 10:00:00, one more at 10:10:00 and at 10:15:30, the right password at 10:15:31. f) 5 wrong passwords, only the clock goes back by 100 seconds, the right password 29 and 30 seconds later by the stopwatch
- Expected: a) 401 (checked); 429 with 29 seconds; 200; 401; 200. b) 401 and 401: both are checked. c) 429. d) 6 times 401, then 429 with 29 seconds. e) 401 and 401 (checked), then 429: no 15 minutes without a failure have passed; the audit log holds 7 `sign_in_refused` and one `sign_in_limit_began`. f) 429 with 1 second, 200
- Would fail if: the count is cleared after the first wait, so 5 new guesses are free every 30 seconds; failures never grow old; or only the failures of the last 15 minutes are counted, so the limit ends while somebody goes on guessing; a success does not end the limit; the 15 minutes are a fixed window; or the limit uses the clock instead of the stopwatch

#### TC-129 SQL inside a value is only text
- Requirement and criterion: SEC-004, FR-010, FR-008, FR-005, SEC-015; SEC-004 no. 2
- Given and steps: Product name `x'); DROP TABLE orders; --`; request key `' OR '1'='1`, sent by two customers, then again by the first one; filter `status=PENDING' OR '1'='1`; user name `a' OR '1'='1` at sign-up; the same name and `sample.user' --` at sign-in, both with the **right** password of the existing `sample.user`; password `' OR '1'='1` for an account that exists
- Expected: 201, and the name is read back letter by letter; 201 and 201 with two own orders, then 200 with the first one; 400; 400; 401 `sign_in_failed` twice, no token and no session; 401. All tables exist, number of orders and products as expected. No value of a caller stands in the text of any statement, also not the harmless name `harmless.name`
- Would fail if: a value is put into the text of a statement: also at the sign-in, where the rule for user names alone would stop these quotes

#### TC-130 Changed settings are really used
- Requirement and criterion: BR-021, BR-010, SEC-012, SEC-014
- Given and steps: One start each. a) `DefaultPageSize` 3, `MaxPageSize` 4, 5 products and 5 orders: list without a size, with 4, with 5. b) `SessionIdleSeconds` 60, `SessionMaxSeconds` 120: a request every 30 seconds until 1:59 and one at 2:01 after the sign-in. c) `SignInFailuresPerUserName` 2: 2 wrong passwords, then the right one 1 second later. d) `SignInFailuresPerSource` 3: 3 failures with different names, then a right password of another name. e) `SignUpsPerSource` 2: 3 sign-ups
- Expected: a) 3 entries, 4 entries, 400 that names 4; for products and for orders. b) 200 each time, then 401. c) 401, 401, 429. d) 401 three times, 429. e) 201, 201, 429
- Would fail if: the setting is read and checked, but the code works with a fixed number

#### TC-131 The commit gets no answer
- Requirement and criterion: FR-008, BR-018, FR-004, NFR-003; AC-008.1
- Given and steps: The application reaches the database through the TCP relay. An interceptor tells the relay that a commit comes. a) Order with K1: the relay hands the commit on, waits for the answer of the database, throws it away and closes the connection. The same request with K1 again. b) The same with an order without a key, sent once. c) Order with K2: the relay closes before it hands the commit on. The same request with K2 again. d) Job, 2,500 PENDING orders: as a) at the commit of batch 2; the next run 300 seconds later. e) An interceptor ends the commit of an order with the failure that Npgsql gives after the time of a command
- Expected: a) 503 `database_not_available`, and the order is saved; then 200 with this order, one order. b) 503, exactly one order: the application does not repeat it by itself. c) 503, nothing saved; then 201, one order. d) One `job_failed`; 2,000 PROCESSING, 500 PENDING; no advisory lock is left; the next run moves 500. 2,500 audit entries, none twice. e) 503 `database_not_available`, never `try_again`
- Would fail if: the application repeats an operation after a lost connection, so one request makes two orders; or the same key gives a second order

#### TC-132 Description of the interface in Development
- Requirement and criterion: NFR-012, SEC-001; SEC-001 no. 4
- Given and steps: Environment Development. a) Read `/openapi/v1.json` and open `/swagger/index.html`. b) The same with `MaxOrderLines` 3, `MaxLineQuantity` 7, `DefaultPageSize` 4, `MaxPageSize` 9. c) Call all 12 functions, with success and with refusals, and compare each answer with the description. d) Call each function without a token, and the Admin functions as a customer; an order with a wrong kind of body without a token
- Expected: a) Exactly the 12 functions, each with role, status and codes as in a fixed table; `Location` only at the 201 of an order; the bearer scheme at all except sign-up and sign-in; each function has a description; the page has three groups and answers 200. b) The rules of the fields show these numbers, and the fixed ones for price, names and password. c) Status, code, kind of content, fields and types fit. d) 401 each time, 403 for the customer; 401 and not 415
- Would fail if: a function or a code is missing, a number is written by hand and not taken from the settings, or Development opens a function

#### TC-133 No description outside Development
- Requirement and criterion: NFR-012, SEC-001; SEC-001 no. 5
- Given and steps: a) Environments Production, Staging and `Develop`: 7 addresses below `/swagger` and `/openapi`, without and with a session. b) The real program without the name of an environment. c) In TC-081: the delivered container, then the same with `ASPNETCORE_ENVIRONMENT=Development`
- Expected: a) and b) 401 without a session, 404 `not_found` with one, as for every unknown address. c) The same, then 200
- Would fail if: the page is registered everywhere, or the program starts in Development if nothing is set

#### TC-134 Limit for successful sign-ins
- Requirement and criterion: SEC-014, SEC-006; SEC-014 no. 10, SEC-014 no. 11, SEC-014 no. 12
- Given and steps: a) 10 right sign-ins, 1 second apart, with capital and small letters and from two sources; then the right password from both, and a wrong one; an open session; another name. b) 10 right sign-ins at once one after the other; again 14:59 and 15:00 minutes later. c) 1 right sign-in at 10:00:00; at 10:14:00 8 right, 4 wrong, 1 right; at 10:15:01 4 wrong, 1 right; the right password at 10:15:02. d) `SignInsPerUserName` 3: 10 right sign-ins at the same moment, held at the table `accounts`. e) `SignInsPerUserName` 1: one attempt without a database, one whose session cannot be saved, then two right ones
- Expected: a) 200 ten times; 429 with 891 seconds three times; the session works; 200 for the other name. No `sign_in_refused`, one `sign_in_limit_began`, 11 sessions. b) 429 with 1 second, then 200. c) All checked; then 429 with 838 seconds. d) Exactly 3 get 200 and 7 get 429; 3 sessions. e) 503, 500, 200, 429
- Would fail if: successes are not counted, wrong passwords count as well, refused attempts make the limit longer, the 15 minutes are a fixed window, or many sign-ins at once pass

### Checked by a person

#### TC-082 Start with the guide alone
- Requirement and criterion: NFR-011
- Given and steps: See section 6
- Expected: See section 6
- Would fail if: a step is missing in the guide

#### TC-083 Record of AI use
- Requirement and criterion: FR-007; AC-007.1
- Given and steps: See section 6
- Expected: See section 6
- Would fail if: something is invented or left out

#### TC-084 Content of the submission repository
- Requirement and criterion: NFR-006
- Given and steps: See section 6
- Expected: See section 6
- Would fail if: an internal file or a wrong author is in the history

#### TC-085 Every criterion has a passed test, and the race tests can fail
- Requirement and criterion: NFR-005, NFR-007
- Given and steps: See section 6
- Expected: See section 6
- Would fail if: a criterion is only mentioned and not tested

### Tests without a case number

They were added while the code was written and reviewed. None of them replaces a case above.

| Test | What it proves |
|---|---|
| `ModuleRulesTests` | The borders between the modules, in the compiled code and in the source files. Samples show that forbidden uses are found |
| `PasswordHasherTests` | A hash made by another Argon2id program is accepted, so memory and rounds are really those in its text |
| `MemoryTests` | The limiter for the sign-in keeps little in memory, removes names and addresses after 15 minutes, and keeps its limit when a check is slow |
| `RequestLimiterTests` | A late check of a session belongs to the minute in which the request came in |
| `DatabaseFailuresTests` | Each failure of the database has one meaning for the caller |
| `ConnectionStringsTests` | At most 80 connections for requests, if the setting names no other number |
| `StartFailuresTests`, `An_unexpected_failure_names_its_place_and_no_secret` | A failed start shows where it happened, and no secret |
| `An_order_holds_the_rows_of_its_products_themselves`, `A_price_change_reads_the_old_price_under_the_row_lock_itself`, `A_new_order_waits_behind_a_price_change_that_waits_for_an_older_order` | Each of the two locks of a product works alone (section 4) |
| `Two_orders_of_one_product_do_not_wait_for_each_other` | Orders share the locks of their products |
| `The_tables_refuse_what_must_never_exist` | The rules of the tables, by direct SQL |
| `The_audit_entry_names_the_target_however_the_address_is_written`, `Only_the_exact_form_of_an_ID_finds_the_order` | Other ways to write an address or an ID |
| `All_addresses_of_one_IPv6_network_are_one_source` | Nobody gets round the limit for a source with many addresses |
| `A_sign_in_outside_the_rules_of_the_sign_up_is_a_failed_one` | Such a sign-in counts as a failure and is no wrong input |
| `A_caller_who_breaks_off_while_sending_is_no_failure`, `A_caller_who_leaves_before_or_during_the_answer_has_one_entry` | A caller who leaves is no failure of the system, and has exactly one entry in the log |
| `The_job_is_told_at_once_although_a_caller_still_sends` | An open request does not hold up the stop of the job |
| `The_test_clock_fires_its_timers_by_the_stopwatch` | The test clock itself |

## 4. Invariants and races

Each row names a protection that is taken out on purpose, and the case that must then fail. This is done in a separate copy, never in the product, and never saved. **Independent check**:
once more by somebody who did not write the code, before the delivery; for BR-003, BR-012, BR-014 and BR-019 NFR-007 asks for it, for the others the possible damage is the reason.
**Implementation**: once, when the case is built. A case that stays green without its protection is a defect of the test and is corrected first. The last column
gets the result.

| Invariant | Interleaving or situation | Case that must fail | Protection that is taken out | By | Proof that it can fail |
|---|---|---|---|---|---|
| NFR-007, BR-003 | The cancellation changed the row, the job waits | TC-034 | `status = 'PENDING'` in the batch of the job | independent check | failed as required, 01/01/2027 |
| NFR-007, BR-003 | The job changed the row, the cancellation waits | TC-034 | `status = 'PENDING'` in the cancellation | independent check | failed as required, 01/01/2027 |
| NFR-007, BR-003 | Two requests set SHIPPED | TC-029 | The expected status in the update | independent check | failed as required, 01/01/2027 |
| BR-003 | The job moves the order between the update and the second reading | TC-030 | The repetition in `ChangeStatus` | implementation | failed as required, 01/01/2027, seen by the author |
| NFR-007, BR-012 | The second instance tries while the first works, one interval later | TC-042, TC-043 | The job lock | independent check | failed as required, 01/01/2027 |
| NFR-007, BR-012 | The same, and the lock exists only inside the process | TC-042 a) and b) | The job lock, replaced by a lock of the program | independent check | failed as required, 01/01/2027 |
| NFR-007, BR-012 | The second instance tries right after a short run of the first | TC-048, TC-051 | The condition on the last start in the claim | independent check | failed as required, 01/01/2027 |
| BR-012 | The clock is set back | TC-050, TC-052 | The known start in the claim | implementation | failed as required, 01/01/2027, seen by the author |
| BR-012 | The run fails | TC-041 | `Pooling=false` of the job connection | implementation | failed as required, 01/01/2027, seen by the author |
| BR-012 | The process dies | TC-047 | The advisory lock, replaced by a mark in a table that the run clears at its end | implementation | failed as required, 01/01/2027, seen by the author |
| FR-004, NFR-009 | No database when the job is due | TC-053 d) | The catching of a failure in `JobTimer` | implementation | failed as required, 01/01/2027, seen by the author |
| FR-004 | The connection is slow | TC-053 c) | Start time taken after the lock: it is taken before the connection is opened | implementation | failed as required, 01/01/2027, seen by the author |
| FR-004 | The first look at the stored start fails | TC-053 e) | The catching of this failure in `JobTimer` | implementation | failed as required, 01/01/2027, seen by the author |
| FR-004 | The claim is slow | TC-053 a) | Next due time from the stored start: it is counted from the end of the claim | implementation | failed as required, 01/01/2027, seen by the author |
| FR-004 | New orders arrive during a run | TC-055 | The time limit that is fixed at the start | implementation | failed as required, 01/01/2027, seen by the author |
| FR-004 | The application stops during a batch | TC-054 | The waiting for the open batch | implementation | failed as required, 01/01/2027, seen by the author |
| NFR-007, BR-014 | The order has read the prices, a change or a deactivation comes before its lines are saved | TC-066 a), TC-067 a) | `FOR SHARE` and the queue lock, both together: each of them alone is enough for these two cases; then the locks without an open transaction | independent check | failed as required, 01/01/2027 |
| NFR-007, BR-014 | The same, and the other side does not use the queue lock | `An_order_holds_the_rows_of_its_products_themselves` | `FOR SHARE` alone | independent check | failed as required, 01/01/2027 |
| BR-018 | New orders arrive while a price change waits for an older order | `A_new_order_waits_behind_a_price_change_that_waits_for_an_older_order` | The queue lock alone | implementation | failed as required, 01/01/2027, seen by the author |
| NFR-007, BR-019 | The price changed before the order got its lock | TC-066 b), TC-004 | The comparison of the prices | independent check | failed as required, 01/01/2027 |
| BR-015 | Price and price | TC-063 | `FOR UPDATE` and the queue lock, both together | implementation | failed as required, 01/01/2027, seen by the author |
| BR-015 | The same, and the other side does not use the queue lock | `A_price_change_reads_the_old_price_under_the_row_lock_itself` | `FOR UPDATE` alone | implementation | failed as required, 01/01/2027, seen by the author |
| BR-015 | Price and deactivation | TC-064 | `FOR UPDATE`, the queue lock and the writing of one column, all together: each of them alone is enough | implementation | failed as required, 01/01/2027, seen by the author |
| BR-016 | The entry fails after the change | TC-041, TC-072, TC-073 | The common transaction of change and entry | implementation | failed as required, 01/01/2027, seen by the author |
| BR-017 | Two inserts of one name; of one key | TC-104, TC-018 | The unique rule | implementation | failed as required, 01/01/2027, seen by the author |
| BR-017 | Two first starts | TC-115 | The setup lock | implementation | failed as required, 01/01/2027, seen by the author |
| BR-017 | The first start breaks off | TC-065 | The transaction of the setup | implementation | failed as required, 01/01/2027, seen by the author |
| BR-018 | Two orders with the same products in opposite order | TC-068 | The sorting before the lock | implementation | failed as required, 01/01/2027, seen by the author |
| BR-018 | Deadlock | TC-069 | The repetition | implementation | failed as required, 01/01/2027, seen by the author |
| BR-018 | Deadlock, and the transaction is broken | TC-069 c), d) | A new transaction for each attempt: all attempts use the same one | implementation | failed as required, 01/01/2027, seen by the author |
| NFR-001 | Two orders of one product at the same moment | `Two_orders_of_one_product_do_not_wait_for_each_other` | The shared form of each of the two locks: it is exclusive | implementation | failed as required, 01/01/2027, seen by the author |
| BR-018 | Lock not free | TC-070 | `lock_timeout` | implementation | failed as required, 01/01/2027, seen by the author |
| FR-008 | Price change or deactivation between two equal requests | TC-019 | The second look-up of the key | implementation | failed as required, 01/01/2027, seen by the author |
| FR-008, FR-004 | The connection breaks during the commit | TC-131 | Repetition only after a deadlock: it also repeats after a lost connection | implementation | failed as required, 01/01/2027, seen by the author |
| FR-008 | Two requests with one key and other lines at the same moment | TC-018 | The comparison after the unique rule was hit | implementation | failed as required, 01/01/2027, seen by the author |
| SEC-001 | Forged token | TC-088, TC-123 | Each check of the token, one after the other: signature, issuer, audience, end, list of algorithms | independent check | failed as required, 01/01/2027; the list of algorithms only after the case was made stricter, seen by the author |
| SEC-002 | A customer calls an Admin function; a function without a rule | TC-090, TC-092 | The permission; the fallback rule | independent check | failed as required, 01/01/2027 |
| SEC-003 | Order of somebody else | TC-093, TC-094 | The owner in the reading, the cancellation, the list and the total | independent check | failed as required, 01/01/2027; the owner in the cancellation only after the case was made stricter, seen by the author |
| SEC-004 | SQL signs in a value; large body | TC-129, TC-095 | The parameter in the sign-in query; the reading of the body | independent check | failed as required, 01/01/2027; the parameter only after the case was made stricter, seen by the author |
| SEC-008 | Limit for each account | TC-101 | The account as the key of the count: it is the session | implementation | failed as required, 01/01/2027, seen by the author |
| SEC-008 | Places that are given back | TC-102, TC-098 | `GiveBack` | implementation | failed as required, 01/01/2027, seen by the author |
| SEC-011 | A weaker hash with the same label | `PasswordHasherTests` | The memory of 19 MiB: only 8 KiB are used | implementation | failed as required, 01/01/2027, seen by the author |
| SEC-012 | Two restarts with other times | TC-110 h) | The saving of the new times at a start | implementation | failed as required, 01/01/2027, seen by the author |
| SEC-011 | Same password twice | TC-106 | A fixed salt | implementation | failed as required, 01/01/2027, seen by the author |
| SEC-012 | No request; longest time; restart with longer times | TC-107, TC-108, TC-110 | One condition of the session after the other; the deletion at the start | independent check | failed as required, 01/01/2027 |
| SEC-012 | The older request is saved last | TC-111 | `GREATEST` in the statement | implementation | failed as required, 01/01/2027, seen by the author |
| SEC-012 | The session cannot be checked | TC-098 | "Failed check" answered with 401 or let through | independent check | failed as required, 01/01/2027 |
| SEC-014 | Many attempts at the same moment | TC-120 | The places for running checks, for the name and for the source | independent check | failed as required, 01/01/2027 |
| SEC-014 | Failures spread over more than 15 minutes | TC-118, TC-119, TC-128 | The 15 minutes since the last one: they are a fixed window | implementation | failed as required, 01/01/2027, seen by the author |
| SEC-014 | Another address in the header | TC-118, TC-119 | The address of the connection: the header `X-Forwarded-For` is trusted | implementation | failed as required, 01/01/2027, seen by the author |
| SEC-014 | One name from two sources | TC-117 | The name alone as the key: the source is part of it | implementation | failed as required, 01/01/2027, seen by the author |
| SEC-014 | Many successful sign-ins, one after the other and at the same moment | TC-134 | The count of the successes; then the places for running checks | implementation | failed as required, 01/01/2027, seen by the author |
| NFR-012 | The program runs in Production | TC-133 | The condition on Development | implementation | failed as required, 01/01/2027, seen by the author |
| SEC-015 | Unknown name | TC-122 | The dummy hash | implementation | failed as required, 01/01/2027, seen by the author |
| SEC-017 | A request fails unexpectedly | TC-097, TC-124 | The text of the failure in the answer; the body in the log | independent check | failed as required, 01/01/2027 |

**Scenarios of the design.** All 30 from `SOFTWARE_DESIGN.md`, table of the test scenarios, are taken over, in the order of that table: TC-019, TC-053, TC-053, TC-095, TC-096, TC-030,
TC-102, TC-102, TC-050, TC-051, TC-098, TC-041, TC-070, TC-041, TC-052, TC-054, TC-115, TC-110, TC-110, TC-111, TC-125, TC-120, TC-120, TC-120, TC-092, the technical check
of the modules, TC-024 with TC-023, TC-021, TC-013, TC-002 and TC-092, TC-126, TC-079, TC-089.

**Wrong programs that this plan must catch**

| Wrong program | Caught by |
|---|---|
| The timer and the limits use the clock of the computer directly; everything works as long as nobody changes it | TC-050 for the timer, TC-101 and TC-128 for the limits |
| The job lock works, but the last start is not stored: two instances with short runs start twice in one interval | TC-048 |
| The status is checked, then written in a second statement; each single test is green | TC-034, TC-029 |
| Too large requests are refused correctly, but before they are counted | TC-096 |
| The container runs and answers, but its log folder belongs to root, so the log is missing | TC-081 |
| The list hides the orders of others, but its total number counts them | TC-094 |
| The limit for a user name is cleared after the first wait of 30 seconds | TC-128 |
| The settings are read and checked at the start, but the code works with fixed numbers | TC-130, TC-007, TC-080 |
| A value of the caller is put into the text of an SQL statement | TC-129 |
| The product is locked and read, but the lock is gone before the order is saved | TC-066, TC-067 |
| The list takes a page first and filters it afterwards; with few rows nobody sees it | TC-023, TC-057 |
| Only the first line of an order is compared with its price | TC-004 |
| The database is away for a moment when the job is due, and the whole application ends | TC-053 |
| Old log files are removed by their number and not by their age: 31 hours instead of 30 days | TC-080 |

## 5. Security topics

| Security topic | Test cases or reason |
|---|---|
| Correct and wrong password | TC-087, TC-122 |
| Duplicate user name | TC-103, TC-104, TC-121 |
| Password salt | TC-106 |
| Login attempts | TC-117, TC-118, TC-120, TC-128; successful ones TC-134 |
| Missing, malformed, expired and revoked token | TC-088, TC-089, TC-107 |
| Token signature | TC-088, TC-123 |
| Idle expiry | TC-107 |
| Idle extension by real activity only | TC-107, TC-109, TC-111. The system has no request of its own that could extend a session |
| Absolute expiry | TC-108 |
| Logout and revocation | TC-089: replacing the key ends every token. A sign out does not exist, because no approved requirement has one |
| Refresh rotation and reuse | not applicable, because there is no refresh token: the approved values of the login say "No renewal without a new sign-in" |
| Concurrent refresh | not applicable, because there is no refresh token. Two requests of one session at the same moment: TC-111 |
| Role without permission | TC-090, TC-091, TC-092 |
| Description of the interface | TC-132, TC-133 |
| Data of another user | TC-093, TC-094 |
| Manipulated identifiers | TC-021, TC-093 |
| Privilege escalation | TC-090, TC-114, TC-123 |
| Role change and permission removal | TC-123: a role never changes (SEC-016), and only the stored one counts |
| Security input validation | TC-002, TC-013, TC-095, TC-105, TC-121, TC-129 |
| Sensitive data in answers and logs | TC-097, TC-100, TC-106, TC-124, TC-126 |

## 6. Manual checklist

| ID | Check | Why not automated | When, who | Result |
|---|---|---|---|---|
| TC-082 | New folder with a new name, made with `git -c core.autocrlf=true clone`; `docker volume ls` shows no volume of this name; images built with `--no-cache --pull`. Then with `README.md` only: start, sign in as Admin and as a customer, place an order, see it in PROCESSING, `down`, `up`, read it again, run all tests: 0 failed, 0 skipped, and the number that the guide names. The requests are tried in PowerShell and in bash. The guide names: the three values to fill in; another port if 8080 is taken; that `down --volumes` deletes the data; that `DB_PASSWORD` counts only for a new volume; the two log settings for an own PostgreSQL; the end of a session after 5 minutes; what a caller does after a 503 whose result is not known (same request key, or look first); that there is no recovery and no change of a password and no MFA; the functions beyond the assignment as additions, and those that are not finished | Only a person notices an unclear step | Before the delivery, project owner | open |
| TC-083 | `AI_USAGE.md` names the tools and for each phase the use, the issues, their correction and the verification. Each statement is compared with the record | Only a person can judge if it is true | Before the delivery, project owner | open |
| TC-084 | `git ls-files` and a search through the whole history: only the kinds of files that NFR-006 allows. No local paths, no user names of a computer, no private or internal names. `git log --all --format="%an <%ae> %cn <%ce>"` shows one author | The list decides what may be published, and the project owner answers for it | Before **each** push, together with TC-127 in the submission repository, and again before the delivery, project owner | open |
| TC-085 | Section 3 and `TEST_RESULTS.md` together show a passed test for each criterion, and section 4 has a result in each row | A program compares IDs. A person checks that it is complete | Before the delivery, project owner | open |

## 7. Not tested, and why

| Not tested | Why |
|---|---|
| SEC-009: recovery, change of password, MFA | Excluded by the approved requirements. TC-082 checks that the guide names it |
| Encryption on the way, a server in front, use of forwarded addresses behind it | Not built; the local setup is reachable only from the own computer. That such a header is ignored is in TC-118 and TC-119 |
| Backup and restore | Not built; before real use it must be tried |
| A clock that is set forward | Accepted limit of the design: a run can then start early after a restart or on another instance |
| An order that was placed before the clock was set back | Accepted limit of the design: it waits until the clock has reached its time |
| Several instances and the limits for requests and sign-ins | Accepted in A-014: each instance counts alone |
| Removal of network addresses and typed names from memory (A-012), seen from outside | No answer, table or log shows this memory. A unit test looks into it instead. The rule itself belongs to the PDPA compliance review before real use |
| More than 100,000 orders, more than 20 callers | No number in the requirements |
| If a change was saved, when its commit got no answer | The caller gets 503 and cannot know it. TC-131 tests the order and the job. What the caller does after other operations is in `SOFTWARE_DESIGN.md`, "Transactions and concurrency", and has no case of its own |
| At most 4 password hashes at once | Not visible from outside, no requirement. Checked when the code is reviewed |
| A request that the web server cannot read as HTTP, such as U+0000 in a header | The server answers by itself, before the application. Such an answer has no reference number and not the common form; nothing is saved |
| A price written as 10.500, a name of spaces only, lower-case status, an empty `status=` | The approved sources do not say what happens. The behaviour is described after the implementation; nothing is promised |

**Weakest spots of this plan**
1. TC-122 compares times. It uses the middle of 7 attempts and a wide limit, so it finds a missing hash, but not a small difference.
2. TC-048 and the other cases with the timer are only as good as the test clock. This clock is checked first, with a timer of its own.
3. TC-080 depends on the clock of Serilog, which the test cannot move. It shows the removal with the next file, not after real 24 hours.
4. TC-075 is measured on a computer that also does other work. A result close to 300 ms must be repeated and not rounded.
