# Day 19: Azure Service Bus topic, two subscriptions, idempotent consumers, dead-letter queue

**Assignment:** publish to a Service Bus topic with two subscriptions, consume
with a competing-consumer worker, make handlers idempotent (dedupe on a message
id), and show the dead-letter queue (DLQ) catching a poison message.

**What was built:** the Day 18 email feature becomes event-driven.
`POST /api/quotes` saves the quote and a `QuoteCreated` event in one database
transaction (outbox). A background publisher sends the event to the topic
`quote-events`. Two subscriptions each get their own copy:

| Subscription | Consumer | Does |
|---|---|---|
| `email-notifications` | `QuoteCreatedEmailHandler` | emails the quote owner (Day 18 email code, reused) |
| `audit-log` | `QuoteCreatedAuditHandler` | writes a row to the new `AuditLogs` table |

Branch `day-19`, created from `organization/main` (`f2e13ae`, which already
contains Day 18). `Day-19/` is a copy of the committed `Day-18/` folder.
Nothing was committed or pushed. Event Grid and deployment are not part of this
change.

**Status:** code, Azure resources, unit and integration tests are done
(results in section 8). The live run against Azure is yours to do: step by
step in section 9.

---

## 1. How it works

### 1.1 Flowchart

```mermaid
flowchart TD
    A["Angular / curl<br/>POST /api/auth/login"] --> B["JWT access token<br/>(NameIdentifier = Users.Id)"]
    B --> C["POST /api/quotes<br/>Bearer token"]
    C --> D{"valid?"}
    D -- no --> D1["400 / 401<br/>nothing saved"]
    D -- yes --> E["ONE database transaction<br/>1. INSERT Quotes<br/>2. INSERT OutboxMessages<br/>(Id = Guid, Type = QuoteCreated, Payload = JSON)"]
    E --> F["201 Created<br/>(request ends here)"]
    E --> G["OutboxSignal.Notify()<br/>wake the publisher"]
    G --> H["OutboxPublisherWorker<br/>(BackgroundService, Day 18 loop)"]
    H --> I["claim row: Pending to Processing"]
    I --> J["ServiceBusSender.SendMessageAsync<br/>MessageId = outbox Guid<br/>Subject = QuoteCreated"]
    J -- fails --> J1["row back to Pending<br/>retry with backoff"]
    J -- ok --> K["row = Published"]
    J --> T[("topic quote-events<br/>duplicate detection 10 min")]
    T --> S1[("subscription<br/>email-notifications")]
    T --> S2[("subscription<br/>audit-log")]
    S1 --> W1["ServiceBusConsumerWorker&lt;Email&gt;<br/>one per API instance<br/>(competing consumers)"]
    S2 --> W2["ServiceBusConsumerWorker&lt;Audit&gt;<br/>one per API instance"]
    W1 --> P1{"poison?<br/>bad JSON, bad quoteId,<br/>unknown Subject,<br/>quote not found"}
    P1 -- yes --> DLQ1[("email-notifications<br/>$deadletterqueue")]
    P1 -- no --> X1{"MessageId already in<br/>ProcessedMessages<br/>for email?"}
    X1 -- yes --> C1["Complete (duplicate, no email)"]
    X1 -- no --> E1["look up owner email in Users<br/>send via ACS<br/>INSERT ProcessedMessages<br/>Complete"]
    E1 -- ACS down --> R1["Abandon, redelivered<br/>after 3 deliveries the DLQ"]
    R1 --> DLQ1
    W2 --> P2{"poison?"}
    P2 -- yes --> DLQ2[("audit-log<br/>$deadletterqueue")]
    P2 -- no --> X2{"MessageId already in<br/>ProcessedMessages<br/>for audit?"}
    X2 -- yes --> C2["Complete (duplicate)"]
    X2 -- no --> E2["ONE transaction:<br/>INSERT ProcessedMessages + AuditLogs<br/>Complete"]
```

### 1.2 What changed from Day 18

```
Day 18:  POST /quotes -> Quote + QuoteNotification row (1 transaction) -> worker -> ACS email
Day 19:  POST /quotes -> Quote + OutboxMessage row     (1 transaction) -> worker -> Service Bus topic
                                                                     -> email-notifications -> email consumer -> ACS
                                                                     -> audit-log           -> audit consumer -> AuditLogs
```

* **Outbox generalised.** Day 18's `QuoteNotifications` row said *"send an email
  to this address"*. Day 19's `OutboxMessages` row says *"this happened"* (`Type`
  + JSON `Payload`). No recipient: the email consumer looks it up, and the audit
  consumer doesn't need one.
* **Same worker loop.** The BackgroundService, the wake-up signal, the claim,
  the backoff and the graceful shutdown are the Day 18 code; only the work per
  row changed (publish instead of email).
* **Same email code.** Owner lookup, HTML-encoded email builder, ACS sender.
  The email is now built from the event, not from a database row.

### 1.3 Event contract (`QuoteCreatedV1`)

```json
{
  "eventId":   "7f3a...c21",          // = outbox Id = Service Bus MessageId
  "quoteId":   12,
  "ownerId":   "2",
  "author":    "Rumi",
  "text":      "...",
  "createdAt": "2026-12-29T10:00:00+00:00"
}
```

Service Bus message: `MessageId` = outbox Guid, `Subject` = `QuoteCreated`,
`ContentType` = `application/json`, `CorrelationId` = the request's trace id,
application property `eventVersion = 1`.

### 1.4 Idempotency: two layers, both keyed on the MessageId

| Layer | Where | Protects against |
|---|---|---|
| 1. Duplicate detection | the topic (10-minute window) | the **publisher** sending the same outbox row twice (crash after send, before "Published" was saved) |
| 2. `ProcessedMessages` table, primary key (`MessageId`, `Consumer`) | each consumer | the **broker** delivering a message again (lock lost, crash before Complete, replay after the window) |

* **Audit consumer: exactly once in effect.** The `ProcessedMessages` row and
  the `AuditLogs` row are inserted by one `SaveChanges`, which is one transaction.
  A second delivery either sees the key and completes without changes, or (two
  deliveries at the same moment) hits the primary key and its insert rolls back.
  `AuditLogs.MessageId` also has a unique index.
* **Email consumer: at least once.** It checks the key, sends, then records it.
  An email can't be part of a database transaction, so a crash between "sent"
  and "recorded" sends it again on redelivery. This is the same honest trade-off
  as Day 18; the window is a few milliseconds.
* The key is **per consumer**: the same MessageId is recorded once by `audit-log`
  and once by `email-notifications`.

### 1.5 Poison messages and the DLQ

Both subscriptions have `max-delivery-count = 3`.

| Failure | Example | Consumer does | Ends in DLQ with reason |
|---|---|---|---|
| permanent | body isn't JSON, `quoteId: "abc"`, missing fields | `DeadLetterMessageAsync` at once | `InvalidPayload` |
| permanent | `Subject` isn't `QuoteCreated` | dead-letter at once | `UnsupportedMessageType` |
| permanent (email only) | quote id that never existed | dead-letter at once | `QuoteNotFound` |
| temporary | ACS down, SQL timeout, any exception | `Abandon` (delivered again) | after the 3rd delivery Service Bus moves it itself: `MaxDeliveryCountExceeded` |

### 1.6 Competing consumers

Every API instance runs one `ServiceBusProcessor` per subscription. Service Bus
locks each message to one receiver, so two instances on the same subscription
**share** the messages and each one is handled once. Each instance logs its name
(`[email-notifications@api-1]`) and writes it to `AuditLogs.HandledBy` and
`ProcessedMessages.HandledBy`, so you can see who took what. `PrefetchCount = 0`
stops one instance from grabbing messages the other could take.

### 1.7 Graceful shutdown

* **Outbox publisher:** the Day 18 behaviour. It stops claiming rows, lets the
  publish in progress finish (bounded by `PublishTimeout`) and saves its result.
  Rows not reached stay `Pending`.
* **Consumers:** `StopAsync` calls `StopProcessingAsync`: no new messages, and
  it waits for the handlers in progress, which then settle their message. The
  email send has its own timeout and isn't cancelled by shutdown. A message
  never settled is unlocked when its lock expires and redelivered, possibly to
  the other instance.
* `HostOptions.ShutdownTimeout` is raised to the longest of `PublishTimeout` and
  `Email:SendTimeout`, plus 10 seconds.

---

## 2. Azure setup (done from the terminal)

Tenant `a5cfd5f8-...` (your personal Free Trial subscription `428c8d92-...`,
spending limit on), resource group `thinkschool-rg`, region Central India.
Git Bash, with `export MSYS_NO_PATHCONV=1` so `/subscriptions/...` ids aren't
rewritten into Windows paths.

```bash
# 0. Checks: right tenant and subscription, token for Service Bus
az account show --query "{tenant:tenantId,sub:id,user:user.name}" -o json
az account get-access-token --resource https://servicebus.azure.net --query expiresOn -o tsv

# 1. Resource provider (was NotRegistered)
az provider register --namespace Microsoft.ServiceBus --wait
az provider show -n Microsoft.ServiceBus --query registrationState -o tsv        # Registered

# 2. Namespace. Standard tier: Basic has queues only, no topics.
az servicebus namespace exists --name sb-quotes-day19 -o json                    # nameAvailable: true
az servicebus namespace create --resource-group thinkschool-rg --name sb-quotes-day19 \
  --location centralindia --sku Standard
#   endpoint  https://sb-quotes-day19.servicebus.windows.net:443/
#   status    Active
#   disableLocalAuth false (shared-access keys exist but the app never uses them)

# 3. Topic with duplicate detection (window 10 minutes), messages live 7 days
az servicebus topic create -g thinkschool-rg --namespace-name sb-quotes-day19 --name quote-events \
  --enable-duplicate-detection true --duplicate-detection-history-time-window PT10M \
  --default-message-time-to-live P7D

# 4. Two subscriptions: 3 deliveries then DLQ, 1-minute lock, expired messages to DLQ too
for SUB in email-notifications audit-log; do
  az servicebus topic subscription create -g thinkschool-rg --namespace-name sb-quotes-day19 \
    --topic-name quote-events --name $SUB \
    --max-delivery-count 3 --lock-duration PT1M --enable-dead-lettering-on-message-expiration true
done

# 5. Data-plane roles for your account, on the namespace only (Entra sign-in, no keys)
ME=$(az ad signed-in-user show --query id -o tsv)                                 # d77dfe41-...
NSID=$(az servicebus namespace show -g thinkschool-rg -n sb-quotes-day19 --query id -o tsv)
az role assignment create --assignee-object-id $ME --assignee-principal-type User \
  --role "Azure Service Bus Data Sender"   --scope $NSID
az role assignment create --assignee-object-id $ME --assignee-principal-type User \
  --role "Azure Service Bus Data Receiver" --scope $NSID
az role assignment list --scope $NSID --query "[].{role:roleDefinitionName,principal:principalType}" -o table
#   Azure Service Bus Data Sender    User
#   Azure Service Bus Data Receiver  User
```

Results:

| Resource | Value |
|---|---|
| Namespace | `sb-quotes-day19` (Standard, Central India) |
| Host name | `sb-quotes-day19.servicebus.windows.net` |
| Topic | `quote-events`, duplicate detection `PT10M`, TTL `P7D` |
| Subscriptions | `email-notifications`, `audit-log`: max delivery 3, lock `PT1M`, DLQ on expiry |
| Roles (you) | Azure Service Bus Data Sender + Data Receiver, scope = namespace |

Day 18's ACS email resources (`acs-quotes-day18`) are reused as they are.

**Cost:** Standard has a base charge of about $10 a month, paid from the Free
Trial credit. Delete it when you are done:
`az servicebus namespace delete -g thinkschool-rg -n sb-quotes-day19`.

---

## 3. Local configuration (User Secrets, not in git)

`appsettings.json` defaults to `Messaging:Transport = InMemory` (no Azure). To
use Service Bus locally, run these once. The project shares its `UserSecretsId`
with Day 17/18; those days ignore the `Messaging` section.

```bash
cd Day-19/QuotesApi/QuotesApi
dotnet user-secrets set "Messaging:Transport" "ServiceBus"
dotnet user-secrets set "Messaging:FullyQualifiedNamespace" "sb-quotes-day19.servicebus.windows.net"
dotnet user-secrets set "Messaging:Credential" "AzureCli"
dotnet user-secrets set "Messaging:TenantId" "a5cfd5f8-e99d-41c7-915e-fb012deb6b8f"
dotnet user-secrets list     # Email:* and DevUser:* from Day 18 are already there
```

The Day 18 secrets (`Email:Provider=Acs`, `Email:Endpoint`, `Email:SenderAddress`,
`Email:Credential=AzureCli`, `Email:TenantId`, `DevUser:Email`, `DevUser:Password`)
are still used by Day 19.

Settings (all in `appsettings.json` except the secrets above):

| Section | Key | Default | Meaning |
|---|---|---|---|
| `Messaging` | `Transport` | `InMemory` | `ServiceBus` to use Azure |
| | `FullyQualifiedNamespace` | — | host name only |
| | `TopicName` / `EmailSubscription` / `AuditSubscription` | `quote-events` / `email-notifications` / `audit-log` | |
| | `Credential` / `TenantId` | `Default` | `AzureCli` locally |
| | `EnableConsumers` | `true` | `false` = publish-only instance |
| | `MaxConcurrentCalls` | `1` | messages in parallel per instance per subscription |
| | `MaxDeliveryCount` | `3` | must match Azure; only for the "last attempt" log |
| | `InstanceName` | machine-pid | shown in logs and audit rows |
| `Outbox` | `PollInterval`, `MaxAttempts`, `RetryBaseDelay`, `LockDuration`, `PublishTimeout`, `BatchSize` | 30s, 5, 30s, 5m, 30s, 10 | Day 18 worker settings, moved from `Email` |
| `Email` | `Enabled`, `Provider`, `SendTimeout`, ... | | the outbox settings moved out |

---

## 4. Code changes (all in `Day-19/QuotesApi`)

### New files

| File | What |
|---|---|
| `QuotesApi/Messaging/OutboxMessage.cs` | outbox row (Guid Id = MessageId, Type, Payload, CorrelationId, Status, Attempts, backoff, lock); `ForQuoteCreated(quote)` |
| `QuotesApi/Messaging/QuoteCreatedV1.cs` | event contract, `MessageTypes.QuoteCreated`, shared JSON options |
| `QuotesApi/Messaging/MessageHandling.cs` | `InboundMessage`, `HandleResult` (Completed / Duplicate / Retry / DeadLetter), `IMessageHandler`, dead-letter reasons |
| `QuotesApi/Messaging/QuoteCreatedReader.cs` | parses the event or says why it is poison |
| `QuotesApi/Messaging/QuoteCreatedEmailHandler.cs` | consumer 1: dedupe, quote exists?, owner email, send, record |
| `QuotesApi/Messaging/QuoteCreatedAuditHandler.cs` | consumer 2: dedupe, AuditLogs + ProcessedMessages in one transaction |
| `QuotesApi/Messaging/ProcessedMessage.cs` | idempotency key entity + `ProcessedMessageStore` |
| `QuotesApi/Messaging/AuditLogEntry.cs` | `AuditLogs` entity |
| `QuotesApi/Messaging/IEventPublisher.cs` | publish one outbox row |
| `QuotesApi/Messaging/ServiceBusEventPublisher.cs` | `ServiceBusSender`, MessageId = outbox Id |
| `QuotesApi/Messaging/InMemoryEventPublisher.cs` | no-broker transport (default and tests): calls both handlers directly |
| `QuotesApi/Messaging/OutboxProcessor.cs` | one pass: claim, publish, record (Day 18 processor, generalised) |
| `QuotesApi/Messaging/OutboxPublisherWorker.cs` | the BackgroundService (Day 18 loop) |
| `QuotesApi/Messaging/OutboxSignal.cs` | wake-up channel (Day 18 signal, renamed) |
| `QuotesApi/Messaging/ServiceBusConsumerWorker.cs` | competing consumer: `ServiceBusProcessor`, explicit Complete / Abandon / DeadLetter, clean stop |
| `QuotesApi/Messaging/MessagingServiceCollectionExtensions.cs` | options, `ServiceBusClient` (Entra), sender, two consumer workers, publisher, shutdown timeout |
| `QuotesApi/Messaging/MessagingDevEndpoints.cs` | Development-only: poison, replay, dead-letter peek, state |
| `QuotesApi/Configuration/MessagingOptions.cs` | `MessagingOptions` + `OutboxOptions` |
| `QuotesApi/Configuration/AzureCredentialKind.cs` | shared credential choice (AzureCli / ManagedIdentity / Default) for ACS and Service Bus |
| `QuotesApi/Migrations/20261229074323_AddServiceBusMessaging(.Designer).cs` | SQLite migration |
| `QuotesApi.Tests/SqlServerMigrations/20261229074756_AddServiceBusMessaging(.Designer).cs` | SQL Server migration |
| `QuotesApi.Tests/QuoteMessagingTests.cs` | integration tests (section 7) |
| `Quotes.Tests.Unit/Messaging/*.cs` | unit tests + SQLite fixture + test doubles (section 7) |

### Changed files

| File | Change |
|---|---|
| `QuotesApi/QuotesApi.csproj` | + `Azure.Messaging.ServiceBus` 7.21.0 |
| `QuotesApi/appsettings.json` | `Email` keeps only email settings; new `Outbox` and `Messaging` sections |
| `QuotesApi/Program.cs` | `AddQuoteEmail` + `AddQuoteMessaging`; maps dev endpoints in Development |
| `QuotesApi/QuoteExtensions.cs` | POST /api/quotes queues `QuoteCreated` (every quote) instead of an email row; no owner lookup in the request any more |
| `QuotesApi/IQuoteRepository.cs`, `QuoteRepository.cs` | `AddAsync(quote, createEvent)`: quote INSERT, then outbox INSERT, in one explicit transaction inside the SQL Server retry strategy |
| `QuotesApi/Quote.cs` | `CopyForRetry()` (a retried transaction adds a fresh copy) |
| `QuotesApi/QuotesDbContext.cs` | `OutboxMessages`, `ProcessedMessages`, `AuditLogs` replace `QuoteNotifications` |
| `QuotesApi/Configuration/EmailOptions.cs` | outbox settings moved to `OutboxOptions`; credential enum shared |
| `QuotesApi/Notifications/NotificationServiceCollectionExtensions.cs` | `AddQuoteEmail`: only the email pieces; the worker moved to Messaging |
| `QuotesApi/Notifications/QuoteNotificationEmailFactory.cs` | builds the email from `QuoteCreatedV1` + recipient |
| `QuotesApi/Diagnostics/QuotesTelemetry.cs` | spans `outbox.publish`, `message.handle`; messaging tags |
| `QuotesApi/Migrations/QuotesDbContextModelSnapshot.cs`, `QuotesApi.Tests/SqlServerMigrations/QuotesDbContextModelSnapshot.cs` | updated by `dotnet ef` |
| `QuotesApi.Tests/TestWebApplicationFactory.cs` | forces `Messaging:Transport=InMemory`, `Outbox:PollInterval=1s`; extra per-test settings |
| `QuotesApi.Tests/RecordingEmailSender.cs` | + `FlakyEmailSender` (fails N times, then works) |
| `QuotesApi.Tests/CorrelationLoggingTests.cs`, `CorsTests.cs`, `TracingIntegrationTests.cs` | stub repositories implement the new `AddAsync` overload |
| `QuotesApi.Tests/QuoteExtensionsTests.cs` | expects 5 migrations, the last `_AddServiceBusMessaging` |

### Deleted (Day 18 classes replaced by the Messaging ones)

`Notifications/QuoteNotification.cs`, `QuoteNotificationProcessor.cs`,
`QuoteNotificationWorker.cs`, `QuoteNotificationSignal.cs`;
`QuotesApi.Tests/QuoteNotificationTests.cs`;
`Quotes.Tests.Unit/Notifications/` (both files).

### Database

Migration `AddServiceBusMessaging` drops `QuoteNotifications` (Day 18 rows are
lost; EF warns "may result in the loss of data", expected) and creates:

| Table | Columns | Keys / indexes |
|---|---|---|
| `OutboxMessages` | Id (Guid), Type, Payload, CorrelationId, Status (text), Attempts, CreatedAt, NextAttemptAt, LockedUntil, PublishedAt, LastError | PK Id; `IX_OutboxMessages_Status_NextAttemptAt` |
| `ProcessedMessages` | MessageId (128), Consumer (100), ProcessedAt, HandledBy | **PK (MessageId, Consumer)**: the idempotency key |
| `AuditLogs` | Id, MessageId, EventType, QuoteId, OwnerId, Payload, CorrelationId, EnqueuedAt, RecordedAt, HandledBy | PK Id; unique `IX_AuditLogs_MessageId` |

```bash
cd Day-19/QuotesApi/QuotesApi
dotnet add package Azure.Messaging.ServiceBus
dotnet ef migrations add AddServiceBusMessaging            # SQLite, applied on startup

cd ..
dotnet restore QuotesApi.Tests
dotnet ef migrations add AddServiceBusMessaging \
  --project QuotesApi.Tests --startup-project QuotesApi.Tests \
  --output-dir SqlServerMigrations                          # SQL Server (tests, Azure SQL later)
```

---

## 5. The code that answers the exercise

### 5.1 Publisher (outbox row to the topic)

```csharp
// POST /api/quotes: quote and event in ONE transaction (QuoteRepository.AddAsync)
await using var transaction = await _context.Database.BeginTransactionAsync(ct);
_context.Quotes.Add(quote);
await _context.SaveChangesAsync(ct);                       // quote gets its Id
_context.OutboxMessages.Add(OutboxMessage.ForQuoteCreated(quote, now, traceId));
await _context.SaveChangesAsync(ct);
await transaction.CommitAsync(ct);

// OutboxPublisherWorker -> OutboxProcessor -> ServiceBusEventPublisher
var message = new ServiceBusMessage(BinaryData.FromString(row.Payload))
{
    MessageId     = row.Id.ToString(),   // same on every retry: duplicate detection + dedupe key
    Subject       = row.Type,            // "QuoteCreated"
    ContentType   = "application/json",
    CorrelationId = row.CorrelationId
};
await _sender.SendMessageAsync(message, publishTimeout.Token);
row.MarkPublished(now);                  // failure: RecordFailure -> Pending + backoff
```

### 5.2 Consumer (competing consumers, explicit settlement)

```csharp
_processor = _client.CreateProcessor("quote-events", subscription, new ServiceBusProcessorOptions
{
    AutoCompleteMessages = false,        // we decide: Complete / Abandon / DeadLetter
    MaxConcurrentCalls   = 1,
    ReceiveMode          = ServiceBusReceiveMode.PeekLock,
    PrefetchCount        = 0             // don't hoard messages another instance could take
});
_processor.ProcessMessageAsync += ProcessMessageAsync;
await _processor.StartProcessingAsync(stoppingToken);

// per message
HandleResult result;
try   { result = await handler.HandleAsync(ToInbound(args.Message), args.CancellationToken); }
catch (Exception ex) { result = HandleResult.Retry(ex.Message); }

switch (result.Outcome)
{
    case MessageOutcome.Completed:
    case MessageOutcome.Duplicate:  await args.CompleteMessageAsync(msg); break;
    case MessageOutcome.DeadLetter: await args.DeadLetterMessageAsync(msg, result.Reason, result.Description); break;
    default:                        await args.AbandonMessageAsync(msg); break;   // 3rd time: Service Bus -> DLQ
}

// shutdown
public override async Task StopAsync(CancellationToken ct)
{
    await _processor.StopProcessingAsync(ct);   // stop receiving, wait for handlers in progress
    await _processor.DisposeAsync();
    await base.StopAsync(ct);
}
```

### 5.3 Idempotency key handling

```csharp
// Audit consumer: both rows in ONE SaveChanges (one transaction)
if (await _processed.ExistsAsync(message.MessageId, "audit-log", ct))
    return HandleResult.Duplicate();

_db.ProcessedMessages.Add(new ProcessedMessage(message.MessageId, "audit-log", now, instance));
_db.AuditLogs.Add(AuditLogEntry.From(message, @event, now, instance));
try
{
    await _db.SaveChangesAsync(ct);
}
catch (DbUpdateException)                    // PK (MessageId, Consumer) hit: a parallel delivery won
{
    if (await _processed.ExistsAsync(message.MessageId, "audit-log", CancellationToken.None))
        return HandleResult.Duplicate();
    throw;
}
return HandleResult.Completed();

// Email consumer: check, send, record (at least once)
if (await _processed.ExistsAsync(message.MessageId, "email-notifications", ct))
    return HandleResult.Duplicate();
await _sender.SendAsync(email, sendTimeout.Token);
await _processed.TryAddAsync(new ProcessedMessage(message.MessageId, "email-notifications", now, instance), CancellationToken.None);
```

```csharp
// EF: the key that makes a second insert impossible
modelBuilder.Entity<ProcessedMessage>().HasKey(p => new { p.MessageId, p.Consumer });
```

### 5.4 Poison detection

```csharp
if (message.Subject != "QuoteCreated")
    return HandleResult.DeadLetter("UnsupportedMessageType", $"Subject '{message.Subject}' is not QuoteCreated.");
try   { parsed = message.Body.ToObjectFromJson<QuoteCreatedV1>(MessageJson.Options); }
catch (JsonException ex) { return HandleResult.DeadLetter("InvalidPayload", ex.Message); }
if (parsed is null || parsed.QuoteId <= 0 || string.IsNullOrEmpty(parsed.OwnerId) /* ... */)
    return HandleResult.DeadLetter("InvalidPayload", "quoteId must be a positive number.");
```

---

## 6. Dev-only endpoints (for the live proof)

Mapped only when `ASPNETCORE_ENVIRONMENT=Development`, and only for a signed-in
user. The first three need `Messaging:Transport=ServiceBus`; otherwise they
return 409.

| Endpoint | Does |
|---|---|
| `POST /api/dev/messaging/poison?kind=bad-quote-id` | sends a broken message to the topic. Kinds: `invalid-json`, `bad-quote-id`, `unknown-type`, `unknown-quote`, `always-fails` |
| `POST /api/dev/messaging/replay/{messageId}` | sends an outbox row again **with the same MessageId** |
| `GET /api/dev/messaging/dead-letters/{subscription}` | peeks the DLQ (reason, description, delivery count, body). The messages stay in the DLQ |
| `GET /api/dev/messaging/state` | latest outbox rows, audit rows and ProcessedMessages |

`always-fails` sets the application property `simulateFailure=true`. Only in
Development, the consumer throws on it, so you can watch deliveries 1, 2 and 3
get abandoned and Service Bus dead-letter it with `MaxDeliveryCountExceeded`.

---

## 7. Tests

### Unit tests (`Quotes.Tests.Unit/Messaging/`, no Azure, in-memory SQLite)

| File | Proves |
|---|---|
| `MessagingModelTests.cs` | outbox row lifecycle (Pending, backoff, Failed, truncation, Published); event refuses an unsaved quote; reader accepts a valid event and flags 8 kinds of poison; Service Bus message uses the outbox Id as MessageId; poison kinds; email builder from the event (HTML-encoded, link); email mask; signal coalescing; instance name |
| `OutboxPublisherTests.cs` | publish and mark Published; backoff then Failed; expired lock takeover; cancelled token claims nothing; worker publishes on signal; **graceful shutdown finishes the in-flight publish and leaves the rest Pending**; worker survives a failing pass; in-memory transport: email fails once, row retried, **audit not duplicated, one email** |
| `MessageHandlerTests.cs` | audit: one row, then Duplicate; email: one send, then Duplicate; per-consumer keys; email failure throws and records nothing (so the redelivery retries); owner without local email: completed, no send; unknown quote: DeadLetter `QuoteNotFound`; poison: DeadLetter from both, nothing written |
| `ServiceBusConsumerWorkerTests.cs` | with a mocked `ServiceBusReceiver`: Completed and Duplicate lead to Complete; DeadLetter leads to `DeadLetterMessageAsync(reason, description)`; Retry and exceptions lead to Abandon; simulated failure only in Development; message fields reach the handler |

### Integration tests (`QuotesApi.Tests/QuoteMessagingTests.cs`, real SQL Server in Docker, real JWT login)

| Test | Proves |
|---|---|
| `CreateQuote_PublishesQuoteCreated_AuditLogsIt_AndEmailsTheOwner` | POST: outbox row Published, payload has the quote id, EventId = MessageId; 1 audit row; 1 email to the owner; 2 ProcessedMessages rows (one per consumer) |
| `CreateQuote_EncodesUserTextInTheHtmlBody` | no HTML injection in the email |
| `CreateQuote_WhenEmailIsDown_Returns201_AuditStillRecorded_RowKeptForRetry` | email failure doesn't fail the request or the audit; row Pending with backoff |
| `CreateQuote_RetriedAfterEmailFailure_SendsOneEmail_AndWritesOneAuditRow` | the event is delivered twice, and each consumer handles it once |
| `SameMessageDeliveredTwice_EachConsumerHandlesItOnce` | dedupe on MessageId, both consumers |
| `SameMessageHandledConcurrently_PrimaryKeyLetsOnlyOneAuditRowIn` | 5 parallel deliveries: 1 Completed, 4 Duplicate, 1 row (real SQL Server PK) |
| `PoisonMessage_IsDeadLettered_ByBothConsumers_AndWritesNothing` (3 kinds) | poison leads to DeadLetter with the right reason |
| `EventForUnknownQuote_EmailDeadLetters_AuditRecords` | `QuoteNotFound` only for email |
| `CreateQuote_WithInvalidBody_QueuesNothing`, `_WithoutToken_QueuesNothing` | no event for a rejected request |
| `CreateQuote_ForOwnerWithoutLocalUser_IsAudited_ButNoEmailIsSent` | Entra owner: audited, no email |

The tests never touch Azure: the factory forces `Messaging:Transport=InMemory`
and `Email:Provider=Log`, whatever your User Secrets say.

```bash
cd Day-19/QuotesApi
dotnet test Quotes.Tests.Unit
dotnet test QuotesApi.Tests          # needs Docker running (SQL Server container)
```

---

## 8. Results

### Automated tests (final code, 2026-12-29)

```
dotnet test Quotes.Tests.Unit
Passed!  - Failed: 0, Passed: 204, Skipped: 0, Total: 204, Duration: 6 s     - Quotes.Tests.Unit.dll

dotnet test QuotesApi.Tests
Passed!  - Failed: 0, Passed: 166, Skipped: 0, Total: 166, Duration: 12 m 45 s - Quotes.Tests.Integration.dll
```

(Day 18 had 170 unit and 159 integration tests.)

### Startup check against the real namespace (no messages sent)

The API was started once on a scratch SQLite database with
`--Messaging:Transport=ServiceBus --Messaging:Credential=AzureCli`:

```
Outbox publisher started (transport ServiceBus, poll every 00:00:30)
[audit-log@startup-check] listening on quote-events/subscriptions/audit-log (max 1 at a time)
[email-notifications@startup-check] listening on quote-events/subscriptions/email-notifications (max 1 at a time)
Now listening on: http://localhost:5299
```

No "Service Bus error" lines: the az login token and the Data Receiver role
work. The full live run (quotes, emails, replay, DLQ) is section 9.

### Live run with two instances (2026-12-29)

Two copies of the Day-19 API (`api-1` on 5219, `api-2` on 5220), one shared
scratch SQLite file, Service Bus transport, AzureCli credential.

**Run 1: email provider `Log`, user `test@example.com`**

| Check | Result |
|---|---|
| 6 quotes, sent to both instances in turn | 6 outbox rows `Published` (attempt 1). 12 messages handled (6 per subscription): api-1 handled 8, api-2 handled 4. Each message + consumer pair appears once. |
| Replay at 14:43:59, inside the 10-minute window | Nothing reached the consumers: Service Bus dropped it (layer 1). |
| Replay at 14:51:04, after the window (shortened to 20 s, see 9.3) | Both consumers: `is a duplicate: already processed, skipped`. Still 1 audit row and 2 ProcessedMessages rows for that message (layer 2). |
| Poison `bad-quote-id` | Dead-lettered by our consumer on delivery 1, both subscriptions: `InvalidPayload - Body is not a valid QuoteCreatedV1: The JSON value could not be converted to System.Int32. Path: $.quoteId` |
| Poison `always-fails` | Abandoned on deliveries 1, 2, 3, which alternated between api-1 and api-2. Then `failed on its last delivery (3 of 3)`, and Service Bus moved it: `MaxDeliveryCountExceeded - Message could not be consumed after 3 delivery attempts.` |
| `az servicebus topic subscription show` | email-notifications: `active 0, deadLetter 2`. audit-log: `active 0, deadLetter 2`. |
| api-2 killed (crash, no graceful stop) | api-1 handled all 6 messages for the next 3 quotes; `active 0` afterwards. |

Consumer log lines (DLQ proof):

```
[audit-log@api-1] message e3db4346-... (delivery 1) dead-lettered: InvalidPayload - Body is not a valid QuoteCreatedV1 ...
[email-notifications@api-2] message e3db4346-... (delivery 1) dead-lettered: InvalidPayload - ...
[email-notifications@api-1] message 7035f0f8-... (delivery 1) failed, will be retried: InvalidOperationException: Simulated failure ...
[email-notifications@api-2] message 7035f0f8-... (delivery 2) failed, will be retried: ...
[email-notifications@api-1] message 7035f0f8-... (delivery 3) failed, will be retried: ...
[email-notifications@api-1] message 7035f0f8-... failed on its last delivery (3 of 3); Service Bus will move it to the dead-letter queue
```

DLQ peek (`GET /api/dev/messaging/dead-letters/email-notifications`, the same for audit-log):

```json
{"path":"quote-events/subscriptions/email-notifications/$deadletterqueue","count":2,"messages":[
  {"messageId":"e3db4346-...","deadLetterReason":"InvalidPayload","deliveryCount":0,"correlationId":"poison-bad-quote-id", ...},
  {"messageId":"7035f0f8-...","deadLetterReason":"MaxDeliveryCountExceeded","deadLetterErrorDescription":"Message could not be consumed after 3 delivery attempts.","deliveryCount":3,"correlationId":"poison-always-fails", ...}]}
```

Azure Portal, Service Bus Explorer, Dead-letter tab (proof from Azure itself):
both subscriptions hold the 2 poison messages, `InvalidPayload` (delivery
count 0, dead-lettered by our consumer) and `MaxDeliveryCountExceeded`
(delivery count 3, moved by Service Bus). Active messages: 0.

**email-notifications**

![email-notifications dead-letter queue](email_notification.png)

**audit-log**

![audit-log dead-letter queue](audit_log.png)

**Run 2: real email (ACS), dev user from User Secrets**

| Time | Result |
|---|---|
| 14:54:00 | Quote #12 added through api-1 and #13 through api-2; audit rows 12 and 13 written |
| 14:54:03 | `[email-notifications@api-1] ... completed: Email sent (provider id d6ab21d1-...)` and `[email-notifications@api-2] ... completed: Email sent (provider id 24b91370-...)`: 2 emails received |
| 14:54:34 | Replay of quote #12's message after the 20 s window: both consumers `is a duplicate: already processed, skipped`; no third email |

The window was set back to `PT10M` after each test. Graceful shutdown
(Ctrl+C, 9.5) was not run here: a background process cannot receive Ctrl+C.

---

## 9. Live test against Azure (to do yourself)

Git Bash. Your `az login` must be on tenant `a5cfd5f8-...` (`az account show`).

### 9.1 Start two instances (competing consumers)

Set the User Secrets from section 3 first. Then, in two terminals, run each
instance on its own SQLite file outside the repo (both share one database, so
use the same file):

```bash
cd Day-19/QuotesApi/QuotesApi
DB="Data Source=C:/Users/Prachi/AppData/Local/Temp/quotes-day19.db"

# terminal 1
ASPNETCORE_ENVIRONMENT=Development dotnet run --no-launch-profile --urls http://localhost:5219 -- \
  --ConnectionStrings:QuotesDb="$DB" --Messaging:InstanceName=api-1

# terminal 2: start it after terminal 1 says "Now listening" (both create
# the database and seed users on start). Both instances publish and consume.
ASPNETCORE_ENVIRONMENT=Development dotnet run --no-launch-profile --urls http://localhost:5220 -- \
  --ConnectionStrings:QuotesDb="$DB" --Messaging:InstanceName=api-2
```

Look for, in both:
`[email-notifications@api-1] listening on quote-events/subscriptions/email-notifications`
and the same for `audit-log`.

### 9.2 Add quotes (publisher, two subscriptions, competing consumers)

```bash
TOKEN=$(curl -s -X POST http://localhost:5219/api/auth/login -H "Content-Type: application/json" \
  -d '{"email":"<your gmail>","password":"<your password>"}' | sed -E 's/.*"access_token":"([^"]+)".*/\1/')

for i in 1 2 3 4 5 6; do
  curl -s -X POST http://localhost:5219/api/quotes -H "Authorization: Bearer $TOKEN" \
    -H "Content-Type: application/json" -d "{\"author\":\"Day 19\",\"text\":\"Competing consumers $i\"}"; echo
done

curl -s http://localhost:5219/api/dev/messaging/state -H "Authorization: Bearer $TOKEN"
```

Expect: 6 outbox rows `Published`, 6 audit rows, 12 ProcessedMessages, 6 emails
in your inbox. `handledBy` is a mix of `api-1` and `api-2`, and the two terminals
show different message ids: each message was handled by one instance only.

### 9.3 Idempotency (same MessageId again)

```bash
ID=<an outbox id from /state>
curl -s -X POST http://localhost:5219/api/dev/messaging/replay/$ID -H "Authorization: Bearer $TOKEN"
```

* **Within 10 minutes of the first publish:** nothing happens in the logs.
  Service Bus dropped it (duplicate detection, layer 1).
* **After 10 minutes:** both consumers log
  `message <id> (delivery 1) is a duplicate: already processed, skipped`.
  No email and no new audit row (layer 2).

To skip the 10-minute wait, shorten the window (20 seconds is the minimum),
replay, then put it back:

```bash
MSYS_NO_PATHCONV=1 az servicebus topic update -g thinkschool-rg --namespace-name sb-quotes-day19 \
  --name quote-events --duplicate-detection-history-time-window PT20S
# wait 20 s after the first publish, replay, check the logs, then:
MSYS_NO_PATHCONV=1 az servicebus topic update -g thinkschool-rg --namespace-name sb-quotes-day19 \
  --name quote-events --duplicate-detection-history-time-window PT10M
```

### 9.4 Poison message to the DLQ

```bash
curl -s -X POST "http://localhost:5219/api/dev/messaging/poison?kind=bad-quote-id"  -H "Authorization: Bearer $TOKEN"
curl -s -X POST "http://localhost:5219/api/dev/messaging/poison?kind=always-fails"  -H "Authorization: Bearer $TOKEN"
# wait ~10 seconds for always-fails (3 deliveries)

curl -s http://localhost:5219/api/dev/messaging/dead-letters/email-notifications -H "Authorization: Bearer $TOKEN"
curl -s http://localhost:5219/api/dev/messaging/dead-letters/audit-log           -H "Authorization: Bearer $TOKEN"

# Azure's own count (proof outside the app)
for SUB in email-notifications audit-log; do
  az servicebus topic subscription show -g thinkschool-rg --namespace-name sb-quotes-day19 \
    --topic-name quote-events --name $SUB \
    --query "{sub:name,active:countDetails.activeMessageCount,deadLetter:countDetails.deadLetterMessageCount}" -o json
done
```

Expect in each DLQ:

* `bad-quote-id`: `deadLetterReason: InvalidPayload` (dead-lettered by our
  consumer on its first delivery; the DLQ peek shows `deliveryCount: 0` because
  it was settled, not abandoned).
* `always-fails`: `deadLetterReason: MaxDeliveryCountExceeded`,
  `deliveryCount: 3` (abandoned 3 times, then moved by Service Bus).
  The logs show `failed on its last delivery (3 of 3); Service Bus will move it to the dead-letter queue`.
* `az ... deadLetter: 2` for each subscription, `active: 0`.

You can also open **Portal → sb-quotes-day19 → Topics → quote-events →
Subscriptions → (name) → Service Bus Explorer → Dead-letter** for a screenshot.

### 9.5 Graceful shutdown

Press Ctrl+C in one terminal. The log shows
`[email-notifications@api-1] stopping: no new messages, waiting for the ones in progress`,
then `stopped`, then `Outbox publisher stopped`. The other instance keeps
consuming everything.

---

