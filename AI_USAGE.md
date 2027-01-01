# How AI was used

The assignment encourages the use of AI tools. This file says what AI did, which issues were found, how they were corrected, and how the result was checked.

**Tool**: [Claude Code](https://claude.com/claude-code) by Anthropic with the model Claude Opus 5.6, in the terminal. AI wrote the documents, the code and the tests.
Commits with AI work carry the line `Co-Authored-By: Claude Opus 5.6`.

**Who decided**: the project owner, Dhivakar Sathiyamoorthi, made the business decisions and approved the requirements, the design and the test plan before the code was written.
[DECISIONS.md](docs/design/DECISIONS.md) names for each decision if it came from the owner or was recommended by AI and accepted.

## Requirements

| | |
|---|---|
| Use | AI turned the assignment into numbered requirements with acceptance criteria, asked questions, and marked every assumption |
| Issues | The first drafts left cases open: operations at the same moment, a price that changes while a customer orders, a currency that nobody had chosen, and what happens if the audit log cannot be written |
| Correction | 11 versions before the code was written, after decisions of the owner and independent reviews. Example: the owner declined the default currency SGD, so the currency is now a setting without a default |
| Check | Section 14 of [BUSINESS_REQUIREMENTS.md](docs/requirements/BUSINESS_REQUIREMENTS.md) lists each version and its reason. The owner approved version 11, and later asked for version 12 (more documents) and version 13 (Swagger page in Development, limit for successful sign-ins) |

## Design

| | |
|---|---|
| Use | AI proposed the architecture, the tables, the contracts, the security and the operation, with the options and their cost |
| Issue | The first version did not say what a caller gets if the connection breaks while the database saves. The work may be done although nobody confirmed it |
| Correction | Version 2 answers 503 `database_not_available`, never repeats the work by itself, and describes the safe repetition with the same request key |
| Check | Approval by the owner. Later the case TC-131 showed in the running system that no second order appears |

## Test plan

| | |
|---|---|
| Use | AI derived 130 cases from the 166 criteria, and later three more for five new criteria, with the expected values written by hand from the requirements |
| Issue | A test of two operations at the same moment can pass by luck and prove nothing |
| Correction | Each race is forced with a real lock, and the plan names the protections that must be taken out to show that the test then fails |
| Check | Approval by the owner. A script compared criteria, cases and real results |

## Implementation

AI wrote the application first. Then four AI agents wrote the tests at the same time, each for one area and in a separate copy of the repository.

| Issue that was found | How | Correction |
|---|---|---|
| Two indirect packages had known vulnerabilities of high severity | The package audit stopped the build | Patched versions are fixed in `Directory.Packages.props`. The warning was not switched off |
| Entity Framework added an index that the design leaves out on purpose | The generated SQL was compared with the design | The rule that adds it was removed and the migration was made again |
| The order module used a class of the product module | Check of the rules between the modules | The rule for prices moved to the shared part. A test now checks these rules |
| A caller who sent too much got a broken connection and not the answer 413 | TC-095 | The application reads the rest, up to 2 MB, and then answers |
| The log file was closed too early at a stop | The first test could not delete its folder | The log is now closed after the application |

## Reviews by AI that did not write the code

Two new agents that knew only the repository read the code: one for correctness, one for security. They found nothing critical or high. Each finding was followed in the code before it was accepted.

| Finding | Severity | Correction |
|---|---|---|
| An order with about 87,000 empty lines made so many errors that the memory could fill up | medium | More than 500 lines give one error |
| A source that was already refused could still fill the memory with user names | medium | Only an allowed attempt keeps its name |
| A caller who was still sending at a stop could take the time that the job needs to end | medium | Web server and job are told at the same moment |
| A limit for sign-ins could end some seconds too early | low | The time counts from the end of the last check |
| Capital letters in the address hid from the audit log which order was meant | low | The comparison ignores them, like the routes do |

Each of them has a test.

## Tests that were wrong

AI also made mistakes in the tests. They matter most, because a wrong test says "passed":

- The application under test ran without a connection pool, unlike the real one. TC-041 stayed green without its protection and showed it. Corrected, then all cases ran again.
- TC-042, TC-053 and TC-122 also stayed green without one of their protections. They were made stricter.
- TC-070 accepted an answer after 4.9 seconds although the plan says 5. It is now exact.
- Three cases (TC-088, TC-093, TC-129) stayed green although one protection was taken out, because a second one stood behind it. A first attempt for TC-088, a token signed with HS384, proved nothing either. All three are now strict enough to notice the loss of the single protection.
- The tests of the Swagger page read only its description. A look at the page in a real browser showed an empty group of functions at the top. It was corrected, and the test now checks the groups.
- An invented password in a test looked like a secret to the secret scan. It was removed before anything was pushed, and no exception was added to the scan.

## Verification

| What | Who or what checked it | Result |
|---|---|---|
| All automatic cases on the final code | Test programs, not a statement of AI | 232 of 232 tests passed |
| Do the tests notice a missing protection? | A further AI agent that had not written the code took out the 16 most important protections, the author the other 31 | Every case fails without its protection. Three of them only after a correction |
| Swagger page | A program that uses the page in Microsoft Edge like a person, and looks into the database after each step | Every scenario passed |
| Speed | The load program, alone on the computer | Limits kept |
| Secrets | gitleaks over the whole history | No finding |
| Documents | Settings, examples and numbers were compared with the code, with real answers and with the saved results | Mistakes corrected. Example: a first text named the checks of a request in the wrong order |

The numbers and their limits are in [TEST_RESULTS.md](docs/implementation/TEST_RESULTS.md).

A limit of this way of working: the reviewers were AI too, of the same kind as the author. They can share its blind spots, and they do not replace a review by a person.

What AI cannot judge is left to the project owner: cases TC-082 to TC-085 of the test plan.
