# Polling Client

This project provides reference polling clients that dispatch NEventStore
commits to application handlers. See the [polling configuration guide](../../docs/Polling.md)
for choosing a mode, configuring storage, and restarting from a saved checkpoint.

## Legacy async sequencer

Timed gap detection is optional and available only in `AsyncPollingClient`.
Start the client in legacy mode with a positive gap-retry delay:

```csharp
using var legacy = new AsyncPollingClient(
    store.Advanced, observer, waitInterval: 100, holeDetectionWaitInterval: 500,
    maxNumOfRetriesBeforeSkip: 3);
legacy.Start(savedCheckpoint);
```

Both delays are in milliseconds. `waitInterval` defaults to 100 and applies
between idle polls. `holeDetectionWaitInterval` defaults to 0 (sequencer off)
and applies between gap retries. Omit `maxNumOfRetriesBeforeSkip` to keep
the default of five retries, or pass a positive count as shown above. A
late commit can still be missed after a gap is skipped and a higher
checkpoint is saved.

## Safe checkpoint polling

Configure and initialize a compatible provider before starting the poller.
The built-in in-memory provider supports the capability. With database
providers, follow their reader and writer setup instructions.

```csharp
// Choose one start call for the client and scope you want:
syncClient.StartFrom(savedCheckpoint, requireSafePolling: true);
asyncClient.Start(savedCheckpoint, requireSafePolling: true);

// Or poll a single bucket:
syncClient.StartFromBucket(bucketId, savedCheckpoint, requireSafePolling: true);
asyncClient.Start(bucketId, savedCheckpoint, requireSafePolling: true);
```

Safe mode bypasses the timed sequencer and fails at startup if the provider
does not advertise support. Start overloads without `requireSafePolling` still select legacy polling. Save the
original checkpoint after handling the commit successfully and use it to
resume. See the [full setup and recovery examples](../../docs/Polling.md#save-stop-and-resume)
for handling errors, stopping, and restarting. The [observer shutdown example](../../docs/Polling.md#stop-from-an-observer-without-waiting-on-the-worker) shows how the callback signals the owner without waiting on itself.

Once stopped, a synchronous `PollingClient2` cannot be restarted. See the
[synchronous resume example](../../docs/Polling.md#resume-a-stopped-synchronous-client)
to continue from the last saved checkpoint using a new client.

## Historical Rx-based client

The historical Rx-based client is no longer part of the package. It is not
the timed async sequencer described above. The original code is kept below
for reference; it requires Rx dependencies. See the `PollingClientRx` test
for an example of using Rx with `PollingClient2`.

### Old Polling Client Code
	
	namespace NEventStore.Client
	{
	    using System;
	    using System.Collections.Generic;
	    using System.Reactive;
	    using System.Reactive.Subjects;
	    using System.Threading;
	    using System.Threading.Tasks;
	    using NEventStore.Logging;
	    using NEventStore.Persistence;
	
	    /// <summary>
	    /// Represents a client that poll the storage for latest commits.
	    /// </summary>
	    public sealed class PollingClient : ClientBase
	    {
	        private readonly int _interval;
	
	        public PollingClient(IPersistStreams persistStreams, int interval = 5000) : base(persistStreams)
	        {
	            if (persistStreams == null)
	            {
	                throw new ArgumentNullException("persistStreams");
	            }
	            if (interval <= 0)
	            {
	                throw new ArgumentException(Messages.MustBeGreaterThanZero.FormatWith("interval"));
	            }
	            _interval = interval;
	        }
	
	        /// <summary>
	        /// Observe commits from the sepecified checkpoint token. If the token is null,
	        /// all commits from the beginning will be observed.
	        /// </summary>
	        /// <param name="checkpointToken">The checkpoint token.</param>
	        /// <returns>
	        /// An <see cref="IObserveCommits" /> instance.
	        /// </returns>
	        public override IObserveCommits ObserveFrom(Int64 checkpointToken = 0)
	        {
	            return new PollingObserveCommits(PersistStreams, _interval, null, checkpointToken);
	        }
	
	        public override IObserveCommits ObserveFromBucket(string bucketId, Int64 checkpointToken = 0)
	        {
	            return new PollingObserveCommits(PersistStreams, _interval, bucketId, checkpointToken);
	        }
	
	        private class PollingObserveCommits : IObserveCommits
	        {
	            private ILog Logger = LogFactory.BuildLogger(typeof (PollingClient));
	            private readonly IPersistStreams _persistStreams;
	            private Int64 _checkpointToken;
	            private readonly int _interval;
	            private readonly string _bucketId;
	            private readonly Subject<ICommit> _subject = new Subject<ICommit>();
	            private readonly CancellationTokenSource _stopRequested = new CancellationTokenSource();
	            private TaskCompletionSource<Unit> _runningTaskCompletionSource;
	            private int _isPolling = 0;
	
	            public PollingObserveCommits(IPersistStreams persistStreams, int interval, string bucketId, Int64 checkpointToken = 0)
	            {
	                _persistStreams = persistStreams;
	                _checkpointToken = checkpointToken;
	                _interval = interval;
	                _bucketId = bucketId;
	            }
	
	            public IDisposable Subscribe(IObserver<ICommit> observer)
	            {
	                return _subject.Subscribe(observer);
	            }
	
	            public void Dispose()
	            {
	                _stopRequested.Cancel();
	                _subject.Dispose();
	                if (_runningTaskCompletionSource != null)
	                {
	                    _runningTaskCompletionSource.TrySetResult(new Unit());
	                }
	            }
	
	            public Task Start()
	            {
	                if (_runningTaskCompletionSource != null)
	                {
	                    return _runningTaskCompletionSource.Task;
	                }
	                _runningTaskCompletionSource = new TaskCompletionSource<Unit>();
	                PollLoop();
	                return _runningTaskCompletionSource.Task;
	            }
	
	            public void PollNow()
	            {
	                DoPoll();
	            }
	
	            private void PollLoop()
	            {
	                if (_stopRequested.IsCancellationRequested)
	                {
	                    Dispose();
	                    return;
	                }
	                TaskHelpers.Delay(_interval, _stopRequested.Token)
	                    .WhenCompleted(_ =>
	                    {
	                        DoPoll();
	                        PollLoop();
	                    },_ => Dispose());
	            }
	
	            private void DoPoll()
	            {
	                if (Interlocked.CompareExchange(ref _isPolling, 1, 0) == 0)
	                {
	                    try
	                    {
	                        var commits = _bucketId == null ? 
	                            _persistStreams.GetFrom(_checkpointToken) :
	                            _persistStreams.GetFrom(_bucketId, _checkpointToken);
	
	                        foreach (var commit in commits)
	                        {
	                            if (_stopRequested.IsCancellationRequested)
	                            {
	                                _subject.OnCompleted();
	                                return;
	                            }
	                            _subject.OnNext(commit);
	                            _checkpointToken = commit.CheckpointToken;
	                        }
	                    }
	                    catch (Exception ex)
	                    {
	                        // These exceptions are expected to be transient
	                        Logger.Error(ex.ToString());
	                    }
	                    Interlocked.Exchange(ref _isPolling, 0);
	                }
	            }
	        }
	    }
	
	    public abstract class ClientBase
	    {
	        private readonly IPersistStreams _persistStreams;
	
	        protected ClientBase(IPersistStreams persistStreams)
	        {
	            _persistStreams = persistStreams;
	        }
	
	        protected IPersistStreams PersistStreams
	        {
	            get { return _persistStreams; }
	        }
	
	
	        /// <summary>
	        /// Observe commits from the sepecified checkpoint token. If the token is null,
	        ///  all commits from the beginning will be observed.
	        /// </summary>
	        /// <param name="checkpointToken">The checkpoint token.</param>
	        /// <returns>An <see cref="IObserveCommits"/> instance.</returns>
	        public abstract IObserveCommits ObserveFrom(Int64 checkpointToken = 0);
	
	        /// <summary>
	        /// Observe commits from a bucket after the sepecified checkpoint token. If the token is null,
	        ///  all commits from the beginning will be observed.
	        /// </summary>
	        /// <param name="bucketId">The bucket id</param>
	        /// <param name="checkpointToken">The checkpoint token.</param>
	        /// <returns>An <see cref="IObserveCommits"/> instance.</returns>
	        public abstract IObserveCommits ObserveFromBucket(string bucketId, Int64 checkpointToken = 0);
	    }
	
	    public interface IObserveCommits : IObservable<ICommit>, IDisposable
	    {
	        Task Start();
	
	        void PollNow();
	    }
	}

