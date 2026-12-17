namespace PepperX.Warden.Server.DataPlane.Resp
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;

    /// <summary>
    /// The subscriptions of one RESP connection as the node confirmed them, and the subscribe or unsubscribe command it is
    /// confirming now. Names are compared byte by byte, as the node does, because they need not be valid UTF-8. Not
    /// thread-safe: the owner locks.
    /// </summary>
    public sealed class RespSubscriptions
    {
        /// <summary>
        /// All subscriptions. In RESP2, a connection that has any is in subscribed mode.
        /// </summary>
        public int Total
        {
            get
            {
                return _Names[0].Count + _Names[1].Count + _Names[_Shards].Count;
            }
        }

        /// <summary>
        /// What the command now being confirmed names: 0 for channels, 1 for patterns, 2 for shard channels.
        /// </summary>
        public int Kind { get; private set; } = 0;

        private const int _Shards = 2;
        private const string _LimitError = "ERR the connection already has ";

        private static readonly string[] _SubscribeVerbs = new string[] { "subscribe", "psubscribe", "ssubscribe" };
        private static readonly string[] _UnsubscribeVerbs = new string[] { "unsubscribe", "punsubscribe", "sunsubscribe" };

        // Latin-1 keeps every byte, so equal strings mean equal names.
        private readonly HashSet<string>[] _Names = new HashSet<string>[] { new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal) };
        private readonly List<string> _Expected = new List<string>();
        private bool _Subscribe = false;
        private int _Next = 0;

        /// <summary>
        /// The number of subscriptions of one kind.
        /// </summary>
        /// <param name="kind">0 for channels, 1 for patterns, 2 for shard channels.</param>
        /// <returns>Count.</returns>
        public int CountOf(int kind)
        {
            return _Names[kind].Count;
        }

        /// <summary>
        /// Begin to follow the confirmations of a command.
        /// </summary>
        /// <param name="kind">0 for channels, 1 for patterns, 2 for shard channels.</param>
        /// <param name="subscribe">True to subscribe, false to unsubscribe.</param>
        /// <param name="names">Names as the client sent them. Empty to unsubscribe from all of this kind.</param>
        /// <returns>How many confirmations the node sends.</returns>
        public int Expect(int kind, bool subscribe, IReadOnlyList<byte[]> names)
        {
            ArgumentNullException.ThrowIfNull(names);
            Kind = kind;
            _Subscribe = subscribe;
            _Next = 0;
            _Expected.Clear();
            foreach (byte[] name in names) _Expected.Add(Encoding.Latin1.GetString(name));
            return _Expected.Count > 0 ? _Expected.Count : Math.Max(1, _Names[kind].Count);
        }

        /// <summary>
        /// Take the next confirmation.
        /// </summary>
        /// <param name="reply">The node's reply.</param>
        /// <param name="name">The name in it without the tenant's prefix, or null when it has none.</param>
        /// <returns>False when it is not the confirmation that had to come, so that the state of the node is in doubt.</returns>
        public bool Confirm(CommandReply reply, byte[]? name)
        {
            ArgumentNullException.ThrowIfNull(reply);

            // The node refuses a name over its limit on subscriptions and goes on with the next one.
            if (reply.IsError)
            {
                _Next++;
                return _Subscribe && reply.Bytes != null && RespAscii.StartsWith(reply.Bytes, _LimitError);
            }

            IReadOnlyList<CommandReply>? items = reply.Items;
            if (items == null || items.Count != 3 || items[0].Bytes == null || items[2].Kind != CommandReplyKindEnum.Integer) return false;
            if (!RespAscii.Is(items[0].Bytes!, _Subscribe ? _SubscribeVerbs[Kind] : _UnsubscribeVerbs[Kind])) return false;

            HashSet<string> set = _Names[Kind];
            string? text = name == null ? null : Encoding.Latin1.GetString(name);
            if (_Expected.Count > 0)
            {
                if (_Next >= _Expected.Count || !String.Equals(text, _Expected[_Next], StringComparison.Ordinal)) return false;
                _Next++;
                if (_Subscribe) set.Add(text!);
                else set.Remove(text!);
            }
            else if (text == null)
            {
                if (!items[1].IsNull || set.Count > 0) return false;
            }
            else if (!set.Remove(text))
            {
                return false;
            }

            return items[2].Integer == (Kind == _Shards ? set.Count : _Names[0].Count + _Names[1].Count);
        }

        /// <summary>
        /// Forget everything: the node connection is gone.
        /// </summary>
        public void Clear()
        {
            foreach (HashSet<string> set in _Names) set.Clear();
            _Expected.Clear();
            _Next = 0;
        }
    }
}
