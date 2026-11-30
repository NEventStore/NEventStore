# Polling and projections

Install `NEventStore.PollingClient` alongside the core package. Use `AsyncPollingClient` when handlers perform asynchronous work, or `PollingClient2` for synchronous callbacks. Use the persistence checkpoint provided by `ICommit.CheckpointToken`, with a separate saved position for each projection and feed scope. Enabling a different feed or bucket requires its own checkpoint policy.

Apply projection writes before recording the checkpoint. Prefer one transaction for the effects, deduplication marker and checkpoint when they share a database. Otherwise make effects idempotent, so interruption after the write but before the checkpoint does not cause a second effect. Avoid claiming exactly-once delivery. The application owns checkpoint persistence; current NEventStore does not maintain a global dispatched flag per commit. Stop and await the polling client before disposing the store; let the observer respect cancellation and surface failures.

## Verify restart against a deliberately stale checkpoint

Run the following as `Program.cs` in a clean console project referencing both core and polling packages. The collections stand in for **durably saved** projection rows and the checkpoint. The in-memory store survives only for the lifetime of this example; the polling clients are restarted independently.

```csharp
using NEventStore;
using NEventStore.PollingClient;

using var store = Wireup.Init().UsingInMemoryPersistence().Build();
Append("order-1");

var projected = new HashSet<long>();
long savedCheckpoint = 0;
int effects = 0;
await PollOnce(savedCheckpoint, saveCheckpoint: false); // Effects written, checkpoint not saved.
await PollOnce(savedCheckpoint, saveCheckpoint: true);  // Same commit delivered again.
Append("order-2");
await PollOnce(savedCheckpoint, saveCheckpoint: true);  // Resume after the first commit.

if (effects != 2 || projected.Count != 2 || savedCheckpoint != projected.Max())
    throw new InvalidOperationException("Unexpected projection effects or checkpoint.");

void Append(string streamId)
{
    using var stream = store.OpenStream(streamId, 0, int.MaxValue);
    stream.Add(new EventMessage { Body = streamId });
    stream.CommitChanges(Guid.NewGuid());
}

async Task PollOnce(long fromCheckpoint, bool saveCheckpoint)
{
    var handled = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
    var observer = new LambdaAsyncObserver<ICommit>((commit, token) =>
    {
        token.ThrowIfCancellationRequested();
        if (projected.Add(commit.CheckpointToken))
            effects++;
        if (saveCheckpoint)
            savedCheckpoint = commit.CheckpointToken;
        handled.TrySetResult(commit.CheckpointToken);
        return Task.FromResult(false); // Stop after one commit for this demonstration.
    }, onErrorAsync: (error, _) =>
    {
        handled.TrySetException(error);
        return Task.CompletedTask;
    });

    await using var client = new AsyncPollingClient(store.Advanced, observer);
    client.Start(fromCheckpoint);
    var received = await handled.Task.WaitAsync(TimeSpan.FromSeconds(10));
    await client.StopAsync();
    if (received <= fromCheckpoint)
        throw new InvalidOperationException("Did not resume after the requested checkpoint.");
}
```

**Further reading (10.2.1):** [sync and async polling example](https://github.com/NEventStore/NEventStore/blob/10.2.1/src/NEventStore.PollingClientExample/MainProgram.cs) and [async client API](https://github.com/NEventStore/NEventStore/blob/10.2.1/src/NEventStore.PollingClient/AsyncPollingClient.cs). The example's checkpoint loader is a stub; use durable storage in an application.
