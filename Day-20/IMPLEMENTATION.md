# Day 20: Transactional outbox, relay crash recovery, EF Core relationship

**Assignment:** a DB write and a queue publish must not diverge. Implement the
transactional outbox: write the domain change and an outbox row in one EF
transaction, then a relay publishes and marks it sent. Prove that no message
is lost if the publish step crashes.

**Starting point:** Day 19 already had the outbox (`OutboxMessages`, the
two-INSERT transaction in `QuoteRepository.AddAsync`, and the
`OutboxProcessor` / `OutboxPublisherWorker` relay). Day 20 adds the missing pieces:

1. **Crash points in the relay** (`IOutboxFaultInjector`), plus a
   Development-only switch that really kills the process, so the crash can be
   tested and demonstrated.
2. **Publish and mark-sent are separate steps.** A crash after the publish
   saves nothing (before, every exception was treated as a failed publish).
3. **Optimistic concurrency on `LockedUntil`.** A relay whose lock expired
   can't overwrite the result of the relay that took the row over.
4. **EF Core relationship** `Quote 1..* OutboxMessage` (FK
   `OutboxMessages.QuoteId`, `Restrict`), with a migration that back-fills
   Day 19 rows.
5. **Startup validation:** `LockDuration > PublishTimeout`, and the crash
   switch is allowed in Development only.
6. **Tests:** 18 unit tests and 3 integration tests that prove it.
7. **Live demo, run for real** (section 7): in-memory and Azure Service Bus,
   with real email; screenshots are in `screenshots/`.

Branch `day-20`, created from `organization/main` (`202baef`, which already
contains Day 19). `Day-20/` is a copy of `Day-19/` (without `bin/`, `obj/` or the
Day 19 screenshots). Nothing was committed or pushed, and nothing outside
`Day-20/` was changed.

The submission answer (table, relay, crash scenario) is in [README.md](README.md).
The live demo was run on 2026-12-30: results and screenshots are in section 7.

---

## 1. How it works

### 1.1 Flow

```mermaid
flowchart TD
    A["POST /api/quotes"] --> B["ONE transaction<br/>INSERT Quotes<br/>INSERT OutboxMessages (QuoteId FK, Pending)<br/>COMMIT"]
    B -- "any failure" --> B1["ROLLBACK: no quote, no event"]
    B --> C["201 Created + OutboxSignal.Notify()"]
    C --> D["OutboxPublisherWorker pass"]
    D --> E["claim: UPDATE ... SET Status=Processing, LockedUntil=now+Lock<br/>WHERE due (Pending, or Processing with expired lock)"]
    E --> F["BeforePublish hook (crash point 1)"]
    F --> G["publish (Service Bus / in-memory), MessageId = row Id"]
    G -- fails --> G1["RecordFailure: Pending + backoff / Failed"]
    G -- ok --> H["AfterPublish hook (crash point 2)"]
    H --> I["MarkPublished<br/>UPDATE ... WHERE Id AND LockedUntil = my claim"]
    I -- "0 rows (claim lost)" --> I1["drop own result, log 'claim-lost'"]
    F -- "CRASH" --> X["nothing saved: row stays Processing"]
    H -- "CRASH" --> X
    X --> Y["lock expires, next pass claims it again"]
    Y --> E
    G --> Z["consumers: ProcessedMessages (MessageId, Consumer)<br/>already there = Duplicate, skip"]
```

### 1.2 The crash windows

| Crash point | Broker has the message? | Row after the crash | Recovery | Consumers |
|---|---|---|---|---|
| Before the claim | no | `Pending` | next pass | handled once |
| After the claim, before the publish (`BeforePublish`) | no | `Processing` | after `LockDuration` | handled once |
| **After the publish, before mark sent (`AfterPublish`)** | **yes** | `Processing` | after `LockDuration`, **published again, same MessageId** | 2nd copy dropped by the topic's duplicate detection, or `Duplicate` in the consumer |
| Database down while marking sent | yes | `Processing` | same as above | same as above |
| After mark sent | yes | `Published` | nothing to do | handled once |

At least once (never zero times) plus idempotent consumers gives effectively once.

### 1.3 Why the relay changed

Day 19's `PublishClaimedAsync` had a single `try` around the publish *and* the
save. If the save after a successful publish failed, the `catch` recorded it
as a *failed publish* (`RecordFailure`) on an entity already marked
`Published`. Day 20 splits it:

* only an exception from `PublishAsync` counts as a failed attempt (backoff,
  retry);
* anything after a successful publish (crash hook, database gone) escapes the
  pass with nothing saved. That is exactly what a killed process leaves
  behind, and the lock-expiry path recovers it;
* both saves go through `TrySaveOwnedAsync`. `LockedUntil` is a concurrency
  token, so the UPDATE only matches if this relay still holds its claim.

### 1.4 EF Core relationship

```csharp
// Quote.cs
private readonly List<OutboxMessage> _outboxMessages = [];
[JsonIgnore] public IReadOnlyCollection<OutboxMessage> OutboxMessages => _outboxMessages;

// OutboxMessage.cs
public int? QuoteId { get; private set; }
public Quote? Quote { get; private set; }

// QuotesDbContext.cs
entity.HasOne(m => m.Quote).WithMany(q => q.OutboxMessages)
      .HasForeignKey(m => m.QuoteId).IsRequired(false)
      .OnDelete(DeleteBehavior.Restrict);
```

* **Optional:** events that are not about a quote still fit.
* **Restrict:** quotes are only soft-deleted. A real delete must not silently
  remove the event history, and the database refuses it.
* **`[JsonIgnore]`:** the navigation never appears in API responses.
* **Effect:** the database itself refuses an event for a quote that doesn't exist.
* **Back-fill:** the migration sets `QuoteId` on Day 19 rows from
  `Payload.quoteId` when that quote exists. A payload that isn't valid JSON is
  skipped. This was checked on a scratch SQLite database: a valid row was
  linked, and the poison and orphan rows stayed NULL.

---

## 2. Files changed (all in `Day-20/`)

### New files

| File | What |
|---|---|
| `QuotesApi/QuotesApi/Messaging/OutboxFaultInjection.cs` | `IOutboxFaultInjector` (`BeforePublish`, `AfterPublish`), `NoOutboxFaults` (default), `CrashAfterPublishFaultInjector` (live demo: `Environment.FailFast` after the publish) |
| `QuotesApi/QuotesApi/Migrations/20261230043400_AddOutboxQuoteRelationship.cs` (+ `.Designer.cs`) | SQLite: `QuoteId` column, index, FK (Restrict), JSON back-fill |
| `QuotesApi/QuotesApi.Tests/SqlServerMigrations/20261230043414_AddOutboxQuoteRelationship.cs` (+ `.Designer.cs`) | the same for SQL Server (`ISJSON` / `JSON_VALUE` back-fill) |
| `QuotesApi/Quotes.Tests.Unit/Messaging/OutboxCrashRecoveryTests.cs` | 7 unit tests: crash before and after the publish, batch, worker restart, two concurrency races |
| `QuotesApi/Quotes.Tests.Unit/Messaging/OutboxTransactionTests.cs` | 6 unit tests: one transaction, rollback (2 ways), FK refuses an orphan event, Restrict, no navigation in JSON |
| `QuotesApi/Quotes.Tests.Unit/Messaging/OutboxOptionsTests.cs` | 5 unit tests: defaults, `LockDuration > PublishTimeout` (2 cases), crash switch Development-only |
| `QuotesApi/QuotesApi.Tests/OutboxCrashRecoveryTests.cs` | 3 integration tests (SQL Server + real host): crash after publish then recovered and consumed once; outbox INSERT fails so the quote rolls back; relationship + dev endpoint |

### Changed files

| File | Change |
|---|---|
| `QuotesApi/QuotesApi/Messaging/OutboxProcessor.cs` | fault hooks around the publish; the publish and mark-sent are separate steps; `TrySaveOwnedAsync` handles `DbUpdateConcurrencyException` (claim lost); the timeout becomes a `TimeoutException` with the same message as before |
| `QuotesApi/QuotesApi/Messaging/OutboxMessage.cs` | `QuoteId` FK + `Quote` navigation; `ForQuoteCreated` sets `QuoteId` |
| `QuotesApi/QuotesApi/Quote.cs` | `OutboxMessages` collection navigation (private list, `[JsonIgnore]`) |
| `QuotesApi/QuotesApi/QuotesDbContext.cs` | relationship `HasOne/WithMany/HasForeignKey/Restrict`; `LockedUntil.IsConcurrencyToken()`; field access mode for `Quote.OutboxMessages` |
| `QuotesApi/QuotesApi/QuoteRepository.cs` | comment only: the event carries the FK, and a failure on the second INSERT rolls back the first |
| `QuotesApi/QuotesApi/Configuration/MessagingOptions.cs` | `OutboxOptions.SimulateCrashAfterPublish` |
| `QuotesApi/QuotesApi/Messaging/MessagingServiceCollectionExtensions.cs` | validation `LockDuration > PublishTimeout` and crash switch Development-only; registers `IOutboxFaultInjector` |
| `QuotesApi/QuotesApi/Messaging/MessagingDevEndpoints.cs` | `/state` shows `QuoteId`, `NextAttemptAt`, `LockedUntil`; new `GET /api/dev/messaging/quotes/{id}/events` (reads through the relationship) |
| `QuotesApi/QuotesApi/appsettings.json` | `Outbox:SimulateCrashAfterPublish: false` (documents the switch) |
| `QuotesApi/QuotesApi/Migrations/QuotesDbContextModelSnapshot.cs` | updated by `dotnet ef` |
| `QuotesApi/QuotesApi.Tests/SqlServerMigrations/QuotesDbContextModelSnapshot.cs` | updated by `dotnet ef` |
| `QuotesApi/Quotes.Tests.Unit/Messaging/SqliteMessagingFixture.cs` | optional fault injector; registers `QuoteRepository` |
| `QuotesApi/Quotes.Tests.Unit/Messaging/TestDoubles.cs` | `SimulatedCrashException`, `CrashingFaultInjector`, `FirstPublishBlocksPublisher` |
| `QuotesApi/QuotesApi.Tests/TestWebApplicationFactory.cs` | optional `outboxFaults` and `dbInterceptors` |
| `QuotesApi/QuotesApi.Tests/QuoteExtensionsTests.cs` | expects 6 migrations, the last `_AddOutboxQuoteRelationship` |
| `README.md` | Day 20 submission: outbox table, relay, crash scenario, live demo screenshots |
| `IMPLEMENTATION.md` | this file |

### Live demo artifacts (new)

| File | What |
|---|---|
| `demo/live_demo.py` | drives the live demo (section 7): crash run, restart, polls `/state`, captures all output |
| `demo/render_screenshots.py` | renders the captured output as the PNGs below |
| `screenshots/01..04-inmemory-*.png` | live run A (in-memory transport + real ACS email) |
| `screenshots/05..08-servicebus-*.png` | live run B (Azure Service Bus + real ACS email) |
| `screenshots/09-servicebus-duplicate-window-reduced-and-restored.png` | Azure CLI: window PT10M to PT20S for the test, then restored to PT10M |
| `screenshots/gmail_ss.png` | the email received in Gmail from the Service Bus run (10:36 AM = 05:06 UTC) |

### Removed from the copy

`audit_log.png` and `email_notification.png` (Day 19 screenshots; they are still in `Day-19/`).

### Database

Migration `AddOutboxQuoteRelationship`:

| Change | Detail |
|---|---|
| `OutboxMessages.QuoteId` | `int NULL` |
| `IX_OutboxMessages_QuoteId` | index for the FK |
| `FK_OutboxMessages_Quotes_QuoteId` | `REFERENCES Quotes(Id)`, `ON DELETE RESTRICT` (NO ACTION) |
| Back-fill | `QuoteId = Payload.quoteId` for existing `QuoteCreated` rows whose quote exists |

The concurrency token needs no schema change; it only changes the generated
UPDATE.

```bash
cd Day-20/QuotesApi/QuotesApi
dotnet ef migrations add AddOutboxQuoteRelationship                # SQLite, applied on startup
cd ..
dotnet ef migrations add AddOutboxQuoteRelationship \
  --project QuotesApi.Tests --startup-project QuotesApi.Tests --output-dir SqlServerMigrations
```

---

## 3. Settings

| Setting (`Outbox:`) | Value in `appsettings.json` | Meaning |
|---|---|---|
| `LockDuration` | `00:05:00` | how long a claimed row stays locked; after a crash the row waits this long before it is published again |
| `PublishTimeout` | `00:00:30` | limit for one publish; must be **less** than `LockDuration` (checked at startup) |
| `PollInterval` | `00:00:30` | the relay checks the table at least this often |
| `SimulateCrashAfterPublish` | `false` | **live demo only**, Development only (startup fails otherwise): kill the process after the publish |

Azure topic `quote-events`: **duplicate detection window `PT10M`** (10 minutes),
set in Day 19.

### Shorter times for testing, and how to restore them

The automated tests never change these files. They pass short values as test
settings (`LockDuration` 30 s, `PublishTimeout` 5 s, `PollInterval` 1 s) and use
a fake clock, so `appsettings.json` keeps the real values.

For the live demo, use **command-line overrides** (`--Outbox:LockDuration=...`).
They apply to that one run only, so `appsettings.json` stays unchanged and
there is nothing to restore. If you edit `appsettings.json` instead, put back
the values in the table above.

The 10-minute **duplicate detection window** lives in Azure. While it is 10
minutes, a message republished within 10 minutes of the first publish is
silently dropped by Service Bus, so the consumers never log "duplicate". That
is correct behaviour (layer 1 of the dedupe), but it hides layer 2. To see the
consumer dedupe, shorten it for the test and **put it back afterwards**:

```bash
# reduce for testing (20 seconds is the minimum)
MSYS_NO_PATHCONV=1 az servicebus topic update -g thinkschool-rg --namespace-name sb-quotes-day19 \
  --name quote-events --duplicate-detection-history-time-window PT20S

# RESTORE when done
MSYS_NO_PATHCONV=1 az servicebus topic update -g thinkschool-rg --namespace-name sb-quotes-day19 \
  --name quote-events --duplicate-detection-history-time-window PT10M

# check
MSYS_NO_PATHCONV=1 az servicebus topic show -g thinkschool-rg --namespace-name sb-quotes-day19 \
  --name quote-events --query duplicateDetectionHistoryTimeWindow -o tsv     # PT10M
```

---

## 4. Tests

### Unit (`Quotes.Tests.Unit/Messaging/`, in-memory SQLite: real SQL for claims, FK and the concurrency token)

| Test | Proves |
|---|---|
| `CrashAfterPublish_BeforeMarkSent_RowStaysProcessing_ThenIsRepublishedWithTheSameMessageId` | after the crash: `Processing`, 0 attempts, lock = start + LockDuration; untouched 1 s before the lock expires; after it, published again (same Id), `Published`, never a third time |
| `CrashAfterPublish_WithTheRealConsumers_NothingIsLost_AndNothingIsHandledTwice` | in-memory transport with the real audit and email handlers: 1 email, 1 audit row, 2 ProcessedMessages before **and** after recovery |
| `CrashBeforePublish_NothingWasSent_RowIsRecovered_AndPublishedExactlyOnce` | crash point 1 |
| `CrashAfterPublish_OtherRowsInTheBatchAreNotLost` | 3 rows, crash on the 1st: the 2nd and 3rd stay `Pending` and go next pass; the 1st goes after its lock |
| `Worker_SurvivesARelayCrash_AndARestartedWorkerFinishesTheRow` | the BackgroundService logs the crashed pass and keeps running; a **new** worker instance (restart) finishes the row from the table |
| `SlowRelayWhoseLockExpired_CannotOverwriteTheRelayThatTookOver` | relay A hangs past its lock, relay B takes over and publishes; A's mark-sent is dropped (`PublishedAt` stays B's) |
| `SlowRelayWhoseLockExpired_CannotTurnAPublishedRowBackIntoAFailure` | same race; A's publish fails afterwards and must not reset a `Published` row to `Pending` |
| `AddAsync_SavesTheQuoteAndItsOutboxRowTogether_LinkedByTheForeignKey` | `Include` in both directions; FK = payload `quoteId` |
| `AddAsync_WhenTheOutboxInsertFails_TheQuoteIsRolledBackToo` | real PK violation on the 2nd INSERT: no quote saved |
| `AddAsync_WhenBuildingTheEventThrows_TheQuoteIsRolledBack` | exception between the INSERTs: nothing saved |
| `Database_RefusesAnOutboxRowForAQuoteThatDoesNotExist` | FK constraint |
| `Database_WillNotDeleteAQuoteThatHasOutboxEvents` | `Restrict` |
| `Quote_JsonResponse_DoesNotIncludeItsOutboxEvents` | `[JsonIgnore]` |
| `OutboxOptionsTests` (5) | defaults valid with no faults; `LockDuration <= PublishTimeout` refused (2 cases); crash switch refused outside Development; in Development it registers the crashing injector |

**Mutation check:** with `IsConcurrencyToken()` removed, both
`SlowRelay...` tests **fail** (2 of 2). With it, they pass. They really test
the fix.

### Integration (`QuotesApi.Tests/OutboxCrashRecoveryTests.cs`, SQL Server in Docker, real host, real JWT login, background relay)

| Test | Proves |
|---|---|
| `RelayCrashesAfterPublish_BeforeMarkSent_MessageIsRepublishedAfterTheLock_AndConsumedOnce` | POST, then the relay publishes and crashes: row `Processing`, `QuoteId` set, 1 email, 1 audit row; still `Processing` 2.5 s later (lock held, relay polling every second); clock moved past the lock, then `Published`, `Attempts` 1, **still 1 email, 1 audit row, 2 ProcessedMessages** |
| `CreateQuote_WhenTheOutboxInsertFails_Returns500_AndNeitherTheQuoteNorTheEventIsSaved` | EF interceptor fails the outbox INSERT: 500, quote count unchanged, 0 outbox rows, nothing published |
| `CreateQuote_TheQuoteAndItsEventAreLinked_ByTheEfCoreRelationship` | `Include` both ways on SQL Server; response has no `outboxMessages`; `GET /api/dev/messaging/quotes/{id}/events` lists the event as `Published` |

```bash
cd Day-20/QuotesApi
dotnet test Quotes.Tests.Unit
dotnet test QuotesApi.Tests --filter "FullyQualifiedName~OutboxCrashRecoveryTests"   # needs Docker
```

---

## 5. Results (2026-12-30)

```
dotnet test Quotes.Tests.Unit --filter "OutboxCrashRecoveryTests|OutboxTransactionTests|OutboxOptionsTests"
Passed!  - Failed: 0, Passed: 18, Skipped: 0, Total: 18          (new Day 20 unit tests)

dotnet test Quotes.Tests.Unit
Passed!  - Failed: 0, Passed: 222, Skipped: 0, Total: 222        (Day 19: 204)

dotnet test QuotesApi.Tests --filter "OutboxCrashRecoveryTests|TestHostStartup_AppliesEfCoreMigrations|QuoteMessagingTests"
Passed: 3 new Day 20 tests + migration test (6 migrations) + all 13 Day 19 messaging tests

dotnet test QuotesApi.Tests
Passed!  - Failed: 0, Passed: 169, Skipped: 0, Total: 169, Duration: 16 m 8 s   (Day 19: 166; +3 Day 20)
```

---

## 6. Live demo: how to run it (PowerShell)

Two PowerShell windows: **A** runs the API, **B** sends requests. Settings are
passed as **environment variables** for that window only, so `appsettings.json`
never changes. Development seeds `test@example.com` / `TestPassword123!`; your
own User Secrets dev user (Gmail) works too and gets a real email.

**Window A: RUN 1, crash switch on**
```powershell
cd C:\Users\Prachi\thinkschool\Day-20\QuotesApi\QuotesApi
Remove-Item "$env:TEMP\quotes-day20.db*" -ErrorAction SilentlyContinue
$env:ASPNETCORE_ENVIRONMENT            = "Development"
$env:ConnectionStrings__QuotesDb       = "Data Source=$env:TEMP\quotes-day20.db"
$env:Messaging__Transport              = "InMemory"      # or ServiceBus (see 7.2)
$env:Outbox__SimulateCrashAfterPublish = "true"
$env:Outbox__LockDuration              = "00:01:00"
$env:Outbox__PublishTimeout            = "00:00:10"
dotnet run --no-launch-profile --urls http://localhost:5219
```

**Window B: log in and create a quote**
```powershell
$base  = "http://localhost:5219"
$login = Invoke-RestMethod -Method Post -Uri "$base/api/auth/login" -ContentType "application/json" `
           -Body '{"email":"test@example.com","password":"TestPassword123!"}'
$h = @{ Authorization = "Bearer $($login.access_token)" }
Invoke-RestMethod -Method Post -Uri "$base/api/quotes" -Headers $h -ContentType "application/json" `
  -Body '{"author":"Day 20","text":"Survives a relay crash"}'
```
Window A: the consumers complete, then `SIMULATED CRASH ...` and `Process terminated.`

**Window A: RUN 2, crash switch off** (within the 1-minute lock, to see `Processing`)
```powershell
Remove-Item Env:Outbox__SimulateCrashAfterPublish, Env:Outbox__LockDuration, Env:Outbox__PublishTimeout
$env:Outbox__PollInterval = "00:00:05"
dotnet run --no-launch-profile --urls http://localhost:5219
```

**Window B: state before and after the lock** (log in again first, it is a new process)
```powershell
$s = Invoke-RestMethod -Uri "$base/api/dev/messaging/state" -Headers $h
$s.outbox    | Format-List id, quoteId, status, attempts, lockedUntil, publishedAt
$s.audit     | Format-Table id, messageId, quoteId
$s.processed | Format-Table messageId, consumer
Invoke-RestMethod -Uri "$base/api/dev/messaging/quotes/1/events" -Headers $h | ConvertTo-Json -Depth 5
```

**Restore:** close window A, or run
`Remove-Item Env:Outbox__*, Env:Messaging__*, Env:ConnectionStrings__QuotesDb`.
For Service Bus, also put the duplicate-detection window back to `PT10M` (section 3).

---

## 7. Live demo: results (run on 2026-12-30)

The demo was run twice against the real app: first with the **in-memory**
transport, then with **Azure Service Bus** (`sb-quotes-day19`). Both runs used
real **Azure Communication Services** email to the Gmail dev user from User
Secrets (masked here as `p***@gmail.com`).

How it was run: the script [`demo/live_demo.py`](demo/live_demo.py) does
exactly the window A / window B steps from section 6. It sets the environment
variables, starts `dotnet bin\Debug\net10.0\QuotesApi.dll`, logs in, posts the
quote, waits for the crash, restarts without the switch and polls `/state`. It
saves every console line and response. The screenshots in
[`screenshots/`](screenshots/) were rendered from that captured output by
[`demo/render_screenshots.py`](demo/render_screenshots.py). They are not screen
grabs, but the text is the real output, with only the email masked and the
token hidden.

```powershell
python live_demo.py inmemory   5231 demo-inmemory
python live_demo.py servicebus 5232 demo-servicebus
python render_screenshots.py
```

### 7.1 Run A: in-memory transport + real email

**RUN 1, crash switch on.** The quote is saved; the relay publishes (both
consumers run, and the email goes out); then the process is killed before
"Published" is saved.

![RUN 1 crash](screenshots/01-inmemory-1-crash-after-publish.png)

```
[10:34:42] POST /api/auth/login  as p***@gmail.com  -> 200 (access_token received)
[10:34:43] POST /api/quotes  -> 201
  {"id": 1, "ownerId": "2", "author": "Day 20", "text": "Survives a relay crash", ...}
[10:34:42 INF] QuoteRepository: Created quote with ID 1; event queued: True (QuoteCreated 610759de-4e10-4a7e-8851-f593f9ffe41f)
[10:34:43 INF] [audit-log@in-memory] message 610759de-... (delivery 1) completed: Audit log 1 written
[10:34:48 INF] QuoteCreatedEmailHandler: Email for quote 1 sent to p***@gmail.com in 5364 ms (... provider id 6908358b-72ee-47b9-be95-c53ce2d8c1f3)
[10:34:48 INF] [email-notifications@in-memory] message 610759de-... (delivery 1) completed: Email sent
[10:34:48 FTL] CrashAfterPublishFaultInjector: SIMULATED CRASH: outbox message 610759de-... (QuoteCreated) was accepted by the broker but is NOT marked Published. ...
Process terminated.
Simulated outbox relay crash after publishing message 610759de-4e10-4a7e-8851-f593f9ffe41f, before marking it Published.
[10:34:49] API process exited with code 2148734499 (FailFast = simulated crash)
```

**RUN 2, restarted 4 s later without the switch.** The row was **not lost**.
It is `Processing`, waiting for the dead relay's lock (`lockedUntil` = crash
time + 1 minute):

![RUN 2 processing](screenshots/02-inmemory-2-restart-row-still-processing.png)

```
[10:34:54] GET /api/dev/messaging/state  -> 200   (right after the restart)
  outbox    id=610759de-4e10-4a7e-8851-f593f9ffe41f quoteId=1 status=Processing attempts=0
            lockedUntil=2026-12-30T05:05:43.0108593Z publishedAt=None lastError=None
  audit     id=1 messageId=610759de-... quoteId=1
  processed messageId=610759de-... consumer=email-notifications
  processed messageId=610759de-... consumer=audit-log
```

**The lock expires.** The row is claimed again and published again with the
**same MessageId**. Both consumers find it in `ProcessedMessages` and skip it:

![RUN 2 recovery](screenshots/03-inmemory-3-recovery-duplicate-skipped.png)

```
[10:35:48 INF] [audit-log@in-memory] message 610759de-... (delivery 1) is a duplicate: already processed, skipped
[10:35:48 INF] [email-notifications@in-memory] message 610759de-... (delivery 1) is a duplicate: already processed, skipped
[10:35:48 INF] OutboxProcessor: Outbox message 610759de-... (QuoteCreated) published on attempt 1 in 130 ms
```

**Final state:** `Published`, still **1** audit row and **2** processed rows.
**1 email** was sent; the second delivery sent none. The quote and its event are
read through the EF Core relationship:

![RUN 2 final](screenshots/04-inmemory-4-final-state-and-relationship.png)

```
[10:35:51] GET /api/dev/messaging/state  -> 200   (after the lock expired)
  outbox    id=610759de-... quoteId=1 status=Published attempts=1
            lockedUntil=None publishedAt=2026-12-30T05:05:48.054817Z lastError=None
  audit     id=1 messageId=610759de-... quoteId=1
  processed messageId=610759de-... consumer=email-notifications
  processed messageId=610759de-... consumer=audit-log
[10:35:51] GET /api/dev/messaging/quotes/1/events  -> 200
  { "id": 1, "author": "Day 20", "events": [ { "messageId": "610759de-4e10-4a7e-8851-f593f9ffe41f",
    "type": "QuoteCreated", "status": "Published", "attempts": 1, "publishedAt": "2026-12-30T05:05:48.054817Z" } ] }
```

### 7.2 Run B: Azure Service Bus + real email

Before the run, the topic's duplicate-detection window was **reduced to 20 s**,
so the republished copy would reach the consumers and show the **consumer**
dedupe instead of being dropped by Service Bus. It was **restored to 10
minutes** straight after the run:

![window reduced and restored](screenshots/09-servicebus-duplicate-window-reduced-and-restored.png)

```powershell
az servicebus topic update -g thinkschool-rg --namespace-name sb-quotes-day19 --name quote-events --duplicate-detection-history-time-window PT20S   # -> PT20S
# ... run ...
az servicebus topic update -g thinkschool-rg --namespace-name sb-quotes-day19 --name quote-events --duplicate-detection-history-time-window PT10M   # -> PT10M
az servicebus topic show   -g thinkschool-rg --namespace-name sb-quotes-day19 --name quote-events --query duplicateDetectionHistoryTimeWindow -o tsv   # PT10M
```
The subscriptions had 0 active messages before and after the run. The 2
dead-letter messages in each are Day 19's poison tests.

RUN 1 extra settings: `Messaging__Transport=ServiceBus`,
`Messaging__FullyQualifiedNamespace=sb-quotes-day19.servicebus.windows.net`,
`Messaging__Credential=AzureCli`, `Messaging__InstanceName=day20-demo`.

**RUN 1:** `SendMessageAsync` succeeded (the message is **on the topic**), then
the process was killed. No consumer had handled it yet:

![SB RUN 1 crash](screenshots/05-servicebus-1-crash-after-publish.png)

```
[10:36:31 INF] [audit-log@day20-demo] listening on quote-events/subscriptions/audit-log (max 1 at a time)
[10:36:31 INF] [email-notifications@day20-demo] listening on quote-events/subscriptions/email-notifications (max 1 at a time)
[10:36:33 INF] QuoteRepository: Created quote with ID 1; event queued: True (QuoteCreated 5a54c37a-4428-4ed8-bb4d-a7b2a69c50ae)
[10:36:36 FTL] CrashAfterPublishFaultInjector: SIMULATED CRASH: outbox message 5a54c37a-... was accepted by the broker but is NOT marked Published. ...
Process terminated.
Simulated outbox relay crash after publishing message 5a54c37a-4428-4ed8-bb4d-a7b2a69c50ae, before marking it Published.
```

**RUN 2, restarted:** the outbox row is `Processing`. The message waited on the
topic and the consumers now handle it once (1 audit row, 1 real email):

![SB RUN 2 processing](screenshots/06-servicebus-2-restart-row-still-processing.png)

```
[10:36:42] GET /api/dev/messaging/state  -> 200   (right after the restart)
  outbox    id=5a54c37a-4428-4ed8-bb4d-a7b2a69c50ae quoteId=1 status=Processing attempts=0
            lockedUntil=2026-12-30T05:07:33.7287511Z publishedAt=None lastError=None
```

**After the lock (and past the 20 s window)** the relay republishes the same
MessageId. Service Bus delivers it, and **both consumers skip it as a
duplicate**:

![SB RUN 2 recovery](screenshots/07-servicebus-3-recovery-duplicate-skipped.png)

```
[10:36:42 INF] [audit-log@day20-demo] message 5a54c37a-... (delivery 1) completed: Audit log 1 written
[10:36:45 INF] QuoteCreatedEmailHandler: Email for quote 1 sent to p***@gmail.com in 2638 ms (... provider id 07dfe3fe-79a7-485e-9a56-d209bc7e8e39)
[10:36:45 INF] [email-notifications@day20-demo] message 5a54c37a-... (delivery 1) completed: Email sent
[10:37:35 INF] [email-notifications@day20-demo] message 5a54c37a-... (delivery 1) is a duplicate: already processed, skipped
[10:37:35 INF] [audit-log@day20-demo] message 5a54c37a-... (delivery 1) is a duplicate: already processed, skipped
[10:37:35 INF] OutboxProcessor: Outbox message 5a54c37a-... (QuoteCreated) published on attempt 1 in 268 ms
```

**Final state:** `Published`, attempts 1, **1** audit row, **2** processed rows,
**1 email**:

![SB RUN 2 final](screenshots/08-servicebus-4-final-state-and-relationship.png)

```
[10:37:39] GET /api/dev/messaging/state  -> 200   (after the lock expired)
  outbox    id=5a54c37a-... quoteId=1 status=Published attempts=1
            lockedUntil=None publishedAt=2026-12-30T05:07:35.6969202Z lastError=None
  audit     id=1 messageId=5a54c37a-... quoteId=1 handledBy=day20-demo
  processed messageId=5a54c37a-... consumer=email-notifications handledBy=day20-demo
  processed messageId=5a54c37a-... consumer=audit-log handledBy=day20-demo
```

### 7.3 What the live runs prove

| Check | In-memory | Service Bus |
|---|---|---|
| Quote + outbox row saved together (`event queued: True`, `quoteId=1` FK) | ✅ | ✅ |
| Relay killed after the publish, before mark-sent | ✅ `FailFast`, exit code 2148734499 | ✅ |
| Row survived the crash (`Processing`, not lost) | ✅ | ✅ (and the message waited on the topic) |
| Republished after the lock, **same MessageId** | ✅ after ~60 s | ✅ after ~60 s |
| Consumers skipped the copy (`is a duplicate`) | ✅ both | ✅ both |
| Exactly 1 audit row, 2 ProcessedMessages, **1 real email** | ✅ | ✅ |
| Quote -> events via the EF relationship | ✅ | ✅ |

**Restore:** the topic window is back to `PT10M` (verified).
`appsettings.json` was not touched (all demo settings were per-process
environment variables). The scratch databases are in `%TEMP%`
(`quotes-day20-demo-*.db`).

### 7.4 The emails that arrived

Gmail received **exactly two** emails, **one per run**, and none for the
republished copies:

| Received | Run | Log line | ACS provider id |
|---|---|---|---|
| 10:34 AM ("added 2026-12-30 05:04 UTC") | A, in-memory | `Email for quote 1 sent ... 10:34:48` | `6908358b-72ee-47b9-be95-c53ce2d8c1f3` |
| 10:36 AM ("added 2026-12-30 05:06 UTC") | B, Service Bus | `Email for quote 1 sent ... 10:36:45` | `07dfe3fe-79a7-485e-9a56-d209bc7e8e39` |

Both say "Quote #1" because each run started with an empty database. Gmail
filed them as spam (Azure's managed `azurecomm.net` test domain has no sender
reputation), which has nothing to do with the app.

![Email from the Service Bus run](screenshots/gmail_ss.png)
