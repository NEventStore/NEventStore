namespace NEventStore.Persistence
{
    /// <summary>
    /// Optional persistence capability for reading commits that can safely be used as resume checkpoints.
    /// </summary>
    /// <remarks>
    /// A read yields matching, visible commits in ascending checkpoint order, strictly after the supplied
    /// checkpoint. Once it yields a checkpoint, no matching commit at or below it may become visible later.
    /// Permanent gaps are allowed. The guarantee depends on the provider's documented writer, reader and
    /// maintenance configuration. Deliberate store resets invalidate previous checkpoint positions.
    /// </remarks>
    public interface ISafeCheckpointPolling
    {
        /// <summary>Whether this persistence instance supports safe polling in its current configuration.</summary>
        bool SupportsSafeCheckpointPolling { get; }

        /// <summary>Reads resumable commits after <paramref name="afterCheckpoint"/>. A null bucket reads all buckets.</summary>
        IEnumerable<ICommit> ReadForPolling(long afterCheckpoint, string? bucketId);

        /// <summary>
        /// Delivers resumable commits after <paramref name="afterCheckpoint"/> to the observer.
        /// A null bucket reads all buckets; returning false from the observer stops the read.
        /// </summary>
        Task ReadForPollingAsync(long afterCheckpoint, string? bucketId, IAsyncObserver<ICommit> observer,
            CancellationToken cancellationToken = default);
    }
}
