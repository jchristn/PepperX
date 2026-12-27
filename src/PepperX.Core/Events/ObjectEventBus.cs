namespace PepperX.Core.Events
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading;
    using System.Threading.Channels;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.Helpers;
    using PepperX.Core.Jobs;
    using PepperX.Core.Serialization;
    using PepperX.Core.Settings;
    using PepperX.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// Publishes object events and delivers them to local subscribers. With cluster fan-out (the default),
    /// events are broadcast through the metadata database (PostgreSQL <c>LISTEN</c>/<c>NOTIFY</c>) and every
    /// node, including the publisher, delivers them from that broadcast, so a subscriber on any node sees
    /// changes made through all nodes. Without fan-out, events are delivered only on the node that produced
    /// them.
    /// <para>
    /// Delivery is best-effort and at-most-once: publishing never blocks or fails the operation that produced
    /// the event, there is no replay, and events produced while a node's listener is reconnecting are lost to
    /// that node's subscribers. Thread-safe.
    /// </para>
    /// </summary>
    public sealed class ObjectEventBus : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Registry that shows this service's loops, or null. Set it before the service starts.
        /// </summary>
        public LivenessRegistry? Liveness { get; set; } = null;

        /// <summary>
        /// Whether events are published at all.
        /// </summary>
        public bool Enabled
        {
            get
            {
                return _Settings.Enabled;
            }
        }

        /// <summary>
        /// Whether publishing an event reaches anyone: notifications are enabled, or an in-process observer (the
        /// RESP keyspace notifier or the blocking registry) is registered. Producers check this before building an
        /// event.
        /// </summary>
        public bool Active
        {
            get
            {
                return _Settings.Enabled || Volatile.Read(ref _ObserverCount) > 0;
            }
        }

        /// <summary>
        /// Whether this bus fans events out across nodes through the database.
        /// </summary>
        public bool ClusterFanout
        {
            get
            {
                return _Db != null && _Settings.ClusterFanout;
            }
        }

        /// <summary>
        /// Whether the cross-node listener is currently connected. Always true without fan-out.
        /// </summary>
        public bool Listening
        {
            get
            {
                return !ClusterFanout || Volatile.Read(ref _Listening) != 0;
            }
        }

        /// <summary>
        /// Number of active subscriptions on this node.
        /// </summary>
        public int SubscriptionCount
        {
            get
            {
                return Volatile.Read(ref _SubscriptionSnapshot).Length;
            }
        }

        /// <summary>
        /// Identifier of this node, stamped on events it produces.
        /// </summary>
        public string NodeId
        {
            get
            {
                return _NodeId;
            }
        }

        #endregion

        #region Private-Members

        private readonly string _Header = "[ObjectEventBus] ";
        private readonly PepperXSerializer _Serializer = new PepperXSerializer();
        private readonly NotificationSettings _Settings;
        private readonly IMetadataDatabaseDriver? _Db;
        private readonly string _NodeId;
        private readonly LoggingModule? _Logging;
        private readonly ConcurrentDictionary<string, ObjectEventSubscription> _Subscriptions = new ConcurrentDictionary<string, ObjectEventSubscription>();
        private readonly object _SubscriptionLock = new object();

        // Copy-on-write view of _Subscriptions for the publish path: enumerating a ConcurrentDictionary takes every
        // bucket lock and allocates, which serialized all writers on a Memory node (M21).
        private ObjectEventSubscription[] _SubscriptionSnapshot = Array.Empty<ObjectEventSubscription>();
        private readonly Channel<ObjectEvent> _Outbound;
        private readonly CancellationTokenSource _Cts = new CancellationTokenSource();
        private Task? _PublishPump;
        private Task? _ListenLoop;
        private TaskCompletionSource<bool> _ListeningSignal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _Listening;
        private int _ObserverCount;
        private Action<ObjectEvent>[] _Observers = Array.Empty<Action<ObjectEvent>>();
        private readonly object _ObserverLock = new object();
        private int _Started;
        private bool _Disposed;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an event bus.
        /// </summary>
        /// <param name="settings">Notification settings.</param>
        /// <param name="nodeId">This node's identifier.</param>
        /// <param name="db">Metadata database used for cross-node fan-out, or null for local-only delivery.</param>
        /// <param name="logging">Optional logging module.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public ObjectEventBus(NotificationSettings settings, string nodeId, IMetadataDatabaseDriver? db = null, LoggingModule? logging = null)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _NodeId = String.IsNullOrEmpty(nodeId) ? throw new ArgumentNullException(nameof(nodeId)) : nodeId;
            _Db = db;
            _Logging = logging;
            _Outbound = Channel.CreateBounded<ObjectEvent>(new BoundedChannelOptions(settings.PublishQueueSize)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = false
            });
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Start the publisher and, with fan-out, the cross-node listener. Waits up to
        /// <paramref name="listenTimeout"/> for the listener to connect so events published immediately after
        /// startup reach this node's subscribers. Safe to call more than once.
        /// </summary>
        /// <param name="listenTimeout">Maximum time to wait for the listener; null for 10 seconds.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task StartAsync(TimeSpan? listenTimeout = null, CancellationToken token = default)
        {
            if (!_Settings.Enabled) return;
            if (Interlocked.Exchange(ref _Started, 1) != 0) return;

            _PublishPump = Task.Run(() => PublishPumpAsync(_Cts.Token));

            if (!ClusterFanout) return;

            _ListenLoop = Task.Run(() => ListenLoopAsync(_Cts.Token));
            Task timeout = Task.Delay(listenTimeout ?? TimeSpan.FromSeconds(10), token);
            Task completed = await Task.WhenAny(_ListeningSignal.Task, timeout).ConfigureAwait(false);
            if (completed != _ListeningSignal.Task)
                _Logging?.Warn(_Header + "event listener did not connect within the startup timeout; it will keep retrying");
        }

        /// <summary>
        /// Publish an event. Non-blocking and never throws for delivery problems; the event is dropped (and
        /// counted) when the outbound queue is full.
        /// </summary>
        /// <param name="evt">Event. <see cref="ObjectEvent.EventId"/>, <see cref="ObjectEvent.NodeId"/>, and
        /// <see cref="ObjectEvent.TimestampUtc"/> are filled in when empty.</param>
        public void Publish(ObjectEvent evt)
        {
            if (evt == null || _Disposed) return;
            if (String.IsNullOrEmpty(evt.NodeId)) evt.NodeId = _NodeId;
            Observe(evt);
            if (!_Settings.Enabled) return;

            PepperXTelemetry.EventPublished(evt.EventType.ToString());

            if (!ClusterFanout)
            {
                // Without fan-out the event only reaches local subscribers; its id is drawn only when one exists.
                ObjectEventSubscription[] subscriptions = Volatile.Read(ref _SubscriptionSnapshot);
                if (subscriptions.Length == 0) return;
                if (String.IsNullOrEmpty(evt.EventId)) evt.EventId = IdGenerator.GenerateEventId();
                Dispatch(evt, subscriptions);
                return;
            }

            if (String.IsNullOrEmpty(evt.EventId)) evt.EventId = IdGenerator.GenerateEventId();

            if (!_Outbound.Writer.TryWrite(evt)) PepperXTelemetry.EventDropped("publish_queue_full");
        }

        /// <summary>
        /// Build and publish an event in one call.
        /// </summary>
        /// <param name="eventType">Event type.</param>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="containerName">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="extentId">Extent identifier, or null.</param>
        /// <param name="sizeBytes">Payload size, or null.</param>
        /// <param name="expiresUtc">Expiry after the change, or null.</param>
        /// <param name="objectId">Object ID; 0 when unknown.</param>
        /// <param name="created">Whether the change created the key.</param>
        public void Publish(ObjectEventTypeEnum eventType, string containerId, string containerName, string key, string? extentId, long? sizeBytes, DateTime? expiresUtc, long objectId = 0, bool created = false)
        {
            if (!Active) return;
            Publish(new ObjectEvent
            {
                EventType = eventType,
                ContainerId = containerId ?? String.Empty,
                ContainerName = containerName ?? String.Empty,
                Key = key ?? String.Empty,
                ExtentId = extentId,
                SizeBytes = sizeBytes,
                ExpiresUtc = expiresUtc,
                ObjectId = objectId > 0 ? objectId : null,
                Created = created,
                TimestampUtc = DateTime.UtcNow
            });
        }

        /// <summary>
        /// Subscribe to events matching a filter.
        /// </summary>
        /// <param name="filter">Filter, or null to receive everything.</param>
        /// <returns>The subscription. Dispose it to unsubscribe.</returns>
        /// <exception cref="InvalidOperationException">Notifications are disabled.</exception>
        public ObjectEventSubscription Subscribe(ObjectEventFilter? filter)
        {
            if (!_Settings.Enabled) throw new InvalidOperationException("Object notifications are disabled on this node.");
            ObjectEventSubscription subscription = new ObjectEventSubscription(
                IdGenerator.GenerateSubscriptionId(),
                (filter ?? new ObjectEventFilter()).Clone(),
                _Settings.SubscriberQueueSize,
                s =>
                {
                    if (_Subscriptions.TryRemove(s.Id, out _))
                    {
                        RefreshSubscriptionSnapshot();
                        PepperXTelemetry.EventSubscriptionChanged(-1);
                    }
                });
            _Subscriptions[subscription.Id] = subscription;
            RefreshSubscriptionSnapshot();
            PepperXTelemetry.EventSubscriptionChanged(1);
            return subscription;
        }

        /// <summary>
        /// Register an in-process observer that sees every event this node produces, synchronously and before
        /// any fan-out, whether or not notifications are enabled. Events from other nodes are not observed (use a
        /// subscription for those). The observer runs on the producer's thread, possibly while the producer holds
        /// key locks, so it must be fast, must not block, and must not throw.
        /// </summary>
        /// <param name="observer">Observer.</param>
        /// <exception cref="ArgumentNullException">The observer is null.</exception>
        public void AddObserver(Action<ObjectEvent> observer)
        {
            if (observer == null) throw new ArgumentNullException(nameof(observer));
            lock (_ObserverLock)
            {
                List<Action<ObjectEvent>> list = new List<Action<ObjectEvent>>(_Observers);
                list.Add(observer);
                _Observers = list.ToArray();
                Volatile.Write(ref _ObserverCount, list.Count);
            }
        }

        /// <summary>
        /// Remove an observer added with <see cref="AddObserver"/>.
        /// </summary>
        /// <param name="observer">Observer.</param>
        public void RemoveObserver(Action<ObjectEvent> observer)
        {
            if (observer == null) return;
            lock (_ObserverLock)
            {
                List<Action<ObjectEvent>> list = new List<Action<ObjectEvent>>(_Observers);
                list.Remove(observer);
                _Observers = list.ToArray();
                Volatile.Write(ref _ObserverCount, list.Count);
            }
        }

        /// <summary>
        /// Stop publishing and listening, and end every subscription.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            _Outbound.Writer.TryComplete();
            try { _Cts.Cancel(); } catch (ObjectDisposedException) { }
            foreach (ObjectEventSubscription subscription in new List<ObjectEventSubscription>(_Subscriptions.Values)) subscription.Dispose();
            try { _PublishPump?.Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
            try { _ListenLoop?.Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
            _Cts.Dispose();
        }

        #endregion

        #region Private-Methods

        private void Observe(ObjectEvent evt)
        {
            Action<ObjectEvent>[] observers = Volatile.Read(ref _Observers);
            for (int i = 0; i < observers.Length; i++)
            {
                try
                {
                    observers[i](evt);
                }
                catch (Exception ex)
                {
                    _Logging?.Debug(_Header + "observer failed: " + ex.Message);
                }
            }
        }

        private void Dispatch(ObjectEvent evt)
        {
            Dispatch(evt, Volatile.Read(ref _SubscriptionSnapshot));
        }

        private static void Dispatch(ObjectEvent evt, ObjectEventSubscription[] subscriptions)
        {
            for (int i = 0; i < subscriptions.Length; i++)
            {
                if (subscriptions[i].Offer(evt)) PepperXTelemetry.EventDelivered();
            }
        }

        private void RefreshSubscriptionSnapshot()
        {
            lock (_SubscriptionLock)
            {
                Volatile.Write(ref _SubscriptionSnapshot, new List<ObjectEventSubscription>(_Subscriptions.Values).ToArray());
            }
        }

        private async Task PublishPumpAsync(CancellationToken token)
        {
            using LivenessHandle? live = Liveness?.RegisterWaiting("events.sender", "Sends this controller's object events to the others.");
            try
            {
                while (await _Outbound.Reader.WaitToReadAsync(token).ConfigureAwait(false))
                {
                    while (_Outbound.Reader.TryRead(out ObjectEvent? evt))
                    {
                        if (_Db == null) continue;
                        string payload = _Serializer.SerializeJson(evt, false) ?? "{}";
                        if (Encoding.UTF8.GetByteCount(payload) > Database.Postgresql.Implementations.PostgresqlEventMethods.MaxPayloadBytes)
                        {
                            PepperXTelemetry.EventDropped("payload_too_large");
                            continue;
                        }

                        try
                        {
                            await _Db.Events.PublishAsync(_Settings.Channel, payload, token).ConfigureAwait(false);
                            live?.Tick();
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested)
                        {
                            return;
                        }
                        catch (Exception ex)
                        {
                            PepperXTelemetry.EventDropped("publish_failed");
                            live?.Fail(ex.Message);
                            _Logging?.Debug(_Header + "publish failed: " + ex.Message);
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Shutdown.
            }
        }

        private async Task ListenLoopAsync(CancellationToken token)
        {
            using LivenessHandle? live = Liveness?.RegisterWaiting("events.listener", "Receives the object events of other controllers.");
            int backoffMs = 250;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await _Db!.Events.ListenAsync(_Settings.Channel, OnPayload, () =>
                    {
                        Interlocked.Exchange(ref _Listening, 1);
                        backoffMs = 250;
                        live?.Tick();
                        _ListeningSignal.TrySetResult(true);
                    }, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    live?.Fail(ex.Message);
                    _Logging?.Warn(_Header + "event listener disconnected: " + ex.Message + "; reconnecting");
                }
                finally
                {
                    Interlocked.Exchange(ref _Listening, 0);
                }

                try
                {
                    await Task.Delay(backoffMs, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                backoffMs = Math.Min(backoffMs * 2, 10000);
            }
        }

        private void OnPayload(string payload)
        {
            try
            {
                ObjectEvent? evt = _Serializer.DeserializeJson<ObjectEvent>(payload);
                if (evt != null) Dispatch(evt);
            }
            catch (Exception ex)
            {
                _Logging?.Debug(_Header + "discarding unparseable event payload: " + ex.Message);
            }
        }

        #endregion
    }
}
