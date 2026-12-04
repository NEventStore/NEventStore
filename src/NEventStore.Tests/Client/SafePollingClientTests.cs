using System.Collections.Concurrent;
using FakeItEasy;
using FluentAssertions;
using NEventStore.Persistence;
using NEventStore.Persistence.AcceptanceTests;
using NEventStore.Persistence.AcceptanceTests.BDD;
using NEventStore.Persistence.InMemory;
using NEventStore.PollingClient;

namespace NEventStore.Tests.Client;

public class when_using_safe_polling_through_store_advanced : SpecificationBase
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private long[] _sync = [];
    private long[] _async = [];

    protected override async Task BecauseAsync()
    {
        using var engine = new InMemoryPersistenceEngine();
        engine.Commit("start".BuildAttempt(bucketId: "target"));
        engine.Commit("other-bucket".BuildAttempt(bucketId: "other"));
        engine.Commit("hidden".BuildAttempt(bucketId: "target"));
        engine.Commit("visible".BuildAttempt(bucketId: "target"));

        var store = new OptimisticEventStore(engine, [new HideStreamHook()], []);
        var syncSeen = new ConcurrentQueue<long>();
        using var syncCompleted = new ManualResetEventSlim();
        using var sync = new PollingClient2(store.Advanced, commit =>
        {
            syncSeen.Enqueue(commit.CheckpointToken);
            syncCompleted.Set();
            return PollingClient2.HandlingResult.Stop;
        }, waitInterval: 10000);
        sync.StartFromBucket("target", 1, requireSafePolling: true);
        sync.PollNow();
        syncCompleted.Wait(Timeout).Should().BeTrue();
        _sync = syncSeen.ToArray();

        var asyncSeen = new ConcurrentQueue<long>();
        using var asyncCompleted = new ManualResetEventSlim();
        var observer = new LambdaAsyncObserver<ICommit>((commit, _) =>
        {
            asyncSeen.Enqueue(commit.CheckpointToken);
            return Task.FromResult(false);
        }, onCompletedAsync: _ =>
        {
            asyncCompleted.Set();
            return Task.CompletedTask;
        });
        using var asyncClient = new AsyncPollingClient(store.Advanced, observer, holeDetectionWaitInterval: 10000);
        asyncClient.Start("target", 1, requireSafePolling: true);
        asyncCompleted.Wait(Timeout).Should().BeTrue();
        await asyncClient.StopAsync();
        _async = asyncSeen.ToArray();
    }

    [Fact]
    public void The_sync_client_advances_over_permanent_gaps_and_applies_hooks() => _sync.Should().Equal(4L);

    [Fact]
    public void The_async_client_advances_over_permanent_gaps_without_using_gap_retries() => _async.Should().Equal(4L);

    private sealed class HideStreamHook : PipelineHookBase
    {
        public override ICommit? SelectCommit(ICommit committed) =>
            committed.StreamId == "hidden" ? null : committed;
    }
}

public class when_safe_polling_cannot_be_guaranteed : SpecificationBase
{
    private Exception? _syncError;
    private Exception? _asyncError;

    protected override void Because()
    {
        var provider = A.Fake<IPersistStreams>();
        var store = new OptimisticEventStore(provider, [new PassThroughHook()], []);
        using var sync = new PollingClient2(store.Advanced, _ => PollingClient2.HandlingResult.Stop);
        using var asyncClient = new AsyncPollingClient(store.Advanced,
            new LambdaAsyncObserver<ICommit>((_, _) => Task.FromResult(false)));
        _syncError = Catch.Exception(() => sync.StartFrom(0, requireSafePolling: true));
        _asyncError = Catch.Exception(() => asyncClient.Start(0, requireSafePolling: true));
    }

    [Fact]
    public void Neither_client_silently_uses_legacy_reads()
    {
        _syncError.Should().BeOfType<NotSupportedException>();
        _asyncError.Should().BeOfType<NotSupportedException>();
    }

    private sealed class PassThroughHook : PipelineHookBase { }
}

public class when_an_async_safe_poll_stops_before_acknowledging_a_commit : SpecificationBase
{
    private readonly List<long> _starts = [];
    private readonly List<long> _deliveries = [];

    protected override async Task BecauseAsync()
    {
        using var engine = new InMemoryPersistenceEngine();
        engine.Commit("first".BuildAttempt());
        engine.Commit("second".BuildAttempt());
        engine.Commit("third".BuildAttempt());

        var provider = A.Fake<IPersistStreams>(o => o.Implements<ISafeCheckpointPolling>());
        var safe = (ISafeCheckpointPolling)provider;
        A.CallTo(() => safe.SupportsSafeCheckpointPolling).Returns(true);
        A.CallTo(() => safe.ReadForPollingAsync(A<long>._, A<string?>._, A<IAsyncObserver<ICommit>>._, A<CancellationToken>._))
            .ReturnsLazily((long checkpoint, string? bucket, IAsyncObserver<ICommit> observer, CancellationToken token) =>
            {
                _starts.Add(checkpoint);
                return _starts.Count == 1
                    ? observer.OnCompletedAsync(token)
                    : engine.ReadForPollingAsync(checkpoint, bucket, observer, token);
            });
        using var client = new AsyncPollingClient(provider, new LambdaAsyncObserver<ICommit>((commit, _) =>
        {
            _deliveries.Add(commit.CheckpointToken);
            return Task.FromResult(commit.CheckpointToken != 3 || _deliveries.Count(x => x == 3) > 1);
        }));
        client.ConfigurePollingClient(1L, requireSafePolling: true);
        await client.PollAsync(CancellationToken.None); // Empty while at a nonzero saved checkpoint.
        await client.PollAsync(CancellationToken.None); // Acknowledge 2, stop at 3.
        await client.PollAsync(CancellationToken.None); // Resume at 2; 3 is delivered again.
    }

    [Fact]
    public void The_saved_position_neither_regresses_nor_acknowledges_the_stopped_commit() =>
        _starts.Should().Equal(1L, 1L, 2L);

    [Fact]
    public void The_unacknowledged_commit_is_delivered_again() => _deliveries.Should().Equal(2L, 3L, 3L);
}

public class when_a_select_hook_rewrites_the_safe_checkpoint : SpecificationBase
{
    private Exception? _syncError;
    private Exception? _asyncError;
    private bool _delivered;

    protected override async Task BecauseAsync()
    {
        using var engine = new InMemoryPersistenceEngine();
        engine.Commit("first".BuildAttempt());
        var store = new OptimisticEventStore(engine, [new RewriteCheckpointHook()], []);
        var reader = (ISafeCheckpointPolling)store.Advanced;
        _syncError = Catch.Exception(() => reader.ReadForPolling(0, null).ToArray());
        var observer = new LambdaAsyncObserver<ICommit>((_, _) =>
        {
            _delivered = true;
            return Task.FromResult(true);
        }, (error, _) =>
        {
            _asyncError = error;
            return Task.CompletedTask;
        });
        await reader.ReadForPollingAsync(0, null, observer);
    }

    [Fact]
    public void Neither_path_delivers_a_checkpoint_the_provider_did_not_issue()
    {
        _syncError.Should().BeOfType<InvalidOperationException>();
        _asyncError.Should().BeOfType<InvalidOperationException>();
        _delivered.Should().BeFalse();
    }

    private sealed class RewriteCheckpointHook : PipelineHookBase
    {
        public override ICommit SelectCommit(ICommit commit) =>
            new Commit(commit.BucketId, commit.StreamId, commit.StreamRevision, commit.CommitId,
                commit.CommitSequence, commit.CommitStamp, 1000, commit.Headers, commit.Events);
    }
}

public class when_the_sync_safe_handler_requests_retry : SpecificationBase
{
    private long[] _received = [];

    protected override void Because()
    {
        using var engine = new InMemoryPersistenceEngine();
        engine.Commit("first".BuildAttempt());
        engine.Commit("second".BuildAttempt());
        var items = new ConcurrentQueue<long>();
        using var complete = new ManualResetEventSlim();
        using var client = new PollingClient2(engine, commit =>
        {
            items.Enqueue(commit.CheckpointToken);
            if (items.Count == 1)
                return PollingClient2.HandlingResult.Retry;
            if (commit.CheckpointToken == 2)
            {
                complete.Set();
                return PollingClient2.HandlingResult.Stop;
            }
            return PollingClient2.HandlingResult.MoveToNext;
        }, waitInterval: 100);
        client.StartFrom(0, requireSafePolling: true);
        client.PollNow();
        complete.Wait(TimeSpan.FromSeconds(10)).Should().BeTrue();
        _received = items.ToArray();
    }

    [Fact]
    public void Retry_does_not_consume_a_checkpoint() => _received.Should().Equal(1L, 1L, 2L);
}
