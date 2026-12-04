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
        /// <summary>Gets a value indicating whether this instance supports safe polling in its current configuration.</summary>
        /// <value><see langword="true"/> if it supports safe polling; otherwise, <see langword="false"/>.</value>
        bool SupportsSafeCheckpointPolling { get; }

        /// <summary>Reads commits that can safely serve as resume checkpoints.</summary>
        /// <param name="afterCheckpoint">The exclusive lower bound for returned checkpoints.</param>
        /// <param name="bucketId">The bucket to read, or <see langword="null"/> to read all buckets.</param>
        /// <returns>Matching commits in ascending checkpoint order.</returns>
        IEnumerable<ICommit> ReadForPolling(long afterCheckpoint, string? bucketId);

        /// <summary>Delivers commits that can safely serve as resume checkpoints.</summary>
        /// <param name="afterCheckpoint">The exclusive lower bound for returned checkpoints.</param>
        /// <param name="bucketId">The bucket to read, or <see langword="null"/> to read all buckets.</param>
        /// <param name="observer">The recipient of matching commits. Returning <see langword="false"/> from its next callback stops the read.</param>
        /// <param name="cancellationToken">The token used to request cancellation.</param>
        /// <returns>A task that represents the asynchronous read.</returns>
        Task ReadForPollingAsync(long afterCheckpoint, string? bucketId, IAsyncObserver<ICommit> observer,
            CancellationToken cancellationToken = default);
    }
}
