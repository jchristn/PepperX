namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Resp;
    using PepperX.Core.Scripting.Lua.Runtime;

    /// <summary>
    /// One running script: the database it has selected, what it has done so far, and the checks for each command it calls.
    /// </summary>
    internal sealed class ScriptRun
    {
        #region Internal-Members

        /// <summary>The script.</summary>
        internal ScriptDefinition Script => _Request.Script;

        /// <summary>Whether the script chose RESP3.</summary>
        internal bool Resp3
        {
            get
            {
                return _Session.Context.ReplyProtocol == ReplyProtocolEnum.Resp3;
            }
            set
            {
                // Some commands build another reply for RESP3, not only another encoding.
                _Session.Context.ReplyProtocol = value ? ReplyProtocolEnum.Resp3 : ReplyProtocolEnum.Resp2;
            }
        }

        /// <summary>Commands that the script has called.</summary>
        internal int Commands { get; private set; } = 0;

        /// <summary>Whether the script has called a command that can write.</summary>
        internal bool Wrote { get; private set; } = false;

        /// <summary>Why the host stopped the script, or null.</summary>
        internal ScriptOutcomeEnum? Stopped { get; private set; } = null;

        /// <summary>The failure of the engine that stopped the script, or null.</summary>
        internal Exception? Failure { get; private set; } = null;

        /// <summary>Whether the script may write to the server's log.</summary>
        internal bool AllowLog => _Request.Limits.AllowLog;

        /// <summary>Messages that the script has logged.</summary>
        internal int Messages { get; private set; } = 0;

        /// <summary>Counts what the script's commands hold.</summary>
        internal ScriptCommandBudget CommandBudget { get; }

        /// <summary>The command table.</summary>
        internal RespCommandTable Table { get; }

        /// <summary>The server.</summary>
        internal IScriptServerCommands Server { get; }

        #endregion

        #region Private-Members

        // Commands that Redis counts as writes in a read-only script although they have no write flag.
        private static readonly HashSet<string> _Replicated = new HashSet<string>(StringComparer.Ordinal) { "publish", "spublish", "pfcount" };
        // In Memory mode these undo their own changes when the script is stopped while they run (MemoryTimeSeriesOperations).
        private static readonly HashSet<string> _UndoesItself = new HashSet<string>(StringComparer.Ordinal) { "ts.add", "ts.madd", "ts.incrby", "ts.decrby", "ts.del" };
        private static readonly HashSet<string> _ReachesDatabases = new HashSet<string>(StringComparer.Ordinal) { "select", "move", "flushall" };

        private const int _MaxMessages = 50;
        private const int _MessageBytes = 256;

        // What others can see of a script that may have to run again, until it is certain that it does not. Null when it is shown at once.
        private ScriptEffects? _Effects;
        // Whether the script may have to run again until it writes. Then the effects are this run's own.
        private bool _CanRestart;
        private readonly ScriptCall _Request;
        private readonly LuaBudget _Budget;
        private readonly bool _ReadOnly;
        private readonly bool _AllowOom;
        private readonly IScriptSession _Session;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="request">The call.</param>
        /// <param name="session">Runs the script's commands inside its isolation.</param>
        /// <param name="table">Command table.</param>
        /// <param name="server">Server.</param>
        /// <param name="budget">Budget of the Lua state.</param>
        internal ScriptRun(ScriptCall request, IScriptSession session, RespCommandTable table, IScriptServerCommands server, LuaBudget budget)
        {
            _Request = request ?? throw new ArgumentNullException(nameof(request));
            Table = table ?? throw new ArgumentNullException(nameof(table));
            Server = server ?? throw new ArgumentNullException(nameof(server));
            _Budget = budget ?? throw new ArgumentNullException(nameof(budget));
            CommandBudget = new ScriptCommandBudget(budget, request.IsDurable);
            if (request.Control != null) CommandBudget.OnChange(request.Control.TryChange);
            _ReadOnly = request.ReadOnly || (request.Script.Flags & ScriptFlagsEnum.NoWrites) != 0;
            _AllowOom = (request.Script.Flags & ScriptFlagsEnum.AllowOom) != 0;
            _Session = session ?? throw new ArgumentNullException(nameof(session));
            _Session.Context.ReplyProtocol = ReplyProtocolEnum.Resp2;
            _CanRestart = session.CanRestart;
            _Effects = _CanRestart ? new ScriptEffects() : request.Effects;
            // Replies are converted at once and arguments are new, so neither side keeps the other's buffers.
            _Session.Context.SharesBuffers = true;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Write a message to the server's log. One script cannot use up what all scripts may log.
        /// </summary>
        /// <param name="level">Redis's log level, 0 to 3.</param>
        /// <param name="message">Message.</param>
        internal void Log(int level, string message)
        {
            if (++Messages > _MaxMessages) return;
            if (Messages == _MaxMessages)
            {
                level = 3;
                message = "the script logged " + _MaxMessages + " messages; the rest is dropped";
            }
            if (_Effects == null)
            {
                Server.Log(level, Script.Label, message);
                return;
            }
            long held = _Effects.HeldBytes;
            _Effects.AddMessage(Server, level, Script.Label, message);
            Hold(held);
        }

        /// <summary>
        /// The script does not run again: show what it did.
        /// </summary>
        internal void Settle()
        {
            if (!_CanRestart) return;
            _CanRestart = false;
            ScriptEffects effects = _Effects!;
            _Effects = _Request.Effects;
            _Budget.Release(effects.HeldBytes);
            effects.Show();
        }

        /// <summary>
        /// Find a command by its arguments, with its subcommand.
        /// </summary>
        /// <param name="args">Arguments, index 0 being the command name.</param>
        /// <returns>The command, or null when PepperX does not have it.</returns>
        internal RespCommandSpec? Find(IReadOnlyList<byte[]> args)
        {
            RespCommandSpec? spec = Table.Find(args[0]);
            // A subcommand's full name (object|encoding) is in the table too, but is not a command.
            if (spec == null || spec.Name.Contains('|')) return null;
            if (spec.Subcommands.Count == 0 || args.Count < 2) return spec;
            return spec.FindSubcommand(Encoding.UTF8.GetString(args[1]));
        }

        /// <summary>
        /// Whether the rules for this caller allow a command.
        /// </summary>
        /// <param name="spec">Command.</param>
        /// <param name="args">Arguments, index 0 being the command name.</param>
        /// <returns>True when allowed.</returns>
        internal bool IsAllowed(RespCommandSpec spec, IReadOnlyList<byte[]> args)
        {
            return _Request.Policy == null || _Request.Policy.Allows(spec, args, _Session.Context.Container);
        }

        /// <summary>
        /// Run a command. The checks come in Redis's order, because the first one that fails gives the error.
        /// </summary>
        /// <param name="args">Arguments, index 0 being the command name. The caller does not use them again.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Reply, which can be an error. What it holds counts until the caller calls <see cref="ScriptCommandBudget.Drop"/>.</returns>
        /// <exception cref="OperationCanceledException">The script has to stop.</exception>
        internal async Task<CommandReply> ExecuteAsync(IReadOnlyList<byte[]> args, CancellationToken token)
        {
            if (++Commands > _Request.Limits.MaxCommands) Stop(ScriptOutcomeEnum.CommandLimit);
            _Budget.CheckNow();

            RespCommandSpec? spec = Find(args);
            if (spec == null) return CommandReply.Error("ERR Unknown Redis command called from script");
            CommandReply? refused = Refuse(spec, args);
            if (refused != null)
            {
                Record(spec, args, _Session.Context.Container.Id, null, refused);
                return refused;
            }

            string container = _Session.Context.Container.Id;
            long start = Stopwatch.GetTimestamp();
            CommandReply reply;
            CommandBudget.Begin();
            try
            {
                reply = await RunAsync(spec, args, token).ConfigureAwait(false);
            }
            finally
            {
                CommandBudget.End();
            }
            Record(spec, args, container, Stopwatch.GetElapsedTime(start), reply);
            // A command costs few units of the budget however long it takes.
            _Budget.CheckNow();
            return reply;
        }

        #endregion

        #region Private-Methods

        private void Record(RespCommandSpec spec, IReadOnlyList<byte[]> args, string containerId, TimeSpan? elapsed, CommandReply reply)
        {
            CommandSourceEnum source = _Session.Context.Source;
            if (_Effects == null)
            {
                Server.Record(spec, args, source, containerId, elapsed, reply);
                return;
            }
            long held = _Effects.HeldBytes;
            _Effects.AddCommand(Server, spec, args, source, containerId, elapsed, reply);
            // Only a transaction that can be undone has effects after the first write. It sends messages after its commit.
            if (!_CanRestart && !reply.IsError && (spec.Name == "publish" || spec.Name == "spublish")) HoldBytes(_MessageBytes + args[1].Length + args[2].Length);
            Hold(held);
        }

        // Counts what the effects have grown by since they held this many bytes.
        private void Hold(long before)
        {
            long bytes = _Effects!.HeldBytes - before;
            if (bytes > 0) HoldBytes(bytes);
        }

        // Until the transaction ends, or until the script that may have to run again does not.
        private void HoldBytes(long bytes)
        {
            if (_Session.Memory != null) _Session.Memory.Add(bytes);
            else _Budget.Hold(bytes);
        }

        private CommandReply? Refuse(RespCommandSpec spec, IReadOnlyList<byte[]> args)
        {
            if (!spec.AcceptsArgumentCount(args.Count)) return CommandReply.Error("ERR Wrong number of args calling Redis command from script");
            if (spec.HasFlag("noscript") || spec.Name.StartsWith("pepperx.", StringComparison.Ordinal)) return CommandReply.Error("ERR This Redis command is not allowed from script");
            if (!IsAllowed(spec, args))
            {
                ScriptDenials? denials = _Session.Context.Scripts?.Denials;
                if (denials != null && _Effects != null) _Effects.AddDenial(denials, spec.Name, Script.Label);
                else denials?.Add(spec.Name, Script.Label);
                return CommandReply.Error(Denied(spec));
            }
            bool writes = spec.IsWrite || _Replicated.Contains(spec.Name);
            if (writes && _ReadOnly) return CommandReply.Error("ERR Write commands are not allowed from read-only scripts.");
            // After its first write a script may finish, so that it does not stop halfway.
            if (spec.IsDenyOom && !Wrote && !_AllowOom && _Session.IsOverMemoryLimit) return CommandReply.Error(RedisErrors.OutOfMemory);
            if (writes)
            {
                if (_CanRestart)
                {
                    // From here on the script has to finish where it is.
                    _Budget.EndPreemption(ScriptSharingLimits.MaxMemoryBytes);
                    Settle();
                }
                if (_Request.Control != null && !_Request.Control.TryWrite(!_Request.IsDurable && _UndoesItself.Contains(spec.Name))) Stop(ScriptOutcomeEnum.Killed);
                Wrote = true;
            }
            return null;
        }

        private async Task<CommandReply> RunAsync(RespCommandSpec spec, IReadOnlyList<byte[]> args, CancellationToken token)
        {
            try
            {
                if (Script.Code.ReachReason == null && _ReachesDatabases.Contains(spec.Name))
                    throw new InvalidOperationException("A script that was classed as staying in its database called " + spec.Name + ".");
                if (spec.IsServerCommand) return await ServerAsync(spec, args, token).ConfigureAwait(false);
                DataTypeCommand command = DataTypeCommandParser.Parse(ToMemory(args), true);
                return await _Session.ExecuteAsync(command, token).ConfigureAwait(false);
            }
            catch (CommandException e)
            {
                return CommandReply.Error(e.Message);
            }
            catch (Exception e) when (KeyCommandErrors.IsKeyError(e))
            {
                return CommandReply.Error(KeyCommandErrors.TextOf(e)!);
            }
            catch (InsufficientStorageException)
            {
                return CommandReply.Error(RedisErrors.OutOfMemory);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (ScriptAbortedException e) when (e.InnerException is OperationCanceledException && token.IsCancellationRequested)
            {
                // The time limit or the caller ended a command that was waiting.
                throw new ScriptStoppedException(e);
            }
            catch (ScriptAbortedException e) when (e.InnerException is LuaAbortException)
            {
                // The command would have held too much memory.
                throw new ScriptStoppedException(e);
            }
            catch (Exception e)
            {
                Failure = e;
                throw new ScriptStoppedException(e);
            }
        }

        private static string Denied(RespCommandSpec spec)
        {
            return "ERR ACL failure in script: User default has no permissions to run the '" + spec.Name + "' command";
        }

        private static IReadOnlyList<ReadOnlyMemory<byte>> ToMemory(IReadOnlyList<byte[]> args)
        {
            ReadOnlyMemory<byte>[] memory = new ReadOnlyMemory<byte>[args.Count];
            for (int i = 0; i < memory.Length; i++) memory[i] = args[i];
            return memory;
        }

        private void Stop(ScriptOutcomeEnum outcome)
        {
            Stopped = outcome;
            _Budget.RequestAbort();
            _Budget.Spend(Int32.MaxValue);
        }

        private async Task<CommandReply> ServerAsync(RespCommandSpec spec, IReadOnlyList<byte[]> args, CancellationToken token)
        {
            switch (spec.Name)
            {
                case "ping":
                    if (args.Count > 2) return CommandReply.Error(RedisErrors.WrongArgumentCount("ping"));
                    return args.Count > 1 ? CommandReply.Bulk(args[1]) : CommandReply.Simple("PONG");
                case "echo":
                    return CommandReply.Bulk(args[1]);
                case "time":
                    long micros = (_Session.Context.NowUtc!.Value.Ticks - DateTime.UnixEpoch.Ticks) / 10;
                    return CommandReply.Arr(
                        CommandReply.Bulk((micros / 1_000_000).ToString(CultureInfo.InvariantCulture)),
                        CommandReply.Bulk((micros % 1_000_000).ToString(CultureInfo.InvariantCulture)));
                case "select":
                    return await SelectAsync(args[1], token).ConfigureAwait(false);
                default:
                    return await Server.ExecuteAsync(spec, args, _Session, token).ConfigureAwait(false);
            }
        }

        private async Task<CommandReply> SelectAsync(byte[] argument, CancellationToken token)
        {
            long index;
            if (!Int64.TryParse(Encoding.UTF8.GetString(argument), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out index)) return CommandReply.Error(RedisErrors.NotInteger);
            if (index < 0 || index > Int32.MaxValue) return CommandReply.Error(RedisErrors.DatabaseIndexOutOfRange);
            await _Session.SelectAsync((int)index, token).ConfigureAwait(false);
            return CommandReply.Ok;
        }

        #endregion
    }
}
