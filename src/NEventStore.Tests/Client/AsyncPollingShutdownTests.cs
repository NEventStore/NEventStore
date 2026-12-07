using FakeItEasy;
using FluentAssertions;
using NEventStore.Persistence;
using NEventStore.Persistence.AcceptanceTests;
using NEventStore.Persistence.AcceptanceTests.BDD;
using NEventStore.Persistence.InMemory;
using NEventStore.PollingClient;

namespace NEventStore.Tests.Client;

public abstract class when_an_async_polling_observer_tries_to_join_its_worker : SpecificationBase
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private readonly TaskCompletionSource<Task> _shutdown = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> _ownerCanceled = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> _callbackFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly InMemoryPersistenceEngine _store = new();
    private AsyncPollingClient _client = null!;
    private long _savedCheckpoint;
    private long _unhandledCheckpoint;
    private Exception? _shutdownError;
    private bool _ownerWaited;
    private bool _ownerJoined;
    protected long ResumedCheckpoint { get; private set; }

    protected virtual bool InErrorCallback => false;
    protected abstract Task Shutdown(AsyncPollingClient client);

    protected override void Context()
    {
        IPersistStreams persistence = _store;
        if (InErrorCallback)
        {
            persistence = A.Fake<IPersistStreams>();
            A.CallTo(() => persistence.GetFromAsync(A<long>._, A<IAsyncObserver<ICommit>>._, A<CancellationToken>._))
                .ReturnsLazily((long _, IAsyncObserver<ICommit> observer, CancellationToken token) =>
                    observer.OnErrorAsync(new StorageException("Read failed"), token));
        }
        else
        {
            _savedCheckpoint = _store.Commit("saved".BuildAttempt())!.CheckpointToken;
            _unhandledCheckpoint = _store.Commit("not acknowledged".BuildAttempt())!.CheckpointToken;
        }
        _client = new AsyncPollingClient(persistence, new LambdaAsyncObserver<ICommit>(
            async (_, token) => { await TryShutdown(token); return false; },
            (_, token) => TryShutdown(token)));
    }

    private async Task TryShutdown(CancellationToken token)
    {
        using var registration = token.Register(() => _ownerCanceled.TrySetResult(true));
        await Task.Yield(); // A thread ID or Task.CurrentId is not a valid callback test after an await.
        Task shutdown = Shutdown(_client);
        _shutdown.TrySetResult(shutdown);
        try
        {
            // Independent escape route: the baseline joins this callback and cannot finish.
            if (await Task.WhenAny(shutdown, _release.Task) == shutdown)
                await shutdown;
        }
        catch (InvalidOperationException)
        {
            // Inspect the fault in the test, then hold the callback to verify the owner's join.
        }
        await _release.Task;
        _callbackFinished.TrySetResult(true);
    }

    protected override async Task BecauseAsync()
    {
        _client.Start(_savedCheckpoint, requireSafePolling: !InErrorCallback);
        Task? shutdown = null;
        Task? owner = null;
        try
        {
            shutdown = await CompleteWithin(_shutdown.Task);
            if (await Task.WhenAny(shutdown, Task.Delay(750)) == shutdown)
            {
                _shutdownError = shutdown.Exception?.InnerException;
                owner = _client.StopAsync();
                await CompleteWithin(_ownerCanceled.Task);
                _ownerWaited = !owner.IsCompleted;
            }
        }
        finally
        {
            _release.TrySetResult(true);
            await CompleteWithin(_callbackFinished.Task);
            if (owner != null)
            {
                await CompleteWithin(owner);
                _ownerJoined = true;
            }
            else if (shutdown != null)
            {
                // In the old implementation this completes only after we release the callback.
                await CompleteWithin(shutdown);
            }
        }
        if (!InErrorCallback)
        {
            var resumed = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
            var reader = new AsyncPollingClient(_store, new LambdaAsyncObserver<ICommit>((commit, _) =>
            {
                resumed.TrySetResult(commit.CheckpointToken);
                return Task.FromResult(false);
            }));
            reader.Start(_savedCheckpoint, requireSafePolling: true);
            try { ResumedCheckpoint = await CompleteWithin(resumed.Task); }
            finally { await CompleteWithin(reader.DisposeAsync().AsTask()); }
        }
    }

    private static async Task<T> CompleteWithin<T>(Task<T> task)
    {
        await CompleteWithin((Task)task);
        return await task;
    }

    private static async Task CompleteWithin(Task task)
    {
        (await Task.WhenAny(task, Task.Delay(Timeout))).Should().BeSameAs(task);
        await task;
    }


    protected override void Cleanup()
    {
        _client.Dispose();
        _store.Dispose();
    }

    [Fact]
    public void The_callback_gets_an_actionable_failure_instead_of_waiting_for_itself() =>
        _shutdownError.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Contain("owner");

    [Fact]
    public void Owner_shutdown_still_joins_the_worker() => (_ownerWaited && _ownerJoined).Should().BeTrue();

    protected void AssertResumeFromSavedCheckpoint() => ResumedCheckpoint.Should().Be(_unhandledCheckpoint);
}

public class when_the_async_commit_observer_calls_stop
    : when_an_async_polling_observer_tries_to_join_its_worker
{
    protected override Task Shutdown(AsyncPollingClient client) => client.StopAsync();

    [Fact]
    public void Returning_false_does_not_acknowledge_the_commit() => AssertResumeFromSavedCheckpoint();
}

public class when_the_async_commit_observer_calls_dispose
    : when_the_async_commit_observer_calls_stop
{
    protected override Task Shutdown(AsyncPollingClient client) => client.DisposeAsync().AsTask();
}

public class when_the_async_error_observer_calls_stop
    : when_an_async_polling_observer_tries_to_join_its_worker
{
    protected override bool InErrorCallback => true;
    protected override Task Shutdown(AsyncPollingClient client) => client.StopAsync();
}

public class when_the_async_error_observer_calls_dispose
    : when_the_async_error_observer_calls_stop
{
    protected override Task Shutdown(AsyncPollingClient client) => client.DisposeAsync().AsTask();
}
