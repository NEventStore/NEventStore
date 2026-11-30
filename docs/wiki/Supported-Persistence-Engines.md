Choose the provider using the versions installed in your application. Do not use the historical wiki's database-version table as a support matrix.

| Provider | Where to verify requirements |
| --- | --- |
| In-memory | Included in [NEventStore](https://www.nuget.org/packages/NEventStore). Suitable for examples and tests, not durable storage. |
| SQL | [NuGet package](https://www.nuget.org/packages/NEventStore.Persistence.Sql) and [provider repository](https://github.com/NEventStore/NEventStore.Persistence.SQL). Check the dialect, ADO.NET provider, target framework and server versions for your release. |
| MongoDB | [NuGet package](https://www.nuget.org/packages/NEventStore.Persistence.MongoDB) and [provider repository](https://github.com/NEventStore/NEventStore.Persistence.MongoDB). Adapter 13.0.0 requires [MongoDB 4.2 or later](https://github.com/NEventStore/NEventStore.Persistence.MongoDB/blob/13.0.0/README.md#mongodb-server-requirement). That is a feature floor, not a recommendation to use an unsupported server. |

The BSON serialization package is not a MongoDB persistence provider. Old entries on the wiki do not establish current maintenance or compatibility.
