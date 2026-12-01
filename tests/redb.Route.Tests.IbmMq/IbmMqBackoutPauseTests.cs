using Microsoft.Extensions.Time.Testing;
using redb.Route.Core;
using redb.Route.IbmMq;

namespace redb.Route.Tests.IbmMq;

/// <summary>
/// The consumer's pause after a backout (<c>backoutDelay</c>), on a fake clock: the next read waits until the delay has
/// passed, a later backout extends the pause, and zero keeps no pause.
/// </summary>
public sealed class IbmMqBackoutPauseTests
{
    [Fact]
    public async Task The_next_read_waits_until_the_delay_after_a_backout_has_passed()
    {
        var time = new FakeTimeProvider();
        var pause = new IbmMqBackoutPause(1000, time);

        await pause.WaitAsync(CancellationToken.None); // no backout yet: no pause
        pause.Begin();
        var read = pause.WaitAsync(CancellationToken.None);

        time.Advance(TimeSpan.FromMilliseconds(999));
        read.IsCompleted.Should().BeFalse("the backed-out message is not read again before the delay");
        time.Advance(TimeSpan.FromMilliseconds(1));
        await read.WaitAsync(TimeSpan.FromSeconds(5));
        pause.Remaining.Should().Be(TimeSpan.Zero);
    }

    [Fact]
    public async Task A_later_backout_extends_the_pause_and_never_shortens_it()
    {
        var time = new FakeTimeProvider();
        var pause = new IbmMqBackoutPause(1000, time);

        pause.Begin();
        time.Advance(TimeSpan.FromMilliseconds(600));
        pause.Begin(); // now ends at 1600
        var read = pause.WaitAsync(CancellationToken.None);

        time.Advance(TimeSpan.FromMilliseconds(500));
        read.IsCompleted.Should().BeFalse("the second backout's pause runs until 1600 ms");
        time.Advance(TimeSpan.FromMilliseconds(500));
        await read.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void A_delay_of_zero_keeps_no_pause()
    {
        var pause = new IbmMqBackoutPause(0, new FakeTimeProvider());

        pause.Begin();

        pause.Remaining.Should().Be(TimeSpan.Zero);
        pause.WaitAsync(CancellationToken.None).IsCompleted.Should().BeTrue();
    }

    [Fact]
    public async Task A_wait_with_a_limit_returns_at_the_limit_while_the_pause_lasts()
    {
        var time = new FakeTimeProvider();
        var pause = new IbmMqBackoutPause(1000, time);
        pause.Begin();

        var wait = pause.WaitAsync(CancellationToken.None, TimeSpan.FromMilliseconds(300));
        time.Advance(TimeSpan.FromMilliseconds(300));
        await wait.WaitAsync(TimeSpan.FromSeconds(5));

        pause.Remaining.Should().Be(TimeSpan.FromMilliseconds(700));
    }

    [Fact]
    public async Task A_stop_ends_the_wait()
    {
        var pause = new IbmMqBackoutPause(1000, new FakeTimeProvider());
        pause.Begin();
        using var stop = new CancellationTokenSource();

        var wait = pause.WaitAsync(stop.Token);
        stop.Cancel();

        await FluentActions.Awaiting(() => wait).Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public void BackoutDelay_defaults_to_one_second_binds_from_the_uri_and_rejects_a_negative_value()
    {
        new IbmMqEndpointOptions().BackoutDelay.Should().Be(1000);

        var opts = new IbmMqEndpointOptions();
        opts.BindFromUri(EndpointUriParser.Parse("wmq:Q?host=localhost&backoutDelay=0").RawParameters);
        opts.BackoutDelay.Should().Be(0);

        var negative = new IbmMqEndpointOptions { BackoutDelay = -1 };
        FluentActions.Invoking(negative.Validate).Should().Throw<ArgumentException>().WithMessage("*backoutDelay*");
    }

    [Fact]
    public void The_builder_sets_backoutDelay()
        => Wmq.Queue("Q").BackoutDelay(2500).Build().Should().Contain("backoutDelay=2500");
}
