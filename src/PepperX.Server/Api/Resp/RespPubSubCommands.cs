namespace PepperX.Server.Api.Resp
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Scripting;
    using PepperX.Core.Services;
    using PepperX.Core.Telemetry;

    /// <summary>
    /// The RESP pub/sub family (D18): <c>SUBSCRIBE</c>, <c>PSUBSCRIBE</c>, <c>SSUBSCRIBE</c> and their
    /// unsubscribes, <c>PUBLISH</c>, <c>SPUBLISH</c>, and <c>PUBSUB</c>, over the node's <see cref="IPubSubBroker"/>.
    /// Subscribe and unsubscribe answer with one frame per channel (RESP2 arrays, RESP3 push frames), each counting
    /// the connection's subscriptions as Redis does: channels plus patterns, or shard channels alone.
    /// </summary>
    internal sealed class RespPubSubCommands
    {
        #region Internal-Members

        /// <summary>
        /// Commands RESP2 allows while the connection has subscriptions.
        /// </summary>
        internal static readonly HashSet<string> AllowedWhileSubscribed = new HashSet<string>(StringComparer.Ordinal)
        {
            "subscribe", "psubscribe", "ssubscribe", "unsubscribe", "punsubscribe", "sunsubscribe", "ping", "quit", "reset"
        };

        #endregion

        #region Private-Members

        private readonly RespProtocolHandler _Handler;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="handler">The RESP handler.</param>
        internal RespPubSubCommands(RespProtocolHandler handler)
        {
            _Handler = handler ?? throw new ArgumentNullException(nameof(handler));
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The error RESP2 gives a command outside the subscribe set while subscribed.
        /// </summary>
        /// <param name="name">Command name (lower case, <c>|</c> for subcommands).</param>
        /// <returns>Error text.</returns>
        internal static string NotAllowedWhileSubscribed(string name)
        {
            return "ERR Can't execute '" + name + "': only (P|S)SUBSCRIBE / (P|S)UNSUBSCRIBE / PING / QUIT / RESET are allowed in this context";
        }

        /// <summary>
        /// Run a pub/sub command.
        /// </summary>
        /// <param name="name">Command or subcommand name.</param>
        /// <param name="args">Arguments.</param>
        /// <param name="state">Connection.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Reply, or <see cref="RespProtocolHandler.NoReply"/> when frames were emitted.</returns>
        internal async Task<CommandReply> ExecuteAsync(string name, IReadOnlyList<byte[]> args, RespConnectionState state, CancellationToken token)
        {
            switch (name)
            {
                case "subscribe": return Subscribe(PubSubKindEnum.Channel, "subscribe", args, state);
                case "psubscribe": return Subscribe(PubSubKindEnum.Pattern, "psubscribe", args, state);
                case "ssubscribe": return Subscribe(PubSubKindEnum.Shard, "ssubscribe", args, state);
                case "unsubscribe": return Unsubscribe(PubSubKindEnum.Channel, "unsubscribe", args, state);
                case "punsubscribe": return Unsubscribe(PubSubKindEnum.Pattern, "punsubscribe", args, state);
                case "sunsubscribe": return Unsubscribe(PubSubKindEnum.Shard, "sunsubscribe", args, state);
                case "publish": return await PublishAsync(args, false, token).ConfigureAwait(false);
                case "spublish": return await PublishAsync(args, true, token).ConfigureAwait(false);
                case "pubsub|channels": return Channels(args, false);
                case "pubsub|shardchannels": return Channels(args, true);
                case "pubsub|numsub": return NumSub(args, false);
                case "pubsub|shardnumsub": return NumSub(args, true);
                case "pubsub|numpat": return CommandReply.Int(_Handler.Broker.PatternCount());
                case "pubsub|help": return Help();
                default: return CommandReply.Error("ERR unknown command '" + name + "'");
            }
        }

        /// <summary>
        /// <c>PUBLISH</c> or <c>SPUBLISH</c> in a script. The message leaves when the script's writes are final, so a script that
        /// is undone or runs again publishes nothing twice. Receivers are counted now.
        /// </summary>
        /// <param name="args">Command, channel, and message.</param>
        /// <param name="shard">Whether it is <c>SPUBLISH</c>.</param>
        /// <param name="session">The running script.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The number of receivers on this node.</returns>
        internal async Task<CommandReply> PublishFromScriptAsync(IReadOnlyList<byte[]> args, bool shard, IScriptSession session, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(session);
            byte[]? prefix = session.Context.Scripts?.Context?.ChannelPrefix;
            if (prefix != null && prefix.Length > 0)
            {
                byte[] channel = new byte[prefix.Length + args[1].Length];
                prefix.CopyTo(channel, 0);
                args[1].CopyTo(channel, prefix.Length);
                args = new byte[][] { args[0], channel, args[2] };
            }
            if (_Handler.Broker.MaxMessageBytes.HasValue && args[2].Length > _Handler.Broker.MaxMessageBytes.Value) return await PublishAsync(args, shard, token).ConfigureAwait(false);
            long receivers = _Handler.Broker.ReceiverCount(args[1], shard);
            await session.AfterCommitAsync(() => PublishAsync(args, shard, CancellationToken.None), token).ConfigureAwait(false);
            return CommandReply.Int(receivers);
        }

        /// <summary>
        /// Drop every subscription without replies (<c>RESET</c>, disconnect).
        /// </summary>
        /// <param name="state">Connection.</param>
        internal void UnsubscribeAll(RespConnectionState state)
        {
            RespSubscriber? subscriber = state.Subscriber;
            if (subscriber == null) return;
            foreach (PubSubKindEnum kind in new PubSubKindEnum[] { PubSubKindEnum.Channel, PubSubKindEnum.Pattern, PubSubKindEnum.Shard })
            {
                long removed = 0;
                foreach (byte[] name in subscriber.Snapshot(kind))
                {
                    _Handler.Broker.Unsubscribe(subscriber, kind, name);
                    subscriber.Remove(kind, name);
                    removed++;
                }
                DataTypeTelemetry.PubSubSubscribersChanged(KindTag(kind), -removed);
            }
        }

        #endregion

        #region Private-Methods

        private static string KindTag(PubSubKindEnum kind)
        {
            switch (kind)
            {
                case PubSubKindEnum.Pattern:
                    return "pattern";
                case PubSubKindEnum.Shard:
                    return "shard";
                default:
                    return "channel";
            }
        }

        private CommandReply Subscribe(PubSubKindEnum kind, string verb, IReadOnlyList<byte[]> args, RespConnectionState state)
        {
            RespSubscriber subscriber = _Handler.SubscriberFor(state);
            RespOutbound outbound = state.Outbound!;
            byte[] verbBytes = Encoding.ASCII.GetBytes(verb);
            int limit = _Handler.Settings.Resp.MaxSubscriptionsPerConnection;
            long added = 0;
            for (int i = 1; i < args.Count; i++)
            {
                byte[] name = args[i];
                lock (outbound.Sync)
                {
                    // Queue output first, so no message can overtake the confirmation.
                    outbound.EnableQueue();
                    if (subscriber.TotalCount >= limit && !Has(subscriber, kind, name))
                    {
                        Emit(state, CommandReply.Error("ERR the connection already has " + limit + " subscriptions; the limit is Resp.MaxSubscriptionsPerConnection"));
                        continue;
                    }
                    if (subscriber.Add(kind, name))
                    {
                        _Handler.Broker.Subscribe(subscriber, kind, name);
                        added++;
                    }
                    long count = kind == PubSubKindEnum.Shard ? subscriber.Shards.Count : subscriber.ChannelAndPatternCount;
                    Emit(state, Frame(verbBytes, CommandReply.Bulk(name), count));
                }
            }
            DataTypeTelemetry.PubSubSubscribersChanged(KindTag(kind), added);
            return RespProtocolHandler.NoReply;
        }

        private CommandReply Unsubscribe(PubSubKindEnum kind, string verb, IReadOnlyList<byte[]> args, RespConnectionState state)
        {
            RespSubscriber? subscriber = state.Subscriber;
            byte[] verbBytes = Encoding.ASCII.GetBytes(verb);
            List<byte[]> names = new List<byte[]>();
            if (args.Count > 1)
            {
                for (int i = 1; i < args.Count; i++) names.Add(args[i]);
            }
            else if (subscriber != null)
            {
                names.AddRange(subscriber.Snapshot(kind));
            }

            if (names.Count == 0)
            {
                long none = subscriber == null ? 0 : (kind == PubSubKindEnum.Shard ? subscriber.Shards.Count : subscriber.ChannelAndPatternCount);
                EmitLocked(state, Frame(verbBytes, CommandReply.Nil, none));
                return RespProtocolHandler.NoReply;
            }

            long removed = 0;
            foreach (byte[] name in names)
            {
                if (subscriber != null && subscriber.Remove(kind, name))
                {
                    _Handler.Broker.Unsubscribe(subscriber, kind, name);
                    removed++;
                }
                long count = subscriber == null ? 0 : (kind == PubSubKindEnum.Shard ? subscriber.Shards.Count : subscriber.ChannelAndPatternCount);
                EmitLocked(state, Frame(verbBytes, CommandReply.Bulk(name), count));
            }
            DataTypeTelemetry.PubSubSubscribersChanged(KindTag(kind), -removed);
            return RespProtocolHandler.NoReply;
        }

        private async Task<CommandReply> PublishAsync(IReadOnlyList<byte[]> args, bool shard, CancellationToken token)
        {
            DataTypeTelemetry.RecordPubSubMessage(shard ? "shard" : "channel");
            long receivers = await _Handler.Broker.PublishAsync(args[1], args[2], shard, token).ConfigureAwait(false);
            return CommandReply.Int(receivers);
        }

        private CommandReply Channels(IReadOnlyList<byte[]> args, bool shard)
        {
            byte[]? pattern = args.Count > 2 ? args[2] : null;
            List<CommandReply> items = new List<CommandReply>();
            foreach (byte[] channel in _Handler.Broker.Channels(pattern, shard)) items.Add(CommandReply.Bulk(channel));
            return CommandReply.Arr(items);
        }

        private CommandReply NumSub(IReadOnlyList<byte[]> args, bool shard)
        {
            List<CommandReply> items = new List<CommandReply>();
            for (int i = 2; i < args.Count; i++)
            {
                items.Add(CommandReply.Bulk(args[i]));
                items.Add(CommandReply.Int(_Handler.Broker.SubscriberCount(args[i], shard)));
            }
            return CommandReply.Arr(items);
        }

        private static CommandReply Help()
        {
            return DataTypeCommandParser.HelpReply("PUBSUB", new string[]
            {
                "CHANNELS [<pattern>]",
                "    Return the currently active channels matching a <pattern> (default: '*').",
                "NUMPAT",
                "    Return number of subscriptions to patterns.",
                "NUMSUB [<channel> ...]",
                "    Return the number of subscribers for the specified channels, excluding",
                "    pattern subscriptions(default: no channels).",
                "SHARDCHANNELS [<pattern>]",
                "    Return the currently active shard level channels matching a <pattern> (default: '*').",
                "SHARDNUMSUB [<shardchannel> ...]",
                "    Return the number of subscribers for the specified shard level channel(s)"
            });
        }

        private static bool Has(RespSubscriber subscriber, PubSubKindEnum kind, byte[] name)
        {
            foreach (byte[] existing in subscriber.Snapshot(kind))
            {
                if (existing.AsSpan().SequenceEqual(name)) return true;
            }
            return false;
        }

        private static CommandReply Frame(byte[] verb, CommandReply name, long count)
        {
            return CommandReply.PushOf(new CommandReply[] { CommandReply.Bulk(verb), name, CommandReply.Int(count) });
        }

        private void EmitLocked(RespConnectionState state, CommandReply frame)
        {
            RespOutbound outbound = state.Outbound!;
            lock (outbound.Sync) Emit(state, frame);
        }

        private static void Emit(RespConnectionState state, CommandReply frame)
        {
            if (state.ExecFrames != null)
            {
                state.ExecFrames.Add(frame);
                return;
            }
            RespOutbound outbound = state.Outbound!;
            byte[] bytes = RespReplyWriter.ToBytes(frame, state.Resp3);
            if (outbound.IsQueued) outbound.Enqueue(bytes);
            else outbound.Write(bytes);
        }

        #endregion
    }
}
