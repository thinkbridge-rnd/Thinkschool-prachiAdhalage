using Azure.Messaging.ServiceBus;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using QuotesApi.Common;
using QuotesApi.Configuration;
using QuotesApi.Data;

namespace QuotesApi.Messaging;

/// <summary>
/// Day 19 demo endpoints, mapped only in Development (Program.cs) and only
/// for a signed-in user. They exist to prove the assignment live:
///   POST /api/dev/messaging/poison?kind=...     send a broken message to the topic
///   POST /api/dev/messaging/replay/{messageId}  publish an outbox row again, same MessageId
///   GET  /api/dev/messaging/dead-letters/{sub}  peek a subscription's dead-letter queue
///   GET  /api/dev/messaging/state               latest outbox, audit and processed rows
///   GET  /api/dev/messaging/quotes/{id}/events  Day 20: a quote and its outbox events (EF relationship)
/// </summary>
public static class MessagingDevEndpoints
{
    public static readonly string[] PoisonKinds =
        ["invalid-json", "bad-quote-id", "unknown-type", "unknown-quote", "always-fails"];

    public static IEndpointRouteBuilder MapMessagingDevEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/dev/messaging")
            .RequireAuthorization()
            .WithTags("Dev: messaging");

        group.MapPost("/poison", async (
            string? kind,
            IServiceProvider services,
            IClock clock,
            CancellationToken cancellationToken) =>
        {
            if (services.GetService<ServiceBusSender>() is not { } sender)
                return NeedsServiceBus();

            kind ??= "bad-quote-id";
            var message = CreatePoison(kind, clock.UtcNow);
            if (message is null)
                return Results.Problem(
                    $"Unknown kind '{kind}'. Use one of: {string.Join(", ", PoisonKinds)}.",
                    statusCode: StatusCodes.Status400BadRequest);

            await sender.SendMessageAsync(message, cancellationToken);

            return Results.Accepted(value: new
            {
                kind,
                messageId = message.MessageId,
                subject = message.Subject,
                expected = kind switch
                {
                    "unknown-quote" => "email-notifications: dead-lettered at once (QuoteNotFound); audit-log: recorded (the event is well formed)",
                    "always-fails" => "both subscriptions: abandoned on deliveries 1-3, then moved to the DLQ by Service Bus (MaxDeliveryCountExceeded)",
                    _ => "both subscriptions: dead-lettered at once by the consumer (InvalidPayload / UnsupportedMessageType)"
                }
            });
        });

        group.MapPost("/replay/{messageId:guid}", async (
            Guid messageId,
            QuotesDbContext db,
            IServiceProvider services,
            CancellationToken cancellationToken) =>
        {
            if (services.GetService<ServiceBusSender>() is not { } sender)
                return NeedsServiceBus();

            var row = await db.OutboxMessages.AsNoTracking()
                .SingleOrDefaultAsync(m => m.Id == messageId, cancellationToken);
            if (row is null)
                return Results.NotFound();

            // Same MessageId as the original publish, on purpose.
            await sender.SendMessageAsync(ServiceBusEventPublisher.ToServiceBusMessage(row), cancellationToken);

            return Results.Accepted(value: new
            {
                messageId,
                expected = "Within 10 minutes of the first publish Service Bus drops it (duplicate detection). " +
                           "After that it is delivered, and both consumers skip it: 'is a duplicate: already processed'."
            });
        });

        group.MapGet("/dead-letters/{subscription}", async (
            string subscription,
            int? max,
            IServiceProvider services,
            IOptions<MessagingOptions> options,
            CancellationToken cancellationToken) =>
        {
            if (services.GetService<ServiceBusClient>() is not { } client)
                return NeedsServiceBus();

            var o = options.Value;
            if (subscription != o.EmailSubscription && subscription != o.AuditSubscription)
                return Results.NotFound();

            // Peek only: the messages stay in the DLQ.
            await using var receiver = client.CreateReceiver(o.TopicName, subscription,
                new ServiceBusReceiverOptions { SubQueue = SubQueue.DeadLetter });
            var messages = await receiver.PeekMessagesAsync(Math.Clamp(max ?? 20, 1, 100), cancellationToken: cancellationToken);

            return Results.Ok(new
            {
                path = $"{o.TopicName}/subscriptions/{subscription}/$deadletterqueue",
                count = messages.Count,
                messages = messages.Select(m => new
                {
                    m.MessageId,
                    m.Subject,
                    m.DeadLetterReason,
                    m.DeadLetterErrorDescription,
                    m.DeliveryCount,
                    m.EnqueuedTime,
                    m.CorrelationId,
                    body = Truncate(m.Body.ToString(), 500)
                })
            });
        });

        group.MapGet("/state", async (QuotesDbContext db, CancellationToken cancellationToken) =>
        {
            var outbox = await db.OutboxMessages.AsNoTracking()
                .OrderByDescending(m => m.CreatedAt).Take(20)
                .Select(m => new
                {
                    m.Id, m.QuoteId, m.Type, Status = m.Status.ToString(), m.Attempts,
                    m.CreatedAt, m.NextAttemptAt, m.LockedUntil, m.PublishedAt, m.LastError
                })
                .ToListAsync(cancellationToken);

            var audit = await db.AuditLogs.AsNoTracking()
                .OrderByDescending(a => a.Id).Take(20)
                .Select(a => new { a.Id, a.MessageId, a.EventType, a.QuoteId, a.OwnerId, a.RecordedAt, a.HandledBy })
                .ToListAsync(cancellationToken);

            var processed = await db.ProcessedMessages.AsNoTracking()
                .OrderByDescending(p => p.ProcessedAt).Take(40)
                .Select(p => new { p.MessageId, p.Consumer, p.ProcessedAt, p.HandledBy })
                .ToListAsync(cancellationToken);

            return Results.Ok(new { outbox, audit, processed });
        });

        // Day 20: the quote and its outbox events through the EF Core
        // relationship (Quote.OutboxMessages, FK OutboxMessages.QuoteId).
        group.MapGet("/quotes/{quoteId:int}/events", async (
            int quoteId, QuotesDbContext db, CancellationToken cancellationToken) =>
        {
            var quote = await db.Quotes.AsNoTracking()
                .Include(q => q.OutboxMessages)
                .SingleOrDefaultAsync(q => q.Id == quoteId, cancellationToken);
            if (quote is null)
                return Results.NotFound();

            return Results.Ok(new
            {
                quote.Id,
                quote.Author,
                quote.CreatedAt,
                events = quote.OutboxMessages
                    .OrderBy(m => m.CreatedAt)
                    .Select(m => new
                    {
                        messageId = m.Id, m.Type, Status = m.Status.ToString(), m.Attempts,
                        m.CreatedAt, m.LockedUntil, m.PublishedAt, m.LastError
                    })
            });
        });

        return app;
    }

    public static ServiceBusMessage? CreatePoison(string kind, DateTimeOffset now)
    {
        string Valid(object quoteId) => MessageJson.Serialize(new
        {
            eventId = Guid.NewGuid(),
            quoteId,
            ownerId = "1",
            author = "Poison test",
            text = "This message is for the dead-letter demo.",
            createdAt = now
        });

        var (subject, body, simulateFailure) = kind switch
        {
            "invalid-json" => (MessageTypes.QuoteCreated, "{ this is not json", false),
            "bad-quote-id" => (MessageTypes.QuoteCreated, Valid("abc"), false),
            "unknown-type" => ("QuoteRenamed", Valid(1), false),
            "unknown-quote" => (MessageTypes.QuoteCreated, Valid(999_999), false),
            "always-fails" => (MessageTypes.QuoteCreated, Valid(1), true),
            _ => (null, null, false)
        };

        if (subject is null || body is null)
            return null;

        var message = new ServiceBusMessage(BinaryData.FromString(body))
        {
            MessageId = Guid.NewGuid().ToString(),
            Subject = subject,
            ContentType = "application/json",
            CorrelationId = $"poison-{kind}"
        };

        if (simulateFailure)
            message.ApplicationProperties[ServiceBusConsumerWorker<QuoteCreatedEmailHandler>.SimulateFailureProperty] = true;

        return message;
    }

    private static IResult NeedsServiceBus() => Results.Problem(
        "Messaging:Transport is InMemory. Set it to ServiceBus to use this endpoint.",
        statusCode: StatusCodes.Status409Conflict);

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max] + "...";
}
