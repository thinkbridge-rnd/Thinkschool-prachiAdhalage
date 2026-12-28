using System.Collections.Concurrent;
using System.Collections;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Azure;
using Azure.Core;
using Azure.Core.Pipeline;
using Azure.Monitor.OpenTelemetry.AspNetCore;
using Azure.Monitor.OpenTelemetry.Exporter;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using QuotesApi.Auth;

namespace QuotesApi.Tests;

[Collection(SqlServerFixture.CollectionName)]
public class ApplicationInsightsTests
{
    [Fact]
    public async Task WithoutConnectionString_ApplicationStartsAndTracesRequests()
    {
        using var setting = new ApplicationInsightsSetting(null);
        var spans = new LockedCollection<Activity>();
        await using var factory = new TestWebApplicationFactory();
        await using var app = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
                services.ConfigureOpenTelemetryTracerProvider(tracing =>
                    tracing.AddInMemoryExporter(spans)));
        });
        using var client = app.CreateClient();

        using var response = await client.GetAsync("/api/quotes/987601");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        app.Services.GetServices<ILoggerProvider>()
            .OfType<OpenTelemetryLoggerProvider>().Should().BeEmpty();
        app.Services.GetRequiredService<TracerProvider>().ForceFlush();
        spans.Should().Contain(span =>
            span.Source.Name == "Microsoft.AspNetCore" &&
            (string?)span.GetTagItem("url.path") == "/api/quotes/987601");
    }

    [Fact]
    public async Task ConfiguredExporter_SendsCorrelatedSignalsWithoutCredentials()
    {
        var connectionString =
            $"InstrumentationKey={Guid.NewGuid():D};IngestionEndpoint=http://127.0.0.1:1";
        const string password = "TestPassword123!";
        using var setting = new ApplicationInsightsSetting(connectionString);
        var policy = new RecordingPolicy();
        var spans = new LockedCollection<Activity>();
        var metrics = new LockedCollection<Metric>();
        var logs = new LockedCollection<LogRecord>();
        await using var factory = new TestWebApplicationFactory();
        await using var app = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                services.PostConfigureAll<AzureMonitorOptions>(options =>
                {
                    options.DisableOfflineStorage = true;
                    options.EnableLiveMetrics = false;
                    options.AddPolicy(policy, HttpPipelinePosition.PerCall);
                });
                services.PostConfigureAll<AzureMonitorExporterOptions>(options =>
                {
                    options.DisableOfflineStorage = true;
                    options.AddPolicy(policy, HttpPipelinePosition.PerCall);
                });
                services.ConfigureOpenTelemetryTracerProvider(tracing =>
                    tracing.AddInMemoryExporter(spans));
                services.ConfigureOpenTelemetryMeterProvider(meter =>
                    meter.AddInMemoryExporter(metrics));
                services.AddOpenTelemetry().WithLogging(logging =>
                    logging.AddInMemoryExporter(logs));
            });
        });

        string accessToken;
        string refreshToken;
        string rotatedToken;
        using (var client = app.CreateClient())
        {
            app.Services.GetServices<ILoggerProvider>()
                .OfType<OpenTelemetryLoggerProvider>().Should().ContainSingle();
            using var login = await client.PostAsJsonAsync(
                "/api/auth/login", new LoginRequest("test@example.com", password));
            login.StatusCode.Should().Be(HttpStatusCode.OK);
            var body = await login.Content.ReadFromJsonAsync<JsonElement>();
            accessToken = body.GetProperty("access_token").GetString()!;
            refreshToken = body.GetProperty("refresh_token").GetString()!;
            using var refresh = await client.PostAsJsonAsync(
                "/api/auth/refresh", new RefreshRequest(refreshToken));
            refresh.StatusCode.Should().Be(HttpStatusCode.OK);
            rotatedToken = (await refresh.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("refresh_token").GetString()!;
            using var quote = await client.GetAsync("/api/quotes/987602");
            quote.StatusCode.Should().Be(HttpStatusCode.NotFound);

            using var unsampled = new HttpRequestMessage(HttpMethod.Get, "/api/quotes/987603");
            unsampled.Headers.Add("traceparent",
                $"00-{ActivityTraceId.CreateRandom()}-{ActivitySpanId.CreateRandom()}-00");
            using var unsampledResponse = await client.SendAsync(unsampled);
            unsampledResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);
        }
        await MakeHttpClientRequestAsync();

        var tracer = app.Services.GetRequiredService<TracerProvider>();
        logs.Should().Contain(log => log.FormattedMessage != null &&
            log.FormattedMessage.Contains("987602", StringComparison.Ordinal));
        var meterProvider = app.Services.GetRequiredService<MeterProvider>();
        tracer.ForceFlush().Should().BeTrue();
        meterProvider.ForceFlush().Should().BeTrue();

        spans.Should().Contain(span => span.OperationName == "auth.authenticate");
        spans.Should().Contain(span => span.OperationName == "refresh_token.rotate");
        var quoteSpan = spans.Should().ContainSingle(span =>
            span.Source.Name == "Microsoft.AspNetCore" &&
            (string?)span.GetTagItem("url.path") == "/api/quotes/987602").Subject;
        spans.Should().NotContain(span =>
            (string?)span.GetTagItem("url.path") == "/api/quotes/987603");
        metrics.Should().Contain(metric => metric.Name == "http.server.request.duration");
        metrics.Should().Contain(metric => metric.Name == "http.client.request.duration");
        metrics.Should().Contain(metric => metric.MeterName == "System.Runtime");

        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!policy.Payloads.Any(value => value.Contains("987602", StringComparison.Ordinal) &&
                   value.Contains("MessageData", StringComparison.Ordinal)) &&
               DateTime.UtcNow < deadline)
            await Task.Delay(100);

        var payload = string.Join("\n", policy.Payloads);
        payload.Should().Contain("RequestData");
        payload.Should().Contain("MetricData");
        payload.Should().Contain("MessageData");
        payload.Should().Contain(quoteSpan.TraceId.ToHexString());
        payload.Should().NotContain(password)
            .And.NotContain(accessToken)
            .And.NotContain(refreshToken)
            .And.NotContain(rotatedToken)
            .And.NotContain(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(refreshToken))))
            .And.NotContain(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rotatedToken))))
            .And.NotContain(connectionString);
        var matchingLogs = logs.Where(log => log.FormattedMessage != null &&
            log.FormattedMessage.Contains("987602", StringComparison.Ordinal) &&
            log.FormattedMessage.Contains("not found", StringComparison.Ordinal)).ToList();
        matchingLogs.Should().ContainSingle();
        matchingLogs[0].TraceId.Should().Be(quoteSpan.TraceId);
        matchingLogs[0].TraceFlags.HasFlag(ActivityTraceFlags.Recorded).Should().BeTrue();
        Assert.True(payload.Contains("Quote with ID 987602 was not found", StringComparison.Ordinal),
            "The Azure log exporter did not emit the correlated repository log.");

        var exportedLogs = payload.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonDocument.Parse(line))
            .ToList();
        try
        {
            var matchingExportedLogs = exportedLogs.Select(document => document.RootElement)
                .Where(item => item.GetProperty("data").GetProperty("baseType").GetString() == "MessageData")
                .Where(item => item.GetProperty("data").GetProperty("baseData").GetProperty("message")
                    .GetString() == "Quote with ID 987602 was not found")
                .ToList();
            matchingExportedLogs.Should().ContainSingle();
            matchingExportedLogs[0].GetProperty("tags").GetProperty("ai.operation.id").GetString()
                .Should().Be(quoteSpan.TraceId.ToHexString());
        }
        finally
        {
            foreach (var document in exportedLogs)
                document.Dispose();
        }
    }

    private static async Task MakeHttpClientRequestAsync()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using var client = new HttpClient();
            var responseTask = client.GetAsync($"http://127.0.0.1:{port}/");
            using var socket = await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(10));
            await socket.GetStream().WriteAsync(
                Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
            using var response = await responseTask.WaitAsync(TimeSpan.FromSeconds(10));
            response.StatusCode.Should().Be(HttpStatusCode.OK);
        }
        finally
        {
            listener.Stop();
        }
    }

    private sealed class ApplicationInsightsSetting : IDisposable
    {
        private readonly string? _original =
            Environment.GetEnvironmentVariable("APPLICATIONINSIGHTS_CONNECTION_STRING");

        public ApplicationInsightsSetting(string? value) =>
            Environment.SetEnvironmentVariable("APPLICATIONINSIGHTS_CONNECTION_STRING", value);

        public void Dispose() =>
            Environment.SetEnvironmentVariable("APPLICATIONINSIGHTS_CONNECTION_STRING", _original);
    }

    private sealed class RecordingPolicy : HttpPipelinePolicy
    {
        public ConcurrentBag<string> Payloads { get; } = new();

        public override void Process(HttpMessage message, ReadOnlyMemory<HttpPipelinePolicy> pipeline)
        {
            using var body = new MemoryStream();
            message.Request.Content?.WriteTo(body, message.CancellationToken);
            Record(body);
            message.Response = new SuccessResponse();
        }

        public override async ValueTask ProcessAsync(
            HttpMessage message, ReadOnlyMemory<HttpPipelinePolicy> pipeline)
        {
            using var body = new MemoryStream();
            if (message.Request.Content is not null)
                await message.Request.Content.WriteToAsync(body, message.CancellationToken);
            Record(body);
            message.Response = new SuccessResponse();
        }

        private void Record(MemoryStream body)
        {
            body.Position = 0;
            if (body.Length >= 2 && body.ReadByte() == 0x1f && body.ReadByte() == 0x8b)
            {
                body.Position = 0;
                using var gzip = new GZipStream(body, CompressionMode.Decompress);
                using var reader = new StreamReader(gzip);
                Payloads.Add(reader.ReadToEnd());
            }
            else
            {
                Payloads.Add(Encoding.UTF8.GetString(body.ToArray()));
            }
        }
    }

    private sealed class LockedCollection<T> : ICollection<T>
    {
        private readonly List<T> _items = [];
        private readonly object _gate = new();
        public int Count { get { lock (_gate) return _items.Count; } }
        public bool IsReadOnly => false;
        public void Add(T item) { lock (_gate) _items.Add(item); }
        public void Clear() { lock (_gate) _items.Clear(); }
        public bool Contains(T item) { lock (_gate) return _items.Contains(item); }
        public void CopyTo(T[] array, int index) { lock (_gate) _items.CopyTo(array, index); }
        public bool Remove(T item) { lock (_gate) return _items.Remove(item); }
        public IEnumerator<T> GetEnumerator()
        {
            lock (_gate) return _items.ToList().GetEnumerator();
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class SuccessResponse : Response
    {
        public override int Status => 200;
        public override string ReasonPhrase => "OK";
        public override Stream? ContentStream { get; set; } =
            new MemoryStream(Encoding.UTF8.GetBytes("{}"));
        public override string ClientRequestId { get; set; } = "";
        public override void Dispose() => ContentStream?.Dispose();
        protected override bool ContainsHeader(string name) => false;
        protected override IEnumerable<HttpHeader> EnumerateHeaders() => [];
        protected override bool TryGetHeader(string name, [NotNullWhen(true)] out string? value)
        {
            value = null;
            return false;
        }
        protected override bool TryGetHeaderValues(string name, [NotNullWhen(true)] out IEnumerable<string>? values)
        {
            values = null;
            return false;
        }
    }
}
