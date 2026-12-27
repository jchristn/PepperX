namespace PepperX.Server.Api.Resp
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Threading;
    using System.Threading.Channels;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Helpers;
    using PepperX.Core.Jobs;
    using PepperX.Core.Models;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using PepperX.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// Redis keyspace notifications (D19) over <see cref="ObjectEventBus"/>. Every object event of a container that
    /// maps to a RESP database (a RESP, REST, S3, WebSocket, or MCP write, an expiry, an eviction, the sweeper)
    /// becomes the <c>__keyspace@&lt;db&gt;__:&lt;key&gt;</c> and <c>__keyevent@&lt;db&gt;__:&lt;event&gt;</c> messages Redis
    /// 8.12.1 publishes for it, filtered by <c>notify-keyspace-events</c> (<c>Resp.NotifyKeyspaceEvents</c>, changed
    /// at runtime by <c>CONFIG SET</c>). Events this node produces are observed directly; in Durable mode with
    /// cluster fan-out, events from other nodes arrive through the bus, so a write on any node notifies subscribers
    /// on every node. Messages are delivered in event order by one pump, after the command that caused them.
    /// </summary>
    public sealed class RespKeyspaceNotifier : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// How long a container's database mapping is cached. Default 10 seconds.
        /// </summary>
        public TimeSpan MappingCacheDuration { get; set; } = TimeSpan.FromSeconds(10);

        /// <summary>
        /// How long a <c>rename_from</c> or <c>move_from</c> event waits for its destination event, which Redis
        /// notifies around it (<c>new</c> before, <c>rename_to</c> after). Default 100 milliseconds.
        /// </summary>
        public TimeSpan HeldEventWait { get; set; } = TimeSpan.FromMilliseconds(100);

        #endregion

        #region Private-Members

        private readonly LivenessHandle? _Live;
        private readonly string _Header = "[RespKeyspaceNotifier] ";
        private readonly RespSettings _Settings;
        private readonly IPubSubBroker _Broker;
        private readonly ObjectEventBus _Events;
        private readonly IMetadataDatabaseDriver _Db;
        private readonly LoggingModule? _Logging;
        private readonly Channel<ObjectEvent> _Queue;
        private readonly CancellationTokenSource _Cts = new CancellationTokenSource();
        private readonly ConcurrentDictionary<string, Mapping> _Mappings = new ConcurrentDictionary<string, Mapping>(StringComparer.Ordinal);
        private readonly Action<ObjectEvent> _Observer;
        private ObjectEventSubscription? _Remote;
        private Task? _Pump;
        private Task? _RemoteLoop;
        private bool _Disposed;

        private static readonly HashSet<string> _Generic = new HashSet<string>(StringComparer.Ordinal)
        {
            "del", "expire", "persist", "rename_from", "rename_to", "copy_to", "restore", "move_from", "move_to"
        };

        private static readonly HashSet<string> _Silent = new HashSet<string>(StringComparer.Ordinal)
        {
            // FLUSHDB and FLUSHALL publish no per-key events in Redis.
            "flushdb", "flushall"
        };

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate and start.
        /// </summary>
        /// <param name="settings">RESP settings (live).</param>
        /// <param name="broker">The node's pub/sub broker.</param>
        /// <param name="events">The node's event bus.</param>
        /// <param name="db">Metadata driver (container to database mapping).</param>
        /// <param name="logging">Optional logging.</param>
        /// <param name="liveness">Registry that shows the loop, or null.</param>
        public RespKeyspaceNotifier(RespSettings settings, IPubSubBroker broker, ObjectEventBus events, IMetadataDatabaseDriver db, LoggingModule? logging = null, LivenessRegistry? liveness = null)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Broker = broker ?? throw new ArgumentNullException(nameof(broker));
            _Events = events ?? throw new ArgumentNullException(nameof(events));
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Logging = logging;
            _Queue = Channel.CreateBounded<ObjectEvent>(new BoundedChannelOptions(262144)
            {
                FullMode = BoundedChannelFullMode.DropWrite,
                SingleReader = true,
                SingleWriter = false
            });
            _Observer = OnLocalEvent;
            _Events.AddObserver(_Observer);
            _Live = liveness?.RegisterWaiting("resp.keyspace-notifier", "Publishes keyspace notifications for the events of keys.");
            _Pump = Task.Run(() => PumpAsync(_Cts.Token));
            if (_Events.ClusterFanout && _Events.Enabled)
            {
                _Remote = _Events.Subscribe(null);
                _RemoteLoop = Task.Run(() => RemoteLoopAsync(_Remote, _Cts.Token));
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The Redis keyspace events an object event stands for, in publish order, each with its class. Exposed for
        /// tests.
        /// </summary>
        /// <param name="evt">Event.</param>
        /// <returns>Events (empty when Redis publishes nothing).</returns>
        public static List<KeyValuePair<KeyspaceEventClassEnum, string>> Translate(ObjectEvent evt)
        {
            List<KeyValuePair<KeyspaceEventClassEnum, string>> list = new List<KeyValuePair<KeyspaceEventClassEnum, string>>(2);
            if (evt == null) return list;
            string? command = evt.Command;
            bool sketch = IsSketchOrVector(evt.ValueType);

            switch (evt.EventType)
            {
                case ObjectEventTypeEnum.Expired:
                    // A flush that drops a key past its expiry is silent like the rest of the flush.
                    if (command != null && _Silent.Contains(command)) return list;
                    list.Add(Pair(KeyspaceEventClassEnum.Expired, "expired"));
                    return list;
                case ObjectEventTypeEnum.Deleted:
                    if (String.Equals(evt.Reason, "Evicted", StringComparison.Ordinal) || String.Equals(command, "evicted", StringComparison.Ordinal))
                    {
                        list.Add(Pair(KeyspaceEventClassEnum.Evicted, "evicted"));
                        return list;
                    }
                    // An empty name marks a removal Redis would not notify (lazy set-member expiry by a read).
                    if (command != null && (command.Length == 0 || _Silent.Contains(command))) return list;
                    if (String.Equals(command, "expired", StringComparison.Ordinal))
                    {
                        list.Add(Pair(KeyspaceEventClassEnum.Expired, "expired"));
                        return list;
                    }
                    if (command == null) command = "del";
                    // A vector set emptied by VREM, like other sketch-type changes, publishes nothing.
                    else if (sketch && !_Generic.Contains(command)) return list;
                    list.Add(Pair(ClassOf(command, evt.ValueType), command));
                    return list;
                case ObjectEventTypeEnum.ExpiryChanged:
                    if (command == null) command = evt.ExpiresUtc.HasValue ? "expire" : "persist";
                    if (sketch && !_Generic.Contains(command)) return list;
                    list.Add(Pair(ClassOf(command, evt.ValueType), command));
                    return list;
                case ObjectEventTypeEnum.Written:
                case ObjectEventTypeEnum.Modified:
                    if (command == null) command = evt.ValueType == ValueTypeEnum.String ? "set" : "restore";
                    if (command.Length == 0 || _Silent.Contains(command)) return list;
                    if (sketch && !_Generic.Contains(command))
                    {
                        // RedisBloom and vector sets publish only "new" when a key is created; TDIGEST.MERGE always
                        // replaces its destination, so it notifies "new" every time.
                        if (evt.Created || command == "tdigest.merge") list.Add(Pair(KeyspaceEventClassEnum.New, "new"));
                        return list;
                    }
                    // Redis publishes "new" (class n) before the command event whenever a write creates the key; RENAME,
                    // MOVE, and COPY always add the destination anew.
                    if (evt.Created || command == "rename_to" || command == "move_to" || command == "copy_to") list.Add(Pair(KeyspaceEventClassEnum.New, "new"));
                    // GEOADD notifies as the sorted-set write it is.
                    if (String.Equals(command, "geoadd", StringComparison.Ordinal)) command = "zadd";
                    list.Add(Pair(ClassOf(command, evt.ValueType), command));
                    return list;
                default:
                    return list;
            }
        }

        /// <summary>
        /// Stop.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            _Events.RemoveObserver(_Observer);
            _Remote?.Dispose();
            _Queue.Writer.TryComplete();
            try { _Cts.Cancel(); } catch (ObjectDisposedException) { }
            try { _Pump?.Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
            try { _RemoteLoop?.Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
            _Cts.Dispose();
        }

        #endregion

        #region Private-Methods

        private void OnLocalEvent(ObjectEvent evt)
        {
            if (!KeyspaceEventFlags.IsActive(_Settings.GetKeyspaceEventClasses())) return;
            _Queue.Writer.TryWrite(evt);
        }

        private async Task RemoteLoopAsync(ObjectEventSubscription subscription, CancellationToken token)
        {
            string own = _Events.NodeId;
            try
            {
                while (await subscription.WaitToReadAsync(token).ConfigureAwait(false))
                {
                    while (subscription.Reader.TryRead(out ObjectEvent? evt))
                    {
                        if (evt == null || String.Equals(evt.NodeId, own, StringComparison.Ordinal)) continue;
                        if (!KeyspaceEventFlags.IsActive(_Settings.GetKeyspaceEventClasses())) continue;
                        _Queue.Writer.TryWrite(evt);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Shutdown.
            }
            catch (Exception ex)
            {
                _Logging?.Debug(_Header + "remote event loop ended: " + ex.Message);
            }
        }

        private async Task PumpAsync(CancellationToken token)
        {
            // RENAME and MOVE notify "new" for the destination before "rename_from" (or "move_from") for the source,
            // then "rename_to" for the destination. The engines publish the source's event first, so it is held
            // until the destination's event arrives (or briefly, when none follows).
            ObjectEvent? held = null;
            try
            {
                while (true)
                {
                    bool more;
                    if (held == null)
                    {
                        more = await _Queue.Reader.WaitToReadAsync(token).ConfigureAwait(false);
                    }
                    else
                    {
                        using (CancellationTokenSource wait = CancellationTokenSource.CreateLinkedTokenSource(token))
                        {
                            wait.CancelAfter(HeldEventWait);
                            try
                            {
                                more = await _Queue.Reader.WaitToReadAsync(wait.Token).ConfigureAwait(false);
                            }
                            catch (OperationCanceledException) when (!token.IsCancellationRequested)
                            {
                                more = true;
                            }
                        }
                        if (!_Queue.Reader.TryPeek(out _))
                        {
                            await SafeNotifyAsync(held, NotifyPartEnum.All, token).ConfigureAwait(false);
                            held = null;
                        }
                    }
                    if (!more) break;

                    while (_Queue.Reader.TryRead(out ObjectEvent? evt))
                    {
                        if (held != null)
                        {
                            if (IsMoveDestination(evt, held))
                            {
                                await SafeNotifyAsync(evt, NotifyPartEnum.NewOnly, token).ConfigureAwait(false);
                                await SafeNotifyAsync(held, NotifyPartEnum.All, token).ConfigureAwait(false);
                                await SafeNotifyAsync(evt, NotifyPartEnum.WithoutNew, token).ConfigureAwait(false);
                                held = null;
                                continue;
                            }
                            await SafeNotifyAsync(held, NotifyPartEnum.All, token).ConfigureAwait(false);
                            held = null;
                        }
                        if (evt.EventType == ObjectEventTypeEnum.Renamed)
                        {
                            // A name moved in the entry tree (FP3.10) notifies like RENAME: "new" and "rename_to" for the new key
                            // around "rename_from" for the old one.
                            ObjectEvent? source = RenameSource(evt);
                            if (source == null) continue;
                            ObjectEvent destination = RenameDestination(evt);
                            await SafeNotifyAsync(destination, NotifyPartEnum.NewOnly, token).ConfigureAwait(false);
                            await SafeNotifyAsync(source, NotifyPartEnum.All, token).ConfigureAwait(false);
                            await SafeNotifyAsync(destination, NotifyPartEnum.WithoutNew, token).ConfigureAwait(false);
                            continue;
                        }
                        if (IsMoveSource(evt))
                        {
                            held = evt;
                            continue;
                        }
                        await SafeNotifyAsync(evt, NotifyPartEnum.All, token).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Shutdown.
            }
        }

        /// <summary>
        /// The Redis keyspace events of a <see cref="ObjectEventTypeEnum.Renamed"/> event, as the two events RENAME publishes: the
        /// old key's <c>rename_from</c> and the new key's <c>rename_to</c> (with <c>new</c>). Exposed for tests.
        /// </summary>
        /// <param name="evt">A Renamed event.</param>
        /// <returns>The old key's event then the new key's, or an empty list when the event is not a rename with a previous key.</returns>
        public static List<ObjectEvent> SplitRename(ObjectEvent evt)
        {
            List<ObjectEvent> list = new List<ObjectEvent>(2);
            ObjectEvent? source = evt == null ? null : RenameSource(evt);
            if (source == null) return list;
            list.Add(source);
            list.Add(RenameDestination(evt!));
            return list;
        }

        private static ObjectEvent? RenameSource(ObjectEvent evt)
        {
            if (evt.EventType != ObjectEventTypeEnum.Renamed || evt.PreviousKey == null) return null;
            return new ObjectEvent
            {
                EventType = ObjectEventTypeEnum.Deleted,
                Command = "rename_from",
                ContainerId = evt.ContainerId,
                ContainerName = evt.ContainerName,
                Key = evt.PreviousKey,
                ValueType = evt.ValueType,
                NodeId = evt.NodeId
            };
        }

        private static ObjectEvent RenameDestination(ObjectEvent evt)
        {
            return new ObjectEvent
            {
                EventType = ObjectEventTypeEnum.Written,
                Command = "rename_to",
                ContainerId = evt.ContainerId,
                ContainerName = evt.ContainerName,
                Key = evt.Key,
                ValueType = evt.ValueType,
                NodeId = evt.NodeId
            };
        }

        private static bool IsMoveSource(ObjectEvent evt)
        {
            return evt.EventType == ObjectEventTypeEnum.Deleted
                && (String.Equals(evt.Command, "rename_from", StringComparison.Ordinal) || String.Equals(evt.Command, "move_from", StringComparison.Ordinal));
        }

        private static bool IsMoveDestination(ObjectEvent evt, ObjectEvent source)
        {
            if (evt.EventType != ObjectEventTypeEnum.Written && evt.EventType != ObjectEventTypeEnum.Modified) return false;
            if (String.Equals(source.Command, "rename_from", StringComparison.Ordinal)) return String.Equals(evt.Command, "rename_to", StringComparison.Ordinal);
            return String.Equals(evt.Command, "move_to", StringComparison.Ordinal);
        }

        private async Task SafeNotifyAsync(ObjectEvent evt, NotifyPartEnum part, CancellationToken token)
        {
            try
            {
                await NotifyAsync(evt, part, token).ConfigureAwait(false);
                _Live?.Tick();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _Live?.Fail(ex.Message);
                _Logging?.Debug(_Header + "notification failed: " + ex.Message);
            }
        }

        private async Task NotifyAsync(ObjectEvent evt, NotifyPartEnum part, CancellationToken token)
        {
            KeyspaceEventClassEnum flags = _Settings.GetKeyspaceEventClasses();
            if (!KeyspaceEventFlags.IsActive(flags)) return;
            List<KeyValuePair<KeyspaceEventClassEnum, string>> names = Translate(evt);
            if (part != NotifyPartEnum.All)
            {
                List<KeyValuePair<KeyspaceEventClassEnum, string>> kept = new List<KeyValuePair<KeyspaceEventClassEnum, string>>(names.Count);
                foreach (KeyValuePair<KeyspaceEventClassEnum, string> n in names)
                {
                    bool isNew = n.Key == KeyspaceEventClassEnum.New;
                    if (isNew == (part == NotifyPartEnum.NewOnly)) kept.Add(n);
                }
                names = kept;
            }
            if (names.Count == 0) return;
            int? db = await DatabaseOfAsync(evt.ContainerId, token).ConfigureAwait(false);
            if (!db.HasValue) return;

            string dbText = db.Value.ToString(CultureInfo.InvariantCulture);
            byte[] key = RedisKeyCodec.Encode(evt.Key);
            foreach (KeyValuePair<KeyspaceEventClassEnum, string> name in names)
            {
                if ((flags & name.Key) == 0) continue;
                byte[] eventName = Encoding.ASCII.GetBytes(name.Value);
                if ((flags & KeyspaceEventClassEnum.Keyspace) != 0)
                {
                    byte[] channel = Concat("__keyspace@" + dbText + "__:", key);
                    if (_Broker.MayHaveReceivers(channel)) _Broker.PublishLocal(channel, eventName);
                    DataTypeTelemetry.RecordPubSubMessage("channel");
                }
                if ((flags & KeyspaceEventClassEnum.Keyevent) != 0)
                {
                    byte[] channel = Concat("__keyevent@" + dbText + "__:", eventName);
                    if (_Broker.MayHaveReceivers(channel)) _Broker.PublishLocal(channel, key);
                    DataTypeTelemetry.RecordPubSubMessage("channel");
                }
            }
        }

        private async Task<int?> DatabaseOfAsync(string containerId, CancellationToken token)
        {
            Mapping? cached;
            if (_Mappings.TryGetValue(containerId, out cached) && cached.ExpiresUtc > DateTime.UtcNow) return cached.Database;

            int? db = null;
            Container? container = await _Db.Containers.ReadByIdAsync(containerId, token).ConfigureAwait(false);
            if (container != null)
            {
                if (container.RespDatabaseIndex.HasValue)
                {
                    db = container.RespDatabaseIndex.Value;
                }
                else if (container.Name.StartsWith(_Settings.ContainerPrefix, StringComparison.Ordinal))
                {
                    int index;
                    string suffix = container.Name.Substring(_Settings.ContainerPrefix.Length);
                    if (Int32.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out index)
                        && index.ToString(CultureInfo.InvariantCulture) == suffix
                        && index < _Settings.DatabaseCount)
                    {
                        Container? claimed = await _Db.Containers.ReadByRespDatabaseIndexAsync(index, token).ConfigureAwait(false);
                        if (claimed == null || String.Equals(claimed.Id, container.Id, StringComparison.Ordinal)) db = index;
                    }
                }
            }
            _Mappings[containerId] = new Mapping(db, DateTime.UtcNow + MappingCacheDuration);
            return db;
        }

        private static KeyspaceEventClassEnum ClassOf(string command, ValueTypeEnum valueType)
        {
            if (_Generic.Contains(command)) return KeyspaceEventClassEnum.Generic;
            if (command == "expired") return KeyspaceEventClassEnum.Expired;
            if (command == "evicted") return KeyspaceEventClassEnum.Evicted;
            if (command == "new") return KeyspaceEventClassEnum.New;
            switch (valueType)
            {
                case ValueTypeEnum.String: return KeyspaceEventClassEnum.String;
                case ValueTypeEnum.List: return KeyspaceEventClassEnum.List;
                case ValueTypeEnum.Set: return KeyspaceEventClassEnum.Set;
                case ValueTypeEnum.Hash: return KeyspaceEventClassEnum.Hash;
                case ValueTypeEnum.SortedSet: return KeyspaceEventClassEnum.SortedSet;
                case ValueTypeEnum.Stream: return KeyspaceEventClassEnum.Stream;
                default: return KeyspaceEventClassEnum.Module;
            }
        }

        private static bool IsSketchOrVector(ValueTypeEnum valueType)
        {
            switch (valueType)
            {
                case ValueTypeEnum.BloomFilter:
                case ValueTypeEnum.CuckooFilter:
                case ValueTypeEnum.CountMinSketch:
                case ValueTypeEnum.TopK:
                case ValueTypeEnum.TDigest:
                case ValueTypeEnum.VectorSet:
                    return true;
                default:
                    return false;
            }
        }

        private static KeyValuePair<KeyspaceEventClassEnum, string> Pair(KeyspaceEventClassEnum cls, string name)
        {
            return new KeyValuePair<KeyspaceEventClassEnum, string>(cls, name);
        }

        private static byte[] Concat(string prefix, byte[] tail)
        {
            byte[] head = Encoding.ASCII.GetBytes(prefix);
            byte[] all = new byte[head.Length + tail.Length];
            Buffer.BlockCopy(head, 0, all, 0, head.Length);
            Buffer.BlockCopy(tail, 0, all, head.Length, tail.Length);
            return all;
        }

        #endregion

        #region Private-Classes

        private enum NotifyPartEnum
        {
            All,
            NewOnly,
            WithoutNew
        }

        private sealed class Mapping
        {
            internal Mapping(int? database, DateTime expiresUtc)
            {
                Database = database;
                ExpiresUtc = expiresUtc;
            }

            internal int? Database { get; }

            internal DateTime ExpiresUtc { get; }
        }

        #endregion
    }
}
