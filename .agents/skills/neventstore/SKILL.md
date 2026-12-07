---
name: neventstore
description: Use NEventStore NuGet packages in .NET applications. Use when wiring an event store, working with streams, commits or snapshots, implementing a checkpointed projection, or choosing or migrating an NEventStore serializer.
---

# NEventStore

1. Inspect the consumer project's target framework, resolved NuGet packages, and existing store wiring. Match the installed APIs and provider capabilities; do not change packages merely to fit an example.
2. Choose the reference for the task:
   - [Streams and commits](references/streams.md): store setup, append/replay, concurrency, and snapshots.
   - [Polling and projections](references/polling.md): checkpoint, legacy replay, and shutdown; follow its safe-polling link only if the installed API supports it.
   - [Serialization](references/serialization.md): package selection, wiring, and persisted-data compatibility.
3. Verify the result in the consumer project. Use an isolated store for examples and tests. Do not initialize, replay into, or migrate a production store as part of a smoke test.

NuGet package IDs in the references describe the published package family. SQL and MongoDB persistence adapters ship separately. An NEventStore serializer package selects a payload format, not a persistence engine.

The baseline examples target the published 10.2.1 API. Newer examples identify
the APIs and provider capabilities they require. Check both the resolved core
and polling package versions, not just the repository branch.

The references include optional links to release-versioned sources for deeper reading. The skill does not require those links to be available.
