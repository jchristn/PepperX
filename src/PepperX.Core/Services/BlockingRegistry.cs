namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading;
    using System.Threading.Channels;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Jobs;
    using PepperX.Core.Memory;
    using PepperX.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// The per-node wait registry for blocking commands (D20). A blocked client waits on its keys in arrival
    /// order; a change to a key (any event this node produces for it, or a wake-up from another node) starts one
    /// serve pass per key that offers the change to the waiters in arrival order, each retrying its command inside
    /// the engine's own key locks, until one finds nothing (or, for stream and time series readers, until every
    /// waiter has tried). In Durable mode every change to a list, sorted set, stream, or time series also sends a
    /// small batched wake-up on <see cref="WakeupChannel"/>, so a waiter on node B is served by a push on node A;
    /// a slow poll covers wake-ups lost while a listener reconnects. Fairness is per node. Thread-safe.
    /// </summary>
    public sealed class BlockingRegistry : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Registry that shows this service's loops, or null. Set it before the service starts.
        /// </summary>
        public LivenessRegistry? Liveness { get; set; } = null;

        /// <summary>
        /// Default <see cref="WakeupChannel"/>. The PostgreSQL driver also announces deleted containers and changed database
        /// indexes on it: an empty node id, then one line with the container's identifier, or <c>*</c> for any container.
        /// </summary>
        public const string DefaultWakeupChannel = "pepperx_resp_wakeup";

        /// <summary>
        /// Container id for the keys of a command whose container does not exist at the moment. A change to the same key of any
        /// container lets such a command try again.
        /// </summary>
        public const string NoContainer = "";

        /// <summary>
        /// Raised when a node of the cluster deleted a container or changed which container a database index means. The argument
        /// is the identifier of the deleted container, or null when any container may be concerned, which includes the time while
        /// this node cannot hear the others. Handlers must not block or throw.
        /// </summary>
        public event Action<string?>? ContainersChanged;

        /// <summary>
        /// The PostgreSQL notification channel for cross-node wake-ups. Default <c>pepperx_resp_wakeup</c>.
        /// </summary>
        public string WakeupChannel
        {
            get
            {
                return _WakeupChannel;
            }
            set
            {
                if (String.IsNullOrEmpty(value)) throw new ArgumentNullException(nameof(WakeupChannel));
                _WakeupChannel = value;
            }
        }

        /// <summary>
        /// How often a Durable node retries every blocked key on its own, covering wake-ups lost while its listener
        /// reconnects. Clamped to 100 ms to 1 minute. Default 2 seconds.
        /// </summary>
        public TimeSpan PollInterval
        {
            get
            {
                return _PollInterval;
            }
            set
            {
                long ms = Math.Clamp((long)value.TotalMilliseconds, 100L, 60000L);
                _PollInterval = TimeSpan.FromMilliseconds(ms);
            }
        }

        /// <summary>
        /// Clients currently blocked on this node (<c>INFO clients blocked_clients</c>).
        /// </summary>
        public int BlockedCount
        {
            get
            {
                return _ByClient.Count;
            }
        }

        /// <summary>
        /// Distinct keys with at least one waiter (<c>INFO clients total_blocking_keys</c>).
        /// </summary>
        public int BlockingKeyCount
        {
            get
            {
                lock (_Lock)
                {
                    return _ByKey.Count;
                }
            }
        }

        /// <summary>
        /// Whether wake-ups cross nodes.
        /// </summary>
        public bool ClusterWide
        {
            get
            {
                return _Cluster != null;
            }
        }

        #endregion

        #region Private-Members

        private LivenessHandle? _SenderLive = null;
        private const int StateWaiting = 0;
        private const int StateServing = 1;
        private const int StateDone = 2;

        private readonly string _Header = "[BlockingRegistry] ";
        private readonly ObjectEventBus? _Events;
        private readonly IEventMethods? _Cluster;
        private readonly string _NodeId;
        private readonly LoggingModule? _Logging;
        private readonly object _Lock = new object();
        private readonly Dictionary<DataTypeLockKey, List<Waiter>> _ByKey = new Dictionary<DataTypeLockKey, List<Waiter>>();
        private readonly Dictionary<DataTypeLockKey, ServeState> _Serving = new Dictionary<DataTypeLockKey, ServeState>();
        private readonly ConcurrentDictionary<long, Waiter> _ByClient = new ConcurrentDictionary<long, Waiter>();
        private readonly Channel<DataTypeLockKey> _Wakeups;
        private readonly CancellationTokenSource _Cts = new CancellationTokenSource();
        private readonly Action<ObjectEvent> _Observer;
        private string _WakeupChannel = DefaultWakeupChannel;
        private TimeSpan _PollInterval = TimeSpan.FromSeconds(2);
        private int _WaiterCount;
        private long _NextSequence;
        private int _Started;
        private int _Connected;
        private bool _Disposed;
        private Task? _Pump;
        private Task? _Listen;
        private Task? _Poll;
        private TaskCompletionSource<bool> _Listening = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="events">The node's event bus; every event it produces may serve a waiter. Null for none.</param>
        /// <param name="cluster">Event methods for cross-node wake-ups (Durable mode), or null for a single node.</param>
        /// <param name="nodeId">This node's identifier.</param>
        /// <param name="logging">Optional logging.</param>
        public BlockingRegistry(ObjectEventBus? events, IEventMethods? cluster, string nodeId, LoggingModule? logging = null)
        {
            _Events = events;
            _Cluster = cluster;
            _NodeId = String.IsNullOrEmpty(nodeId) ? "node" : nodeId;
            _Logging = logging;
            _Wakeups = Channel.CreateBounded<DataTypeLockKey>(new BoundedChannelOptions(65536)
            {
                FullMode = BoundedChannelFullMode.DropWrite,
                SingleReader = true,
                SingleWriter = false
            });
            _Observer = OnEvent;
            _Events?.AddObserver(_Observer);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Start the cross-node sender, listener, and poll (Durable mode). Safe to call more than once.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task StartAsync(CancellationToken token = default)
        {
            if (_Cluster == null) return;
            if (Interlocked.Exchange(ref _Started, 1) != 0) return;
            _Pump = Task.Run(() => PumpAsync(_Cts.Token));
            _Listen = Task.Run(() => ListenLoopAsync(_Cts.Token));
            _Poll = Task.Run(() => PollLoopAsync(_Cts.Token));
            Task timeout = Task.Delay(TimeSpan.FromSeconds(10), token);
            Task done = await Task.WhenAny(_Listening.Task, timeout).ConfigureAwait(false);
            if (done != _Listening.Task) _Logging?.Warn(_Header + "wake-up listener did not connect within the startup timeout; it will keep retrying");
        }

        /// <summary>
        /// Block until a change serves the command, the timeout passes, the client is unblocked, or the token is
        /// cancelled. The caller has already tried the command once and found nothing.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token (the connection's).</param>
        /// <returns>The outcome and, when served, the reply.</returns>
        public async Task<BlockingResult> BlockAsync(BlockingRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (_Disposed) return new BlockingResult(BlockingOutcomeEnum.Cancelled, null);

            if (request.Arrival == 0) request.Arrival = Interlocked.Increment(ref _NextSequence);
            Waiter waiter = new Waiter(request, request.Arrival);
            lock (_Lock)
            {
                foreach (DataTypeLockKey key in request.Keys)
                {
                    List<Waiter>? list;
                    if (!_ByKey.TryGetValue(key, out list))
                    {
                        list = new List<Waiter>();
                        _ByKey[key] = list;
                    }
                    if (list.Contains(waiter)) continue;
                    int place = list.Count;
                    while (place > 0 && list[place - 1].Sequence > waiter.Sequence) place--;
                    list.Insert(place, waiter);
                }
                Interlocked.Increment(ref _WaiterCount);
            }
            _ByClient[request.ClientId] = waiter;
            DataTypeTelemetry.BlockedClientsChanged(1);

            Timer? timer = null;
            if (request.TimeoutSeconds > 0)
            {
                long ms = (long)Math.Ceiling(request.TimeoutSeconds * 1000.0);
                if (ms < 1) ms = 1;
                if (ms > UInt32.MaxValue - 2) ms = UInt32.MaxValue - 2;
                timer = new Timer(_ => Finish(waiter, BlockingOutcomeEnum.TimedOut), null, ms, Timeout.Infinite);
            }

            using (CancellationTokenRegistration registration = token.Register(() => Finish(waiter, BlockingOutcomeEnum.Cancelled)))
            {
                // A change that landed between the caller's try and the registration above would otherwise be missed.
                foreach (DataTypeLockKey key in request.Keys) Signal(key);
                try
                {
                    return await waiter.Completion.Task.ConfigureAwait(false);
                }
                finally
                {
                    if (timer != null) await timer.DisposeAsync().ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// <c>CLIENT UNBLOCK</c>: end a client's wait as a timeout or with the <c>UNBLOCKED</c> error.
        /// </summary>
        /// <param name="clientId">Client id.</param>
        /// <param name="error">Reply with the error rather than the timeout reply.</param>
        /// <returns>True when the client was blocked.</returns>
        public bool Unblock(long clientId, bool error)
        {
            Waiter? waiter;
            if (!_ByClient.TryGetValue(clientId, out waiter)) return false;
            return Finish(waiter, error ? BlockingOutcomeEnum.UnblockedError : BlockingOutcomeEnum.UnblockedTimeout);
        }

        /// <summary>
        /// Whether a client is blocked here.
        /// </summary>
        /// <param name="clientId">Client id.</param>
        /// <returns>True when blocked.</returns>
        public bool IsBlocked(long clientId)
        {
            return _ByClient.ContainsKey(clientId);
        }

        /// <summary>
        /// A key changed: offer the change to its waiters.
        /// </summary>
        /// <param name="containerId">Container id.</param>
        /// <param name="key">Key.</param>
        public void Signal(string containerId, string key)
        {
            if (Volatile.Read(ref _WaiterCount) == 0) return;
            Signal(new DataTypeLockKey(containerId, key));
        }

        /// <summary>
        /// Offer a change to every waiter of a container, for example because the container was deleted.
        /// </summary>
        /// <param name="containerId">Container id, or null for the waiters of every container.</param>
        public void SignalContainer(string? containerId)
        {
            if (Volatile.Read(ref _WaiterCount) == 0) return;
            List<DataTypeLockKey> keys = new List<DataTypeLockKey>();
            lock (_Lock)
            {
                foreach (DataTypeLockKey key in _ByKey.Keys)
                {
                    if (containerId == null || String.Equals(key.ContainerId, containerId, StringComparison.Ordinal)) keys.Add(key);
                }
            }
            foreach (DataTypeLockKey key in keys) Signal(key);
        }

        /// <summary>
        /// End every wait (shutdown) and stop the cross-node loops.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            _Events?.RemoveObserver(_Observer);
            foreach (Waiter waiter in new List<Waiter>(_ByClient.Values)) Finish(waiter, BlockingOutcomeEnum.Cancelled);
            _Wakeups.Writer.TryComplete();
            try { _Cts.Cancel(); } catch (ObjectDisposedException) { }
            try { _Pump?.Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
            try { _Listen?.Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
            try { _Poll?.Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
            _Cts.Dispose();
        }

        #endregion

        #region Private-Methods

        private void OnEvent(ObjectEvent evt)
        {
            if (evt == null || evt.Key == null) return;
            if (Volatile.Read(ref _WaiterCount) > 0) SignalChange(new DataTypeLockKey(evt.ContainerId, evt.Key));
            if (_Cluster == null || _Disposed) return;
            switch (evt.ValueType)
            {
                case ValueTypeEnum.List:
                case ValueTypeEnum.SortedSet:
                case ValueTypeEnum.Stream:
                case ValueTypeEnum.TimeSeries:
                    _Wakeups.Writer.TryWrite(new DataTypeLockKey(evt.ContainerId, evt.Key));
                    break;
            }
        }

        private void SignalChange(DataTypeLockKey key)
        {
            Signal(key);
            Signal(new DataTypeLockKey(NoContainer, key.Key));
        }

        private void Signal(DataTypeLockKey key)
        {
            lock (_Lock)
            {
                if (!_ByKey.ContainsKey(key)) return;
                ServeState? state;
                if (_Serving.TryGetValue(key, out state))
                {
                    state.Dirty = true;
                    return;
                }
                _Serving[key] = new ServeState();
            }
            // It works for other clients, not under the limits of the command or the script that has written.
            using (ExecutionContext.SuppressFlow())
            {
                _ = Task.Run(() => ServeKeyAsync(key));
            }
        }

        private async Task ServeKeyAsync(DataTypeLockKey key)
        {
            // Started from a write that still holds its container; this pass waits for the container on its own.
            MemoryGateAudit.Detach();
            while (true)
            {
                List<Waiter> snapshot;
                lock (_Lock)
                {
                    List<Waiter>? list;
                    if (!_ByKey.TryGetValue(key, out list) || list.Count == 0)
                    {
                        _Serving.Remove(key);
                        return;
                    }
                    snapshot = new List<Waiter>(list);
                    _Serving[key].Dirty = false;
                }

                foreach (Waiter waiter in snapshot)
                {
                    if (Interlocked.CompareExchange(ref waiter.State, StateServing, StateWaiting) != StateWaiting) continue;

                    CommandReply? reply;
                    try
                    {
                        reply = await waiter.Request.Attempt(_Cts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (_Cts.IsCancellationRequested)
                    {
                        reply = null;
                    }
                    catch (ScriptBusyException)
                    {
                        // A script holds the container. As in Redis, a blocked client waits it out: try again.
                        reply = null;
                        lock (_Lock)
                        {
                            ServeState? state;
                            if (_Serving.TryGetValue(key, out state)) state.Dirty = true;
                        }
                    }
                    catch (Exception ex)
                    {
                        reply = CommandReply.Error("ERR " + ex.Message);
                    }

                    if (reply != null)
                    {
                        Volatile.Write(ref waiter.State, StateDone);
                        Complete(waiter, BlockingOutcomeEnum.Served, reply);
                        continue;
                    }

                    int pending = Interlocked.Exchange(ref waiter.PendingOutcome, 0);
                    if (pending != 0)
                    {
                        Volatile.Write(ref waiter.State, StateDone);
                        Complete(waiter, (BlockingOutcomeEnum)(pending - 1), null);
                    }
                    else
                    {
                        Volatile.Write(ref waiter.State, StateWaiting);
                        // An outcome may have arrived between the exchange and the write.
                        pending = Interlocked.Exchange(ref waiter.PendingOutcome, 0);
                        if (pending != 0) Finish(waiter, (BlockingOutcomeEnum)(pending - 1));
                    }
                    if (!waiter.Request.ServeAllOnSignal) break;
                }

                lock (_Lock)
                {
                    ServeState? state;
                    if (_Serving.TryGetValue(key, out state) && state.Dirty && _ByKey.ContainsKey(key)) continue;
                    _Serving.Remove(key);
                    return;
                }
            }
        }

        private bool Finish(Waiter waiter, BlockingOutcomeEnum outcome)
        {
            int previous = Interlocked.CompareExchange(ref waiter.State, StateDone, StateWaiting);
            if (previous == StateWaiting)
            {
                Complete(waiter, outcome, null);
                return true;
            }
            if (previous == StateServing)
            {
                // The serve pass owns the waiter; it applies this outcome if its retry finds nothing.
                Interlocked.CompareExchange(ref waiter.PendingOutcome, (int)outcome + 1, 0);
                return true;
            }
            return false;
        }

        private void Complete(Waiter waiter, BlockingOutcomeEnum outcome, CommandReply? reply)
        {
            lock (_Lock)
            {
                foreach (DataTypeLockKey key in waiter.Request.Keys)
                {
                    List<Waiter>? list;
                    if (_ByKey.TryGetValue(key, out list))
                    {
                        list.Remove(waiter);
                        if (list.Count == 0) _ByKey.Remove(key);
                    }
                }
                Interlocked.Decrement(ref _WaiterCount);
            }
            Waiter? current;
            if (_ByClient.TryGetValue(waiter.Request.ClientId, out current) && ReferenceEquals(current, waiter)) _ByClient.TryRemove(waiter.Request.ClientId, out _);
            DataTypeTelemetry.BlockedClientsChanged(-1);
            PepperXTelemetry.BlockingCompleted(OutcomeTag(outcome));
            waiter.Completion.TrySetResult(new BlockingResult(outcome, reply));
        }

        private static string OutcomeTag(BlockingOutcomeEnum outcome)
        {
            switch (outcome)
            {
                case BlockingOutcomeEnum.Served: return "served";
                case BlockingOutcomeEnum.TimedOut: return "timeout";
                case BlockingOutcomeEnum.Cancelled: return "cancelled";
                default: return "unblocked";
            }
        }

        private async Task PumpAsync(CancellationToken token)
        {
            using LivenessHandle? live = Liveness?.RegisterWaiting("blocking.sender", "Tells the other controllers which keys changed, for their waiting commands.");
            _SenderLive = live;
            try
            {
                while (await _Wakeups.Reader.WaitToReadAsync(token).ConfigureAwait(false))
                {
                    HashSet<DataTypeLockKey> batch = new HashSet<DataTypeLockKey>();
                    while (batch.Count < 512 && _Wakeups.Reader.TryRead(out DataTypeLockKey? key)) batch.Add(key);

                    StringBuilder sb = new StringBuilder(_NodeId);
                    foreach (DataTypeLockKey key in batch)
                    {
                        string line = "\n" + key.ContainerId + "\t" + RedisKeyCodec.ToBase64(key.Key);
                        if (sb.Length + line.Length > 7000)
                        {
                            await SendAsync(sb.ToString(), token).ConfigureAwait(false);
                            sb.Clear();
                            sb.Append(_NodeId);
                        }
                        sb.Append(line);
                    }
                    if (sb.Length > _NodeId.Length) await SendAsync(sb.ToString(), token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // Shutdown.
            }
        }

        private async Task SendAsync(string payload, CancellationToken token)
        {
            try
            {
                await _Cluster!.PublishAsync(_WakeupChannel, payload, token).ConfigureAwait(false);
                _SenderLive?.Tick();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _SenderLive?.Fail(ex.Message);
                _Logging?.Debug(_Header + "wake-up notify failed: " + ex.Message);
            }
        }

        private async Task ListenLoopAsync(CancellationToken token)
        {
            using LivenessHandle? live = Liveness?.RegisterWaiting("blocking.listener", "Receives the keys that other controllers changed.");
            int backoffMs = 250;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await _Cluster!.ListenAsync(_WakeupChannel, OnWakeup, () =>
                    {
                        backoffMs = 250;
                        live?.Tick();
                        Volatile.Write(ref _Connected, 1);
                        _Listening.TrySetResult(true);
                        // Messages sent while this node was not listening are lost.
                        ContainersChanged?.Invoke(null);
                    }, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    live?.Fail(ex.Message);
                    _Logging?.Warn(_Header + "wake-up listener disconnected: " + ex.Message + "; reconnecting");
                }
                finally
                {
                    Volatile.Write(ref _Connected, 0);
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

        private void OnWakeup(string payload)
        {
            try
            {
                string[] lines = payload.Split('\n');
                if (lines.Length < 2 || String.Equals(lines[0], _NodeId, StringComparison.Ordinal)) return;
                for (int i = 1; i < lines.Length; i++)
                {
                    int tab = lines[i].IndexOf('\t');
                    if (tab < 0 && lines[i].Length > 0) ContainersChanged?.Invoke(lines[i] == "*" ? null : lines[i]);
                    if (tab <= 0 || Volatile.Read(ref _WaiterCount) == 0) continue;
                    string key = RedisKeyCodec.Decode(Convert.FromBase64String(lines[i].Substring(tab + 1)));
                    SignalChange(new DataTypeLockKey(lines[i].Substring(0, tab), key));
                }
            }
            catch (Exception ex)
            {
                _Logging?.Debug(_Header + "discarding unreadable wake-up: " + ex.Message);
            }
        }

        private async Task PollLoopAsync(CancellationToken token)
        {
            using LivenessHandle? live = Liveness?.Register("blocking.poll", "Looks again for waiting commands whose wake-up was lost.", _PollInterval);
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(_PollInterval, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                if (Volatile.Read(ref _Connected) == 0) ContainersChanged?.Invoke(null);
                SignalContainer(null);
                live?.Tick();
            }
        }

        #endregion

        #region Private-Classes

        private sealed class Waiter
        {
            internal Waiter(BlockingRequest request, long sequence)
            {
                Request = request;
                Sequence = sequence;
            }

            internal BlockingRequest Request { get; }

            internal long Sequence { get; }

            internal TaskCompletionSource<BlockingResult> Completion { get; } = new TaskCompletionSource<BlockingResult>(TaskCreationOptions.RunContinuationsAsynchronously);

            internal int State;

            internal int PendingOutcome;
        }

        private sealed class ServeState
        {
            internal bool Dirty { get; set; }
        }

        #endregion
    }
}
