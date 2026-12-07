namespace Test.Shared.Suites.Parsing
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// A RESP2 and a RESP3 connection to the reference Redis, both on database 15, with a unique key prefix whose
    /// keys are deleted when the case ends. Never flushes anything.
    /// </summary>
    internal sealed class RedisPair : IDisposable
    {
        /// <summary>RESP2 connection.</summary>
        internal RawResp Resp2 { get; }

        /// <summary>RESP3 connection.</summary>
        internal RawResp Resp3 { get; }

        /// <summary>Unique key prefix for this case.</summary>
        internal string Prefix { get; }

        private readonly List<string> _Keys = new List<string>();

        private RedisPair(RawResp resp2, RawResp resp3)
        {
            Resp2 = resp2;
            Resp3 = resp3;
            Prefix = "tprs:" + Guid.NewGuid().ToString("N").Substring(0, 10) + ":";
        }

        internal static async Task<RedisPair> OpenAsync()
        {
            RawResp r2 = await RawResp.ConnectAsync(RedisReference.Endpoint, CancellationToken.None).ConfigureAwait(false);
            await r2.CommandAsync("SELECT", "15").ConfigureAwait(false);
            RawResp r3 = await RawResp.ConnectAsync(RedisReference.Endpoint, CancellationToken.None).ConfigureAwait(false);
            await r3.CommandAsync("HELLO", "3").ConfigureAwait(false);
            await r3.CommandAsync("SELECT", "15").ConfigureAwait(false);
            return new RedisPair(r2, r3);
        }

        /// <summary>
        /// A key under this case's prefix, deleted at the end.
        /// </summary>
        internal string Key(string name)
        {
            string k = Prefix + name;
            if (!_Keys.Contains(k)) _Keys.Add(k);
            return k;
        }

        /// <summary>
        /// Run a command on the RESP2 connection and return the raw reply.
        /// </summary>
        internal Task<string> Run(params string[] args)
        {
            return Resp2.CommandAsync(args);
        }

        /// <summary>
        /// Run a command on the connection for a protocol and return the raw reply.
        /// </summary>
        internal Task<string> Run(ReplyProtocolEnum protocol, params string[] args)
        {
            return (protocol == ReplyProtocolEnum.Resp3 ? Resp3 : Resp2).CommandAsync(args);
        }

        /// <summary>
        /// Assert that Redis and the parser refuse a command with the same text. Keys in the arguments should be
        /// made with <see cref="Key"/> (or not exist) so the state Redis sees is known.
        /// </summary>
        internal async Task SameError(params string[] args)
        {
            string redis = await Resp2.CommandAsync(args).ConfigureAwait(false);
            string? mine = ParserKit.ErrorOf(args);
            string label = String.Join(" ", args);
            Check.True(redis.StartsWith("-", StringComparison.Ordinal), "Redis accepted '" + label + "': " + CommandReplyWire.Escape(redis) + (mine != null ? " (parser: " + mine + ")" : ""));
            string redisText = redis.Substring(1).TrimEnd('\r', '\n');
            Check.Equal(redisText, mine, "error for '" + label + "'");
        }

        /// <summary>
        /// Assert that Redis does not refuse a command at parse level and the parser accepts it too. Returns Redis's
        /// raw reply.
        /// </summary>
        internal async Task<string> SameAccept(params string[] args)
        {
            string redis = await Resp2.CommandAsync(args).ConfigureAwait(false);
            string? mine = ParserKit.ErrorOf(args);
            string label = String.Join(" ", args);
            Check.True(mine == null, "parser refused '" + label + "': " + mine + " (Redis: " + CommandReplyWire.Escape(redis) + ")");
            return redis;
        }

        /// <summary>
        /// Assert that a mapped reply equals what Redis sends for a command, in one protocol.
        /// </summary>
        internal async Task SameReply(ReplyProtocolEnum protocol, CommandReply mine, params string[] args)
        {
            string redis = await Run(protocol, args).ConfigureAwait(false);
            string wire = CommandReplyWire.Render(mine, protocol);
            Check.Equal(CommandReplyWire.Escape(redis), CommandReplyWire.Escape(wire), protocol + " reply for '" + String.Join(" ", args) + "'");
        }

        internal async Task CleanupAsync()
        {
            if (_Keys.Count == 0) return;
            List<string> del = new List<string> { "DEL" };
            del.AddRange(_Keys);
            await Resp2.CommandAsync(del.ToArray()).ConfigureAwait(false);
        }

        public void Dispose()
        {
            Resp2.Dispose();
            Resp3.Dispose();
        }
    }
}
