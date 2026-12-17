namespace PepperX.Server.Api.Resp
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Memory;
    using PepperX.Core.Resp;
    using PepperX.Core.Scripting;
    using PepperX.Core.Scripting.Host;
    using SyslogLogging;

    /// <summary>
    /// The commands and state of the server that scripts use: <c>PUBLISH</c>, <c>INFO</c>, and the others that no engine runs.
    /// </summary>
    internal sealed class RespScriptServer : IScriptServerCommands
    {
        #region Private-Members

        private const string _Header = "[Script] ";

        private readonly RespProtocolHandler _Handler;
        private readonly RespServerCommands _Server;
        private readonly RespPubSubCommands _PubSub;
        private readonly LoggingModule? _Logging;
        private readonly ScriptLogLimit _LogLimit = new ScriptLogLimit();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="handler">RESP handler.</param>
        /// <param name="server">Server commands.</param>
        /// <param name="pubSub">Pub/sub commands.</param>
        /// <param name="logging">Log, or null.</param>
        internal RespScriptServer(RespProtocolHandler handler, RespServerCommands server, RespPubSubCommands pubSub, LoggingModule? logging)
        {
            _Handler = handler ?? throw new ArgumentNullException(nameof(handler));
            _Server = server ?? throw new ArgumentNullException(nameof(server));
            _PubSub = pubSub ?? throw new ArgumentNullException(nameof(pubSub));
            _Logging = logging;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<CommandReply> ExecuteAsync(RespCommandSpec spec, IReadOnlyList<byte[]> args, IScriptSession session, CancellationToken token = default)
        {
            switch (spec.Name)
            {
                case "publish":
                    return await _PubSub.PublishFromScriptAsync(args, false, session, token).ConfigureAwait(false);
                case "spublish":
                    return await _PubSub.PublishFromScriptAsync(args, true, session, token).ConfigureAwait(false);
                case "info":
                case "lastsave":
                case "command":
                case "client|help":
                case "config|help":
                    return await _Server.ExecuteAsync(spec, args, State(session), token).ConfigureAwait(false);
                case "script|help":
                    return RespScriptCommands.Help();
                case "function|help":
                    return RespFunctionCommands.Help();
                default:
                    if (spec.Name.StartsWith("command|", StringComparison.Ordinal)) return await _Server.ExecuteAsync(spec, args, State(session), token).ConfigureAwait(false);
                    if (spec.Name.StartsWith("pubsub|", StringComparison.Ordinal)) return await _PubSub.ExecuteAsync(spec.Name, args, State(session), token).ConfigureAwait(false);
                    // A command that changes or reads the caller's connection has no meaning here.
                    return CommandReply.Error("ERR This Redis command is not allowed from script");
            }
        }

        /// <inheritdoc />
        public void Record(RespCommandSpec spec, IReadOnlyList<byte[]> args, CommandSourceEnum source, string containerId, TimeSpan? elapsed, CommandReply reply)
        {
            // INFO commandstats and errorstats count RESP only, so the commands of a script that came over HTTP stay out of them.
            if (source == CommandSourceEnum.Resp)
            {
                if (elapsed == null) _Handler.Statistics.RecordRejected(spec.Name);
                else _Handler.Statistics.RecordCall(spec.Name, (long)elapsed.Value.TotalMicroseconds, reply.IsError);
                if (reply.IsError) _Handler.Statistics.RecordError(reply.AsString() ?? String.Empty);
            }
            _Handler.RecordScriptCommand(spec, args, source, containerId);
        }

        /// <inheritdoc />
        public void Record(ScriptCommandTally tally)
        {
            ArgumentNullException.ThrowIfNull(tally);
            if (tally.Source == CommandSourceEnum.Resp) _Handler.Statistics.Record(tally);
            _Handler.RecordScriptCommands(tally);
        }

        /// <inheritdoc />
        public byte[]? SampleKey(RespCommandSpec spec, IReadOnlyList<byte[]> args)
        {
            return _Handler.SampleScriptKey(spec, args);
        }

        /// <inheritdoc />
        public void Log(int level, string sha, string message)
        {
            if (!_LogLimit.TryWrite(out long dropped)) return;
            if (dropped > 0) _Logging?.Warn(_Header + dropped + " messages of scripts were dropped; they may log " + ScriptLogLimit.PerSecond + " in a second");
            string line = _Header + sha + ": " + message;
            if (level >= 3) _Logging?.Warn(line);
            else if (level == 2) _Logging?.Info(line);
            else _Logging?.Debug(line);
        }

        #endregion

        #region Private-Methods

        private static RespConnectionState State(IScriptSession session)
        {
            return new RespConnectionState { Resp3 = session.Context.ReplyProtocol == ReplyProtocolEnum.Resp3 };
        }

        #endregion
    }
}
