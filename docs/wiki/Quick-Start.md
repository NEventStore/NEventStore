## Append and replay

In a new console app, install the core package:

```sh
dotnet add package NEventStore
```

This example uses in-memory persistence. It is suitable for tests and experiments; it does not persist data across process restarts.

```csharp
using NEventStore;

using var store = Wireup.Init().UsingInMemoryPersistence().Build();

const string streamId = "order-42";
using (var stream = store.OpenStream(streamId, 0, int.MaxValue))
{
    stream.Add(new EventMessage { Body = "Order opened" });
    stream.CommitChanges(Guid.NewGuid());
}

using var replay = store.OpenStream(streamId);
foreach (var message in replay.CommittedEvents)
    Console.WriteLine(message.Body);
```

- Store instances are designed to be shared across threads; stream instances are not. Open and dispose a stream per operation.
- `OpenStream` with a minimum revision of zero can return an empty stream. Use `CreateStream` when the caller knows the stream is new; it does not reserve the stream against competing writers.
- For async code use `OpenStreamAsync` and `CommitChangesAsync` with the request cancellation token. See the [sync and async stream example](https://github.com/NEventStore/NEventStore/blob/10.2.1/src/NEventStore.Example/MainProgram.cs) for snapshots and replay after a snapshot.
- On a stale revision, reload and re-evaluate the command. Reconcile a duplicate commit ID separately, especially after an ambiguous write result.

## Move beyond the in-memory example

- Choose a [persistence provider](Supported-Persistence-Engines) and follow its own connection, schema and permissions documentation. Only initialize storage when the deployment permits it.
- Match the serializer to the persisted data. The core repository ships Newtonsoft.Json, System.Text.Json, BSON, MessagePack, and a legacy-only Binary package. Validate previously stored events and snapshots before changing serializers. See the [serializer release notes](https://github.com/NEventStore/NEventStore/blob/10.2.1/Changelog.md#systemtextjson-serializer).
- Configure [logging](Logging) and any pipeline hooks at startup. An application must supply its own hook behavior; the authorization hook in the source example is not an application security policy.

## Poll for projection work

Add `NEventStore.PollingClient`. For sync handlers use `PollingClient2` with `StartFrom(checkpoint)` and `Stop()`; for async handlers use `AsyncPollingClient` with `Start(checkpoint)` and await `StopAsync()` before disposing the store. The [polling example](https://github.com/NEventStore/NEventStore/blob/10.2.1/src/NEventStore.PollingClientExample/MainProgram.cs) shows both APIs. Its checkpoint loader is a stub.

Save the last successfully processed `ICommit.CheckpointToken` durably per projection and feed. Resume from the saved token, not a stream revision. Persist it after projection writes succeed, or atomically with those writes. Make the handler idempotent so a crash between applying an effect and saving its checkpoint does not apply the effect twice.
