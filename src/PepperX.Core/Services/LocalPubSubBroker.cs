namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Telemetry;

    /// <summary>
    /// The in-process pub/sub broker (Memory mode, and the node-local half of <see cref="PostgresqlPubSubBroker"/>).
    /// Channels are matched by their exact bytes; patterns use Redis glob rules. A publish delivers to channel
    /// subscribers first, then to pattern subscribers, each in subscription order. Publishing never blocks: each
    /// subscriber buffers its own output. Thread-safe.
    /// </summary>
    public class LocalPubSubBroker : IPubSubBroker
    {
        #region Public-Members

        /// <inheritdoc />
        public virtual bool ClusterWide
        {
            get
            {
                return false;
            }
        }

        /// <inheritdoc />
        public virtual int? MaxMessageBytes
        {
            get
            {
                return null;
            }
        }

        #endregion

        #region Private-Members

        private readonly ConcurrentDictionary<string, Entry> _Channels = new ConcurrentDictionary<string, Entry>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, Entry> _Shards = new ConcurrentDictionary<string, Entry>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, Entry> _Patterns = new ConcurrentDictionary<string, Entry>(StringComparer.Ordinal);
        private readonly object _Lock = new object();
        private Entry[] _PatternList = Array.Empty<Entry>();
        private bool _Disposed;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public LocalPubSubBroker()
        {
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public virtual Task StartAsync(CancellationToken token = default)
        {
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public bool Subscribe(IPubSubSubscriber subscriber, PubSubKindEnum kind, byte[] name)
        {
            if (subscriber == null) throw new ArgumentNullException(nameof(subscriber));
            if (name == null) throw new ArgumentNullException(nameof(name));
            ConcurrentDictionary<string, Entry> map = Map(kind);
            string key = Key(name);
            lock (_Lock)
            {
                Entry? entry;
                if (!map.TryGetValue(key, out entry))
                {
                    entry = new Entry((byte[])name.Clone());
                    map[key] = entry;
                    if (kind == PubSubKindEnum.Pattern) RebuildPatternList();
                }
                foreach (IPubSubSubscriber s in entry.Subscribers)
                {
                    if (ReferenceEquals(s, subscriber)) return false;
                }
                IPubSubSubscriber[] grown = new IPubSubSubscriber[entry.Subscribers.Length + 1];
                Array.Copy(entry.Subscribers, grown, entry.Subscribers.Length);
                grown[grown.Length - 1] = subscriber;
                entry.Subscribers = grown;
            }
            return true;
        }

        /// <inheritdoc />
        public bool Unsubscribe(IPubSubSubscriber subscriber, PubSubKindEnum kind, byte[] name)
        {
            if (subscriber == null) throw new ArgumentNullException(nameof(subscriber));
            if (name == null) throw new ArgumentNullException(nameof(name));
            ConcurrentDictionary<string, Entry> map = Map(kind);
            string key = Key(name);
            lock (_Lock)
            {
                Entry? entry;
                if (!map.TryGetValue(key, out entry)) return false;
                int index = -1;
                for (int i = 0; i < entry.Subscribers.Length; i++)
                {
                    if (ReferenceEquals(entry.Subscribers[i], subscriber))
                    {
                        index = i;
                        break;
                    }
                }
                if (index < 0) return false;
                if (entry.Subscribers.Length == 1)
                {
                    map.TryRemove(key, out _);
                    entry.Subscribers = Array.Empty<IPubSubSubscriber>();
                    if (kind == PubSubKindEnum.Pattern) RebuildPatternList();
                    return true;
                }
                IPubSubSubscriber[] shrunk = new IPubSubSubscriber[entry.Subscribers.Length - 1];
                Array.Copy(entry.Subscribers, 0, shrunk, 0, index);
                Array.Copy(entry.Subscribers, index + 1, shrunk, index, entry.Subscribers.Length - index - 1);
                entry.Subscribers = shrunk;
            }
            return true;
        }

        /// <inheritdoc />
        public virtual Task<long> PublishAsync(byte[] channel, byte[] message, bool shard, CancellationToken token = default)
        {
            if (channel == null) throw new ArgumentNullException(nameof(channel));
            if (message == null) throw new ArgumentNullException(nameof(message));
            return Task.FromResult(Deliver(channel, message, shard));
        }

        /// <inheritdoc />
        public long PublishLocal(byte[] channel, byte[] message)
        {
            if (channel == null) throw new ArgumentNullException(nameof(channel));
            if (message == null) throw new ArgumentNullException(nameof(message));
            return Deliver(channel, message, false);
        }

        /// <inheritdoc />
        public long ReceiverCount(byte[] channel, bool shard)
        {
            ArgumentNullException.ThrowIfNull(channel);
            long count = SubscriberCount(channel, shard);
            if (shard) return count;
            foreach (Entry pattern in Volatile.Read(ref _PatternList))
            {
                if (GlobPattern.IsMatch(pattern.Name, channel)) count += pattern.Subscribers.Length;
            }
            return count;
        }

        /// <inheritdoc />
        public bool MayHaveReceivers(byte[] channel)
        {
            if (Volatile.Read(ref _PatternList).Length > 0) return true;
            return !_Channels.IsEmpty && _Channels.ContainsKey(Key(channel));
        }

        /// <inheritdoc />
        public List<byte[]> Channels(byte[]? pattern, bool shard)
        {
            List<byte[]> list = new List<byte[]>();
            foreach (Entry entry in (shard ? _Shards : _Channels).Values)
            {
                if (entry.Subscribers.Length == 0) continue;
                if (pattern != null && !GlobPattern.IsMatch(pattern, entry.Name)) continue;
                list.Add(entry.Name);
            }
            return list;
        }

        /// <inheritdoc />
        public long SubscriberCount(byte[] channel, bool shard)
        {
            Entry? entry;
            if ((shard ? _Shards : _Channels).TryGetValue(Key(channel), out entry)) return entry.Subscribers.Length;
            return 0;
        }

        /// <inheritdoc />
        public long PatternCount()
        {
            return _Patterns.Count;
        }

        /// <inheritdoc />
        public long ChannelCount(bool shard)
        {
            return (shard ? _Shards : _Channels).Count;
        }

        /// <summary>
        /// Stop any listener.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            Dispose(true);
        }

        #endregion

        #region Protected-Methods

        /// <summary>
        /// Deliver a message to this node's subscribers.
        /// </summary>
        /// <param name="channel">Channel.</param>
        /// <param name="message">Payload.</param>
        /// <param name="shard">Shard namespace.</param>
        /// <returns>Receivers.</returns>
        protected long Deliver(byte[] channel, byte[] message, bool shard)
        {
            long receivers = 0;
            Entry? entry;
            if ((shard ? _Shards : _Channels).TryGetValue(Key(channel), out entry))
            {
                IPubSubSubscriber[] subscribers = entry.Subscribers;
                if (subscribers.Length > 0)
                {
                    PubSubMessage msg = new PubSubMessage(shard ? PubSubKindEnum.Shard : PubSubKindEnum.Channel, null, channel, message);
                    foreach (IPubSubSubscriber s in subscribers)
                    {
                        s.Deliver(msg);
                        receivers++;
                    }
                }
            }

            if (!shard)
            {
                Entry[] patterns = Volatile.Read(ref _PatternList);
                foreach (Entry pattern in patterns)
                {
                    IPubSubSubscriber[] subscribers = pattern.Subscribers;
                    if (subscribers.Length == 0 || !GlobPattern.IsMatch(pattern.Name, channel)) continue;
                    PubSubMessage msg = new PubSubMessage(PubSubKindEnum.Pattern, pattern.Name, channel, message);
                    foreach (IPubSubSubscriber s in subscribers)
                    {
                        s.Deliver(msg);
                        receivers++;
                    }
                }
            }

            if (receivers > 0) PepperXTelemetry.PubSubDelivered(receivers);
            return receivers;
        }

        /// <summary>
        /// Release resources.
        /// </summary>
        /// <param name="disposing">Disposing.</param>
        protected virtual void Dispose(bool disposing)
        {
        }

        #endregion

        #region Private-Methods

        private ConcurrentDictionary<string, Entry> Map(PubSubKindEnum kind)
        {
            switch (kind)
            {
                case PubSubKindEnum.Pattern: return _Patterns;
                case PubSubKindEnum.Shard: return _Shards;
                default: return _Channels;
            }
        }

        private void RebuildPatternList()
        {
            List<Entry> list = new List<Entry>(_Patterns.Values);
            list.Sort((Entry a, Entry b) => a.Sequence.CompareTo(b.Sequence));
            Volatile.Write(ref _PatternList, list.ToArray());
        }

        private static string Key(byte[] name)
        {
            return Encoding.Latin1.GetString(name);
        }

        #endregion

        #region Private-Classes

        private sealed class Entry
        {
            private static long _NextSequence = 0;

            internal Entry(byte[] name)
            {
                Name = name;
                Sequence = Interlocked.Increment(ref _NextSequence);
            }

            internal byte[] Name { get; }

            internal long Sequence { get; }

            internal IPubSubSubscriber[] Subscribers
            {
                get
                {
                    return Volatile.Read(ref _Subscribers);
                }
                set
                {
                    Volatile.Write(ref _Subscribers, value);
                }
            }

            private IPubSubSubscriber[] _Subscribers = Array.Empty<IPubSubSubscriber>();
        }

        #endregion
    }
}
