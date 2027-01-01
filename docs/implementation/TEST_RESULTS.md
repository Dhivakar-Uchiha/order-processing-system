# Test results

What was run on 01/01/2027 and what came out. The cases and their expected values are defined in [TEST_PLAN.md](../testing/TEST_PLAN.md), the results stand here.

- **Code**: commit `1931e0d`. Later commits change only documents and the example settings.
- **Computer**: Windows 11, 8 processors, 32 GB memory, .NET 10.0.16, Docker Desktop, PostgreSQL 18.7. Other systems were not tried.

## Summary

| Check | Result |
|---|---|
| Build | 0 warnings, 0 errors. `dotnet format` finds nothing |
| Unit tests | 35 of 35 passed |
| Integration tests, real PostgreSQL | 192 of 192 passed, 2 min 7 s |
| Container tests | 5 of 5 passed, 2 min 17 s |
| Skipped tests | 0 |
| Complete workflow in the browser | passed, see [below](#the-workflow-in-the-browser) |
| Speed | TC-075 and TC-076 passed |
| Secret scan of the whole history (gitleaks 8.30.1) | no finding |
| Known vulnerabilities in packages | none |
| Manual cases TC-082 to TC-085 | **open**, they belong to the project owner |

## Coverage

| | Planned | Passed | Open |
|---|---|---|---|
| Automatic cases | 129 | 129 | 0 |
| Manual cases | 4 | 0 | 4 |
| Acceptance criteria in scope | 171 | 170 by automatic cases | 1: AC-007.1, the record of AI use, is a manual case (TC-083) |

SEC-009 (recovery and change of a password, MFA) is excluded by the approved requirements and has no case.
One case can have several tests, and some tests check more than the plan asks for. That is why there are 232 tests for 127 cases; the other two automatic cases are the speed program.

Code coverage in percent was not measured.

## Speed

100,000 stored orders, 19 customers and 1 Admin at the same time, 20 s to warm up, 120 s measured. PostgreSQL in a container with 512 MB, with safe writing to disk (`fsync` on). Limit: 300 ms for 95 of 100 requests.

| Operation | Requests | 50 of 100 | 95 of 100 | 99 of 100 | Longest |
|---|---|---|---|---|---|
| Place an order | 13,391 | 49.0 ms | **77.0 ms** | 103.9 ms | 236.9 ms |
| Read an order | 13,392 | 26.6 ms | **43.7 ms** | 60.5 ms | 149.2 ms |
| List of a customer | 13,385 | 26.7 ms | **43.9 ms** | 59.7 ms | 204.0 ms |
| Cancel an order | 13,392 | 57.9 ms | **90.4 ms** | 116.6 ms | 241.4 ms |
| List of the Admin | 1,427 | 43.5 ms | **62.0 ms** | 78.3 ms | 207.0 ms |
| List of the Admin with a filter | 1,427 | 36.5 ms | **61.9 ms** | 77.2 ms | 196.9 ms |

Unexpected answers: 0. The background job did not run during these 120 seconds.

**Background job**: 10,000 orders beside 100,000 others in one run: 3.38 s. Limit: 60 s.

**The same on a busy computer.** A run directly before it was disturbed by an update of Windows (processor 90 % busy before the start). The limits were kept as well: 95 of 100 requests within 199.8 ms for the slowest operation, and 4.38 s for the job.

How to read these numbers:

- Callers, application and database shared one computer, and a browser was open. The table is one run, not an average of several.
- They show that the limits are kept on this computer. They are no promise for another one.
- The index `ix_products_name_id` was not used, because the trial had only few products.

## Operations at the same moment

Each race is forced with a real lock in the database, so it does not depend on luck.

| Situation | Case | Result |
|---|---|---|
| Cancellation against the job, in both orders | TC-034 | One wins, the other is refused. Never both |
| Two instances start the job together | TC-042, TC-043 | One run |
| A price changes, or a product is deactivated, while an order is placed | TC-066, TC-067 | The order has the price that was shown, or it is refused |
| A lock is not released | TC-070 | 503 `try_again` after 5 to 7 seconds |
| The answer to a commit is lost | TC-131 | 503, and the repetition with the same key gives the first order |

## Can the tests fail?

A test that cannot fail proves nothing. So each protection that the test plan names in section 4 was taken out, one after the other, in a separate copy, and the named case was run.

| Who took the protections out | Which | Result |
|---|---|---|
| An AI agent that had not written the code | The 16 rows that the plan marks as "independent check" | Every case failed for the right reason, except in three places |
| The author (AI) | The other 31 rows | Every case failed for the right reason |

In the three places a second protection stood behind the first one, so the case stayed green. The cases were made stricter and then failed as well:

| Protection | What the case checks now |
|---|---|
| Owner in the cancellation update (TC-093) | PostgreSQL shows that no transaction has touched the order, not even one that was rolled back |
| SQL parameter at sign-in (TC-129) | No value of a caller stands in the text of any statement |
| List of allowed token algorithms (TC-088) | A token with a right signature, but with the second name of the algorithm, is refused |

## The workflow in the browser

A program used the Swagger page in Microsoft Edge like a person, without a visible window, and looked into the database after the steps. It is no check by a person.

| Start | Environment | Result |
|---|---|---|
| Docker, from a fresh clone | Development | 30 of 30 scenarios passed |
| `dotnet run` | Development | 29 of 29 passed |
| Visual Studio 2026, started with Ctrl+F5 | Development | 29 of 29 passed |
| Docker, and `dotnet run` | Production | The Swagger page is absent, the functions work: 16 of 16 checks passed each |

The scenario that only ran with Docker waits until a session ends after 5 minutes without a request.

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
| Container: user, file system, ports (TC-126) | as designed |
| Review of the code by two AI agents that had not written it | nothing critical or high; 3 medium and 2 low findings, all corrected and tested |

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
