using QuotesApi.Collections;

namespace QuotesApi.Tests;

public sealed class BlockingCollectionRepository : ICollectionRepository
{
    public TaskCompletionSource RequestStarted { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<Collection?> GetByIdAsync(
        int id,
        CancellationToken cancellationToken)
    {
        RequestStarted.TrySetResult();

        await Task.Delay(
            Timeout.InfiniteTimeSpan,
            cancellationToken);

        return null;
    }

    public Task AddAsync(
        Collection collection,
        CancellationToken cancellationToken)
        => throw new NotImplementedException();

    public Task UpdateAsync(
        Collection collection,
        CancellationToken cancellationToken)
        => throw new NotImplementedException();

    public Task DeleteAsync(
        Collection collection,
        CancellationToken cancellationToken)
        => throw new NotImplementedException();
}