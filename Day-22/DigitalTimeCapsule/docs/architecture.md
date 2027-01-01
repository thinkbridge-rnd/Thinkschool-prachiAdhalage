# Digital Time Capsule: Architecture

## Product and scope
Users create time capsules holding messages, photos and files. They pick a future unlock date and add recipients, who are emailed when the capsule unlocks.

Initial scope:
- create and manage capsules
- add content references and recipients
- schedule an unlock date
- unlock capsules when they are due
- email recipients

## Approach: modular monolith with Clean / Onion layers
The application is **one ASP.NET Core 10 deployable with one database**, split into modules that each own their own data.

Why not microservices: one team, one product and modest load. A monolith gives simple deployment, local debugging and real transactions. Module boundaries still keep the code separable, and a module can be extracted later if it ever needs to scale on its own.

Each module has three layers. Dependencies point inward only: `Infrastructure → Application → Domain`.
- **Domain**: entities, value objects, business rules. It depends on nothing except `BuildingBlocks.Abstractions`.
- **Application**: use cases and ports (interfaces such as repositories and the email sender).
- **Infrastructure**: EF Core, email, storage and workers. It also holds the module's `Add<Module>Module()` registration method.
- **API**: the single entry point and composition root. It references only each module's Infrastructure project.

## Bounded contexts
| Module | Responsibility |
|---|---|
| **Identity** | User authentication; recipient identity. Exposes the current user through `ICurrentUser`. |
| **CapsuleManagement** | The `TimeCapsule` aggregate: create, edit, schedule and unlock; enforces capsule rules; runs the unlock worker. |
| **ContentStorage** | Messages, photos and file references (`ContentItem`). Owns encryption (`IContentEncryptor`). |
| **DeliveryNotifications** | Reacts to `CapsuleUnlocked` and emails recipients exactly once per unlock. |

**How modules communicate (in one process):**
- **No module references another module's projects.** An architecture test enforces this.
- **Cross-module data is passed by id.** A capsule holds `ContentReference(ContentId)`, not the content itself.
- **The current user** reaches other modules through `ICurrentUser` in `BuildingBlocks.Abstractions`.
- **Side effects travel as integration events** (`BuildingBlocks.Events`). These are written to an outbox and dispatched in-process to `IIntegrationEventHandler<T>`.
- **Each module owns its tables** (its own schema). No module reads another module's tables.

## Core aggregate: `TimeCapsule`
| Property | Type |
|---|---|
| Id | `CapsuleId` |
| OwnerId | `OwnerId` |
| Title | `CapsuleTitle` (required, at most 200 characters) |
| UnlockAt | `DateTimeOffset?` |
| Status | `Draft → Scheduled → Unlocked` |
| CreatedAt | `DateTimeOffset` |
| Recipients | list of `Recipient(EmailAddress)` |
| ContentReferences | list of `ContentReference(ContentId)` |

**Rules (enforced in the aggregate):**
1. **Every capsule has an owner.** `OwnerId` rejects an empty id.
2. **The unlock date must be in the future** when scheduling.
3. **Only the owner can modify the capsule**, and nobody can modify it once it has unlocked.
4. **A scheduled capsule's content cannot be accessed** until it unlocks (`EnsureContentAccessible`).
5. **It unlocks only once.** A second `Unlock()` returns `false` and raises no event.
6. **Notifications are sent once per unlock event.** DeliveryNotifications stores `(UnlockEventId, RecipientEmail)` with a unique constraint and skips pairs already sent.

## Asynchronous flows
```mermaid
sequenceDiagram
    actor U as User
    participant API
    participant CM as CapsuleManagement
    participant DB as Database (+ outbox)
    participant W as Unlock worker
    participant D as Outbox dispatcher
    participant DN as DeliveryNotifications
    U->>API: create + schedule capsule (future date)
    API->>CM: Schedule()
    CM->>DB: capsule = Scheduled + CapsuleScheduled event (one transaction)
    loop every minute
        W->>DB: scheduled capsules with UnlockAt <= now
        W->>CM: Unlock() (only once)
        CM->>DB: capsule = Unlocked + CapsuleUnlocked event (one transaction)
    end
    D->>DB: read unsent outbox rows
    D->>DN: CapsuleUnlocked
    DN->>DN: skip recipients already emailed for this event
    DN-->>U: email to each recipient
```

**Flow A: schedule a capsule**
1. The user creates a capsule and picks a future unlock date.
2. CapsuleManagement validates the request through the aggregate rules and saves the capsule as **Scheduled**.
3. A `CapsuleScheduled` event is recorded in the same transaction.

**Flow B: unlock and notify**
1. A `BackgroundService` periodically loads the Scheduled capsules whose `UnlockAt <= now`.
2. It marks each one **Unlocked**. This is safe against duplicate processing for two reasons:
   - `Unlock()` is idempotent, so a second call does nothing.
   - The save uses an optimistic concurrency check, so if two workers race, only one commit wins.
3. A `CapsuleUnlocked` event is recorded in the same transaction.
4. DeliveryNotifications handles the event and emails each recipient not already recorded for that event.

**Outbox pattern:** the state change and its event are committed together in the module's database transaction, so an event is never lost or published for a change that rolled back. A dispatcher worker later delivers unsent outbox rows and marks them sent. Delivery is *at least once*, which is why the notification handler de-duplicates. There is no message broker; in-process dispatch is enough for one deployable.

## Technology choices
- **Platform:** ASP.NET Core 10 minimal APIs, with xUnit for tests.
- **Data:** EF Core with one DbContext and schema per module. SQLite locally; SQL Server in Azure.
- **Background work:** a .NET `BackgroundService` for the unlock worker and the outbox dispatcher. There is no scheduler library and no broker.
- **Time:** `TimeProvider`, injected so time-dependent rules can be tested.
- **Later:** email through a pluggable `IEmailSender`, and content encryption and blob storage inside ContentStorage. None of these is implemented in the scaffold.
