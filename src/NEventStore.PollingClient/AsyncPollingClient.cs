using NEventStore.Logging;
using NEventStore.Persistence;
using Microsoft.Extensions.Logging;

namespace NEventStore.PollingClient
{
    /// <summary>
    /// A Polling Client that uses the Asynchronous API of the store.
    /// </summary>
    public class AsyncPollingClient : IDisposable, IAsyncDisposable
    {
        /// <summary>
        /// Decorator used to enable Commit Re-Sequencing.
        /// During normal operations Commits might arrive out of order, or there can be holes in the sequence for whatever reason.
        /// In a rebuild scenario the stream is stable and commits will be read in the correct order, holes can be safely skipped.
        /// </summary>
        private sealed class CommitSequencer : IAsyncObserver<ICommit>
        {
            private readonly AsyncPollingClientObserver _observer;
            private readonly ILogger _logger = LogFactory.BuildLogger(typeof(CommitSequencer));
            /// <summary>
            /// How many retries we did on a hole.
            /// </summary>
            public int NumOfRetries { get; private set; }
            private readonly int _maxNumOfRetriesBeforeSkip;

            /// <summary>Starts gap detection at the saved checkpoint with this client's retry limit.</summary>
            /// <param name="observer">The observer that tracks delivered checkpoints.</param>
            /// <param name="checkpoint">The last processed checkpoint.</param>
            /// <param name="maxNumOfRetriesBeforeSkip">The number of retries before offering a higher commit.</param>
            public CommitSequencer(AsyncPollingClientObserver observer, long checkpoint, int maxNumOfRetriesBeforeSkip)
            {
                _observer = observer;
                _observer.ProcessedCheckpoint = checkpoint;
                _maxNumOfRetriesBeforeSkip = maxNumOfRetriesBeforeSkip;
            }

            public Task OnCompletedAsync(CancellationToken cancellationToken = default)
            {
                return _observer.OnCompletedAsync(cancellationToken);
            }

            public Task OnErrorAsync(Exception ex, CancellationToken cancellationToken = default)
            {
                return _observer.OnErrorAsync(ex, cancellationToken);
            }

            public Task<bool> OnNextAsync(ICommit value, CancellationToken cancellationToken = default)
            {
                if (value.CheckpointToken != _observer.ProcessedCheckpoint + 1)
                {
                    if (NumOfRetries < _maxNumOfRetriesBeforeSkip)
                    {
                        NumOfRetries++;
                        if (_logger.IsEnabled(LogLevel.Debug))
                        {
                            _logger.LogDebug("Hole detected on {Checkpoint} - {NumOfRetries}", value.CheckpointToken, NumOfRetries);
                        }
                        // stop the reading, the caller will wait then resume reading from the same checkpoint
                        return Task.FromResult(false);
                    }
                    // we reached the max number of retries, skip the hole
                    if (_logger.IsEnabled(LogLevel.Warning))
                    {
                        _logger.LogWarning("Skipping hole on {Checkpoint}", value.CheckpointToken);
                    }
                }

                NumOfRetries = 0;
                return _observer.OnNextAsync(value, cancellationToken);
            }
        }

        /// <summary>
        /// Async Observer Decorator that wraps the original observer: it is used to:
        /// - Track the last processed commit.
        /// - Track if the user request to stop the polling from inside the observer.
        /// </summary>
        private sealed class AsyncPollingClientObserver : IAsyncObserver<ICommit>
        {
#if NET8_0_OR_GREATER
            private static readonly Task<bool> ContinuePollingTask = Task.FromResult(true);
            private static readonly Task<bool> StopPollingTask = Task.FromResult(false);
#endif
            private readonly IAsyncObserver<ICommit> _observer;

            public bool StopPolling { get; private set; }
            private bool _requireSafePolling;

            /// <summary>Resets the observer to the caller's saved resume position.</summary>
            /// <param name="checkpoint">The last successfully processed checkpoint.</param>
            /// <param name="requireSafePolling"><see langword="true"/> to require safe polling; <see langword="false"/> to use legacy polling.</param>
            internal void Reset(long checkpoint, bool requireSafePolling)
            {
                // An empty first poll must keep the caller's saved resume position.
                ProcessedCheckpoint = checkpoint;
                StopPolling = false;
                _requireSafePolling = requireSafePolling;
            }
            /// <summary>
            /// The last correctly processed commit.
            /// </summary>
            public long ProcessedCheckpoint { get; internal set; }

            public AsyncPollingClientObserver(IAsyncObserver<ICommit> observer)
            {
                _observer = observer;
            }
            public Task OnCompletedAsync(CancellationToken cancellationToken = default)
            {
                return _observer.OnCompletedAsync(cancellationToken);
            }

            public Task OnErrorAsync(Exception ex, CancellationToken cancellationToken = default)
            {
                return _observer.OnErrorAsync(ex, cancellationToken);
            }

#if NET8_0_OR_GREATER
            public Task<bool> OnNextAsync(ICommit value, CancellationToken cancellationToken = default)
            {
                StopPolling = false;
                var goOnTask = _observer.OnNextAsync(value, cancellationToken);

                // The common catch-up path often uses observers that complete synchronously after
                // recording the commit. Modern targets can detect that completed task and update
                // checkpoint/stop state without allocating an async state machine per commit.
                // Faulted or incomplete tasks intentionally flow through the awaited path so
                // exception and cancellation behavior stays identical to the compatibility target.
                if (goOnTask.IsCompletedSuccessfully)
                {
                    return ToCompletedTask(CompleteOnNext(value, goOnTask.Result));
                }

                return CompleteOnNextAsync(value, goOnTask);
            }
#else
            public async Task<bool> OnNextAsync(ICommit value, CancellationToken cancellationToken = default)
            {
                StopPolling = false;
                var goOn = await _observer.OnNextAsync(value, cancellationToken).ConfigureAwait(false);
                return CompleteOnNext(value, goOn);
            }
#endif

            private bool CompleteOnNext(ICommit value, bool goOn)
            {
                StopPolling = !goOn;
                // In safe mode, a stop does not acknowledge this commit; the next poll can redeliver it.
                if (goOn || !_requireSafePolling)
                    ProcessedCheckpoint = value.CheckpointToken;
                return goOn;
            }

#if NET8_0_OR_GREATER
            private async Task<bool> CompleteOnNextAsync(ICommit value, Task<bool> goOnTask)
            {
                return CompleteOnNext(value, await goOnTask.ConfigureAwait(false));
            }

            private static Task<bool> ToCompletedTask(bool goOn)
            {
                return goOn ? ContinuePollingTask : StopPollingTask;
            }
#endif
        }

        /// <summary>Tracks whether a captured background polling context still belongs to a running worker.</summary>
        private sealed class WorkerLifetime
        {
            public volatile bool IsActive = true;
        }

        // Set once per worker, not per delivery. The marker follows observer awaits without
        // changing the fast path for synchronously completing observers.
        private readonly AsyncLocal<WorkerLifetime?> _workerLifetime = new();
        private readonly ILogger _logger;
        private readonly IPersistStreams _persistStreams;
        private readonly AsyncPollingClientObserver _commitObserver;
        private readonly Int32 _waitInterval;
        private readonly int _holeDetectionWaitInterval;
        private const int DefaultMaxNumOfRetriesBeforeSkip = 5;
        private readonly int _maxNumOfRetriesBeforeSkip;
        private Func<long, CancellationToken, Task>? _pollingFunc;
        private Int64 _checkpointToken;
        private CancellationTokenSource? _cancellationTokenSource;
        private Task? _pollingTask;
        private int _isPolling;
        private CommitSequencer? _commitSequencer;

        /// <summary>
        /// Creates an NEventStore Polling Client
        /// </summary>
        /// <param name="persistStreams">the store to check</param>
        /// <param name="commitObserver">the observer to notify</param>
        /// <param name="waitInterval">Interval in Milliseconds to wait when the provider
        /// return no more commit and the next request</param>
        /// <param name="holeDetectionWaitInterval">Interval in Milliseconds to wait before retry when a hole was detected in the stream. 0 = disable hole detection.</param>
        public AsyncPollingClient(
            IPersistStreams persistStreams,
            IAsyncObserver<ICommit> commitObserver,
            Int32 waitInterval = 100,
            Int32 holeDetectionWaitInterval = 0)
            : this(persistStreams, commitObserver, waitInterval, holeDetectionWaitInterval, DefaultMaxNumOfRetriesBeforeSkip)
        {
            // Keep the original constructor signature and five-retry behavior for existing callers.
        }

        /// <summary>Creates a polling client with a custom retry limit for legacy gap detection.</summary>
        /// <param name="persistStreams">The store to poll.</param>
        /// <param name="commitObserver">The observer to notify.</param>
        /// <param name="waitInterval">The delay in milliseconds between idle polls.</param>
        /// <param name="holeDetectionWaitInterval">The delay in milliseconds between legacy gap retries; zero disables gap detection.</param>
        /// <param name="maxNumOfRetriesBeforeSkip">The positive number of retries before offering a higher commit.</param>
        /// <remarks>Safe polling bypasses timed gap detection and does not use this limit.</remarks>
        /// <exception cref="ArgumentNullException"><paramref name="persistStreams"/> or <paramref name="commitObserver"/> is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxNumOfRetriesBeforeSkip"/> is less than one.</exception>
        public AsyncPollingClient(
            IPersistStreams persistStreams,
            IAsyncObserver<ICommit> commitObserver,
            Int32 waitInterval,
            Int32 holeDetectionWaitInterval,
            Int32 maxNumOfRetriesBeforeSkip)
        {
            if (commitObserver is null)
            {
                throw new ArgumentNullException(nameof(commitObserver));
            }

            _persistStreams = persistStreams ?? throw new ArgumentNullException(nameof(persistStreams));
            _commitObserver = new AsyncPollingClientObserver(commitObserver);
            _logger = LogFactory.BuildLogger(GetType());
            _waitInterval = waitInterval;
            _holeDetectionWaitInterval = holeDetectionWaitInterval;
            if (maxNumOfRetriesBeforeSkip < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(maxNumOfRetriesBeforeSkip), "The retry count must be positive.");
            }
            _maxNumOfRetriesBeforeSkip = maxNumOfRetriesBeforeSkip;
            LastActivityTimestamp = DateTime.UtcNow;
        }

        /// <summary>
        /// Tells the caller the last tick count when the last activity occurred. This is useful for the caller
        /// to setup Health check that verify if the polling client is really active and it is really loading new commits.
        /// This value is obtained with DateTime.UtcNow
        /// </summary>
        public DateTime LastActivityTimestamp { get; private set; }

        /// <summary>
        /// If the polling client encounter an exception it immediately retry, but we need to tell to the caller code
        /// that the last polling encounter an error. This is needed to detect a polling client stuck as an example
        /// with deserialization problems.
        /// </summary>
        public String? LastPollingError { get; private set; }

#if NET9_0_OR_GREATER
        private readonly Lock _startLock = new Lock();
#else
        private readonly object _startLock = new object();
#endif

        /// <summary>Starts legacy polling across all buckets.</summary>
        /// <param name="checkpointToken">The last successfully processed checkpoint, or zero to start at the beginning.</param>
        public void Start(Int64 checkpointToken = 0) => Start(checkpointToken, false);

        /// <summary>Starts polling across all buckets.</summary>
        /// <param name="checkpointToken">The last successfully processed checkpoint, or zero to start at the beginning.</param>
        /// <param name="requireSafePolling"><see langword="true"/> to require safe polling; <see langword="false"/> to use legacy polling.</param>
        /// <exception cref="NotSupportedException">Safe polling was requested, but the persistence provider does not support it.</exception>
        public void Start(long checkpointToken, bool requireSafePolling) =>
            StartCore(null, checkpointToken, requireSafePolling);

        /// <summary>Starts legacy polling for the specified bucket.</summary>
        /// <param name="bucketId">The bucket to poll.</param>
        /// <param name="checkpointToken">The last successfully processed checkpoint, or zero to start at the beginning.</param>
        public void Start(string bucketId, Int64 checkpointToken = 0) =>
            Start(bucketId, checkpointToken, false);

        /// <summary>Starts polling for the specified bucket.</summary>
        /// <param name="bucketId">The bucket to poll.</param>
        /// <param name="checkpointToken">The last successfully processed checkpoint, or zero to start at the beginning.</param>
        /// <param name="requireSafePolling"><see langword="true"/> to require safe polling; <see langword="false"/> to use legacy polling.</param>
        /// <exception cref="NotSupportedException">Safe polling was requested, but the persistence provider does not support it.</exception>
        public void Start(string bucketId, long checkpointToken, bool requireSafePolling) =>
            StartCore(bucketId, checkpointToken, requireSafePolling);

        private void StartCore(string? bucketId, long checkpointToken, bool requireSafePolling)
        {
            lock (_startLock)
            {
                if (_isDisposed)
                    throw new ObjectDisposedException(GetType().FullName);

                if (_pollingTask is not null)
                    throw new InvalidOperationException("The polling client is already started.");

                ConfigurePollingClient(checkpointToken, bucketId, requireSafePolling);
                _cancellationTokenSource = new CancellationTokenSource();
                StartPollingThread(_cancellationTokenSource.Token);
            }
        }

        /// <summary>Selects a safe or legacy read for the requested bucket scope.</summary>
        /// <param name="checkpointToken">The last successfully processed checkpoint, or zero to start at the beginning.</param>
        /// <param name="bucketId">The bucket to poll, or <see langword="null"/> to poll all buckets.</param>
        /// <param name="requireSafePolling"><see langword="true"/> to require safe polling; <see langword="false"/> to use legacy polling.</param>
        /// <exception cref="NotSupportedException">Safe polling was requested, but the persistence provider does not support it.</exception>
        internal void ConfigurePollingClient(Int64 checkpointToken = 0, string? bucketId = null,
            bool requireSafePolling = false)
        {
            var safePolling = requireSafePolling ? SafePolling.Require(_persistStreams) : null;
            _checkpointToken = checkpointToken;
            _commitObserver.Reset(checkpointToken, requireSafePolling);
            _commitSequencer = null;
            if (safePolling is not null)
            {
                // The provider guarantees visibility order. Waiting for numeric gaps would delay valid reads.
                _pollingFunc = (after, cancellationToken) =>
                    safePolling.ReadForPollingAsync(after, bucketId, _commitObserver, cancellationToken);
                return;
            }

            IAsyncObserver<ICommit> commitObserver;
            if (_holeDetectionWaitInterval > 0)
            {
                // Only legacy polling uses the configured retry limit; safe polling returned above.
                _commitSequencer = new CommitSequencer(_commitObserver, _checkpointToken, _maxNumOfRetriesBeforeSkip);
                commitObserver = _commitSequencer;
            }
            else
            {
                commitObserver = _commitObserver;
            }
            if (bucketId == null)
                _pollingFunc = (long checkpointToken, CancellationToken cancellationToken) => _persistStreams.GetFromAsync(checkpointToken, commitObserver, cancellationToken);
            else
                _pollingFunc = (long checkpointToken, CancellationToken cancellationToken) => _persistStreams.GetFromAsync(bucketId, checkpointToken, commitObserver, cancellationToken);
        }

        /// <summary>
        /// Simply start the timer that will queue wake up tokens.
        /// </summary>
        private void StartPollingThread(CancellationToken cancellationToken)
        {
            if (_pollingFunc == null) return;
            // Keep a direct handle to the worker task so StopAsync/Dispose can await the actual
            // polling loop instead of repeatedly sleeping and hoping the worker has observed the
            // cancellation request. That makes shutdown bounded by the in-flight poll itself,
            // which is the real lifetime contract callers care about.
            _pollingTask = Task.Run(() => PollingLoopAsync(cancellationToken), CancellationToken.None);
        }

        /// <summary>Runs background polls until canceled or stopped by the observer.</summary>
        /// <param name="cancellationToken">The token that requests shutdown of this worker.</param>
        private async Task PollingLoopAsync(CancellationToken cancellationToken)
        {
            var lifetime = new WorkerLifetime();
            _workerLifetime.Value = lifetime;
            try
            {
                while (!cancellationToken.IsCancellationRequested && !_commitObserver.StopPolling)
                {
                    // Poll again immediately after consuming commits so catch-up paths can drain the
                    // store as fast as the observer allows. The idle delay is only useful when the
                    // previous poll did not advance the checkpoint and we genuinely need to back off.
                    bool madeProgress = await PollAsyncInternal(cancellationToken).ConfigureAwait(false);
                    if (!madeProgress && !cancellationToken.IsCancellationRequested && !_commitObserver.StopPolling)
                    {
                        await Task.Delay(_waitInterval, cancellationToken).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Cancellation is the normal stop path. Swallow it here so StopAsync can await the
                // worker task directly without turning routine shutdown into an error.
            }
            catch (Exception ex)
            {
                if (_logger.IsEnabled(LogLevel.Error))
                {
                    _logger.LogError(ex, "Error during Polling operation");
                }
                LastPollingError = ex.Message;
            }
            finally
            {
                // Detached work can inherit this context. Once this worker exits, the
                // inherited marker must not prevent that work from stopping a later run.
                lifetime.IsActive = false;
                _workerLifetime.Value = null;
            }
        }

        /// <summary>Requests cancellation and waits for the background polling worker to exit.</summary>
        /// <remarks>Call from the subscription owner, outside callbacks on this client's background worker.</remarks>
        /// <exception cref="InvalidOperationException">Called from this client's active background polling context.</exception>
        public async Task StopAsync()
        {
            // The worker is waiting for its callback, so it cannot also be joined from that
            // callback. Reject before canceling or clearing the owner's handle to the worker.
            if (_workerLifetime.Value?.IsActive == true)
                throw new InvalidOperationException("The polling worker cannot stop or dispose itself. Signal the subscription owner and return so the owner can await shutdown.");

            var cancellationTokenSource = _cancellationTokenSource;
            var pollingTask = _pollingTask;

#if NET8_0_OR_GREATER
            if (cancellationTokenSource != null)
            {
                await cancellationTokenSource.CancelAsync().ConfigureAwait(false);
            }
#else
            cancellationTokenSource?.Cancel();
#endif
            _cancellationTokenSource = null;
            _pollingTask = null;

            if (pollingTask == null)
            {
                return;
            }

            try
            {
                await pollingTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // The polling loop swallows cooperative cancellation, but keep this catch to avoid
                // leaking a cancellation fault if a future refactor changes where the exception is observed.
            }
        }

        /// <summary>
        /// Poll the store for new commits.
        /// </summary>
        public Task PollAsync(CancellationToken token)
        {
            // The public manual-poll API does not expose whether the checkpoint advanced, but
            // the polling loop needs that signal internally. Returning the Task<bool> as Task
            // preserves the public contract while avoiding an extra async wrapper allocation.
            return PollAsyncInternal(token);
        }

        private async Task<bool> PollAsyncInternal(CancellationToken token)
        {
            if (Interlocked.CompareExchange(ref _isPolling, 1, 0) == 0)
            {
                try
                {
                    LastActivityTimestamp = DateTime.UtcNow;
                    bool madeProgress = false;
                    if (_commitSequencer == null)
                    {
                        long checkpointBeforePoll = _checkpointToken;
                        await _pollingFunc!(_checkpointToken, token).ConfigureAwait(false);
                        _checkpointToken = _commitObserver.ProcessedCheckpoint;
                        madeProgress = _checkpointToken != checkpointBeforePoll;
                    }
                    else
                    {
                        do
                        {
                            long checkpointBeforePoll = _checkpointToken;
                            await _pollingFunc!(_checkpointToken, token).ConfigureAwait(false);
                            _checkpointToken = _commitObserver.ProcessedCheckpoint;
                            madeProgress |= _checkpointToken != checkpointBeforePoll;
                            if (_commitObserver.StopPolling)
                            {
                                break;
                            }
                            // todo: should also check if the user requested to stop the polling from the observer ?
                            if (_commitSequencer.NumOfRetries > 0)
                            {
                                await Task.Delay(_holeDetectionWaitInterval, token).ConfigureAwait(false);
                            }
                        }
                        while (!token.IsCancellationRequested && _commitSequencer.NumOfRetries > 0);
                    }

                    return madeProgress;
                }
                finally
                {
                    Interlocked.Exchange(ref _isPolling, 0);
                }
            }

            return false;
        }

        private Boolean _isDisposed;

        /// <summary>Stops and disposes the polling client.</summary>
        /// <exception cref="InvalidOperationException">Called from this client's active background polling context.</exception>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Dispose the polling client.
        /// </summary>
        protected virtual void Dispose(Boolean isDisposing)
        {
            if (_isDisposed)
            {
                return;
            }
            if (isDisposing)
            {
                StopAsync().GetAwaiter().GetResult();
            }
            _isDisposed = true;
        }

        /// <summary>Stops and disposes the polling client asynchronously.</summary>
        /// <exception cref="InvalidOperationException">Called from this client's active background polling context.</exception>
        public async ValueTask DisposeAsync()
        {
            await DisposeAsync(true).ConfigureAwait(false);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Dispose the polling client asynchronously.
        /// </summary>
        protected virtual async Task DisposeAsync(Boolean isDisposing)
        {
            if (_isDisposed)
            {
                return;
            }
            if (isDisposing)
            {
                await StopAsync().ConfigureAwait(false);
            }
            _isDisposed = true;
        }

        ///// <summary>
        ///// Finalizer.
        ///// </summary>
        //~AsyncPollingClient()
        //{
        //    Dispose(false);
        //}
    }
}
