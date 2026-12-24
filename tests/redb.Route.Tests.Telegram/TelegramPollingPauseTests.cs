using System.Diagnostics;
using System.Net;
using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.Telegram;
using Telegram.Bot.Args;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Polling;
using Telegram.Bot.Requests;
using Telegram.Bot.Types;

namespace redb.Route.Tests.Telegram;

/// <summary>
/// A transient polling error pauses the getUpdates loop before its retry: Telegram.Bot waits for the error handler, so
/// the pause of the handler is the pause of the loop. The pause follows the reconnect schedule (1 s growing to 30 s by
/// default), is at least the <c>retry_after</c> the Bot API asks for, starts over after a getUpdates that is answered,
/// and ends when the consumer stops. No network: the errors and the answers are raised through the test seams.
/// </summary>
public sealed class TelegramPollingPauseTests
{
    private const string Token = "123456:AAAA-Test_Token";

    private static (TelegramEndpoint Endpoint, TelegramConsumer Consumer) Stand()
    {
        var endpoint = (TelegramEndpoint)new TelegramComponent()
            .CreateEndpoint(EndpointUriParser.Parse($"telegram://receive?token={Token}"));
        var consumer = (TelegramConsumer)endpoint.CreateConsumer(Substitute.For<IProcessor>());
        consumer.AttachToLiveBot = false;
        return (endpoint, consumer);
    }

    private static Exception BadGateway() => new ApiRequestException("Bad Gateway", 502);

    private static Exception TooManyRequests(int retryAfter) =>
        new ApiRequestException($"Too Many Requests: retry after {retryAfter}", 429,
            new ResponseParameters { RetryAfter = retryAfter });

    private static async Task<TimeSpan> Timed(Func<Task> action)
    {
        var sw = Stopwatch.StartNew();
        await action();
        return sw.Elapsed;
    }

    [Fact]
    public async Task A_transient_polling_error_pauses_the_retry_on_the_reconnect_schedule()
    {
        var (_, consumer) = Stand();
        await consumer.Start();
        try
        {
            var first = await Timed(() => consumer.RaiseErrorForTest(BadGateway(), HandleErrorSource.PollingError));
            var second = await Timed(() => consumer.RaiseErrorForTest(BadGateway(), HandleErrorSource.PollingError));

            first.Should().BeGreaterThan(TimeSpan.FromMilliseconds(900), "the first pause of the schedule is 1 second");
            first.Should().BeLessThan(TimeSpan.FromMilliseconds(1800));
            second.Should().BeGreaterThan(TimeSpan.FromMilliseconds(1900), "the pause doubles after a failed round");
        }
        finally
        {
            await consumer.Stop();
        }
    }

    [Fact]
    public async Task The_pause_is_at_least_the_retry_after_of_the_Bot_API()
    {
        var (_, consumer) = Stand();
        await consumer.Start();
        try
        {
            var paused = await Timed(() => consumer.RaiseErrorForTest(TooManyRequests(3), HandleErrorSource.PollingError));

            paused.Should().BeGreaterThan(TimeSpan.FromMilliseconds(2900), "the Bot API asked to retry after 3 seconds");
        }
        finally
        {
            await consumer.Stop();
        }
    }

    [Fact]
    public async Task An_answered_getUpdates_starts_the_schedule_over()
    {
        var (_, consumer) = Stand();
        await consumer.Start();
        try
        {
            await consumer.RaiseErrorForTest(BadGateway(), HandleErrorSource.PollingError);
            await consumer.RaiseErrorForTest(BadGateway(), HandleErrorSource.PollingError);

            await consumer.ApiResponseForTest(Response(new GetUpdatesRequest(), HttpStatusCode.OK));
            var after = await Timed(() => consumer.RaiseErrorForTest(BadGateway(), HandleErrorSource.PollingError));

            after.Should().BeLessThan(TimeSpan.FromMilliseconds(1800), "the schedule starts over with 1 second");
        }
        finally
        {
            await consumer.Stop();
        }
    }

    [Fact]
    public async Task A_failed_answer_or_another_request_does_not_start_the_schedule_over()
    {
        var (_, consumer) = Stand();
        await consumer.Start();
        try
        {
            await consumer.RaiseErrorForTest(BadGateway(), HandleErrorSource.PollingError);

            await consumer.ApiResponseForTest(Response(new GetUpdatesRequest(), HttpStatusCode.BadGateway));
            await consumer.ApiResponseForTest(Response(new GetMeRequest(), HttpStatusCode.OK));
            var after = await Timed(() => consumer.RaiseErrorForTest(BadGateway(), HandleErrorSource.PollingError));

            after.Should().BeGreaterThan(TimeSpan.FromMilliseconds(1900), "no getUpdates was answered");
        }
        finally
        {
            await consumer.Stop();
        }
    }

    [Fact]
    public async Task The_stop_ends_the_pause()
    {
        var (_, consumer) = Stand();
        await consumer.Start();

        var raised = consumer.RaiseErrorForTest(TooManyRequests(30), HandleErrorSource.PollingError);
        await Task.Delay(200);
        raised.IsCompleted.Should().BeFalse("the Bot API asked to retry after 30 seconds");

        var stopped = await Timed(async () =>
        {
            await consumer.Stop();
            await raised;
        });

        stopped.Should().BeLessThan(TimeSpan.FromSeconds(5), "the stop ends the pause");
    }

    [Fact]
    public async Task An_error_of_the_update_handler_does_not_pause()
    {
        var (_, consumer) = Stand();
        await consumer.Start();
        try
        {
            var handled = await Timed(() =>
                consumer.RaiseErrorForTest(new InvalidOperationException("handler"), HandleErrorSource.HandleUpdateError));

            handled.Should().BeLessThan(TimeSpan.FromMilliseconds(500), "only a failed getUpdates is retried");
        }
        finally
        {
            await consumer.Stop();
        }
    }

    [Fact]
    public async Task A_fatal_error_does_not_pause()
    {
        var (_, consumer) = Stand();
        await consumer.Start();
        try
        {
            var handled = await Timed(() =>
                consumer.RaiseErrorForTest(new ApiRequestException("Unauthorized", 401), HandleErrorSource.PollingError));

            handled.Should().BeLessThan(TimeSpan.FromMilliseconds(500), "a fatal error stops the stream");
            consumer.FatalPollingErrorDetected.Should().BeTrue();
        }
        finally
        {
            await consumer.Stop();
        }
    }

    private static ApiResponseEventArgs Response<TResult>(global::Telegram.Bot.Requests.Abstractions.IRequest<TResult> request,
        HttpStatusCode status) =>
        new(new HttpResponseMessage(status), new ApiRequestEventArgs(request, new HttpRequestMessage()));
}
