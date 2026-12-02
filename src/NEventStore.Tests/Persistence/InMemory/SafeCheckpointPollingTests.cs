using FluentAssertions;
using NEventStore.Persistence.AcceptanceTests;
using NEventStore.Persistence.AcceptanceTests.BDD;
using NEventStore.Persistence.InMemory;

namespace NEventStore.Tests.Persistence.InMemory;

public class when_resuming_after_concurrent_checkpoints_across_buckets : SpecificationBase
{
    private long[] _received = [];

    protected override async Task BecauseAsync()
    {
        using var allocated = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var secondStarted = new ManualResetEventSlim();
        var timeout = TimeSpan.FromSeconds(10);
        using var engine = new InMemoryPersistenceEngine(checkpoint =>
        {
            if (checkpoint != 1)
                return;
            allocated.Set();
            if (!release.Wait(timeout))
                throw new TimeoutException("The first writer was never released.");
        });

        var first = Task.Factory.StartNew(
            () => engine.Commit("first".BuildAttempt(bucketId: "a")),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Task<ICommit?>? second = null;
        long[] before = [];
        try
        {
            allocated.Wait(timeout).Should().BeTrue();
            second = Task.Factory.StartNew(() =>
            {
                secondStarted.Set();
                return engine.Commit("second".BuildAttempt(bucketId: "b"));
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            secondStarted.Wait(timeout).Should().BeTrue();
            // The unfixed engine can finish the second append while the first is paused.
            if (await Task.WhenAny(second, Task.Delay(750)) == second)
            {
                await second;
                before = engine.GetFrom(0).Select(c => c.CheckpointToken).ToArray();
            }
        }
        finally
        {
            release.Set();
            await first;
            if (second != null)
                await second;
        }

        _received = before.Concat(engine.GetFrom(before.LastOrDefault()).Select(c => c.CheckpointToken)).ToArray();
    }

    [Fact]
    public void The_saved_position_never_skips_the_delayed_commit()
    {
        _received.Should().Equal(1L, 2L);
    }
}

public class when_reading_safe_checkpoints_in_memory : SafeCheckpointPollingContract
{
    protected override NEventStore.Persistence.IPersistStreams CreateStore() => new InMemoryPersistenceEngine();
}
