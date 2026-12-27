namespace PepperX.Core.Events
{
    using System;
    using System.Threading;
    using System.Threading.Channels;
    using System.Threading.Tasks;
    using PepperX.Core.Jobs;
    using PepperX.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// Every committed change of the cluster, one at a time, for a file protocol server on this controller
    /// (archive/FILE_PROTOCOLS_PLAN.md FP12). A change made through this controller arrives directly from the producer, with what the
    /// producer already did about it (<see cref="ChangeOrigin"/>), also when notifications are off; a change made through
    /// another controller arrives through the event bus's fan-out. The handler runs on the feed's own task, in order.
    /// </summary>
    /// <remarks>
    /// Delivery is at most once, as the bus's: changes are lost while the bus's listener reconnects, and when more than
    /// the feed's capacity wait. Use it to tell clients early, and the database to decide.
    /// </remarks>
    internal sealed class ObjectChangeFeed : IDisposable
    {
        #region Internal-Members

        /// <summary>
        /// Changes that may wait before new ones are dropped (and counted, <c>pepperx.events.dropped</c>).
        /// </summary>
        internal const int Capacity = 65536;

        #endregion

        #region Private-Members

        private const string _Header = "[ObjectChangeFeed] ";
        private readonly ObjectEventBus _Events;
        private readonly Func<ObjectEvent, bool> _Wanted;
        private readonly Func<ObjectEvent, object?>? _Capture;
        private readonly Func<ObjectChange, CancellationToken, Task> _Handler;
        private readonly LoggingModule? _Logging;
        private readonly Channel<ObjectChange> _Queue;
        private readonly CancellationTokenSource _Stop = new CancellationTokenSource();
        private readonly Action<ObjectEvent> _Observer;
        private readonly ObjectEventSubscription? _Remote;
        private readonly LivenessHandle? _Live;
        private readonly Task _Pump;
        private readonly Task _RemotePump;
        private int _Disposed = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate and start.
        /// </summary>
        /// <param name="events">The controller's event bus, started.</param>
        /// <param name="wanted">Whether an event is worth delivering now. Runs on the producer's thread: it must be fast and must not block.</param>
        /// <param name="capture">State to read at the time of a local change, before the producer goes on, or null. Same rules as <paramref name="wanted"/>.</param>
        /// <param name="handler">Handles one change. An exception is logged and the feed goes on.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <param name="live">The feed's entry in the liveness registry, or null. The feed disposes it.</param>
        internal ObjectChangeFeed(ObjectEventBus events, Func<ObjectEvent, bool> wanted, Func<ObjectEvent, object?>? capture, Func<ObjectChange, CancellationToken, Task> handler, LoggingModule? logging = null, LivenessHandle? live = null)
        {
            _Events = events ?? throw new ArgumentNullException(nameof(events));
            _Wanted = wanted ?? throw new ArgumentNullException(nameof(wanted));
            _Capture = capture;
            _Handler = handler ?? throw new ArgumentNullException(nameof(handler));
            _Logging = logging;
            _Live = live;
            _Queue = Channel.CreateBounded<ObjectChange>(new BoundedChannelOptions(Capacity) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true, SingleWriter = false });
            _Observer = OnLocal;
            _Events.AddObserver(_Observer);
            _Remote = _Events.Enabled && _Events.ClusterFanout ? _Events.Subscribe(null) : null;
            _Pump = Task.Run(() => PumpAsync(_Stop.Token));
            _RemotePump = _Remote == null ? Task.CompletedTask : Task.Run(() => PumpRemoteAsync(_Remote, _Stop.Token));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Stop. Changes still waiting are dropped.
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _Disposed, 1) != 0) return;
            _Events.RemoveObserver(_Observer);
            _Remote?.Dispose();
            _Queue.Writer.TryComplete();
            _Stop.Cancel();
            try
            {
                Task.WaitAll(new Task[] { _Pump, _RemotePump }, TimeSpan.FromSeconds(2));
            }
            catch (AggregateException)
            {
            }
            _Live?.Dispose();
            _Stop.Dispose();
        }

        #endregion

        #region Private-Methods

        private void OnLocal(ObjectEvent evt)
        {
            if (!_Wanted(evt)) return;
            Queue(new ObjectChange(evt, true, ChangeOrigin.SmbShareId, _Capture?.Invoke(evt)));
        }

        private void Queue(ObjectChange change)
        {
            if (!_Queue.Writer.TryWrite(change)) PepperXTelemetry.EventDropped("change_feed_full");
        }

        private async Task PumpRemoteAsync(ObjectEventSubscription remote, CancellationToken token)
        {
            try
            {
                while (await remote.WaitToReadAsync(token).ConfigureAwait(false))
                {
                    while (remote.Reader.TryRead(out ObjectEvent? evt))
                    {
                        // This controller's own changes come back from the fan-out; the observer has delivered them.
                        if (String.Equals(evt.NodeId, _Events.NodeId, StringComparison.Ordinal) || !_Wanted(evt)) continue;
                        Queue(new ObjectChange(evt, false, null, null));
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        private async Task PumpAsync(CancellationToken token)
        {
            try
            {
                while (await _Queue.Reader.WaitToReadAsync(token).ConfigureAwait(false))
                {
                    while (_Queue.Reader.TryRead(out ObjectChange? change))
                    {
                        try
                        {
                            await _Handler(change, token).ConfigureAwait(false);
                            _Live?.Tick();
                        }
                        catch (Exception ex) when (!token.IsCancellationRequested)
                        {
                            _Live?.Fail(ex.Message);
                            _Logging?.Debug(_Header + "a change was not handled: " + ex.GetType().Name + ": " + ex.Message);
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        #endregion
    }
}
