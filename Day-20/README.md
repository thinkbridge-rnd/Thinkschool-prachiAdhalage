# Day 20: The outbox pattern

> **Assignment:** A DB write and a queue publish must not diverge. Implement the
> transactional outbox: write the domain change + an outbox row in one EF
> transaction, then a relay publishes and marks sent. Prove no message is lost
> if the publish step crashes.
>
> **Exercise:** Paste the outbox table + relay. Describe the crash scenario you
> tested and why no message is lost or duplicated (at-least-once + idempotent
> consumer).

| Exercise asks for | Section |
|---|---|
| The outbox table | [1](#1-the-outbox-table) |
| Domain change + outbox row in one EF transaction | [2](#2-domain-change--outbox-row-in-one-ef-transaction) |
| The relay (publish, then mark sent) | [3](#3-the-relay) |
| The crash scenario I tested | [4](#4-the-crash-scenario-i-tested) |
| Why no message is lost or duplicated | [5](#5-why-no-message-is-lost-or-duplicated) |
| Proof: live run, screenshots, the email | [6](#6-proof-live-run-screenshots-email) |

Everything else (every changed file, all tests, settings) is in
[IMPLEMENTATION.md](IMPLEMENTATION.md).

---

## 1. The outbox table

### SQL (SQL Server; SQLite has the same columns)

```sql
CREATE TABLE [OutboxMessages] (
    [Id]            uniqueidentifier NOT NULL,   -- = Service Bus MessageId, the same on every retry
    [Type]          nvarchar(100)    NOT NULL,   -- "QuoteCreated" (sent as the Service Bus Subject)
    [Payload]       nvarchar(max)    NOT NULL,   -- the QuoteCreatedV1 event as JSON
    [CorrelationId] nvarchar(100)    NULL,       -- trace id of the HTTP request
    [Status]        nvarchar(20)     NOT NULL,   -- Pending | Processing | Published | Failed
    [Attempts]      int              NOT NULL,
    [CreatedAt]     datetime2        NOT NULL,
    [NextAttemptAt] datetime2        NOT NULL,   -- retry backoff
    [LockedUntil]   datetime2        NULL,       -- the relay's claim; EF concurrency token
    [PublishedAt]   datetime2        NULL,       -- "marked sent"
    [LastError]     nvarchar(1000)   NULL,
    [QuoteId]       int              NULL,       -- FK to the quote this event is about
    CONSTRAINT [PK_OutboxMessages] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_OutboxMessages_Quotes_QuoteId] FOREIGN KEY ([QuoteId])
        REFERENCES [Quotes] ([Id])               -- ON DELETE RESTRICT
);
CREATE INDEX [IX_OutboxMessages_Status_NextAttemptAt] ON [OutboxMessages] ([Status], [NextAttemptAt]);
CREATE INDEX [IX_OutboxMessages_QuoteId]              ON [OutboxMessages] ([QuoteId]);
```

A row's life:

```
Pending ──claim──► Processing ──publish OK + saved──► Published
   ▲                   │  │
   │   publish fails   │  └── relay crashes: stays Processing until LockedUntil passes, then claimed again
   └───── (backoff) ───┘
                       └── fails MaxAttempts times ──► Failed
```

### Entity (`Messaging/OutboxMessage.cs`, shortened)

```csharp
public class OutboxMessage
{
    public Guid Id { get; private set; }                 // Service Bus MessageId
    public string Type { get; private set; }             // QuoteCreated
    public string Payload { get; private set; }          // event JSON
    public string? CorrelationId { get; private set; }
    public OutboxMessageStatus Status { get; private set; }
    public int Attempts { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime NextAttemptAt { get; private set; }
    public DateTime? LockedUntil { get; private set; }
    public DateTime? PublishedAt { get; private set; }
    public string? LastError { get; private set; }

    public int? QuoteId { get; private set; }            // FK  (EF Core relationship)
    public Quote? Quote { get; private set; }            // navigation

    public static OutboxMessage ForQuoteCreated(Quote quote, DateTimeOffset now, string? correlationId)
    {
        var id = Guid.NewGuid();                          // EventId = MessageId = row Id
        var @event = new QuoteCreatedV1(id, quote.Id, quote.OwnerId, quote.Author, quote.Text, ...);
        var message = Create(MessageTypes.QuoteCreated, MessageJson.Serialize(@event), now, correlationId, id);
        message.QuoteId = quote.Id;
        return message;
    }

    public void MarkPublished(DateTimeOffset now)
    {
        Attempts++;
        Status = OutboxMessageStatus.Published;
        PublishedAt = now.UtcDateTime;
        LockedUntil = null;
        LastError = null;
    }

    public void RecordFailure(string error, DateTimeOffset now, int maxAttempts, TimeSpan retryBaseDelay)
    {
        Attempts++;
        LockedUntil = null;
        LastError = error;
        if (Attempts >= maxAttempts) { Status = OutboxMessageStatus.Failed; return; }
        Status = OutboxMessageStatus.Pending;
        NextAttemptAt = now.UtcDateTime + retryBaseDelay * Math.Pow(2, Attempts - 1);  // exponential backoff
    }
}
```

### EF Core mapping (`QuotesDbContext.cs`)

```csharp
modelBuilder.Entity<OutboxMessage>(entity =>
{
    entity.HasKey(m => m.Id);
    entity.Property(m => m.Id).ValueGeneratedNever();
    entity.Property(m => m.Type).IsRequired().HasMaxLength(OutboxMessage.MaxTypeLength);
    entity.Property(m => m.Payload).IsRequired();
    entity.Property(m => m.Status).HasConversion<string>().HasMaxLength(20);

    // The relay's query: due Pending rows (and expired Processing ones).
    entity.HasIndex(m => new { m.Status, m.NextAttemptAt })
        .HasDatabaseName("IX_OutboxMessages_Status_NextAttemptAt");

    // EF Core relationship: one quote has many outbox events.
    entity.HasOne(m => m.Quote)
        .WithMany(q => q.OutboxMessages)
        .HasForeignKey(m => m.QuoteId)
        .IsRequired(false)
        .OnDelete(DeleteBehavior.Restrict);

    // Optimistic concurrency: "mark sent" only succeeds for the relay that still owns the claim.
    entity.Property(m => m.LockedUntil).IsConcurrencyToken();
});
```

---

## 2. Domain change + outbox row in one EF transaction

`POST /api/quotes` → `QuoteRepository.AddAsync`:

```csharp
var strategy = _context.Database.CreateExecutionStrategy();   // SQL Server retry policy
var (saved, outboxMessage) = await strategy.ExecuteAsync(async () =>
{
    var toSave = quote;
    if (attempt++ > 0) { _context.ChangeTracker.Clear(); toSave = quote.CopyForRetry(); }

    await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);

    _context.Quotes.Add(toSave);
    await _context.SaveChangesAsync(cancellationToken);   // INSERT quote: its Id is now known

    var message = createEvent(toSave);                    // OutboxMessage.ForQuoteCreated(...), QuoteId = FK
    _context.OutboxMessages.Add(message);
    await _context.SaveChangesAsync(cancellationToken);   // INSERT outbox row

    await transaction.CommitAsync(cancellationToken);     // both rows, or neither
    return (toSave, message);
});
// after the commit: OutboxSignal.Notify() wakes the relay; the request returns 201
```

There are two `SaveChanges` calls because the event JSON contains the quote's
database id. Both run inside **one** transaction, so if anything fails before
`Commit`, both INSERTs are rolled back. The request never talks to the broker,
so a slow or broken broker never slows down or fails the request.

---

## 3. The relay

### The loop (`Messaging/OutboxPublisherWorker.cs`, a `BackgroundService`)

```csharp
protected override async Task ExecuteAsync(CancellationToken stoppingToken)
{
    while (!stoppingToken.IsCancellationRequested)
    {
        var handled = await RunPassAsync(stoppingToken);   // new DI scope -> OutboxProcessor.ProcessDueAsync

        if (handled >= _options.BatchSize)
            continue;                                      // there may be more: go again at once

        await WaitForWorkAsync(stoppingToken);             // until POST /api/quotes signals, or PollInterval
    }
}
// RunPassAsync catches and logs any exception: one failed (or crashed) pass never stops the host.
```

### One pass (`Messaging/OutboxProcessor.cs`)

```csharp
public async Task<int> ProcessDueAsync(CancellationToken stoppingToken)
{
    var now = _clock.UtcNow.UtcDateTime;

    // 1. Due rows: Pending and due, OR Processing whose lock expired (its relay crashed).
    var dueIds = await _db.OutboxMessages
        .AsNoTracking()
        .Where(m =>
            (m.Status == OutboxMessageStatus.Pending && m.NextAttemptAt <= now) ||
            (m.Status == OutboxMessageStatus.Processing && m.LockedUntil <= now))
        .OrderBy(m => m.CreatedAt)
        .Select(m => m.Id)
        .Take(_options.BatchSize)
        .ToListAsync(stoppingToken);

    var handled = 0;
    foreach (var id in dueIds)
    {
        if (stoppingToken.IsCancellationRequested) break;      // graceful shutdown
        if (!await TryClaimAsync(id, stoppingToken)) continue; // another relay took it
        await PublishClaimedAsync(id);
        handled++;
    }
    return handled;
}

// 2. Claim: a conditional UPDATE. Only one relay can win it.
private async Task<bool> TryClaimAsync(Guid id, CancellationToken cancellationToken)
{
    var now = _clock.UtcNow.UtcDateTime;
    var lockedUntil = now + _options.LockDuration;

    var claimed = await _db.OutboxMessages
        .Where(m => m.Id == id &&
            ((m.Status == OutboxMessageStatus.Pending && m.NextAttemptAt <= now) ||
             (m.Status == OutboxMessageStatus.Processing && m.LockedUntil <= now)))
        .ExecuteUpdateAsync(s => s
            .SetProperty(m => m.Status, OutboxMessageStatus.Processing)
            .SetProperty(m => m.LockedUntil, lockedUntil),
            cancellationToken);

    return claimed == 1;
}

// 3. Publish, then mark sent.
private async Task PublishClaimedAsync(Guid id)
{
    var message = await _db.OutboxMessages.SingleAsync(m => m.Id == id); // LockedUntil = my claim

    _faults.BeforePublish(message);              // crash point 1 (tests / live demo only)

    Exception? publishError = null;
    using (var publishTimeout = new CancellationTokenSource(_options.PublishTimeout))
    {
        try   { await _publisher.PublishAsync(message, publishTimeout.Token); }  // MessageId = message.Id
        catch (Exception ex) { publishError = ex; }
    }

    if (publishError is null)
    {
        _faults.AfterPublish(message);           // crash point 2: broker HAS it, DB says Processing

        message.MarkPublished(_clock.UtcNow);    // "mark sent"
        if (!await TrySaveOwnedAsync(message)) return;
        _logger.LogInformation("Outbox message {MessageId} ({Type}) published on attempt {Attempt} ...");
        return;
    }

    message.RecordFailure(error, _clock.UtcNow, _options.MaxAttempts, _options.RetryBaseDelay);
    await TrySaveOwnedAsync(message);            // back to Pending with backoff, or Failed
}

// UPDATE ... WHERE Id = @id AND LockedUntil = @myClaim (concurrency token).
private async Task<bool> TrySaveOwnedAsync(OutboxMessage message)
{
    try { await _db.SaveChangesAsync(CancellationToken.None); return true; }
    catch (DbUpdateConcurrencyException)
    {
        // My lock expired and another relay took the row over: keep its result, drop mine.
        _db.Entry(message).State = EntityState.Detached;
        return false;
    }
}
```

The publisher (`ServiceBusEventPublisher`) sends the row as
`new ServiceBusMessage(payload) { MessageId = row.Id, Subject = row.Type }`. The
**MessageId is the outbox row's Guid**, so it's the same on every retry.

---

## 4. The crash scenario I tested

**The relay is killed after the broker accepted the message and before the row
was marked `Published`.** This is the worst moment: the message is out, but
the database still says it isn't.

```
10:36:33  POST /api/quotes        Quote 1 + OutboxMessage 5a54c37a-... committed (Pending)
10:36:33  relay claims the row    Status = Processing, LockedUntil = 10:37:33
10:36:36  relay publishes         Service Bus HAS the message
10:36:36  *** CRASH ***           Environment.FailFast: "Published" never saved
10:36:40  app restarted           row still Processing, still locked: nobody touches it
10:36:42  consumers               receive the original from the topic: 1 audit row, 1 email
10:37:35  lock expired            relay claims the row again, publishes AGAIN, same MessageId
10:37:35  consumers               "is a duplicate: already processed, skipped" (both)
10:37:35  relay                   Status = Published, Attempts = 1
```

### How it was tested

**Live, on the real app, twice** (section 6): once with the in-memory transport
and once with **Azure Service Bus**, both with real email. A Development-only
switch, `Outbox:SimulateCrashAfterPublish=true`, makes the relay call
`Environment.FailFast` at crash point 2. That is a real process kill: no
`finally`, no graceful shutdown, no `SaveChanges`.

**Automated:** the same crash is triggered by a test fault injector that throws
at crash point 1 or 2. Nothing is saved, exactly like a dead process.

| Test | Where | Proves |
|---|---|---|
| `RelayCrashesAfterPublish_BeforeMarkSent_MessageIsRepublishedAfterTheLock_AndConsumedOnce` | integration: real SQL Server, real host and relay | `Processing` after the crash; untouched while locked; `Published` after it; **1 email, 1 audit row, 2 ProcessedMessages** |
| `CrashAfterPublish_WithTheRealConsumers_NothingIsLost_AndNothingIsHandledTwice` | unit (SQLite) | the same with the real audit and email consumers |
| `CrashAfterPublish_BeforeMarkSent_RowStaysProcessing_ThenIsRepublishedWithTheSameMessageId` | unit | sent twice with the **same** MessageId, never a third time |
| `CrashBeforePublish_NothingWasSent_RowIsRecovered_AndPublishedExactlyOnce` | unit | crash between the claim and the publish |
| `CrashAfterPublish_OtherRowsInTheBatchAreNotLost` | unit | rows behind the crashed one are not held up |
| `Worker_SurvivesARelayCrash_AndARestartedWorkerFinishesTheRow` | unit | a new worker (the app after a restart) recovers from the table alone |
| `SlowRelayWhoseLockExpired_CannotOverwriteTheRelayThatTookOver` (+ failure variant) | unit | the concurrency token stops a stale relay from overwriting the newer result (fails without the token: checked) |
| `CreateQuote_WhenTheOutboxInsertFails_Returns500_AndNeitherTheQuoteNorTheEventIsSaved` | integration | the DB write and the event can't diverge: both rows or neither |

Results: **222/222 unit** and **169/169 integration** tests pass.

---

## 5. Why no message is lost or duplicated

### No message is lost: at-least-once

1. **The event is written in the same transaction as the quote.** If the quote
   exists, its event exists. If the transaction fails, neither does. There is
   no moment where the quote is saved and the event isn't.
2. **The outbox table, not the relay's memory, is the queue.** A crash at any
   point leaves the row in the table.
3. **"Published" is saved only *after* the broker accepted the message.** A
   crash before that save leaves the row `Pending` or `Processing`, and both
   are picked up again:
   * `Pending`: on the next pass;
   * `Processing`: once `LockedUntil` has passed (the dead relay's claim expires).
4. A failed publish is retried with exponential backoff, and only marked
   `Failed` after `MaxAttempts`. It is still in the table, never silently dropped.

The cost of this is that **the same message can be published more than once**
(crash after the publish, before the save). That is what **at-least-once**
means: never zero times, sometimes twice.

### Nothing is done twice: idempotent consumer

1. **Same MessageId on every publish.** The id is the outbox row's Guid, so a
   republished message is recognisable.
2. **Service Bus duplicate detection** (10-minute window on the topic) drops a
   second copy with the same MessageId that arrives within the window.
3. **Each consumer remembers what it has handled.** Before doing any work, it
   checks `ProcessedMessages`, whose primary key is `(MessageId, Consumer)`:

   ```csharp
   // QuoteCreatedAuditHandler.HandleAsync
   if (await _processed.ExistsAsync(message.MessageId, Name, cancellationToken))
       return HandleResult.Duplicate();                       // seen it: skip

   _db.ProcessedMessages.Add(new ProcessedMessage(message.MessageId, Name, now, _instance));
   _db.AuditLogs.Add(AuditLogEntry.From(message, @event, now, _instance));
   await _db.SaveChangesAsync(cancellationToken);             // both rows or neither
   // two deliveries at the same moment: the primary key lets only one insert win -> the other is Duplicate
   ```

   The audit row and its `ProcessedMessages` key are written in one
   transaction, and `AuditLogs.MessageId` is also unique. A repeat can never add
   a second audit row.
4. **Only one relay can finish a row.** The concurrency token on `LockedUntil`
   means a relay that lost its claim can't overwrite the result of the relay
   that took over.

**At-least-once delivery plus an idempotent consumer makes each event
effectively processed once.** The live runs show it: the message was
**published twice** and **acted on once**.


---

## 6. Proof: live run, screenshots, email

Run on 2026-12-30, on the real app. Full commands and output:
[IMPLEMENTATION.md section 7](IMPLEMENTATION.md#7-live-demo-results-run-on-2026-12-30).

### Azure Service Bus run

**1. Crash after the publish:** the quote and event are saved, the message is
sent to the topic, then `FailFast` kills the process.
![Crash after publish](screenshots/05-servicebus-1-crash-after-publish.png)

**2. After the restart the row is still `Processing`:** not lost, waiting for
the dead relay's lock.
![Row still processing](screenshots/06-servicebus-2-restart-row-still-processing.png)

**3. The consumers handle the original once (1 audit row, 1 email). After the
lock the relay republishes the same MessageId, and both consumers skip it as a
duplicate.**
![Republished, duplicate skipped](screenshots/07-servicebus-3-recovery-duplicate-skipped.png)

**4. Final state:** `Published`, attempts 1, 1 audit row, 2 processed rows. The
quote and its event are linked through the EF relationship.
![Final state](screenshots/08-servicebus-4-final-state-and-relationship.png)

**5. The one email that arrived** (10:36 AM = 05:06 UTC, the Service Bus run).
The republished message sent **no second email**.
![Email received](screenshots/gmail_ss.png)

**6. Duplicate-detection window:** reduced to 20 s for the test (so the copy
reached the consumers), then restored to 10 minutes.
![Window reduced and restored](screenshots/09-servicebus-duplicate-window-reduced-and-restored.png)

### In-memory run (same steps, no Azure)

| Step | Screenshot |
|---|---|
| Crash after the publish | [01-inmemory-1-crash-after-publish.png](screenshots/01-inmemory-1-crash-after-publish.png) |
| Row still `Processing` after the restart | [02-inmemory-2-restart-row-still-processing.png](screenshots/02-inmemory-2-restart-row-still-processing.png) |
| Republished, duplicate skipped | [03-inmemory-3-recovery-duplicate-skipped.png](screenshots/03-inmemory-3-recovery-duplicate-skipped.png) |
| Final state + relationship | [04-inmemory-4-final-state-and-relationship.png](screenshots/04-inmemory-4-final-state-and-relationship.png) |

The in-memory run sent its own single email at 10:34 AM (05:04 UTC). Each run
started with an empty database, so both quotes are "#1": **one email per run,
none for the republished copies.**
