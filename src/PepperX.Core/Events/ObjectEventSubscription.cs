namespace PepperX.Core.Events
{
    using System;
    using System.Threading;
    using System.Threading.Channels;
    using System.Threading.Tasks;
    using PepperX.Core.Telemetry;

    /// <summary>
    /// One subscriber's view of the event stream: a bounded queue of matching events. When the queue is full,
    /// new events are dropped and <see cref="TakeOverflow"/> reports the gap once so the subscriber knows to
    /// resynchronize. Thread-safe. Dispose to stop receiving events.
    /// </summary>
    public sealed class ObjectEventSubscription : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Subscription identifier (prefix <c>sub_</c>).
        /// </summary>
        public string Id { get; }

        /// <summary>
        /// The filter this subscription was created with. Never null.
        /// </summary>
        public ObjectEventFilter Filter { get; }

        /// <summary>
        /// UTC creation time.
        /// </summary>
        public DateTime CreatedUtc { get; } = DateTime.UtcNow;

        /// <summary>
        /// Reader for the subscription's queued events. Completes when the subscription is disposed.
        /// </summary>
        public ChannelReader<ObjectEvent> Reader
        {
            get
            {
                return _Channel.Reader;
            }
        }

        #endregion

        #region Private-Members

        private readonly Channel<ObjectEvent> _Channel;
        private readonly Action<ObjectEventSubscription> _OnDispose;
        private long _Dropped;
        private int _Disposed;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a subscription. Created by <see cref="ObjectEventBus.Subscribe"/>.
        /// </summary>
        /// <param name="id">Subscription identifier.</param>
        /// <param name="filter">Filter.</param>
        /// <param name="capacity">Queue capacity (at least 1).</param>
        /// <param name="onDispose">Callback that unregisters the subscription.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public ObjectEventSubscription(string id, ObjectEventFilter filter, int capacity, Action<ObjectEventSubscription> onDispose)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            Id = id;
            Filter = filter ?? throw new ArgumentNullException(nameof(filter));
            _OnDispose = onDispose ?? throw new ArgumentNullException(nameof(onDispose));
            _Channel = Channel.CreateBounded<ObjectEvent>(new BoundedChannelOptions(Math.Max(1, capacity))
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = false
            });
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Offer an event to this subscription. Non-blocking: when the queue is full, the event is dropped and
        /// counted.
        /// </summary>
        /// <param name="evt">Event.</param>
        /// <returns>True if queued.</returns>
        public bool Offer(ObjectEvent evt)
        {
            if (Volatile.Read(ref _Disposed) != 0) return false;
            if (!Filter.Matches(evt)) return false;
            if (_Channel.Writer.TryWrite(evt)) return true;
            Interlocked.Increment(ref _Dropped);
            PepperXTelemetry.EventDropped("subscriber_overflow");
            return false;
        }

        /// <summary>
        /// Return and reset the number of events dropped since the last call.
        /// </summary>
        /// <returns>Dropped event count; zero when nothing was lost.</returns>
        public long TakeOverflow()
        {
            return Interlocked.Exchange(ref _Dropped, 0);
        }

        /// <summary>
        /// Wait until an event is available or the subscription ends.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when an event can be read; false when the subscription has ended.</returns>
        public ValueTask<bool> WaitToReadAsync(CancellationToken token = default)
        {
            return _Channel.Reader.WaitToReadAsync(token);
        }

        /// <summary>
        /// Stop the subscription: no further events are queued, and the reader completes once drained.
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _Disposed, 1) != 0) return;
            _Channel.Writer.TryComplete();
            _OnDispose(this);
        }

        #endregion
    }
}
