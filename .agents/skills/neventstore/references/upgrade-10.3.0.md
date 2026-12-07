# Upgrade from 10.2.1 to 10.3.0

Upgrade the core, polling and serializer packages used by the application together. The core `NEventStore` package includes in-memory persistence. This repository also ships `NEventStore.PollingClient` and the five [serializer packages](serialization.md). Database persistence providers have separate packages and version requirements.

## Polling

- Move async shutdown to the subscription owner. Awaiting `StopAsync()` or `DisposeAsync()`, or calling `Dispose()`, from that client's active background worker now throws `InvalidOperationException`. Signal the owner and return, then let the owner await shutdown, as in the [async example](safe-polling.md#stop-before-a-commit-and-resume-asynchronously).
- Create a new `PollingClient2` after `Stop()` or `HandlingResult.Stop`. Calls to `StartFrom` or `StartFromBucket` on the stopped instance now throw `InvalidOperationException`. Wait for any old in-flight work and [resume from the application's saved checkpoint](polling.md#resume-with-a-fresh-synchronous-client).
- Legacy start overloads still select legacy polling. If pinned to 10.2.1, omit `requireSafePolling` and the optional upgrade to the five-argument constructor. A positive `holeDetectionWaitInterval` uses five retries with the original constructor. In 10.3.0, an empty first async read keeps the requested resume position, including with gap detection disabled.
- Before enabling safe polling, verify provider support and keep the original checkpoint and feed scope. Investigate suspected historical gaps separately. See [safe checkpoint polling](safe-polling.md).

## MessagePack 4

`NEventStore.Serialization.MsgPack` now depends on MessagePack **4.0.0**. Applications using the adapter's default constructor or `UsingMsgPackSerialization()` can keep their existing calls. Rebuild custom MessagePack 3 resolver configuration against the v4 formatter factories. For example, replace `TypelessContractlessStandardResolver.Instance` with `MessagePackFormatterFactory.Default.WithTypeless(loader)`. The adapter default uses `TypelessTypeLoader.LoadAnyType()`, which upstream marks obsolete and reserves for trusted data. For an explicit type list, include every concrete type stored in a polymorphic slot.

Run this example with `NEventStore.Serialization.MsgPack` 10.3.0:

```csharp
using MessagePack;
using NEventStore.Serialization.MsgPack;

var loader = TypelessTypeLoader.AllowedTypes(typeof(ItemAdded));
var options = new MessagePackSerializerOptions(
    MessagePackFormatterFactory.Default.WithTypeless(loader));
var serializer = new MsgPackSerializer(options);
// Pass the same options to UsingMsgPackSerialization(options) when wiring a store.
using var payload = new MemoryStream();
serializer.Serialize<object>(payload, new ItemAdded { Sku = "A" });
payload.Position = 0;
if (serializer.Deserialize<object>(payload) is not ItemAdded { Sku: "A" })
    throw new InvalidOperationException("The polymorphic payload did not round-trip.");

public sealed class ItemAdded
{
    public string Sku { get; set; } = "";
}
```

Read representative 10.2.1 event and snapshot fixtures with the candidate before upgrading a store. If older readers will share the store during rollout, verify that they can also read bytes from the new writer. Review any custom options, type aliases and compression settings against the [MessagePack v3 to v4 migration guide](https://github.com/MessagePack-CSharp/MessagePack-CSharp/blob/v4.0.0/doc/migrating_v3-v4.md).
