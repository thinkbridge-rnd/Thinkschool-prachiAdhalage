using Azure.Messaging.ServiceBus;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using QuotesApi.Configuration;
using QuotesApi.Messaging;

namespace Quotes.Tests.Unit.Messaging;

/// <summary>
/// Day 19: how the competing-consumer worker settles each message, with a
/// mocked ServiceBusReceiver (no Azure). The handler is a stub returning a
/// fixed result.
/// </summary>
public sealed class ServiceBusConsumerWorkerTests
{
    private readonly ServiceBusReceiver _receiver = Substitute.For<ServiceBusReceiver>();

    [Fact]
    public async Task Completed_CompletesTheMessage()
    {
        var message = Received();

        await RunAsync(HandleResult.Completed("ok"), message);

        await _receiver.Received(1).CompleteMessageAsync(message, Arg.Any<CancellationToken>());
        await _receiver.DidNotReceiveWithAnyArgs().AbandonMessageAsync(default!, default, default);
    }

    [Fact]
    public async Task Duplicate_CompletesTheMessage_WithoutDoingTheWorkAgain()
    {
        var message = Received(deliveryCount: 2);

        await RunAsync(HandleResult.Duplicate(), message);

        await _receiver.Received(1).CompleteMessageAsync(message, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DeadLetter_MovesItToTheDlq_WithReasonAndDescription()
    {
        var message = Received();

        await RunAsync(HandleResult.DeadLetter(DeadLetterReasons.InvalidPayload, "quoteId must be a positive number."), message);

        await _receiver.Received(1).DeadLetterMessageAsync(
            message,
            DeadLetterReasons.InvalidPayload,
            "quoteId must be a positive number.",
            Arg.Any<CancellationToken>());
        await _receiver.DidNotReceiveWithAnyArgs().CompleteMessageAsync(default!, default);
    }

    [Fact]
    public async Task Retry_AbandonsIt_SoServiceBusDeliversItAgain()
    {
        var message = Received();

        await RunAsync(HandleResult.Retry("provider down"), message);

        await _receiver.Received(1).AbandonMessageAsync(message, Arg.Any<IDictionary<string, object>>(), Arg.Any<CancellationToken>());
        await _receiver.DidNotReceiveWithAnyArgs().DeadLetterMessageAsync(default!, default(string)!, default, default);
    }

    [Fact]
    public async Task HandlerException_AbandonsIt()
    {
        var message = Received();

        await RunAsync(new InvalidOperationException("database down"), message);

        await _receiver.Received(1).AbandonMessageAsync(message, Arg.Any<IDictionary<string, object>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SimulatedFailure_InDevelopment_AbandonsWithoutCallingTheHandler()
    {
        var message = Received(simulateFailure: true);
        var handler = new StubHandler(HandleResult.Completed());

        await RunAsync(handler, message, allowSimulatedFailures: true);

        handler.Calls.Should().Be(0);
        await _receiver.Received(1).AbandonMessageAsync(message, Arg.Any<IDictionary<string, object>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SimulatedFailureFlag_IsIgnoredOutsideDevelopment()
    {
        var message = Received(simulateFailure: true);
        var handler = new StubHandler(HandleResult.Completed());

        await RunAsync(handler, message, allowSimulatedFailures: false);

        handler.Calls.Should().Be(1);
        await _receiver.Received(1).CompleteMessageAsync(message, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handler_ReceivesTheMessageFields()
    {
        var message = Received(deliveryCount: 3);
        var handler = new StubHandler(HandleResult.Completed());

        await RunAsync(handler, message);

        handler.Last!.MessageId.Should().Be("msg-1");
        handler.Last.Subject.Should().Be(MessageTypes.QuoteCreated);
        handler.Last.DeliveryCount.Should().Be(3);
        handler.Last.CorrelationId.Should().Be("trace-1");
        handler.Last.Body.ToString().Should().Be("{}");
    }

    private static ServiceBusReceivedMessage Received(int deliveryCount = 1, bool simulateFailure = false) =>
        ServiceBusModelFactory.ServiceBusReceivedMessage(
            body: BinaryData.FromString("{}"),
            messageId: "msg-1",
            subject: MessageTypes.QuoteCreated,
            correlationId: "trace-1",
            deliveryCount: deliveryCount,
            properties: simulateFailure
                ? new Dictionary<string, object> { [ServiceBusConsumerWorker<StubHandler>.SimulateFailureProperty] = true }
                : null);

    private Task RunAsync(HandleResult result, ServiceBusReceivedMessage message) =>
        RunAsync(new StubHandler(result), message);

    private Task RunAsync(Exception error, ServiceBusReceivedMessage message) =>
        RunAsync(new StubHandler(error), message);

    private async Task RunAsync(StubHandler handler, ServiceBusReceivedMessage message, bool allowSimulatedFailures = false)
    {
        var services = new ServiceCollection().AddSingleton(handler).BuildServiceProvider();

        var worker = new ServiceBusConsumerWorker<StubHandler>(
            Substitute.For<ServiceBusClient>(),
            services.GetRequiredService<IServiceScopeFactory>(),
            new MessagingOptions { InstanceName = "unit" },
            subscription: "test-sub",
            consumerName: "test",
            allowSimulatedFailures,
            NullLogger<ServiceBusConsumerWorker<StubHandler>>.Instance);

        await worker.ProcessMessageAsync(new ProcessMessageEventArgs(message, _receiver, CancellationToken.None));
    }

    public sealed class StubHandler : IMessageHandler
    {
        private readonly HandleResult? _result;
        private readonly Exception? _error;

        public StubHandler(HandleResult result) => _result = result;
        public StubHandler(Exception error) => _error = error;

        public int Calls { get; private set; }
        public InboundMessage? Last { get; private set; }
        public string ConsumerName => "test";

        public Task<HandleResult> HandleAsync(InboundMessage message, CancellationToken cancellationToken)
        {
            Calls++;
            Last = message;
            return _error is null ? Task.FromResult(_result!) : Task.FromException<HandleResult>(_error);
        }
    }
}
