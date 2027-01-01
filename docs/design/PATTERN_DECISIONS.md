# Design Pattern Decisions: Order Processing System

| Version | Status | Approved on | Author and project owner |
|---|---|---|---|
| 2 | Approved | 01/01/2027 | Dhivakar Sathiyamoorthi |

A pattern is used only if a requirement gives the problem that it solves.

## Used

| Pattern | Problem here | Where | Simpler form, and why it is not enough | Price |
|---|---|---|---|---|
| Modular monolith | Rules of accounts, products and orders must not mix; one transaction is needed (BR-014, BR-016) | Folders and a test | Layers for everything: borders blur | The test must be kept |
| Conditional update | Two callers change one status (BR-003) | `CancelOrder`, `ChangeStatus`, job | Read, check, write: loses the race | The number of rows must always be checked |
| Short row lock in a fixed order | An order needs several products unchanged (BR-014, BR-018) | `ProductCatalog.LockForOrderAsync` | One conditional statement cannot cover several products and name the differing ones | A price change waits for the orders that are being saved at this moment |
| Fair queue (advisory lock before the row lock) | New orders would pass a waiting price change again and again (BR-018, D-002) | `ProductCatalog`, for orders and for changes | Only the row lock: correct, but under a steady stream of orders for one product a change could wait until 503 | One more statement for each order, and two locks to understand |
| Idempotency key | A repeated request must not order twice (FR-008) | `CreateOrder`, unique rule, second look-up before a refusal | Only looking up the key first: two requests at the same moment both find nothing | One column, one more query before a refusal |
| Background worker | Time starts the work (FR-004) | `JobTimer` and `PendingOrdersJob` | Changing the status when somebody reads it: the order would not move by itself | Lock and stored time |
| Transition table | Which moves an Admin may make (BR-002) | `OrderStatus.Before` | Conditions in the code of `ChangeStatus` | It holds two of the four moves. The cancellation and the job have one move each, in the condition of their own statement |
| Result instead of exception | Refusals are normal answers with details, such as current prices (BR-019) | `Refusal` | Exceptions: hidden paths | Each caller must handle it |
| Dependency injection | The clock and the database address change in tests (NFR-005, NFR-007) | Container of the framework | Static access: time cannot be controlled | None |
| One class for each use case | Each has its own transaction and order of checks | `CreateOrder`, `CancelOrder`, `ChangeStatus` | One large service | A few more files |

## Expected, but not used

| Pattern | Why not here | What is used instead | Signal to think again |
|---|---|---|---|
| Repository | EF Core already hides the storage. A second layer would hide the locks, which matter most here | `AppDbContext` inside the use case | A second kind of storage |
| Own unit of work | The database context and its transaction are one | `TransactionRunner`, which only adds the repetition | Several databases |
| Mediator, command bus | One caller for each use case; it adds a package and hides the way | Direct call | Many steps that all use cases really share |
| State (one class for each status) | The statuses differ only in their legal moves, not in behaviour. The race needs the database anyway | `OrderStatus.Before` for the moves of the Admin, and the condition in each statement | Each status gets its own behaviour |
| Strategy | There is no second variant of anything. The minimum order age is one number, not another algorithm | A setting | Several rules for prices or shipping |
| Factory | An order is created in one way | Constructor | Several kinds of orders |
| Domain events, outbox | Nobody listens. The audit entry must be in the same transaction | Direct call | Another system needs the changes |
| CQRS with separate stores | Reading and writing need the same data at the same moment | Separate query methods | Very different load, measured |
| Optimistic version number | Nobody edits a form for minutes. A price is set, not changed from an old value (A-006) | Conditional update, short lock | An edit page with old values |
| Clean architecture with several projects | Mostly storing and checking; one adapter | Folders and a test | Several real adapters |
| Entities with behaviour (rich domain model) | Most rules depend on what is stored at this moment, so they stand beside their lock or inside their statement. The entities hold only data. The cost: the rules are private methods of the use cases, and most of them need a database to test | Rules in `CreateOrder`, `CancelOrder`, `ChangeStatus` and `ProductCatalog` | Rules that need no stored data, for example for discounts |
| An interface for each class | There is one version of each type, and the tests use the real ones. The framework already offers the clock as `TimeProvider` | The class itself | A second version of a type |
| Options pattern of .NET | The settings are needed before the container of the framework exists, for example for the system log. One message names every wrong setting, and some are checked in pairs. The cost: own code for reading, and no new values while the application runs, which BR-021 does not ask for | `AppSettings`, read once at the start | Settings that must change without a restart |
