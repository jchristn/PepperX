namespace Test.Shared.Scripting
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Scripting;
    using PepperX.Core.Resp;
    using PepperX.Core.Scripting.Host;

    /// <summary>
    /// A server for scripts that has no clients and no channels. It keeps what scripts log.
    /// </summary>
    internal sealed class TestScriptServer : IScriptServerCommands
    {
        #region Internal-Members

        /// <summary>What <c>INFO</c> does in place of replying, or null.</summary>
        internal Func<CancellationToken, Task>? OnInfo { get; set; } = null;

        /// <summary>Messages of <c>redis.log</c>: level, a space, and the text.</summary>
        internal List<string> Messages { get; } = new List<string>();

        /// <summary>Calls that were counted together.</summary>
        internal List<ScriptCommandTally> Tallies { get; } = new List<ScriptCommandTally>();

        /// <summary>Whether every call's key is wanted as a sample.</summary>
        internal bool SamplesKeys { get; set; } = false;

        /// <summary>Called for every command that a script calls, also for refused ones.</summary>
        internal Action<RespCommandSpec, IReadOnlyList<byte[]>>? OnRecord { get; set; } = null;

        #endregion

        #region Private-Members

        private readonly Dictionary<RespCommandSpec, List<IReadOnlyList<byte[]>>> _Asked = new Dictionary<RespCommandSpec, List<IReadOnlyList<byte[]>>>();

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public async Task<CommandReply> ExecuteAsync(RespCommandSpec spec, IReadOnlyList<byte[]> args, IScriptSession session, CancellationToken token = default)
        {
            switch (spec.Name)
            {
                case "publish":
                case "spublish":
                case "pubsub|numpat":
                    return CommandReply.Zero;
                case "pubsub|channels":
                    return CommandReply.EmptyArray;
                case "pubsub|numsub":
                    return CommandReply.Arr(CommandReply.Bulk(args[2]), CommandReply.Zero);
                case "info":
                    if (OnInfo != null) await OnInfo(token).ConfigureAwait(false);
                    return CommandReply.Verbatim("txt", "# Server\r\n");
                case "command|count":
                    return CommandReply.Int(400);
                case "command|getkeys":
                    return CommandReply.Arr(CommandReply.Bulk(args[3]));
                case "lastsave":
                    return CommandReply.One;
                default:
                    throw new NotSupportedException(spec.Name);
            }
        }

        /// <inheritdoc/>
        public void Record(RespCommandSpec spec, IReadOnlyList<byte[]> args, CommandSourceEnum source, string containerId, TimeSpan? elapsed, CommandReply reply)
        {
            OnRecord?.Invoke(spec, args);
        }

        /// <inheritdoc/>
        public void Record(ScriptCommandTally tally)
        {
            Tallies.Add(tally);
            if (OnRecord == null) return;
            // Asked about each call, also in a run that did not count. Those of the last run come last.
            List<IReadOnlyList<byte[]>> asked = _Asked.TryGetValue(tally.Spec, out List<IReadOnlyList<byte[]>>? calls) ? calls : new List<IReadOnlyList<byte[]>>();
            _Asked.Remove(tally.Spec);
            for (int i = (int)Math.Max(0, asked.Count - tally.Calls - tally.Rejected); i < asked.Count; i++) OnRecord(tally.Spec, asked[i]);
        }

        /// <inheritdoc/>
        public byte[]? SampleKey(RespCommandSpec spec, IReadOnlyList<byte[]> args)
        {
            if (OnRecord != null)
            {
                if (!_Asked.TryGetValue(spec, out List<IReadOnlyList<byte[]>>? calls)) _Asked[spec] = calls = new List<IReadOnlyList<byte[]>>();
                calls.Add(args);
            }
            return SamplesKeys && spec.KeySpecs.Count > 0 && args.Count > 1 ? args[1] : null;
        }

        /// <inheritdoc/>
        public void Log(int level, string sha, string message)
        {
            Messages.Add(level + " " + message);
        }

        #endregion
    }
}
