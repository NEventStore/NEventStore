NEventStore core 10.2.1 does not expose a portable `EnlistInAmbientTransaction()` wireup method. The old core example is not a supported way to enable distributed transactions. A persistence provider may offer its own configuration; consult the documentation and source for the installed provider version.

Keep transactions within the application boundary that actually needs them. Do not assume a stream commit, a projection write and publication to an external broker are one atomic operation. Verify [transactional behavior](Transactional-Integrity) on the target database before relying on it.
