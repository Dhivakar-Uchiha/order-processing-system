# Design Pattern Decisions: Order Processing System

| Version | Status | Approved on | Author and project owner |
|---|---|---|---|
| 1 | Approved | 01/01/2027 | Dhivakar Sathiyamoorthi |

A pattern is used only if a requirement gives the problem that it solves.

## Used

| Pattern | Problem here | Where | Simpler form, and why it is not enough | Price |
|---|---|---|---|---|
| Modular monolith | Rules of accounts, products and orders must not mix; one transaction is needed (BR-014, BR-016) | Folders and a test | Layers for everything: borders blur | The test must be kept |
| Conditional update | Two callers change one status (BR-003) | `CancelOrder`, `ChangeStatus`, job | Read, check, write: loses the race | The number of rows must always be checked |
| Short row lock in a fixed order | An order needs several products unchanged (BR-014, BR-018) | `ProductCatalog.LockForOrderAsync` | One conditional statement cannot cover several products and name the differing ones | A price change waits briefly |
| Idempotency key | A repeated request must not order twice (FR-008) | `CreateOrder`, unique rule, second look-up before a refusal | Only looking up the key first: two requests at the same moment both find nothing | One column, one more query before a refusal |
| Background worker | Time starts the work (FR-004) | `JobTimer` and `PendingOrdersJob` | Changing the status when somebody reads it: the order would not move by itself | Lock and stored time |
| Transition table | Which moves are legal (BR-002) | `OrderStatus` | Conditions in several places | None |
| Result instead of exception | Refusals are normal answers with details, such as current prices (BR-019) | `Refusal` | Exceptions: hidden paths | Each caller must handle it |
| Dependency injection | The clock and the database address change in tests (NFR-005, NFR-007) | Container of the framework | Static access: time cannot be controlled | None |
| One class for each use case | Each has its own transaction and order of checks | `CreateOrder`, `CancelOrder`, `ChangeStatus` | One large service | A few more files |

## Expected, but not used

| Pattern | Why not here | What is used instead | Signal to think again |
|---|---|---|---|
| Repository | EF Core already hides the storage. A second layer would hide the locks, which matter most here | `AppDbContext` inside the use case | A second kind of storage |
| Own unit of work | The database context and its transaction are one | `TransactionRunner`, which only adds the repetition | Several databases |
| Mediator, command bus | One caller for each use case; it adds a package and hides the way | Direct call | Many steps that all use cases really share |
| State (one class for each status) | The statuses differ only in their legal moves, not in behaviour. The race needs the database anyway | Transition table | Each status gets its own behaviour |
| Strategy | There is no second variant of anything. The minimum order age is one number, not another algorithm | A setting | Several rules for prices or shipping |
| Factory | An order is created in one way | Constructor | Several kinds of orders |
| Domain events, outbox | Nobody listens. The audit entry must be in the same transaction | Direct call | Another system needs the changes |
| CQRS with separate stores | Reading and writing need the same data at the same moment | Separate query methods | Very different load, measured |
| Optimistic version number | Nobody edits a form for minutes. A price is set, not changed from an old value (A-006) | Conditional update, short lock | An edit page with old values |
| Clean architecture with several projects | Mostly storing and checking; one adapter | Folders and a test | Several real adapters |

## How to explain the three most important ones

- **Conditional update**: "The database changes the order only if it is still PENDING, and tells me how many rows it changed. If it is zero, somebody was first, and I
  read again to give an honest answer."
- **Lock in a fixed order**: "While an order is saved, its products cannot change. All callers lock them in the order of their ID, so two callers never wait for each other
  in a circle."
- **No repository**: "EF Core is already one. What I must show in the code is the lock and the condition, and a repository would hide exactly that."
