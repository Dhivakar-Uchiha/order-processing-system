# Test results

What was run on 01/01/2027 and what came out. The cases and their expected values are defined in [TEST_PLAN.md](../testing/TEST_PLAN.md), the results stand here.

- **Code**: commit `3c3c092`, all tests in a fresh clone. The speed was measured at `e5cdc80`; since then only markers in two tests and the rule for an unusual pool setting have changed. Later commits change only documents.
- **Computer**: Windows 11, 8 processors, 32 GB memory, .NET 10.0.16, Docker Desktop, PostgreSQL 18.7. Other systems were not tried.

## Summary

| Check | Result |
|---|---|
| Build | 0 warnings, 0 errors. `dotnet format` finds nothing |
| Unit tests | 91 of 91 passed |
| Integration tests, real PostgreSQL | 208 of 208 passed, 2 min 34 s |
| Container tests | 5 of 5 passed, 1 min 8 s |
| Skipped tests | 0 |
| Complete workflow in the browser | passed, see [below](#the-workflow-in-the-browser) |
| Speed | TC-075 and TC-076 passed |
| Secret scan of the whole history (gitleaks 8.30.1) | no real secret. Three invented markers in one commit are named as exceptions in `.gitleaksignore`; a key that is planted for the test is found |
| Known vulnerabilities in packages | none |
| API by hand, by the project owner in Swagger | 7 of 15 prepared scenarios tried, all passed, on commit `4b6d18e`. 8 were not run to the end |
| Manual cases TC-082 to TC-085 | **open**, they belong to the project owner |

## Coverage

| | Planned | Passed | Open |
|---|---|---|---|
| Automatic cases | 129 | 129 | 0 |
| Manual cases | 4 | 0 | 4 |
| Acceptance criteria in scope | 171 | 170 by automatic cases | 1: AC-007.1, the record of AI use, is a manual case (TC-083) |

SEC-009 (recovery and change of a password, MFA) is excluded by the approved requirements and has no case.
One case can have several tests, and some tests check more than the plan asks for. That is why there are 304 tests for 127 cases; the other two automatic cases are the speed program.

Code coverage in percent was not measured.

## Speed

100,000 stored orders, 19 customers and 1 Admin at the same time, 20 s to warm up, 120 s measured. PostgreSQL in a container with 512 MB, with safe writing to disk (`fsync` on). Limit: 300 ms for 95 of 100 requests.

| Operation | Requests | 50 of 100 | 95 of 100 (p95) | 99 of 100 | Longest |
|---|---|---|---|---|---|
| Place an order | 11,308 | 57.4 ms | **112.7 ms** | 167.8 ms | 745.3 ms |
| Read an order | 11,308 | 28.9 ms | **58.3 ms** | 91.7 ms | 546.2 ms |
| List of a customer | 11,308 | 28.8 ms | **59.4 ms** | 96.1 ms | 498.4 ms |
| Cancel an order | 11,309 | 62.0 ms | **121.5 ms** | 194.1 ms | 723.7 ms |
| List of the Admin | 1,294 | 45.2 ms | **78.0 ms** | 117.1 ms | 401.6 ms |
| List of the Admin with a filter | 1,293 | 38.8 ms | **75.3 ms** | 109.3 ms | 508.9 ms |

Unexpected answers: 0. The background job did not run during these 120 seconds.

**Background job**: 10,000 orders beside 100,000 others in one run: 4.95 s. Limit: 60 s.

How to read these numbers:

- Callers, application and database shared one computer, whose processor was 11 to 64 % busy before the start. The application ran as a Release build, not in its container. The table is one run, not an average of several; an earlier run of the version
  before the last corrections gave 90.4 ms for the slowest operation, and another one on a busy computer 199.8 ms.
- Most of the time of a sign-in is the password hash on purpose: one took 29 to 49 ms (the middle of 20, three times). Sign-ins are not in the table.
- They show that the limits are kept on this computer. They are no promise for another one.
- The index `ix_products_name_id` was not used, because the trial had only few products.

## Operations at the same moment

Each race is forced with a real lock in the database, so it does not depend on luck.

| Situation | Case | Result |
|---|---|---|
| Cancellation against the job, in both orders | TC-034 | One wins, the other is refused. Never both |
| Two instances start the job together | TC-042, TC-043 | One run |
| A price changes, or a product is deactivated, while an order is placed | TC-066, TC-067 | The order has the price that was shown, or it is refused |
| A price change waits while new orders keep coming | `A_new_order_waits_behind_a_price_change_that_waits_for_an_older_order` | The change has its turn, and the new order waits behind it |
| A lock is not released | TC-070 | 503 `try_again` after 5 to 7 seconds |
| The answer to a commit is lost | TC-131 | 503, and the repetition with the same key gives the first order |

## Can the tests fail?

A test that cannot fail proves nothing. So each protection that the test plan names in section 4 was taken out, one after the other, in a separate copy, and the named case was run.

| Who took the protections out | Which | Result |
|---|---|---|
| An AI agent that had not written the code | The rows that the plan marks as "independent check" | Every case failed for the right reason, except in three places |
| The author (AI) | The other rows | Every case failed for the right reason |

The rows that the last corrections touch were proved again with the new code: the locks of products (for orders again by an agent that had not written the code), deadlock, job timer, sessions and password hash. The others were proved on the version before.

In the three places a second protection stood behind the first one, so the case stayed green. The cases were made stricter and then failed as well:

| Protection | What the case checks now |
|---|---|
| Owner in the cancellation update (TC-093) | PostgreSQL shows that no transaction has touched the order, not even one that was rolled back |
| SQL parameter at sign-in (TC-129) | No value of a caller stands in the text of any statement |
| List of allowed token algorithms (TC-088) | A token with a right signature, but with the second name of the algorithm, is refused |

**A second search for blind tests** before the delivery: a new AI agent put 14 mistakes of its own into copies. 3 were noticed by the named case and 1 by the container test (TC-081). The other 10 stayed unseen, although the program was right in each of these places. The tests were
made stricter, and each mistake was then noticed:

| Mistake | Noticed now by |
|---|---|
| A repetition after a deadlock inside the same, broken transaction | TC-069 |
| A much weaker password hash with the same label | `PasswordHasherTests` |
| The timer of the job ends if its first look at the database fails | TC-053 e) |
| New session times are not saved at a restart | TC-110 h) |
| Times with more digits than the database stores; a wait that is rounded down | TC-014, TC-050; TC-117 |
| A failed run reports the duration 0 | TC-041, TC-049 |
| Products with equal names are not sorted by their ID | TC-057 |
| The minute of the request limit starts too late | TC-102 |
| Orders of one product wait for each other | `Two_orders_of_one_product_do_not_wait_for_each_other` |

## The workflow in the browser

A program used the Swagger page in Microsoft Edge like a person, without a visible window, and looked into the database after the steps. It is no check by a person.

| Start | Environment | Version | Result |
|---|---|---|---|
| Docker, from a fresh clone | Development | `31ee477` | 29 of 29 scenarios passed |
| `dotnet run` | Development | `31ee477` | 29 of 29 passed |
| Docker, and `dotnet run` | Production | `31ee477` | The Swagger page is absent, the functions work: 16 of 16 checks passed each |
| Visual Studio 2026, started with Ctrl+F5 | Development | `1931e0d`, before the last corrections | 29 of 29 passed |
| Docker: a session ends after 5 minutes without a request | Development | `1931e0d` | passed. TC-107 checks the same automatically with a test clock |

## Security checks

| Check | Result |
|---|---|
| Every function with a missing, forged, expired or changed token (TC-088) | 401 |
| Customer on functions of the Admin, and on orders of others (TC-090, TC-093, TC-094) | 403, or 404 as for an unknown order |
| A new function without a named permission (TC-092) | closed |
| SQL in input (TC-129), too large bodies (TC-095) | no effect, 413 |
| Guessing of passwords, also with many requests at once (TC-120) | limited |
| Repeated successful sign-ins of one user name, also at once (TC-134) | limited; nobody can use up the limit of somebody else |
| Swagger page outside Development, also in the delivered container (TC-133) | absent, answered like an unknown address |
| Secrets, names and bodies in the logs and answers (TC-097, TC-124) | not found |
| Container: user, read-only file system, capabilities, ports (TC-081) | as designed |
| Review of the code by two AI agents that had not written it | nothing critical or high; 3 medium and 2 low findings, all corrected and tested |
| Two complete reviews of the repository and one more of all source files before the delivery, by AI | no critical or high finding in the program; the confirmed ones are corrected, the most important stand in [AI_USAGE.md](../../AI_USAGE.md) |

**Not checked**: a penetration test by people, a scan of the base images, and the compliance with the PDPA. The compliance review is needed before real personal data are used.

## Still open

| Case | What the project owner checks |
|---|---|
| TC-082 | A person who does not know the project starts it with the README alone |
| TC-083 | Each statement in [AI_USAGE.md](../../AI_USAGE.md) is true |
| TC-084 | The repository and its history hold only what NFR-006 allows |
| TC-085 | The list of criteria and results is complete |

## Repeat it

The commands are in the [README](../../README.md#tests). The speed program writes its report to `artifacts/load`.
