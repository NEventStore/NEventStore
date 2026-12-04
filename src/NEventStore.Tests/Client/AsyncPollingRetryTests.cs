using FakeItEasy;
using FluentAssertions;
using NEventStore.Persistence;
using NEventStore.Persistence.AcceptanceTests;
using NEventStore.Persistence.AcceptanceTests.BDD;
using NEventStore.PollingClient;

namespace NEventStore.Tests.Client;

public abstract class using_async_polling_with_a_checkpoint_gap : SpecificationBase
{
    protected virtual int? RetryLimit => null;
    protected virtual int RetryDelay => 1;
    protected virtual bool LateCommitArrives => false;
    protected virtual bool RequireSafePolling => false;
    protected List<long> LegacyReads { get; } = [];
    protected List<long> SafeReads { get; } = [];
    protected List<long> Delivered { get; } = [];

    protected override async Task BecauseAsync()
    {
        var provider = A.Fake<IPersistStreams>(o => o.Implements<ISafeCheckpointPolling>());
        var safe = (ISafeCheckpointPolling)provider;
        A.CallTo(() => safe.SupportsSafeCheckpointPolling).Returns(true);
        A.CallTo(() => safe.ReadForPollingAsync(A<long>._, A<string?>._, A<IAsyncObserver<ICommit>>._, A<CancellationToken>._))
            .ReturnsLazily((long after, string? _, IAsyncObserver<ICommit> observer, CancellationToken token) =>
            {
                SafeReads.Add(after);
                return Deliver(observer, token, 2);
            });
        A.CallTo(() => provider.GetFromAsync(A<long>._, A<IAsyncObserver<ICommit>>._, A<CancellationToken>._))
            .ReturnsLazily((long after, IAsyncObserver<ICommit> observer, CancellationToken token) =>
            {
                LegacyReads.Add(after);
                return LateCommitArrives && LegacyReads.Count == 2
                    ? Deliver(observer, token, 1, 2)
                    : Deliver(observer, token, 2);
            });

        var consumer = new LambdaAsyncObserver<ICommit>((commit, _) =>
        {
            Delivered.Add(commit.CheckpointToken);
            return Task.FromResult(true);
        });
        using var client = RetryLimit is int limit
            ? new AsyncPollingClient(provider, consumer, 100, RetryDelay, maxNumOfRetriesBeforeSkip: limit)
            : new AsyncPollingClient(provider, consumer, holeDetectionWaitInterval: RetryDelay);
        client.ConfigurePollingClient(requireSafePolling: RequireSafePolling);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await client.PollAsync(timeout.Token);
    }

    private static async Task Deliver(IAsyncObserver<ICommit> observer, CancellationToken token, params long[] checkpoints)
    {
        foreach (long checkpoint in checkpoints)
        {
            var commit = A.Fake<ICommit>();
            A.CallTo(() => commit.CheckpointToken).Returns(checkpoint);
            if (!await observer.OnNextAsync(commit, token))
                break;
        }
        await observer.OnCompletedAsync(token);
    }
}

public class when_the_async_sequencer_uses_the_original_constructor : using_async_polling_with_a_checkpoint_gap
{
    [Fact]
    public void It_retries_five_times_from_the_same_checkpoint_before_skipping_the_gap()
    {
        LegacyReads.Should().Equal(0L, 0L, 0L, 0L, 0L, 0L);
        Delivered.Should().Equal(2L);
    }
}

public class when_the_async_sequencer_has_a_custom_retry_count : using_async_polling_with_a_checkpoint_gap
{
    protected override int? RetryLimit => 2;

    [Fact]
    public void It_retries_twice_before_skipping_the_gap()
    {
        LegacyReads.Should().Equal(0L, 0L, 0L);
        Delivered.Should().Equal(2L);
    }
}

public class when_a_lower_checkpoint_arrives_during_the_configured_retry_window : using_async_polling_with_a_checkpoint_gap
{
    protected override int? RetryLimit => 3;
    protected override bool LateCommitArrives => true;

    [Fact]
    public void It_delivers_the_late_commit_before_the_higher_checkpoint()
    {
        LegacyReads.Should().Equal(0L, 0L);
        Delivered.Should().Equal(1L, 2L);
    }
}

public class when_gap_detection_is_disabled_with_a_configured_retry_count : using_async_polling_with_a_checkpoint_gap
{
    protected override int? RetryLimit => 3;
    protected override int RetryDelay => 0;

    [Fact]
    public void It_does_not_retry()
    {
        LegacyReads.Should().Equal(0L);
        Delivered.Should().Equal(2L);
    }
}

public class when_safe_async_polling_has_a_configured_retry_count : using_async_polling_with_a_checkpoint_gap
{
    protected override int? RetryLimit => 3;
    protected override bool RequireSafePolling => true;

    [Fact]
    public void It_uses_only_the_safe_reader_and_delivers_across_the_gap()
    {
        LegacyReads.Should().BeEmpty();
        SafeReads.Should().Equal(0L);
        Delivered.Should().Equal(2L);
    }
}

public class when_the_async_sequencer_has_an_invalid_retry_count : SpecificationBase
{
    private Exception? _zero;
    private Exception? _negative;

    protected override void Because()
    {
        var provider = A.Fake<IPersistStreams>();
        var observer = new LambdaAsyncObserver<ICommit>((_, _) => Task.FromResult(true));
        _zero = Catch.Exception(() => new AsyncPollingClient(provider, observer, 100, 1, 0));
        _negative = Catch.Exception(() => new AsyncPollingClient(provider, observer, 100, 1, -1));
    }

    [Fact]
    public void A_retry_count_must_be_positive()
    {
        _zero.Should().BeOfType<ArgumentOutOfRangeException>().Which.ParamName.Should().Be("maxNumOfRetriesBeforeSkip");
        _negative.Should().BeOfType<ArgumentOutOfRangeException>().Which.ParamName.Should().Be("maxNumOfRetriesBeforeSkip");
    }
}
