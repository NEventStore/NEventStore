---
name: neventstore
description: Use NEventStore NuGet packages in .NET applications. Use when wiring an event store, working with streams, commits or snapshots, implementing a checkpointed projection, or choosing or migrating an NEventStore serializer.
---

# NEventStore

Use **10.3.0** as the default for new examples. In an existing application, check its target framework, resolved NuGet versions, persistence provider and store wiring before choosing APIs.

- [Streams and commits](references/streams.md) covers setup, append, replay, concurrency and snapshots.
- [Polling and projections](references/polling.md) covers checkpointing, legacy polling and shutdown. Choose [safe polling](references/safe-polling.md) when the provider supports it.
- [Serialization](references/serialization.md) covers the five serializer packages, wiring and round-trip tests. SQL and MongoDB persistence adapters ship separately.
- [Upgrade from 10.2.1](references/upgrade-10.3.0.md) covers stopped clients, MessagePack 4 options and rollout checks.

Verify examples against the consumer's resolved packages and use an isolated store for tests.
