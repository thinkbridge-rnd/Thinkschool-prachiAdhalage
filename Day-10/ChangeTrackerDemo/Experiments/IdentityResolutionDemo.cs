
using ChangeTrackerDemo.Data;
using Microsoft.EntityFrameworkCore;

namespace ChangeTrackerDemo.Experiments;

public static class IdentityResolutionDemo
{
    public static async Task Run(
        DbContextOptions<QuotesDbContext> options)
    {
        // 1. Normal tracking query
        using (var context = new QuotesDbContext(options))
        {
            var result = await (
                from first in context.Quotes
                where first.Id == 1
                from second in context.Quotes
                where second.Id == first.Id
                select new { First = first, Second = second }
            ).SingleAsync();

            Console.WriteLine(
                $"Tracking: {ReferenceEquals(result.First, result.Second)}");
        }

        // 2. Normal no-tracking query
        using (var context = new QuotesDbContext(options))
        {
            var result = await (
                from first in context.Quotes.AsNoTracking()
                where first.Id == 1
                from second in context.Quotes.AsNoTracking()
                where second.Id == first.Id
                select new { First = first, Second = second }
            ).SingleAsync();

            Console.WriteLine(
                $"AsNoTracking: {ReferenceEquals(result.First, result.Second)}");
        }

        // 3. No-tracking with identity resolution
        using (var context = new QuotesDbContext(options))
        {
            var result = await (
                from first in context.Quotes
                    .AsNoTrackingWithIdentityResolution()
                where first.Id == 1
                from second in context.Quotes
                    .AsNoTrackingWithIdentityResolution()
                where second.Id == first.Id
                select new { First = first, Second = second }
            ).SingleAsync();

            Console.WriteLine(
                $"AsNoTrackingWithIdentityResolution: " +
                $"{ReferenceEquals(result.First, result.Second)}");
        }
    }
}
