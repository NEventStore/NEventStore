using FakeItEasy;
using FluentAssertions;
using NEventStore.Persistence;
using NEventStore.Persistence.AcceptanceTests;
using NEventStore.Persistence.AcceptanceTests.BDD;
using NEventStore.PollingClient;

namespace NEventStore.Tests.Client;

public abstract class when_starting_a_stopped_synchronous_poller : SpecificationBase
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private const string BucketId = "target";
    private readonly TaskCompletionSource<bool> _handlingCommit = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> _pageReleased = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ManualResetEventSlim _allowHandlerToReturn = new();
    private IStoreEvents _store = null!;
    private PollingClient2 _client = null!;
    private ICommit _saved = null!;
    private ICommit _otherBucket = null!;
    private ICommit _nextInBucket = null!;
    private Exception? _global;
    private Exception? _globalSafe;
    private Exception? _scoped;
    private Exception? _scopedSafe;
    private long _resumedGlobally;
    private long _resumedInBucket;
    private bool _stopReturnedBeforeHandler;

    protected abstract bool StopFromHandler { get; }

    protected override void Context()
    {
        _store = Wireup.Init().UsingInMemoryPersistence().Build();
        _saved = _store.Advanced.Commit("saved".BuildAttempt(bucketId: BucketId))!;
        _otherBucket = _store.Advanced.Commit("other".BuildAttempt(bucketId: "other"))!;
        _nextInBucket = _store.Advanced.Commit("next".BuildAttempt(bucketId: BucketId))!;

        var provider = A.Fake<IPersistStreams>();
        A.CallTo(() => provider.GetFrom(0)).ReturnsLazily(() => ReadPage());
        _client = new PollingClient2(provider, _ =>
        {
            _handlingCommit.TrySetResult(true);
            if (StopFromHandler)
                return PollingClient2.HandlingResult.Stop;

            if (!_allowHandlerToReturn.Wait(Timeout))
                throw new TimeoutException("The test did not release the commit handler.");
            return PollingClient2.HandlingResult.MoveToNext;
        });
    }

    private IEnumerable<ICommit> ReadPage()
    {
        try { yield return _saved; }
        finally { _pageReleased.TrySetResult(true); }
    }

    protected override async Task BecauseAsync()
    {
        _client.StartFrom();
        _client.PollNow();
        try
        {
            await CompleteWithin(_handlingCommit.Task);
            if (StopFromHandler)
            {
                // Enumeration is disposed after the worker handles the Stop result.
                await CompleteWithin(_pageReleased.Task);
            }
            else
            {
                await CompleteWithin(Task.Run(_client.Stop));
                _stopReturnedBeforeHandler = !_pageReleased.Task.IsCompleted;
            }

            _global = Catch.Exception(() => _client.StartFrom(_saved.CheckpointToken));
            _scoped = Catch.Exception(() => _client.StartFromBucket(BucketId, _saved.CheckpointToken));
            _globalSafe = Catch.Exception(() => _client.StartFrom(_saved.CheckpointToken, requireSafePolling: true));
            _scopedSafe = Catch.Exception(() => _client.StartFromBucket(BucketId, _saved.CheckpointToken, requireSafePolling: true));
        }
        finally
        {
            _allowHandlerToReturn.Set();
        }

        await CompleteWithin(_pageReleased.Task);
        _resumedGlobally = await Resume(null);
        _resumedInBucket = await Resume(BucketId);
    }

    private async Task<long> Resume(string? bucketId)
    {
        var received = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var fresh = new PollingClient2(_store.Advanced, commit =>
        {
            received.TrySetResult(commit.CheckpointToken);
            return PollingClient2.HandlingResult.Stop;
        });

        if (bucketId == null)
            fresh.StartFrom(_saved.CheckpointToken);
        else
            fresh.StartFromBucket(bucketId, _saved.CheckpointToken, requireSafePolling: true);

        fresh.PollNow();
        await CompleteWithin(received.Task);
        return await received.Task;
    }

    private static async Task CompleteWithin(Task task)
    {
        (await Task.WhenAny(task, Task.Delay(Timeout))).Should().BeSameAs(task);
        await task;
    }

    protected override void Cleanup()
    {
        _client?.Dispose();
        _store?.Dispose();
        _allowHandlerToReturn.Dispose();
    }

    [Fact]
    public void Global_legacy_start_is_rejected() =>
        _global.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Contain("new PollingClient2");

    [Fact]
    public void Global_safe_start_is_rejected() => _globalSafe.Should().BeOfType<InvalidOperationException>();

    [Fact]
    public void Bucket_legacy_start_is_rejected() => _scoped.Should().BeOfType<InvalidOperationException>();

    [Fact]
    public void Bucket_safe_start_is_rejected() => _scopedSafe.Should().BeOfType<InvalidOperationException>();

    [Fact]
    public void A_fresh_global_client_resumes_at_the_next_commit() =>
        _resumedGlobally.Should().Be(_otherBucket.CheckpointToken);

    [Fact]
    public void A_fresh_bucket_client_resumes_at_the_next_commit_in_that_bucket() =>
        _resumedInBucket.Should().Be(_nextInBucket.CheckpointToken);

    protected void AssertStopDidNotWaitForHandler() => _stopReturnedBeforeHandler.Should().BeTrue();
}

public class when_starting_a_synchronous_poller_after_explicit_stop : when_starting_a_stopped_synchronous_poller
{
    protected override bool StopFromHandler => false;

    [Fact]
    public void Stop_does_not_wait_for_the_active_handler() => AssertStopDidNotWaitForHandler();
}

public class when_starting_a_synchronous_poller_after_handler_stop : when_starting_a_stopped_synchronous_poller
{
    protected override bool StopFromHandler => true;
}
