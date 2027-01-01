namespace QuotesApi.Resilience;

/// <summary>
/// Tunable settings for the outbound HTTP resilience pipeline, bound from the
/// "HttpResilience" configuration section. The defaults below are the
/// assignment targets, so the pipeline works even when the section is absent.
/// </summary>
public sealed class HttpResilienceSettings
{
    public const string SectionName = "HttpResilience";

    // ---- Retry ----------------------------------------------------------
    /// <summary>Retries after the first attempt (3 retries = up to 4 attempts).</summary>
    public int MaxRetryAttempts { get; set; } = 3;

    /// <summary>
    /// Base delay for exponential backoff. With jitter the waits are roughly
    /// 1s, 2s, 4s, randomised so many clients don't retry in lockstep.
    /// </summary>
    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Upper bound for any single backoff wait.</summary>
    public TimeSpan RetryMaxDelay { get; set; } = TimeSpan.FromSeconds(30);

    // ---- Circuit breaker ------------------------------------------------
    /// <summary>Open the circuit when at least this share of calls fail (0.5 = 50%).</summary>
    public double CircuitBreakerFailureRatio { get; set; } = 0.5;

    /// <summary>Sliding window over which the failure ratio is measured.</summary>
    public TimeSpan CircuitBreakerSamplingDuration { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Minimum calls inside the window before the ratio is evaluated, so one
    /// failure out of one call does not trip the breaker.
    /// </summary>
    public int CircuitBreakerMinimumThroughput { get; set; } = 10;

    /// <summary>How long the circuit stays open (fails fast) before a trial call.</summary>
    public TimeSpan CircuitBreakerBreakDuration { get; set; } = TimeSpan.FromSeconds(30);

    // ---- Timeout --------------------------------------------------------
    /// <summary>Maximum time a single attempt may take before it is cancelled.</summary>
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Day 22: maximum time for the whole call, retries and backoff included,
    /// so a caller never waits for all attempts plus all delays.
    /// </summary>
    public TimeSpan TotalTimeout { get; set; } = TimeSpan.FromSeconds(30);

    // ---- Bulkhead (Day 22) ------------------------------------------------
    /// <summary>Calls allowed to run against the dependency at the same time.</summary>
    public int BulkheadMaxConcurrency { get; set; } = 10;

    /// <summary>Extra calls that may wait for a free slot; beyond that they are rejected at once.</summary>
    public int BulkheadQueueLimit { get; set; } = 5;
}
