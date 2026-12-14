using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;

namespace QuotesApi.Tests;

[Collection(SqlServerFixture.CollectionName)]
public class CollectionCancellationTests
{
    [Fact]
    public async Task GetCollection_WhenRequestIsCancelled_DoesNotComplete()
    {
        await using var factory = new TestWebApplicationFactory(
            useBlockingCollectionRepository: true);
        using var client = factory.CreateClient();

        using var cts = new CancellationTokenSource();

        var requestTask = client.GetAsync(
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