using FluentAssertions;
using NEventStore.Persistence.AcceptanceTests;
using NEventStore.Persistence.AcceptanceTests.BDD;
using NEventStore.Persistence.InMemory;

namespace NEventStore.Tests.Persistence.InMemory;

public abstract class when_refreshing_the_in_memory_checkpoint_index_concurrently : SpecificationBase
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private InMemoryPersistenceEngine _engine = null!;
    private readonly ManualResetEventSlim _paused = new();
    private readonly ManualResetEventSlim _resume = new();
    private int _pauseOnce;
    private (string StreamId, long Checkpoint)[] _global = [];
    private (string StreamId, long Checkpoint)[] _bucket = [];
    private (string StreamId, long Checkpoint)[] _resumed = [];

    protected override void Context()
    {
        _engine = new InMemoryPersistenceEngine(_ => { }, () =>
        {
            if (Interlocked.Exchange(ref _pauseOnce, 1) != 0)
                return;
            _paused.Set();
            if (!_resume.Wait(Timeout))
                throw new TimeoutException("The paused mutation was not released.");
        });
        _engine.Commit("old".BuildAttempt(bucketId: "target"));
    }

    protected abstract void Mutate(InMemoryPersistenceEngine engine);

    protected virtual void BeforeCompetingWrite(InMemoryPersistenceEngine engine) { }

    protected override async Task BecauseAsync()
    {
        var mutation = Task.Run(() => Mutate(_engine));
        Task? writer = null;
        using var writerStarted = new ManualResetEventSlim();
        try
        {
            _paused.Wait(Timeout).Should().BeTrue();
            writer = Task.Factory.StartNew(() =>
            {
                writerStarted.Set();
                BeforeCompetingWrite(_engine);
                _engine.Commit("first".BuildAttempt(bucketId: "target"));
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            writerStarted.Wait(Timeout).Should().BeTrue();
            // The unfixed path lets this write (and any intervening reset) finish before release.
            await Task.WhenAny(writer, Task.Delay(750));
        }
        finally
        {
            _resume.Set();
            await mutation;
            if (writer != null)
                await writer;
        }

        _engine.Commit("second".BuildAttempt(bucketId: "target"));
        _global = Read(_engine.GetFrom(0));
        _bucket = Read(_engine.GetFrom("target", 0));
        _resumed = Read(_engine.GetFrom(1));
    }

    protected override void Cleanup()
    {
        _engine?.Dispose();
        _paused.Dispose();
        _resume.Dispose();
    }

    private static (string, long)[] Read(IEnumerable<ICommit> commits) =>
        commits.Select(c => (c.StreamId, c.CheckpointToken)).ToArray();

    [Fact]
    public void The_global_index_contains_the_new_commits_in_order() =>
        _global.Should().Equal(("first", 1L), ("second", 2L));

    [Fact]
    public void Both_indexes_contain_the_same_commits() =>
        _bucket.Should().Equal(_global);

    [Fact]
    public void Resuming_after_the_first_new_commit_returns_the_second() =>
        _resumed.Should().Equal(("second", 2L));
}

public class when_purging_the_in_memory_store_during_an_append
    : when_refreshing_the_in_memory_checkpoint_index_concurrently
{
    protected override void Mutate(InMemoryPersistenceEngine engine) => engine.Purge();
}

public class when_dropping_the_in_memory_store_during_an_append
    : when_refreshing_the_in_memory_checkpoint_index_concurrently
{
    protected override void Mutate(InMemoryPersistenceEngine engine) => engine.Drop();
}

public class when_deleting_an_in_memory_stream_across_a_checkpoint_reset
    : when_refreshing_the_in_memory_checkpoint_index_concurrently
{
    protected override void Mutate(InMemoryPersistenceEngine engine) => engine.DeleteStream("target", "old");

    protected override void BeforeCompetingWrite(InMemoryPersistenceEngine engine) => engine.Drop();
}

public class when_purging_an_in_memory_bucket_across_a_checkpoint_reset
    : when_refreshing_the_in_memory_checkpoint_index_concurrently
{
    protected override void Mutate(InMemoryPersistenceEngine engine) => engine.Purge("target");

    protected override void BeforeCompetingWrite(InMemoryPersistenceEngine engine) => engine.Drop();
}
