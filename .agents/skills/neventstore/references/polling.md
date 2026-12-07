# Polling and projections

Install `NEventStore.PollingClient` alongside the core package. Use `AsyncPollingClient` when handlers perform asynchronous work, or `PollingClient2` for synchronous callbacks. Use the persistence checkpoint provided by `ICommit.CheckpointToken`, with a separate saved position for each projection and feed scope. Enabling a different feed or bucket requires its own checkpoint policy.

Apply projection writes before recording the checkpoint. Prefer one transaction for the effects, deduplication marker and checkpoint when they share a database. Otherwise make effects idempotent, so interruption after the write but before the checkpoint does not cause a second effect. Avoid claiming exactly-once delivery. The application owns checkpoint persistence; current NEventStore does not maintain a global dispatched flag per commit. Shut down before disposing the store. A synchronous stop only signals; it does not join. An asynchronous stop or dispose awaits the background worker and belongs to the subscription owner, not to the worker's callback.

## Choose a polling mode

- **Safe polling** requires an initialized provider that supports `ISafeCheckpointPolling`. Pass `requireSafePolling: true` to the [safe start overloads](safe-polling.md).
- **Legacy polling** is the default when you omit `requireSafePolling`. The async client defaults to a 100 ms idle delay and a zero gap delay. Set `holeDetectionWaitInterval` to a positive millisecond value to enable gap detection. The original constructor tries five times before skipping a gap. The 10.3.0 overload accepts a positive `maxNumOfRetriesBeforeSkip`. The synchronous client has no timed sequencer. Permanent gaps are legal, and a commit that arrives after the retry window can be missed.

## Stop and resume

- **Async:** never await `StopAsync()` or `DisposeAsync()` on the same client inside one of its background callbacks, and don't call synchronous `Dispose()` there. In 10.3.0 these calls throw `InvalidOperationException` on the active background worker. Signal the owner and return. The owner calls and awaits shutdown outside the callback. `StopAsync()` joins the background worker only; await any directly invoked `PollAsync` separately. Returning `false` stops delivery; only safe mode explicitly leaves that commit unacknowledged in the poller. In all modes, the next run starts from the application's durable checkpoint.
- **Sync:** `Stop()` and `HandlingResult.Stop` are terminal for the instance. In 10.3.0 starting a stopped instance throws `InvalidOperationException`. No in-flight read is canceled or joined. Let the old read and handler finish before restarting or disposing shared storage, then create a fresh client using the [same scope and saved position](#resume-with-a-fresh-synchronous-client).
- Polling callbacks may receive `OnErrorAsync` without the worker setting `LastPollingError`. Conversely an unhandled provider exception can set `LastPollingError` and exit the async loop. Monitor successful reads and errors, not just `LastActivityTimestamp`, which reports attempts. Recreate or stop and restart the async client from the durable checkpoint after a failure.

## Resume with a fresh synchronous client

After coordinating completion of any old read or handler, reload the durable
checkpoint. Use a new client, the same scope, and the same mode:

```csharp
var savedCheckpoint = await LoadCheckpointAsync();
using var resumed = new PollingClient2(store.Advanced, commit =>
{
    ApplyAndSave(commit, commit.CheckpointToken);
    return PollingClient2.HandlingResult.MoveToNext;
});
resumed.StartFromBucket(bucketId, savedCheckpoint);
// For all buckets: resumed.StartFrom(savedCheckpoint).
// If this subscription already uses safe polling, keep requireSafePolling: true.
// Keep resumed in scope for the lifetime of the subscription.
```

`LoadCheckpointAsync` and `ApplyAndSave` are application code. If a handler
returns `HandlingResult.Stop` before applying a commit, do not persist that
commit's checkpoint. `Stop()` and `Dispose()` do not wait for an in-flight
synchronous read or handler.

## Verify restart against a deliberately stale checkpoint

Run the following as `Program.cs` in a modern .NET console project referencing the core and polling 10.3.0 packages. The collections stand in for **durably saved** projection rows and the checkpoint. The in-memory store survives only for the lifetime of this example; the polling clients are restarted independently.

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

    await using var client = new AsyncPollingClient(store.Advanced, observer,
        waitInterval: 100, holeDetectionWaitInterval: 500, maxNumOfRetriesBeforeSkip: 3);
    client.Start(fromCheckpoint);
    // This is the owner, not the callback. It is safe to await shutdown here.
    var received = await handled.Task.WaitAsync(TimeSpan.FromSeconds(10));
    await client.StopAsync();
    if (received <= fromCheckpoint)
        throw new InvalidOperationException("Did not resume after the requested checkpoint.");
}
```
