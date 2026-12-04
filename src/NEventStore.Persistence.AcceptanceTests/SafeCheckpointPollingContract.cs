using NEventStore.Persistence.AcceptanceTests.BDD;

namespace NEventStore.Persistence.AcceptanceTests
{
    /// <summary>
    /// Common resume and bucket-scope checks for providers implementing safe polling.
    /// Providers should also test their own concurrent writer and visibility protocol.
    /// </summary>
    public abstract class SafeCheckpointPollingContract : SpecificationBase
    {
        private bool _matches;

        /// <summary>Creates an isolated, empty, initialized persistence instance.</summary>
        protected abstract IPersistStreams CreateStore();

        /// <inheritdoc/>
        protected override async Task BecauseAsync()
        {
            using var store = CreateStore();
            var reader = (ISafeCheckpointPolling)store;
            var first = store.Commit("first".BuildAttempt(bucketId: "target"))!.CheckpointToken;
            var other = store.Commit("other".BuildAttempt(bucketId: "other"))!.CheckpointToken;
            var last = store.Commit("last".BuildAttempt(bucketId: "target"))!.CheckpointToken;
            var received = new List<long>();
            Exception? error = null;
            var observer = new LambdaAsyncObserver<ICommit>((commit, _) =>
            {
                received.Add(commit.CheckpointToken);
                return Task.FromResult(true);
            }, (exception, _) =>
            {
                error = exception;
                return Task.CompletedTask;
            });
            await reader.ReadForPollingAsync(first, "target", observer).ConfigureAwait(false);
            _matches = reader.SupportsSafeCheckpointPolling
                && first < other && other < last
                && reader.ReadForPolling(first, null).Select(c => c.CheckpointToken).SequenceEqual([other, last])
                && reader.ReadForPolling(first, "target").Select(c => c.CheckpointToken).SequenceEqual([last])
                && error is null && received.SequenceEqual([last]);
        }

        [Fact]
        public void Both_read_paths_resume_exclusively_and_allow_buckets_to_have_gaps()
        {
            if (!_matches)
                throw new InvalidOperationException("The provider did not satisfy the safe polling resume and bucket-scope contract.");
        }
    }
}
