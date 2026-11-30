A commit groups the events for a stream operation. Optimistic concurrency, duplicate commit handling, and durable writes depend on the persistence provider's contract. Do not treat the legacy dispatch table or historical SQL statement ordering as guarantees of the current implementation.

A successful event-store commit does not imply that a separate read model or external message has been updated. Keep a separate durable checkpoint for each projection or subscriber. Where the projection and checkpoint share a database, persist them in one transaction when practical. Otherwise use idempotent processing to recover if a process stops between the effect and checkpoint write.

There is no current global dispatched state to configure in the core. For transactions and isolation, see [Transaction Support](Transaction-Support) and the documentation for the installed provider.
