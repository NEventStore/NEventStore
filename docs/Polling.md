# Configuring commit polling

Use the `NEventStore.PollingClient` package with an initialized event store. Pass
`store.Advanced` to the client so the normal pipeline hooks remain in effect.
Start one client per subscription, either for all buckets or for one bucket.
The examples assume your application loads `savedCheckpoint` for that
subscription and supplies the projection handlers. Start at `0` for a new
projection that should read all retained commits.

| Mode | Client | Behavior |
| --- | --- | --- |
| Legacy, no gap detection | `PollingClient2` or `AsyncPollingClient` | Reads after the saved checkpoint without waiting for missing numbers. |
| Legacy, timed gap detection | `AsyncPollingClient` only | Gives late checkpoints a chance to arrive, then skips the gap if it persists. Best effort, not a no-loss guarantee. |
| Safe checkpoint polling | Either client, with a compatible provider | The provider bounds the read so an eligible lower checkpoint cannot appear after the poller has advanced past it. Gaps are allowed. |

## Legacy async sequencer

Pass a positive `holeDetectionWaitInterval` to the async client and use its
legacy `Start` overload. Both intervals are in milliseconds.

```csharp
using var legacy = new AsyncPollingClient(
    store.Advanced, observer, waitInterval: 100, holeDetectionWaitInterval: 500,
    maxNumOfRetriesBeforeSkip: 3);
legacy.Start(savedCheckpoint);
// For a single bucket, use legacy.Start(bucketId, savedCheckpoint) instead.
```

- `waitInterval` defaults to **100 ms**. It controls the delay between ordinary
  idle polls, not the delay between gap retries.
- `holeDetectionWaitInterval` defaults to **0** (sequencer disabled). A positive
  value is the pause before retrying from the same checkpoint when the next
  returned commit is not the expected consecutive number.
- The original constructor uses **five retries**. To override that count, pass
  a positive `maxNumOfRetriesBeforeSkip` to the overload shown above. The example
  retries **three times** at 500 ms per retry, about 1.5 seconds of waiting plus
  query time while the gap remains visible. If it persists, the sequencer logs a
  warning and offers the higher commit to the handler.
- Rollbacks, deleted commits, pipeline filters, and commits in other buckets
  can all create legitimate gaps. If a lower commit arrives after the higher
  one has been handled and saved, a restart from the saved checkpoint will
  not recover it. The synchronous client has no timed sequencer.

## Safe checkpoint polling

Configure and initialize the provider before starting the poller. For example,
the built-in in-memory provider can be used without provider-specific options:

```csharp
using var store = Wireup.Init().UsingInMemoryPersistence().Build();
```

For a database provider, use a version that implements
`ISafeCheckpointPolling` and follow its configuration instructions for readers,
writers, and storage initialization. Some providers require every writer
sharing the store to opt in together. For SQL, launch polling outside any
ambient transaction. For MongoDB using public Wireup, call
`InitializeStorageEngine()` before `Build()` so topology and capability are
established before starting the client.

Choose **one** of these start calls per client:

```csharp
using var safe = new AsyncPollingClient(store.Advanced, observer, waitInterval: 100);
safe.Start(savedCheckpoint, requireSafePolling: true);
// For one bucket, use safe.Start(bucketId, savedCheckpoint, requireSafePolling: true) instead.
```

```csharp
using var safe = new PollingClient2(store.Advanced, commit =>
{
    ApplyAndSave(commit, commit.CheckpointToken);
    return PollingClient2.HandlingResult.MoveToNext;
});
safe.StartFrom(savedCheckpoint, requireSafePolling: true);
// For one bucket, use safe.StartFromBucket(bucketId, savedCheckpoint, requireSafePolling: true) instead.
```

These types are in `NEventStore.PollingClient`; event store and commit types are
in `NEventStore`. Safe polling bypasses timed gap detection even if an async
client was constructed with a positive `holeDetectionWaitInterval` or custom
`maxNumOfRetriesBeforeSkip`. If the
provider does not advertise support, startup throws `NotSupportedException`
instead of silently using legacy polling. Start overloads without
`requireSafePolling` still select legacy polling.

## Save, stop, and resume

The observer or handler owns the durable checkpoint. Save the original
`commit.CheckpointToken` only after handling that commit successfully. Prefer
committing the projection update and checkpoint together; otherwise design
the handler to tolerate redelivery. A checkpoint belongs to its store and
subscription. Pipeline hooks may filter commits but must not rewrite safe
checkpoints. Safe polling prevents new misses in a qualified configuration;
it does not repair earlier misses or make a saved position valid after a
destructive reset or a restore that lost writes.

A finite database timeout limits a blocked attempt; it never tells the poller
to skip a gap. In safe mode an async observer returning `false` stops without
acknowledging that commit internally. After stopping, restart from the
application's last durably handled checkpoint, not from an observed higher
checkpoint or the provider's upper bound.

If an async polling exception escapes the provider, the background loop records `LastPollingError` and exits. Use a
fresh client or await `StopAsync()` before starting the same instance again.
On a reused async client, `LastPollingError` can still contain the prior error.

An async observer running on the background worker cannot stop or dispose its
own client. `StopAsync()`, `DisposeAsync()`, and `Dispose()` report
`InvalidOperationException` there rather than waiting on that same worker.
Let the subscription owner await shutdown outside the callback: signal the owner
and return, or return `false` from `OnNextAsync` to stop delivery. Safe mode
does not acknowledge that commit. If you also call `PollAsync` directly,
await that task separately; `StopAsync()` joins only the background worker.

### Resume a stopped synchronous client

`PollingClient2.Stop()` and returning `HandlingResult.Stop` from the handler
both permanently stop that instance. `StartFrom` and `StartFromBucket` then
throw `InvalidOperationException`, in legacy and safe modes. `Stop()` only
requests shutdown. It doesn't cancel a database call or wait for an in-flight
read or handler. Keep the store alive until its in-flight work has finished,
and coordinate that completion before starting another reader for the same
projection.

After the old client's in-flight work has finished, create a **new**
`PollingClient2`. This example assumes a compatible provider and reloads the
checkpoint durable storage recorded for that subscription:

```csharp
var lastSavedCheckpoint = await LoadCheckpointAsync();
using var resumedClient = new PollingClient2(store.Advanced, commit =>
{
    ApplyAndSave(commit, commit.CheckpointToken);
    return PollingClient2.HandlingResult.MoveToNext;
});

// Preserve the original scope and polling mode.
resumedClient.StartFromBucket(bucketId, lastSavedCheckpoint, requireSafePolling: true);
// For all buckets, use StartFrom(lastSavedCheckpoint, requireSafePolling: true) instead.
// For legacy polling, omit requireSafePolling. Keep the client in scope while it runs.
```

### Stop from an observer without waiting on the worker

The observer can ask to stop before handling a commit, or signal an error.
The code that started the client (the subscription owner) receives that
signal and waits for shutdown outside the callback.

#### Supply the application shutdown token

`applicationStopping` is a standard .NET `CancellationToken` supplied by
your application. NEventStore does not create it. In a console app, create
a `CancellationTokenSource` and cancel it on Ctrl+C:

```csharp
using var shutdown = new CancellationTokenSource();

ConsoleCancelEventHandler onCtrlC = (_, args) =>
{
    args.Cancel = true; // Let the owner finish shutting down before the process exits.
    shutdown.Cancel();
};
Console.CancelKeyPress += onCtrlC;
try
{
    var savedCheckpoint = await LoadCheckpointAsync();
    await RunProjectionAsync(store, savedCheckpoint, shutdown.Token);
}
finally
{
    Console.CancelKeyPress -= onCtrlC;
}
```

In a .NET `BackgroundService`, pass the `stoppingToken` supplied to
`ExecuteAsync` instead. If you're wiring this up elsewhere in a Generic
Host, pass `IHostApplicationLifetime.ApplicationStopping`. You don't need
the console handler when the host already supplies a token.

#### Have the owner await shutdown

`ShouldPauseBefore` and `ApplyAndSaveAsync` are your projection code.
The application token and the observer callbacks only **request** shutdown.
The owner awaits `StopAsync()` after the request, not inside the callback.

```csharp
async Task RunProjectionAsync(
    IStoreEvents store, long savedCheckpoint, CancellationToken applicationStopping)
{
    var stopRequested = new TaskCompletionSource<Exception?>(
        TaskCreationOptions.RunContinuationsAsynchronously);
    using var registration = applicationStopping.Register(
        () => stopRequested.TrySetResult(null));

    var observer = new LambdaAsyncObserver<ICommit>(
        async (commit, token) =>
        {
            if (stopRequested.Task.IsCompleted || ShouldPauseBefore(commit))
            {
                stopRequested.TrySetResult(null);
                return false; // Do not handle or save this commit.
            }

            await ApplyAndSaveAsync(commit, commit.CheckpointToken, token);
            return true;
        },
        onErrorAsync: (error, _) =>
        {
            stopRequested.TrySetResult(error);
            return Task.CompletedTask; // Do not wait for StopAsync here.
        });

    await using var client = new AsyncPollingClient(store.Advanced, observer);
    client.Start(savedCheckpoint, requireSafePolling: true);

    var error = await stopRequested.Task;
    await client.StopAsync(); // Outside the callback; waits for the worker.
    if (error is not null)
        Console.Error.WriteLine(error);
}
```

This signal handles errors delivered to `OnErrorAsync`. If a provider throws
without notifying the observer, the worker can exit with `LastPollingError`
set instead; monitor that property separately.

### Resume after stopping before a commit

The next time you run the projection, load the checkpoint that was actually
saved and pass the new run's shutdown token. The console example already does
this each time it starts, and `RunProjectionAsync` creates a fresh observer and
stop signal. For example, if the last saved checkpoint is 41 and the observer
returned `false` before applying 42, pass 41 so safe polling can deliver 42
again. Don't reuse a token already canceled by the previous shutdown.

### Report an error without requesting shutdown

Some providers can notify `IAsyncObserver<ICommit>.OnErrorAsync` without throwing,
so the async loop may retry without setting `LastPollingError`. Supply an
explicit error callback when using `LambdaAsyncObserver<ICommit>`:

```csharp
var observer = new LambdaAsyncObserver<ICommit>(
    async (commit, token) =>
    {
        await ApplyAndSaveAsync(commit, commit.CheckpointToken, token);
        return true;
    },
    onErrorAsync: (error, _) =>
    {
        Console.Error.WriteLine(error);
        return Task.CompletedTask;
    });
```

Monitor observer errors and successful reads or projection progress.
`LastActivityTimestamp` on the async client records attempts, not successful
reads; an idle healthy subscription may have no new checkpoint to save.
