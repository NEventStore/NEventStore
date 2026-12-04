using NEventStore.Persistence;

namespace NEventStore.PollingClient
{
    /// <summary>Validates the provider capability required by safe polling.</summary>
    internal static class SafePolling
    {
        /// <summary>Gets the safe polling reader without falling back to legacy reads.</summary>
        /// <param name="persistence">The configured persistence engine.</param>
        /// <returns>The provider's safe polling reader.</returns>
        /// <exception cref="NotSupportedException">The persistence engine does not advertise safe polling support.</exception>
        internal static ISafeCheckpointPolling Require(IPersistStreams persistence) =>
            persistence is ISafeCheckpointPolling { SupportsSafeCheckpointPolling: true } safePolling
                ? safePolling
                : throw new NotSupportedException("The persistence provider does not support safe checkpoint polling.");
    }
}
