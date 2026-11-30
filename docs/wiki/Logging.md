NEventStore 10.2.1 uses `Microsoft.Extensions.Logging`. Configure the application's `ILoggerFactory` at startup with `Wireup.Init().WithLoggerFactory(loggerFactory)` before selecting persistence. Keep the factory alive while the store is in use. The wireup configures a library-wide logger delegate; do not assume separate stores have isolated logging configuration.

For example, in a console app with `NEventStore` and `Microsoft.Extensions.Logging.Console`:

```csharp
using Microsoft.Extensions.Logging;
using NEventStore;

using var loggerFactory = LoggerFactory.Create(builder => builder.AddConsole());
using var store = Wireup.Init()
    .WithLoggerFactory(loggerFactory)
    .UsingInMemoryPersistence()
    .Build();
```

See the [logging wireup implementation](https://github.com/NEventStore/NEventStore/blob/10.2.1/src/NEventStore/LoggingWireupExtensions.cs). The old `NEventStore.Logging.ILog` examples are historical; use a provider that integrates with `Microsoft.Extensions.Logging` instead.
