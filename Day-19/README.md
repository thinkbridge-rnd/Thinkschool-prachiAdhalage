# Day 19: Azure Service Bus topics + DLQ

When a quote is created, the Quotes API publishes a `QuoteCreated` event to the
Service Bus topic **`quote-events`**. The topic has two subscriptions:

| Subscription | Consumer | What it does |
|---|---|---|
| `email-notifications` | email worker | emails the quote owner |
| `audit-log` | audit worker | writes an audit row |

Every API instance runs both consumers (competing consumers). Each subscription
has max delivery count 3, then the dead-letter queue (DLQ).

Full design, setup and tests: [IMPLEMENTATION.md](IMPLEMENTATION.md).

---

## 1. Publisher

`QuotesApi/QuoteRepository.cs`, `QuotesApi/Messaging/ServiceBusEventPublisher.cs`

```csharp
// POST /api/quotes: the quote and its event are saved in ONE transaction (outbox)
await using var transaction = await _context.Database.BeginTransactionAsync(ct);
_context.Quotes.Add(quote);
await _context.SaveChangesAsync(ct);                       // quote gets its Id
_context.OutboxMessages.Add(OutboxMessage.ForQuoteCreated(quote, now, traceId));
await _context.SaveChangesAsync(ct);
await transaction.CommitAsync(ct);

// Background publisher: outbox row -> topic
var message = new ServiceBusMessage(BinaryData.FromString(row.Payload))
{
    MessageId     = row.Id.ToString(),   // fixed id, same on every retry (idempotency key)
    Subject       = row.Type,            // "QuoteCreated"
    ContentType   = "application/json",
    CorrelationId = row.CorrelationId
};
await _sender.SendMessageAsync(message, publishTimeout.Token);
row.MarkPublished(now);
```

## 2. Consumer (competing consumers)

`QuotesApi/Messaging/ServiceBusConsumerWorker.cs`

```csharp
_processor = _client.CreateProcessor("quote-events", subscription, new ServiceBusProcessorOptions
{
    AutoCompleteMessages = false,        // we settle each message ourselves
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
    default:                        await args.AbandonMessageAsync(msg); break;   // after 3 deliveries: DLQ
}
```

Two instances (`api-1`, `api-2`) on the same subscriptions shared the work, and
each message was handled once:

```
[audit-log@api-1]           message 2f288284-... (delivery 1) completed: Audit log 1 written
[email-notifications@api-1] message 2f288284-... (delivery 1) completed: Email sent
[audit-log@api-2]           message 69cf04b9-... (delivery 1) completed: Audit log 4 written
[email-notifications@api-2] message 69cf04b9-... (delivery 1) completed: Email sent
```

6 quotes gave 12 handled messages: api-1 handled 8, api-2 handled 4, and no
message was handled twice.

## 3. Idempotency key handling (dedupe on MessageId)

There are two layers of protection:

1. **Service Bus duplicate detection** on the topic (10-minute window): a
   second send with the same `MessageId` is dropped.
2. **`ProcessedMessages` table** with primary key `(MessageId, Consumer)`: each
   consumer handles a message id only once, at any time.

`QuotesApi/Messaging/QuoteCreatedAuditHandler.cs`, `QuoteCreatedEmailHandler.cs`

```csharp
// EF: the key that makes a second insert impossible
modelBuilder.Entity<ProcessedMessage>().HasKey(p => new { p.MessageId, p.Consumer });

// Audit consumer: dedupe row + audit row in ONE SaveChanges
if (await _processed.ExistsAsync(message.MessageId, "audit-log", ct))
    return HandleResult.Duplicate();

_db.ProcessedMessages.Add(new ProcessedMessage(message.MessageId, "audit-log", now, instance));
_db.AuditLogs.Add(AuditLogEntry.From(message, @event, now, instance));
try
{
    await _db.SaveChangesAsync(ct);
}
catch (DbUpdateException)                    // a parallel delivery already inserted the key
{
    if (await _processed.ExistsAsync(message.MessageId, "audit-log", CancellationToken.None))
        return HandleResult.Duplicate();
    throw;
}
return HandleResult.Completed();

// Email consumer: check, send, then record
if (await _processed.ExistsAsync(message.MessageId, "email-notifications", ct))
    return HandleResult.Duplicate();
await _sender.SendAsync(email, sendTimeout.Token);
await _processed.TryAddAsync(new ProcessedMessage(message.MessageId, "email-notifications", now, instance), CancellationToken.None);
```

**Proof:** the same message was sent again after the duplicate-detection
window. Both consumers skipped it: no second email, and still one audit row.

```
[audit-log@api-1]           message 3abaa85b-... (delivery 1) completed: Audit log 12 written
[email-notifications@api-1] message 3abaa85b-... (delivery 1) completed: Email sent (provider id d6ab21d1-...)
... replay of the same MessageId ...
[email-notifications@api-1] message 3abaa85b-... (delivery 1) is a duplicate: already processed, skipped
[audit-log@api-1]           message 3abaa85b-... (delivery 1) is a duplicate: already processed, skipped
```

## 4. Poison message in the DLQ

Two poison messages were sent to the topic:

| Poison | What happens | DLQ reason |
|---|---|---|
| `quoteId: "abc"` (bad body) | consumer dead-letters it on the first delivery | `InvalidPayload` |
| handler always throws | abandoned 3 times, then Service Bus moves it | `MaxDeliveryCountExceeded` |

```csharp
// Poison detection: QuotesApi/Messaging/QuoteCreatedReader.cs
try   { parsed = message.Body.ToObjectFromJson<QuoteCreatedV1>(MessageJson.Options); }
catch (JsonException ex) { return HandleResult.DeadLetter("InvalidPayload", ex.Message); }
```

**Consumer logs**

```
[audit-log@api-1] message e3db4346-... (delivery 1) dead-lettered: InvalidPayload - Body is not a valid QuoteCreatedV1: The JSON value could not be converted to System.Int32. Path: $.quoteId
[email-notifications@api-1] message 7035f0f8-... (delivery 1) failed, will be retried: InvalidOperationException: Simulated failure
[email-notifications@api-2] message 7035f0f8-... (delivery 2) failed, will be retried: InvalidOperationException: Simulated failure
[email-notifications@api-1] message 7035f0f8-... (delivery 3) failed, will be retried: InvalidOperationException: Simulated failure
[email-notifications@api-1] message 7035f0f8-... failed on its last delivery (3 of 3); Service Bus will move it to the dead-letter queue
```

**Azure CLI** (`az servicebus topic subscription show ... --query countDetails`)

```
email-notifications   active: 0   deadLetter: 2
audit-log             active: 0   deadLetter: 2
```

**Azure Portal: Service Bus Explorer, Dead-letter tab**

email-notifications:

![email-notifications dead-letter queue](email_notification.png)

audit-log:

![audit-log dead-letter queue](audit_log.png)

Both subscriptions hold the 2 poison messages: `InvalidPayload` (delivery
count 0, dead-lettered by our consumer) and `MaxDeliveryCountExceeded`
(delivery count 3, moved by Service Bus after 3 failed deliveries).
