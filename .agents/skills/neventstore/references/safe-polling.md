# Safe checkpoint polling

Use this reference only when the installed polling package exposes
`requireSafePolling` and the selected provider version and deployment support
it. This API is **not in 10.2.1**. Confirm support before switching an existing
projection; do not infer it from the presence of the core API alone.

- Initialize storage as required by the provider before starting. Use
  `store.Advanced` so pipeline hooks still apply. Hooks may filter a commit
  but must not rewrite its checkpoint. The in-memory provider supports the
  capability in these versions; SQL and MongoDB providers are separate
  packages with their own version, initialization, and deployment requirements.
- Start at the application's last durably handled checkpoint. The provider
  bounds the visible window; missing checkpoint numbers do not have to be
  retried. Raw `GetFrom*` reads still have their ordinary semantics. A provider
  that lacks `ISafeCheckpointPolling` support causes startup to fail with
  `NotSupportedException`, not silently fall back.
- Keep the same feed scope when resuming. Safe polling neither fixes historical
  misses nor makes a cursor valid after a destructive reset, restore that loses
  data, or switching stores. If a safe read fails or times out, retain the
  saved position. Do not jump to the highest checkpoint observed.

## Async: stop before a commit, then resume

This runnable console example uses Core and PollingClient packages with the
new API and the built-in in-memory provider. In an application, replace the
example checkpoint variable with durable storage. The stop signal is owned by
each run; the observer does not wait on its worker. An error follows the same
route to the owner.

```csharp
using NEventStore;
using NEventStore.PollingClient;

using var store = Wireup.Init().UsingInMemoryPersistence().Build();
const string bucketId = "orders";
Append(bucketId, "first");
Append("another-bucket", "unrelated");
Append(bucketId, "next");
Append(bucketId, "stop-here");

long savedCheckpoint = 0;
var handled = new List<string>();
await RunUntil("next");      // Save "first", then stop before "next".
await RunUntil("stop-here"); // Resume "next", ignoring the other bucket.

if (!handled.SequenceEqual(new[] { "first", "next" }))
    throw new InvalidOperationException("Unexpected delivery after resume.");

void Append(string bucket, string streamId)
{
    using var stream = store.OpenStream(bucket, streamId, 0, int.MaxValue);
    stream.Add(new EventMessage { Body = streamId });
    stream.CommitChanges(Guid.NewGuid());
}

async Task RunUntil(string pauseBeforeStream)
{
    var finished = new TaskCompletionSource<Exception?>(
        TaskCreationOptions.RunContinuationsAsynchronously);
    var observer = new LambdaAsyncObserver<ICommit>((commit, _) =>
    {
        if (commit.StreamId == pauseBeforeStream)
        {
            finished.TrySetResult(null);
            return Task.FromResult(false); // Do not handle or save this commit.
        }

        handled.Add(commit.StreamId);
        savedCheckpoint = commit.CheckpointToken;
        return Task.FromResult(true);
    }, onErrorAsync: (error, _) =>
    {
        finished.TrySetResult(error);
        return Task.CompletedTask;
    });

    await using var client = new AsyncPollingClient(store.Advanced, observer);
    client.Start(bucketId, savedCheckpoint, requireSafePolling: true);
    // For all buckets, use client.Start(savedCheckpoint, requireSafePolling: true).
    var error = await finished.Task.WaitAsync(TimeSpan.FromSeconds(10));
    await client.StopAsync(); // Owner, outside the observer.
    if (error is not null)
        throw new InvalidOperationException("Projection read failed.", error);
}
```

The wait deadline is for the disposable smoke test. In a long-running host,
also let the application's shutdown token signal the owner. For example, in
a `BackgroundService`, use the `stoppingToken` parameter passed to
`ExecuteAsync`. That token is from the .NET host, not NEventStore. Keep
the polling client in scope until the owner completes shutdown.
