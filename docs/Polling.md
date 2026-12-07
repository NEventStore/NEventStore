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
instead of silently using legacy polling. Legacy start overloads remain unchanged.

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

Call `Stop()` on the synchronous client; an in-flight synchronous database
call is not canceled by this method. If an async polling exception escapes
the provider, the background loop records `LastPollingError` and exits. Use a
fresh client or await `StopAsync()` before starting the same instance again.
On a reused async client, `LastPollingError` can still contain the prior error.

An async observer running on the background worker cannot stop or dispose its
own client. `StopAsync()`, `DisposeAsync()`, and `Dispose()` report
`InvalidOperationException` there rather than waiting on that same worker.
Let the subscription owner await shutdown outside the callback: signal the owner
and return, or return `false` from `OnNextAsync` to stop delivery. Safe mode
does not acknowledge that commit. If you also call `PollAsync` directly,
await that task separately; `StopAsync()` joins only the background worker.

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
