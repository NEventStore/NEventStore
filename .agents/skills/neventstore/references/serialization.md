# Choosing and verifying a serializer

Match the format already in the store unless the caller asks for a migration. Inspect actual provider wiring first: some providers serialize through their own document API. The extensions below configure the core serialization wireup on a `PersistenceWireup`; installing the NuGet package alone does not select it.

| Package | Namespace under `NEventStore.Serialization` | Wireup call | Considerations |
| --- | --- | --- | --- |
| `NEventStore.Serialization.Json` | `Json` | `UsingJsonSerialization()` | Uses Newtonsoft.Json type metadata and omits null/default values by default. Check binders, converters and metadata against existing payloads. Only deserialize trusted store contents. |
| `NEventStore.Serialization.SystemTextJson` | `SystemTextJson` | `UsingJsonSerialization()` | Same extension name as the Newtonsoft package; import only the intended namespace or call the extension class explicitly. Designed for Newtonsoft-compatible type metadata, but swapping is experimental. Verify real stored events and snapshots first. |
| `NEventStore.Serialization.Bson` | `Bson` | `UsingBsonSerialization()` | A payload serializer, not the MongoDB persistence engine. Check type/discriminator handling for existing BSON. |
| `NEventStore.Serialization.MsgPack` | `MsgPack` | `UsingMsgPackSerialization()` | Uses MessagePack 4.0.0. The default is typeless and intended for trusted store contents. See [MessagePack migration](upgrade-10.3.0.md#messagepack-4). |
| `NEventStore.Serialization.Binary` | `Binary` | `UsingBinarySerialization()` | Legacy BinaryFormatter compatibility only. Do not use for new applications or untrusted data. Use a compatible isolated legacy runtime for verification; do not enable unsafe serialization in application defaults. |

## Round-trip a payload

In a clean console project, reference the relevant serializer package at 10.3.0. This test exercises serialization directly. The in-memory engine stores objects without serializing them.

```csharp
using NEventStore.Serialization;
using NEventStore.Serialization.SystemTextJson;

ISerialize serializer = new SystemTextJsonSerializer();
using var payload = new MemoryStream();
serializer.Serialize(payload, new ItemAdded { Sku = "A" });
// Some serializers close the stream they write to.
using var input = new MemoryStream(payload.ToArray());

if (serializer.Deserialize<ItemAdded>(input)?.Sku != "A")
    throw new InvalidOperationException("Serializer did not preserve the payload.");

[Serializable]
public sealed class ItemAdded
{
    public string Sku { get; set; } = "";
}
```

Substitute the namespace from the table and the constructor: `new JsonSerializer(null)`, `new BsonSerializer()`, or `new MsgPackSerializer()`. Test `new BinarySerializer()` only in the isolated legacy case described above with a trusted fixture.

A round-trip using only the new writer does not prove backward compatibility. Before a serializer change, load representative saved event and snapshot bytes from the old application, then read them with the candidate and assert their runtime types and values. Include polymorphic event bodies and actual options. If a rolling deployment must support old readers, separately check that the old configuration can read newly written payloads.
