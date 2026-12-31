
using Microsoft.EntityFrameworkCore;
using QuotesApi.Collections;
using QuotesApi.Models;
using QuotesApi.Messaging;

namespace QuotesApi.Data;

public class QuotesDbContext : DbContext
{
    public QuotesDbContext(
        DbContextOptions<QuotesDbContext> options)
        : base(options)
    {
    }

    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<Quote> Quotes => Set<Quote>();

    public DbSet<Collection> Collections => Set<Collection>();

    public DbSet<User> Users => Set<User>();

    // Day 19: transactional outbox (replaces Day 18's QuoteNotifications),
    // drained by OutboxPublisherWorker into the Service Bus topic.
    // Day 20: linked to Quotes by a foreign key (OutboxMessage.QuoteId).
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    // Day 19: consumer idempotency keys and the audit consumer's table.
    public DbSet<ProcessedMessage> ProcessedMessages => Set<ProcessedMessage>();
    public DbSet<AuditLogEntry> AuditLogs => Set<AuditLogEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Day 19: transactional outbox. The Id is the Service Bus MessageId.
        modelBuilder.Entity<OutboxMessage>(entity =>
        {
            entity.HasKey(m => m.Id);
            entity.Property(m => m.Id).ValueGeneratedNever();

            entity.Property(m => m.Type).IsRequired().HasMaxLength(OutboxMessage.MaxTypeLength);
            entity.Property(m => m.Payload).IsRequired();
            entity.Property(m => m.CorrelationId).HasMaxLength(OutboxMessage.MaxCorrelationIdLength);

            // Stored as text ("Pending"), readable in the database.
            entity.Property(m => m.Status).HasConversion<string>().HasMaxLength(20);
            entity.Property(m => m.LastError).HasMaxLength(OutboxMessage.MaxErrorLength);

            // Read back as UTC, like Quote.CreatedAt.
            entity.Property(m => m.CreatedAt).HasConversion(v => v, v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
            entity.Property(m => m.NextAttemptAt).HasConversion(v => v, v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
            entity.Property(m => m.LockedUntil).HasConversion(
                v => v, v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v);
            entity.Property(m => m.PublishedAt).HasConversion(
                v => v, v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v);

            // The publisher's query: due Pending rows (and expired Processing ones).
            entity.HasIndex(m => new { m.Status, m.NextAttemptAt })
                .HasDatabaseName("IX_OutboxMessages_Status_NextAttemptAt");

            // Day 20: EF Core relationship. One quote has many outbox events
            // (QuoteCreated today; QuoteDeleted etc. could follow); an event
            // belongs to at most one quote. Optional, so events that are not
            // about a quote still fit. Restrict: quotes are only soft-deleted,
            // and a real delete must never silently remove its event history.
            entity.HasOne(m => m.Quote)
                .WithMany(q => q.OutboxMessages)
                .HasForeignKey(m => m.QuoteId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.Restrict);

            // Day 20: optimistic concurrency for the relay. Every claim writes a
            // new LockedUntil, so "UPDATE ... WHERE Id = @id AND LockedUntil =
            // @lockIClaimedWith" only succeeds for the relay that still owns the
            // row. A slow relay whose lock expired and was taken over gets a
            // DbUpdateConcurrencyException instead of overwriting the result
            // of the relay that took over.
            entity.Property(m => m.LockedUntil).IsConcurrencyToken();
        });

        // Day 19: idempotency key of the consumers. The composite primary key
        // is what makes "same MessageId, same consumer" impossible twice.
        modelBuilder.Entity<ProcessedMessage>(entity =>
        {
            entity.HasKey(p => new { p.MessageId, p.Consumer });
            entity.Property(p => p.MessageId).HasMaxLength(ProcessedMessage.MaxMessageIdLength);
            entity.Property(p => p.Consumer).HasMaxLength(ProcessedMessage.MaxConsumerLength);
            entity.Property(p => p.HandledBy).HasMaxLength(ProcessedMessage.MaxHandledByLength);
            entity.Property(p => p.ProcessedAt).HasConversion(v => v, v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
        });

        // Day 19: written by the "audit-log" consumer.
        modelBuilder.Entity<AuditLogEntry>(entity =>
        {
            entity.ToTable("AuditLogs");
            entity.HasKey(a => a.Id);
            entity.Property(a => a.MessageId).IsRequired().HasMaxLength(ProcessedMessage.MaxMessageIdLength);
            entity.Property(a => a.EventType).IsRequired().HasMaxLength(AuditLogEntry.MaxEventTypeLength);
            entity.Property(a => a.OwnerId).IsRequired().HasMaxLength(AuditLogEntry.MaxOwnerIdLength);
            entity.Property(a => a.Payload).IsRequired();
            entity.Property(a => a.CorrelationId).HasMaxLength(OutboxMessage.MaxCorrelationIdLength);
            entity.Property(a => a.HandledBy).HasMaxLength(ProcessedMessage.MaxHandledByLength);
            entity.Property(a => a.RecordedAt).HasConversion(v => v, v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
            entity.Property(a => a.EnqueuedAt).HasConversion(
                v => v, v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v);

            // A second safety net next to ProcessedMessages: one audit row per message.
            entity.HasIndex(a => a.MessageId).IsUnique();
        });

modelBuilder.Entity<RefreshToken>(entity =>
{
    entity.HasIndex(x => x.TokenHash).IsUnique();
    entity.HasIndex(x => x.FamilyId);

    entity.HasOne(x => x.User)
        .WithMany()
        .HasForeignKey(x => x.UserId)
        .OnDelete(DeleteBehavior.Cascade);
});

        // Soft-deleted quotes are hidden from every query.
        modelBuilder.Entity<Quote>()
            .HasQueryFilter(q => !q.IsDeleted);

        // Day 20: Quote.OutboxMessages is a read-only view over a private list.
        modelBuilder.Entity<Quote>()
            .Navigation(q => q.OutboxMessages)
            .UsePropertyAccessMode(PropertyAccessMode.Field);

        // Day 11 fix: Author was nvarchar(max), which SQL Server cannot use as an
        // index key. Quote.Create already caps it at MaxAuthorLength (200), so
        // the column matches the domain rule and parameters are sent as
        // nvarchar(200) instead of nvarchar(4000).
        modelBuilder.Entity<Quote>()
            .Property(q => q.Author)
            .HasMaxLength(Quote.MaxAuthorLength);

        // Serves GET /api/authors/quotes. Every query filters on IsDeleted = 0
        // (query filter), then
        //   - the author page reads Author in index order (no hash, no sort) and
        //     stops once the page is filled;
        //   - the quotes lookup seeks IsDeleted = 0 AND Author = each page author.
        // INCLUDE (Text) makes it covering (Id is already in it as the clustered
        // key): without it the optimizer judged ~1,000 key lookups dearer than a
        // full scan and kept scanning all 50,000 rows (profiling/after-attempt1-no-include).
        // IncludeProperties is SQL Server only; SQLite ignores it.
        modelBuilder.Entity<Quote>()
            .HasIndex(q => new { q.IsDeleted, q.Author })
            .HasDatabaseName("IX_Quotes_IsDeleted_Author")
            .IncludeProperties(q => q.Text);

        // CreatedAt is stored as UTC. The database keeps no "kind", so mark values
        // read back as UTC; otherwise JSON would show them without the trailing "Z".
        modelBuilder.Entity<Quote>()
            .Property(q => q.CreatedAt)
            .HasConversion(
                v => v,
                v => v.HasValue
                    ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc)
                    : v);

        modelBuilder.Entity<Collection>(entity =>
        {
            entity.HasKey(c => c.Id);

            entity.Property(c => c.Name)
                .IsRequired()
                .HasMaxLength(80);

            entity.Property(c => c.OwnerId)
                .IsRequired();

            entity.OwnsMany(c => c.Items, item =>
            {
                item.WithOwner().HasForeignKey("CollectionId");

                item.Property<int>("Id");
                item.HasKey("Id");

                item.Property(i => i.QuoteId).IsRequired();
                item.Property(i => i.AddedAt).IsRequired();

                item.HasIndex("CollectionId", nameof(CollectionItem.QuoteId))
                    .IsUnique();
            });

            entity.Navigation(c => c.Items)
                .UsePropertyAccessMode(PropertyAccessMode.Field);
        });
    }
}
