# Streams, commits, and snapshots

Install `NEventStore` for the core APIs. In an existing project, keep its configured persistence engine and initialization policy. The in-memory engine below is suitable for examples and tests; its data disappears when the store is disposed.

A bucket and stream ID identify a stream. A **stream revision** counts events within that stream; a **commit sequence** tracks batches of events within it. A **checkpoint token** is a persistence read position, not a stream revision. An `IEventStream` is single-threaded: open and dispose a separate instance for each operation.

## Append, replay, and detect an outdated writer

Run the following as `Program.cs` in a clean console project referencing `NEventStore`. The two writers are opened at the same revision, then committed in a deterministic order.

```csharp
using NEventStore;

using var store = Wireup.Init().UsingInMemoryPersistence().Build();
const string streamId = "order-42";

using (var stream = store.OpenStream(streamId, 0, int.MaxValue))
{
    stream.Add(new EventMessage { Body = new ItemAdded("A") });
    stream.CommitChanges(Guid.NewGuid());
}

using (var winner = store.OpenStream(streamId))
using (var stale = store.OpenStream(streamId))
{
    winner.Add(new EventMessage { Body = new ItemAdded("B") });
    stale.Add(new EventMessage { Body = new ItemAdded("C") });
    winner.CommitChanges(Guid.NewGuid());

    try
    {
        stale.CommitChanges(Guid.NewGuid());
        throw new InvalidOperationException("Expected an optimistic concurrency conflict.");
    }
    catch (ConcurrencyException)
    {
        // Reopen, replay, and re-evaluate the command against the new state.
    }
}

using var replay = store.OpenStream(streamId);
var items = replay.CommittedEvents.Select(e => ((ItemAdded)e.Body!).Sku);
if (!items.SequenceEqual(new[] { "A", "B" }))
    throw new InvalidOperationException("Unexpected event history.");

public sealed record ItemAdded(string Sku);
```

- Use `OpenStreamAsync` and `CommitChangesAsync` with the request cancellation token in async code. Await operations on one stream in sequence.
- A concurrency failure means the stream advanced; do not keep retrying the same stale stream. A duplicate commit ID is a different case: reconcile whether that logical write already succeeded. Do not mint a new ID solely to retry an ambiguous result.
- Where supported, store snapshots with the revision they represent. Read the latest appropriate snapshot via `store.Advanced.GetSnapshot`, then open the stream from that snapshot and apply the subsequent events. Fall back to replay from the beginning if no usable snapshot exists. A snapshot is an optimization, not the event history.
