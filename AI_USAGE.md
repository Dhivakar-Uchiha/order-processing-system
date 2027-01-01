# How AI was used

The assignment encourages the use of AI tools. This file says what AI did, which issues were found, how they were corrected, and how the result was checked.

| Tool | What it was used for |
|---|---|
| [Claude Code](https://claude.com/claude-code) by Anthropic, model Claude Opus 5.6, in the terminal | Wrote the documents, the code and the tests, ran them, corrected them, and did one of the two final reviews |
| ChatGPT by OpenAI | Helped the project owner to clarify the assignment, to write the instructions for Claude Code and to plan the tests. At the end it reviewed the finished repository twice by reading it. It did not run the application and did not change a file |

The work had two parts, and both used Claude Code:

1. **Specification with an orchestrator.** This is a workflow for AI agents that the project owner keeps outside this repository. It leads through fixed phases: analysis, requirements, technology, design, test design and planning. An agent that did not write a document reviews it, and the next phase begins only after the written approval of the project owner.
   The reviewers refused the requirements once, the design twice, the test plan five times and the implementation plan once before they passed. The owner also sent the design back twice after further independent audits.
2. **Direct implementation.** The approved plan had 20 tasks. The orchestrator had begun with them and 5 were written, when the owner decided to continue without it. This repository holds the direct implementation: Claude Code wrote it anew from the approved specifications, in larger steps than the plan.

The plan, the records of the orchestrator and the code of that first attempt are not part of this repository. The README shows the [whole lifecycle](README.md#ai-assisted-engineering-workflow) as a diagram. The first 37 commits
carry a line that names Claude as co-author. The later ones do not, although they contain AI work in the same way.

**Who decided**: the project owner, Dhivakar Sathiyamoorthi, made the business decisions and approved the requirements, the design and the test plan before the code was written.
[DECISIONS.md](docs/design/DECISIONS.md) names for each decision if it came from the owner or was recommended by AI and accepted.

## Requirements

| | |
|---|---|
| Use | AI turned the assignment into numbered requirements with acceptance criteria, asked questions, and marked every assumption |
| Issues | The first drafts left cases open: operations at the same moment, a price that changes while a customer orders, a currency that nobody had chosen, and what happens if the audit log cannot be written |
| Correction | 11 versions before the code was written, after decisions of the owner and independent reviews. Example: AI proposed the default currency SGD, although the assignment names none. The owner declined it and asked for INR. AI did not put that in either and left the setting without a default. The project keeps this. Version 14 replaced the reason that AI had first given: a wrong currency cannot be corrected later |
| Check | Section 14 of [BUSINESS_REQUIREMENTS.md](docs/requirements/BUSINESS_REQUIREMENTS.md) lists each version and its reason. The owner approved version 11, and later asked for version 12 (more documents), version 13 (Swagger page in Development, limit for successful sign-ins) and version 14 (corrections after the final reviews) |

## Design

| | |
|---|---|
| Use | AI proposed the architecture, the tables, the contracts, the security and the operation, with the options and their cost |
| Issue | The first version did not say what a caller gets if the connection breaks while the database saves. The work may be done although nobody confirmed it |
| Correction | Version 2 answers 503 `database_not_available`, never repeats the work by itself, and describes the safe repetition with the same request key |
| Check | Independent reviews, then approval by the owner, again after version 2. Later the case TC-131 showed in the running system that no second order appears |

## Test plan

| | |
|---|---|
| Use | AI derived 130 cases from the 166 criteria, and later three more for five new criteria, with the expected values taken from the requirements and not from the code |
| Issue | A test of two operations at the same moment can pass by luck and prove nothing |
| Correction | Each race is forced with a real lock, and the plan names the protections that must be taken out to show that the test then fails |
| Check | Independent reviews, then approval by the owner together with the implementation plan. A script compared criteria, cases and real results |

## Implementation

AI wrote the application first. Then four AI agents wrote the tests at the same time, each for one area and in a separate copy of the repository.

| Issue that was found | How | Correction |
|---|---|---|
| Two indirect packages had known vulnerabilities of high severity | The package audit stopped the build | Patched versions are fixed in `Directory.Packages.props`. The check stays on; since the final reviews a finding is a visible warning and no longer stops the build |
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

**Before the delivery** the finished repository was reviewed twice more as a whole, once by new agents of Claude Code and once by ChatGPT, and ChatGPT also read all source files again. Claude Code checked each finding in the code, and
by a trial where one was possible. False ones were rejected. The most important confirmed ones:

| Finding | Severity | Correction |
|---|---|---|
| Under a steady stream of orders for one product, a price change could wait until it was refused after 30 seconds | medium | A fair queue before the row lock (D-002) |
| The check of the borders between the modules did not see most forbidden uses | medium | It now reads the compiled code |
| The load program ended with success although it had measured nothing, and could leave its database behind | low | Both corrected |
| A slow check of a session counted in the next minute | low | It belongs to the minute in which the request came in |
| The steps of the README could create a second order when they were repeated, or fail when the job was faster | medium | New steps, tried in both shells |

A further agent that reviewed these corrections found one more: a caller with many IPv6 addresses got round the limit for a source (low). Now the whole network counts as one source.

## Tests that were wrong

AI also made mistakes in the tests. They matter most, because a wrong test says "passed":

- The application under test ran without a connection pool, unlike the real one. TC-041 stayed green without its protection and showed it. Corrected, then all cases ran again.
- TC-042, TC-053 and TC-122 also stayed green without one of their protections. They were made stricter.
- TC-070 accepted an answer after 4.9 seconds although the plan says 5. It is now exact.
- Three cases (TC-088, TC-093, TC-129) stayed green although one protection was taken out, because a second one stood behind it. A first attempt for TC-088, a token signed with HS384, proved nothing either. All three are now strict enough to notice the loss of the single protection.
- The tests of the Swagger page read only its description. A look at the page in a real browser showed an empty group of functions at the top. It was corrected, and the test now checks the groups.
- At the end a new agent put 14 mistakes into copies of the program. 11 of them stayed unseen, although the program itself was right in each place. Examples: a shorter password hash with the same label, or a repetition inside a broken transaction.
  One was checked by another test, the other ten led to stricter tests. Each was then shown to fail.
- An invented password in a test looked like a secret to the secret scan. It was removed. Later the same happened with three invented markers. They are out of the files, but one commit still holds them, so the scan has an exception for exactly these places.

## Verification

| What | Who or what checked it | Result |
|---|---|---|
| All automatic cases on the final code | Test programs, not a statement of AI | 304 of 304 tests passed |
| Do the tests notice a missing protection? | A further AI agent that had not written the code took out the most important protections, the author the others | Every case fails without its protection. Those that first stayed green were made stricter (see above) |
| Swagger page | A program that uses the page in Microsoft Edge like a person, and looks into the database after each step | Every scenario passed |
| Speed | The load program, with no other test at the same time | Limits kept |
| Secrets | gitleaks over the whole history | No real secret. Three invented markers of two tests looked like keys; they are named as the only exceptions in `.gitleaksignore` |
| Documents | Settings, examples and numbers were compared with the code, with real answers and with the saved results | Mistakes corrected. Example: a first text named the checks of a request in the wrong order |

The numbers and their limits are in [TEST_RESULTS.md](docs/implementation/TEST_RESULTS.md).

A limit of this way of working: the reviewers were AI too, of the same kind as the author. They can share its blind spots, and they do not replace a review by a person.

What AI cannot judge is left to the project owner: cases TC-082 to TC-085 of the test plan.
