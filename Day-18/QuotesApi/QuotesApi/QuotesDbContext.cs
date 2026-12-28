
using Microsoft.EntityFrameworkCore;
using QuotesApi.Collections;
using QuotesApi.Models;
using QuotesApi.Notifications;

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

    // Day 18: outbox of new-quote emails, drained by QuoteNotificationWorker.
    public DbSet<QuoteNotification> QuoteNotifications => Set<QuoteNotification>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<QuoteNotification>(entity =>
        {
            entity.HasKey(n => n.Id);

            entity.HasOne(n => n.Quote)
                .WithMany()
                .HasForeignKey(n => n.QuoteId)
                .OnDelete(DeleteBehavior.Cascade);

            // Matches Quote's soft-delete filter (EF warns when a required
            // navigation points at a filtered entity). The worker uses
            // IgnoreQueryFilters: a quote deleted after it was created still
            // gets its "added" email.
            entity.HasQueryFilter(n => !n.Quote.IsDeleted);

            entity.Property(n => n.Recipient)
                .IsRequired()
                .HasMaxLength(QuoteNotification.MaxRecipientLength);

            // Stored as text ("Pending"), readable in the database.
            entity.Property(n => n.Status)
                .HasConversion<string>()
                .HasMaxLength(20);

            entity.Property(n => n.ProviderMessageId).HasMaxLength(200);
            entity.Property(n => n.LastError).HasMaxLength(QuoteNotification.MaxErrorLength);

            // Read back as UTC, like Quote.CreatedAt.
            entity.Property(n => n.CreatedAt).HasConversion(v => v, v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
            entity.Property(n => n.NextAttemptAt).HasConversion(v => v, v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
            entity.Property(n => n.LockedUntil).HasConversion(
                v => v, v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v);
            entity.Property(n => n.SentAt).HasConversion(
                v => v, v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v);

            // The worker's query: due Pending rows (and expired Processing ones).
            entity.HasIndex(n => new { n.Status, n.NextAttemptAt })
                .HasDatabaseName("IX_QuoteNotifications_Status_NextAttemptAt");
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
