using System.Threading.Channels;

namespace QuotesApi.Messaging;

/// <summary>
/// In-memory wake-up between POST /api/quotes and the outbox publisher
/// (Day 18's QuoteNotificationSignal, renamed). The outbox table is the
/// durable queue; this only says "there is new work, look now". Capacity 1
/// with DropWrite: many quotes at once collapse into one wake-up and the
/// request never waits. A lost signal is harmless: the publisher also polls.
/// </summary>
public sealed class OutboxSignal
{
    private readonly Channel<bool> _channel = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropWrite,
            SingleReader = true,
            SingleWriter = false
        });

    public void Notify() => _channel.Writer.TryWrite(true);

    /// <summary>Waits for a signal or until the token is cancelled. True when a signal was consumed.</summary>
    public async Task<bool> WaitAsync(CancellationToken cancellationToken)
    {
        if (!await _channel.Reader.WaitToReadAsync(cancellationToken))
            return false;

        return _channel.Reader.TryRead(out _);
    }
}
