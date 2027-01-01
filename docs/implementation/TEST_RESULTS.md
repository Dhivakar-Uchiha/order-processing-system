# Test results

What was run on 01/01/2027 and what came out. The cases and their expected values are defined in [TEST_PLAN.md](../testing/TEST_PLAN.md), which stays as it was approved; the results stand here.

- **Code**: commit `cb9705c`. The speed was measured on `f0b60f5`; `src/` is the same in both.
- **Computer**: Windows 11, 8 processors, 32 GB memory, .NET 10.0.16, Docker Desktop, PostgreSQL 18.7. Other systems were not tried.

## Summary

| Check | Result |
|---|---|
| Build | 0 warnings, 0 errors. `dotnet format` finds nothing |
| Unit tests | 34 of 34 passed |
| Integration tests, real PostgreSQL | 179 of 179 passed, 1 min 49 s |
| Container tests | 5 of 5 passed, 1 min 37 s |
| Skipped tests | 0 |
| Speed | TC-075 and TC-076 passed |
| Secret scan of the whole history (gitleaks 8.30.1) | no finding |
| Known vulnerabilities in packages | none |
| Manual cases TC-082 to TC-085 | **open**, they belong to the project owner |

## Coverage

| | Planned | Passed | Open |
|---|---|---|---|
| Automatic cases | 126 | 126 | 0 |
| Manual cases | 4 | 0 | 4 |
| Acceptance criteria in scope | 166 | 165 by automatic cases | 1: AC-007.1, the record of AI use, is a manual case (TC-083) |

SEC-009 (recovery and change of a password, MFA) is excluded by the approved requirements and has no case.
One case can have several tests, and some tests check more than the plan asks for. That is why there are 218 tests for 124 cases; the other two automatic cases are the speed program.

Code coverage in percent was not measured.

## Speed

100,000 stored orders, 19 customers and 1 Admin at the same time, 20 s to warm up, 120 s measured. PostgreSQL in a container with 512 MB, with safe writing to disk (`fsync` on). Limit: 300 ms for 95 of 100 requests.

| Operation | Requests | 50 of 100 | 95 of 100 | 99 of 100 | Longest |
|---|---|---|---|---|---|
| Place an order | 15,766 | 42.1 ms | **63.0 ms** | 77.5 ms | 113.3 ms |
| Read an order | 15,762 | 23.1 ms | **36.8 ms** | 47.3 ms | 77.7 ms |
| List of a customer | 15,762 | 23.2 ms | **37.1 ms** | 46.1 ms | 74.0 ms |
| Cancel an order | 15,767 | 49.5 ms | **72.5 ms** | 88.0 ms | 141.4 ms |
| List of the Admin | 1,686 | 37.1 ms | **53.2 ms** | 67.2 ms | 95.1 ms |
| List of the Admin with a filter | 1,687 | 30.7 ms | **53.3 ms** | 66.5 ms | 87.4 ms |

Unexpected answers: 0. The background job did not run during these 120 seconds.

**Background job**: 10,000 orders beside 100,000 others in one run: 5.18 s. Limit: 60 s.

How to read these numbers:

- Callers, application and database shared one computer, and a browser was open. It is one run, not an average of several.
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

A test that cannot fail proves nothing. An AI agent that had not written the code took out the protections that the test plan names, one after the other, and ran the named cases. With all protections in place these cases passed, 41 of 41.

Every removal made its case fail for the right reason, with these exceptions:

| Protection | What happened | Meaning |
|---|---|---|
| Owner in the cancellation update (TC-093) | The case stayed green | The second reading checks the owner too, and then everything is rolled back. Without both, the case fails |
| SQL parameter at sign-in (TC-129) | The case stayed green | The rule for user names stops a quote before the query. Without both, the case fails |
| List of allowed token algorithms (TC-088) | The case stayed green, also with an added token that is signed with HS384 | Such a token is refused without the list as well. No test proves the list alone |

In these three places two protections lie behind each other. The system is safe there, but a test would not notice if only one of them were lost.

## Security checks

| Check | Result |
|---|---|
| Every function with a missing, forged, expired or changed token (TC-088) | 401 |
| Customer on functions of the Admin, and on orders of others (TC-090, TC-093, TC-094) | 403, or 404 as for an unknown order |
| A new function without a named permission (TC-092) | closed |
| SQL in input (TC-129), too large bodies (TC-095) | no effect, 413 |
| Guessing of passwords, also with many requests at once (TC-120) | limited |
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
