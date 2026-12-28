using System.Threading.Channels;

namespace QuotesApi.Notifications;

/// <summary>
/// In-memory wake-up queue between POST /api/quotes and the worker.
/// The outbox table is the durable queue; this channel only says "there is
/// new work, look now" so the email goes out within a second instead of on
/// the next poll. Capacity 1 with DropWrite: many quotes created at once
/// collapse into one wake-up, and the request never waits on the channel.
/// Losing a signal is harmless: the worker also polls the table.
/// </summary>
public sealed class QuoteNotificationSignal
{
    private readonly Channel<bool> _channel = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropWrite,
            SingleReader = true,
            SingleWriter = false
        });

    public void Notify() => _channel.Writer.TryWrite(true);

    /// <summary>
    /// Waits for a signal or until the token is cancelled (shutdown or the
    /// poll interval). Returns true when a signal was consumed.
    /// </summary>
    public async Task<bool> WaitAsync(CancellationToken cancellationToken)
    {
        if (!await _channel.Reader.WaitToReadAsync(cancellationToken))
            return false;

        return _channel.Reader.TryRead(out _);
    }
}
