namespace PepperX.Server.Api.Resp
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Services;

    /// <summary>
    /// A RESP connection's pub/sub side: its channel, pattern, and shard-channel subscriptions (in the order made,
    /// one entry each) and the delivery of <c>message</c>, <c>pmessage</c>, and <c>smessage</c> frames (RESP2
    /// arrays, RESP3 push frames) through the connection's queued output.
    /// </summary>
    internal sealed class RespSubscriber : IPubSubSubscriber
    {
        #region Internal-Members

        /// <inheritdoc />
        public long SubscriberId => _State.Id;

        /// <summary>
        /// Plain channel subscriptions.
        /// </summary>
        internal List<byte[]> Channels { get; } = new List<byte[]>();

        /// <summary>
        /// Pattern subscriptions.
        /// </summary>
        internal List<byte[]> Patterns { get; } = new List<byte[]>();

        /// <summary>
        /// Shard channel subscriptions.
        /// </summary>
        internal List<byte[]> Shards { get; } = new List<byte[]>();

        /// <summary>
        /// Channels plus patterns (the count in subscribe and unsubscribe replies).
        /// </summary>
        internal int ChannelAndPatternCount
        {
            get
            {
                lock (_Lock) return Channels.Count + Patterns.Count;
            }
        }

        /// <summary>
        /// Every subscription (RESP2 subscribed mode is on while this is above zero).
        /// </summary>
        internal int TotalCount
        {
            get
            {
                lock (_Lock) return Channels.Count + Patterns.Count + Shards.Count;
            }
        }

        #endregion

        #region Private-Members

        private static readonly byte[] _Message = new byte[] { (byte)'m', (byte)'e', (byte)'s', (byte)'s', (byte)'a', (byte)'g', (byte)'e' };
        private static readonly byte[] _PMessage = System.Text.Encoding.ASCII.GetBytes("pmessage");
        private static readonly byte[] _SMessage = System.Text.Encoding.ASCII.GetBytes("smessage");

        private readonly RespConnectionState _State;
        private readonly RespOutbound _Outbound;
        private readonly object _Lock = new object();
        private readonly HashSet<string>[] _Members = new HashSet<string>[] { new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal) };

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="state">Connection.</param>
        /// <param name="outbound">Connection output.</param>
        internal RespSubscriber(RespConnectionState state, RespOutbound outbound)
        {
            _State = state ?? throw new ArgumentNullException(nameof(state));
            _Outbound = outbound ?? throw new ArgumentNullException(nameof(outbound));
        }

        #endregion

        #region Internal-Methods

        /// <inheritdoc />
        public bool Deliver(PubSubMessage message)
        {
            CommandReply frame;
            switch (message.Kind)
            {
                case PubSubKindEnum.Pattern:
                    frame = CommandReply.PushOf(new CommandReply[] { CommandReply.Bulk(_PMessage), CommandReply.Bulk(message.Pattern!), CommandReply.Bulk(message.Channel), CommandReply.Bulk(message.Payload) });
                    break;
                case PubSubKindEnum.Shard:
                    frame = CommandReply.PushOf(new CommandReply[] { CommandReply.Bulk(_SMessage), CommandReply.Bulk(message.Channel), CommandReply.Bulk(message.Payload) });
                    break;
                default:
                    frame = CommandReply.PushOf(new CommandReply[] { CommandReply.Bulk(_Message), CommandReply.Bulk(message.Channel), CommandReply.Bulk(message.Payload) });
                    break;
            }
            byte[] bytes = RespReplyWriter.ToBytes(frame, _State.Resp3);
            lock (_Outbound.Sync)
            {
                return _Outbound.Enqueue(bytes);
            }
        }

        /// <summary>
        /// The subscription list for a namespace.
        /// </summary>
        /// <param name="kind">Namespace.</param>
        /// <returns>A copy of the list.</returns>
        internal List<byte[]> Snapshot(PubSubKindEnum kind)
        {
            lock (_Lock) return new List<byte[]>(List(kind));
        }

        /// <summary>
        /// Record a subscription.
        /// </summary>
        /// <param name="kind">Namespace.</param>
        /// <param name="name">Channel or pattern.</param>
        /// <returns>True when new.</returns>
        internal bool Add(PubSubKindEnum kind, byte[] name)
        {
            lock (_Lock)
            {
                if (!_Members[(int)kind].Add(System.Text.Encoding.Latin1.GetString(name))) return false;
                List(kind).Add(name);
                return true;
            }
        }

        /// <summary>
        /// Forget a subscription.
        /// </summary>
        /// <param name="kind">Namespace.</param>
        /// <param name="name">Channel or pattern.</param>
        /// <returns>True when it existed.</returns>
        internal bool Remove(PubSubKindEnum kind, byte[] name)
        {
            lock (_Lock)
            {
                if (!_Members[(int)kind].Remove(System.Text.Encoding.Latin1.GetString(name))) return false;
                List<byte[]> list = List(kind);
                int index = IndexOf(list, name);
                if (index >= 0) list.RemoveAt(index);
                return true;
            }
        }

        #endregion

        #region Private-Methods

        private List<byte[]> List(PubSubKindEnum kind)
        {
            switch (kind)
            {
                case PubSubKindEnum.Pattern: return Patterns;
                case PubSubKindEnum.Shard: return Shards;
                default: return Channels;
            }
        }

        private static int IndexOf(List<byte[]> list, byte[] name)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].AsSpan().SequenceEqual(name)) return i;
            }
            return -1;
        }

        #endregion
    }
}
