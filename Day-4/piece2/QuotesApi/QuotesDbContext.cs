
using Microsoft.EntityFrameworkCore;
using QuotesApi.Collections;
using QuotesApi.Models;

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

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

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
