using System.Collections.Concurrent;
using System.Diagnostics;
using QuotesApi.Diagnostics;

namespace Quotes.Tests.Unit.Tracing;

/// <summary>
/// Records completed spans from the application's ActivitySource.
/// ActivityListener is process-wide and xUnit runs test classes in parallel,
/// so each test starts its own root Activity and only reads spans that belong
/// to that root's trace.
/// </summary>
internal sealed class SpanCollector : IDisposable
{
    private readonly ConcurrentQueue<Activity> _stopped = new();
    private readonly ActivityListener _listener;

    public SpanCollector()
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == QuotesTelemetry.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) =>
                ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => _stopped.Enqueue(activity)
        };
        ActivitySource.AddActivityListener(_listener);
    }

    public IReadOnlyList<Activity> SpansIn(Activity root) =>
        _stopped.Where(span => span.TraceId == root.TraceId).ToArray();

    public static Activity StartRoot() =>
        new Activity("test-root").SetIdFormat(ActivityIdFormat.W3C).Start();

    public void Dispose() => _listener.Dispose();
}
