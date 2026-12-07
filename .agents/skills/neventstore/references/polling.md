# Polling and projections

Install `NEventStore.PollingClient` alongside the core package. Use `AsyncPollingClient` when handlers perform asynchronous work, or `PollingClient2` for synchronous callbacks. Use the persistence checkpoint provided by `ICommit.CheckpointToken`, with a separate saved position for each projection and feed scope. Enabling a different feed or bucket requires its own checkpoint policy.

Apply projection writes before recording the checkpoint. Prefer one transaction for the effects, deduplication marker and checkpoint when they share a database. Otherwise make effects idempotent, so interruption after the write but before the checkpoint does not cause a second effect. Avoid claiming exactly-once delivery. The application owns checkpoint persistence; current NEventStore does not maintain a global dispatched flag per commit. Shut down before disposing the store. A synchronous stop only signals; it does not join. An asynchronous stop or dispose awaits the background worker and belongs to the subscription owner, not to the worker's callback.

## Choose by installed API

- **Published 10.2.1 baseline:** use the legacy start overloads. A missing lower checkpoint can still appear after you save a higher one. The async client can try to fill gaps with `new AsyncPollingClient(store.Advanced, observer, waitInterval: 100, holeDetectionWaitInterval: 500)`. Both delays are in milliseconds; the defaults are 100 and 0, respectively. A zero hole delay disables gap detection; otherwise the baseline gives a gap five retries. Permanent gaps are legal, and a late commit after the retry window can be missed. With gap detection off in 10.2.1, an empty first async read can also reset the client's in-memory position; keep projection effects idempotent and preserve your own saved position. Newer clients keep the supplied resume position on an empty read.
- **Newer polling packages:** if the installed constructor exposes `maxNumOfRetriesBeforeSkip`, it can override the default of five for legacy async polling. E.g. add `maxNumOfRetriesBeforeSkip: 3` to the call above. The synchronous client has no timed sequencer.
- **Safe-capable versions:** if the resolved polling package exposes the `requireSafePolling` start overloads and the initialized provider supports the capability, use [safe checkpoint polling](safe-polling.md). It does not use timed gap skipping. These APIs are not in 10.2.1. Do not mix in a source-only API when writing for published 10.2.1.

## Stop and resume

- **Async:** never await `StopAsync()` or `DisposeAsync()` on the same client inside one of its background callbacks, and don't call synchronous `Dispose()` there. Older clients can wait on themselves; versions with the guard throw `InvalidOperationException`. Signal the owner and return. The owner calls and awaits shutdown outside the callback. `StopAsync()` joins the background worker only; await any directly invoked `PollAsync` separately. Returning `false` stops delivery; only safe mode explicitly leaves that commit unacknowledged in the poller. In all modes, the next run starts from the application's durable checkpoint.
- **Sync:** `Stop()` and `HandlingResult.Stop` are terminal for the instance. Old versions silently allow a start call on a stopped worker; versions with the guard throw `InvalidOperationException`. No in-flight read is canceled or joined. Let the old read and handler finish before restarting or disposing shared storage, then create a fresh client using the [same scope and saved position](#resume-with-a-fresh-synchronous-client).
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

Run the following as `Program.cs` in a modern .NET console project referencing the published core and polling 10.2.1 packages. The collections stand in for **durably saved** projection rows and the checkpoint. The in-memory store survives only for the lifetime of this example; the polling clients are restarted independently.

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
    // This is the owner, not the callback. It is safe to await shutdown here.
    var received = await handled.Task.WaitAsync(TimeSpan.FromSeconds(10));
    await client.StopAsync();
    if (received <= fromCheckpoint)
        throw new InvalidOperationException("Did not resume after the requested checkpoint.");
}
```

**Further reading (10.2.1):** [sync and async polling example](https://github.com/NEventStore/NEventStore/blob/10.2.1/src/NEventStore.PollingClientExample/MainProgram.cs) and [async client API](https://github.com/NEventStore/NEventStore/blob/10.2.1/src/NEventStore.PollingClient/AsyncPollingClient.cs). The example's checkpoint loader is a stub; use durable storage in an application.
