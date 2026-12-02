using NEventStore.Persistence;

namespace NEventStore.PollingClient
{
    internal static class SafePolling
    {
        internal static ISafeCheckpointPolling Require(IPersistStreams persistence) =>
            persistence is ISafeCheckpointPolling { SupportsSafeCheckpointPolling: true } safePolling
                ? safePolling
                : throw new NotSupportedException("The persistence provider does not support safe checkpoint polling.");
    }
}
