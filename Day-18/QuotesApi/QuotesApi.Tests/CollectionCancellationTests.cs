using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;

namespace QuotesApi.Tests;

[Collection(SqlServerFixture.CollectionName)]
public class CollectionCancellationTests
{
    // Day 12: GET now goes through the read side (DbContext projection) and no
    // longer touches ICollectionRepository, so the cancellation is exercised on
    // a command instead: endpoint -> MediatR -> command handler -> repository.
    [Fact]
    public async Task DeleteCollection_WhenRequestIsCancelled_DoesNotComplete()
    {
        await using var factory = new TestWebApplicationFactory(
            useTestAuthentication: true,
            useBlockingCollectionRepository: true);
        using var client = factory.CreateClient();
        new TestIdentity("collection-editor", "quotes.write")
            .ApplyTo(client.DefaultRequestHeaders);

        using var cts = new CancellationTokenSource();

        var requestTask = client.DeleteAsync(
            "/api/collections/1",
            cts.Token);

        // Wait until the request reaches our blocking repository.
        await factory.BlockingRepository.RequestStarted.Task
            .WaitAsync(TimeSpan.FromSeconds(5));

        // Cancel the HTTP request.
        cts.Cancel();

        // The HTTP request should be cancelled.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await requestTask);
    }
}
