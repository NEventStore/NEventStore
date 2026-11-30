## Streams, commits and snapshots

A stream is identified by its bucket and stream ID. Applications rebuild aggregate state by replaying committed events in stream order. A commit groups the events and headers written by one operation; the stream revision counts events, while the commit sequence counts commits. A checkpoint token is a position in a persistence feed and is not a revision within a stream.

Concurrent commands may load the same stream revision. If one commits first, another writer can encounter optimistic concurrency failure. Reload and re-evaluate the command rather than repeatedly committing against stale state. A duplicate commit ID represents a different condition: reconcile whether the same logical write already succeeded. Exact enforcement belongs to the selected persistence engine.

A snapshot stores materialized state at a known revision. When one is available and usable, load its payload and apply the subsequent committed events. Otherwise replay from the beginning. A snapshot is an optimization; it is not a substitute for the event history.

## Projections and external consumers

The current store does not maintain a global dispatch flag for all consumers. Each projection needs its own durable checkpoint and replay policy. Poll committed events, make repeated delivery safe and record progress only after successful application. See the [Quick Start](Quick-Start) and [Transactional Integrity](Transactional-Integrity).

## Persistence boundaries

NEventStore provides a common persistence API, not a universal schema, isolation level or guarantee across multiple writes. Verify indexing, durability, transaction support and server compatibility against the [selected provider](Supported-Persistence-Engines). The in-memory engine is not durable storage.
