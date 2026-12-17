namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Runtime.ExceptionServices;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Resp;
    using PepperX.Core.Scripting.Libraries;
    using PepperX.Core.Scripting.Lua;
    using PepperX.Core.Scripting.Lua.Runtime;
    using PepperX.Core.Telemetry;

    /// <summary>
    /// Compiles scripts and runs them against an engine: the globals, the <c>redis</c> object, conversions, limits, and error texts.
    /// The engine isolates the script before it calls <see cref="RunAsync"/>. This type is thread-safe.
    /// </summary>
    internal sealed class ScriptHost
    {
        #region Private-Members

        private const string _ChunkName = "user_script";

        private readonly RespCommandTable _Table;
        private readonly IScriptServerCommands _Server;
        private readonly LuaStatePool _States;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="table">Command table.</param>
        /// <param name="server">Commands and state of the server.</param>
        /// <param name="redisVersion">The version that <c>INFO</c> reports.</param>
        /// <param name="maxIdleStates">Most Lua states to keep for later scripts.</param>
        internal ScriptHost(RespCommandTable table, IScriptServerCommands server, string redisVersion, int maxIdleStates)
        {
            _Table = table ?? throw new ArgumentNullException(nameof(table));
            _Server = server ?? throw new ArgumentNullException(nameof(server));
            _States = new LuaStatePool(maxIdleStates, state =>
            {
                RedisLibraries.Open(state);
                new RedisLibrary(redisVersion).Open(state);
            });
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// SHA-1 of a script's source, as Redis names it.
        /// </summary>
        /// <param name="source">Source.</param>
        /// <returns>Lowercase hexadecimal.</returns>
        internal static string Sha(ReadOnlySpan<byte> source)
        {
            return Convert.ToHexStringLower(SHA1.HashData(source));
        }

        /// <summary>
        /// Compile a script.
        /// </summary>
        /// <param name="source">Source.</param>
        /// <param name="limits">Limits for the compilation.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The script.</returns>
        /// <exception cref="CommandException">The source is not valid, or it is too large to compile within the limits.</exception>
        internal ScriptDefinition Compile(ReadOnlySpan<byte> source, ScriptLimits limits, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(limits);
            ScriptShebang? shebang = ScriptShebang.Parse(source);
            try
            {
                long start = Stopwatch.GetTimestamp();
                CompiledScript code = _States.Compile(source.Slice(shebang?.Length ?? 0), _ChunkName, limits.MaxMemoryBytes, limits.MaxDuration, token, limits.Pool);
                ScriptTelemetry.RecordCompile(Stopwatch.GetElapsedTime(start));
                return new ScriptDefinition(Sha(source), code, shebang);
            }
            catch (LuaCompileException e)
            {
                throw new CommandException("ERR Error compiling script (new function): " + e.Message);
            }
            catch (LuaAbortException e) when (e.Reason != LuaAbortReason.Requested)
            {
                throw new CommandException("ERR Error compiling script (new function): the script is too large to compile");
            }
        }

        /// <summary>
        /// Run a script, isolated by an engine from every other operation.
        /// </summary>
        /// <param name="engine">Engine.</param>
        /// <param name="request">The call.</param>
        /// <param name="token">Cancellation token. It stops the script, and the caller then gets an <see cref="OperationCanceledException"/>.</param>
        /// <returns>Reply and outcome. Errors of the script are replies, not exceptions.</returns>
        /// <exception cref="ScriptBusyException">Another script has held the container longer than the busy threshold.</exception>
        internal async Task<ScriptResult> ExecuteAsync(IDataTypeEngine engine, ScriptCall request, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(engine);
            ArgumentNullException.ThrowIfNull(request);
            DataTypeLockKey[] keys = new DataTypeLockKey[request.Keys.Count];
            for (int i = 0; i < keys.Length; i++) keys[i] = new DataTypeLockKey(request.Context.Container.Id, RedisKeyCodec.Decode(request.Keys[i]));

            ScriptResult? result = null;
            int attempts = 0;
            ScriptExecutionRequest execution = new ScriptExecutionRequest(async (session, bodyToken) =>
            {
                result = null;
                attempts++;
                ScriptResult run = await RunAsync(request, session, bodyToken).ConfigureAwait(false);
                run.Attempts = attempts;
                result = run;
                // A script that raised an error keeps what it wrote. One that was stopped is undone where the engine can do that.
                if (run.Outcome != ScriptOutcomeEnum.Completed && run.Outcome != ScriptOutcomeEnum.Error) throw session.Abort(new OperationCanceledException(run.Reply.AsString()));
                return run.Reply;
            })
            {
                Keys = keys,
                ScriptId = request.Script.Sha,
                ReachesOtherDatabases = request.Script.Code.ReachReason != null,
                ReadOnly = request.ReadOnly || (request.Script.Flags & ScriptFlagsEnum.NoWrites) != 0,
                AllowOom = (request.Script.Flags & ScriptFlagsEnum.AllowOom) != 0
            };
            try
            {
                await engine.ScriptExecuteAsync(request.Context, execution, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException e) when (result != null && !token.IsCancellationRequested)
            {
                if (request.InTransaction && engine.Mode == ServerModeEnum.Durable) throw new ScriptLimitException(result, e);
                // Stopped at a limit: the result says which.
            }
            return result!;
        }

        /// <summary>
        /// Run a script in a session that an engine has opened.
        /// </summary>
        /// <param name="request">The call.</param>
        /// <param name="session">Session.</param>
        /// <param name="token">Cancellation token. It stops the script, and the caller then gets an <see cref="OperationCanceledException"/>.</param>
        /// <returns>Reply and outcome. Errors of the script are replies, not exceptions.</returns>
        internal async Task<ScriptResult> RunAsync(ScriptCall request, IScriptSession session, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            token.ThrowIfCancellationRequested();
            ScriptDefinition script = request.Script;
            if (script.HasShebang)
            {
                ScriptFlagsEnum flags = script.Flags;
                bool noWrites = (flags & ScriptFlagsEnum.NoWrites) != 0;
                if (request.ReadOnly && !noWrites) return Refuse("ERR Can not execute a script with write flag using *_ro command.");
                if (!noWrites && (flags & ScriptFlagsEnum.AllowOom) == 0 && _Server.IsOverMemoryLimit()) return Refuse(RedisErrors.OutOfMemory);
            }

            LuaState state = _States.Rent();
            ScriptRun run = new ScriptRun(request, session, _Table, _Server, state.Budget);
            bool reusable = false;
            state.GlobalState.HostData = run;
            try
            {
                // The budget stops Lua code. This stops a command that waits, such as one on a database lock.
                using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                if (request.Limits.MaxDuration != TimeSpan.MaxValue) deadline.CancelAfter(request.Limits.MaxDuration);
                state.Budget.Start(request.Limits.MaxMemoryBytes, request.Limits.MaxDuration, token, request.Limits.Pool);
                request.Control?.Start(() =>
                {
                    state.Budget.RequestAbort();
                    _ = deadline.CancelAsync();
                });
                try
                {
                    ScriptSandbox.SetArguments(state, ToTable(request.Keys, state.Budget), ToTable(request.Arguments, state.Budget));
                    LuaValue[] values = await state.ExecuteAsync(new LuaClosure(state, script.Code.Prototype), deadline.Token).ConfigureAwait(false);
                    CommandReply reply = ScriptReplies.ToReply(values.Length == 0 ? LuaValue.Nil : values[0], run.Resp3, request.Limits.MaxReplyDepth, state.Budget);
                    reusable = true;
                    return new ScriptResult(reply, ScriptOutcomeEnum.Completed, run.Commands, run.Wrote);
                }
                catch (LuaRuntimeException e)
                {
                    string message = await DescribeAsync(state, e, deadline.Token).ConfigureAwait(false);
                    reusable = true;
                    return new ScriptResult(Error(message + Suffix(script, e.OriginSource, e.OriginLine)), ScriptOutcomeEnum.Error, run.Commands, run.Wrote);
                }
                finally
                {
                    // Before the state serves another script.
                    request.Control?.End();
                }
            }
            catch (OperationCanceledException e)
            {
                if (run.Failure != null) ExceptionDispatchInfo.Throw(run.Failure);
                token.ThrowIfCancellationRequested();
                LuaCanceledException? stopped = e as LuaCanceledException;
                ScriptOutcomeEnum outcome = run.Stopped ?? (request.Control != null && request.Control.IsKilled ? ScriptOutcomeEnum.Killed : state.Budget.Reason == LuaAbortReason.Memory ? ScriptOutcomeEnum.MemoryLimit : ScriptOutcomeEnum.TimeLimit);
                return new ScriptResult(Error(StopMessage(outcome, request.Limits) + Suffix(script, stopped?.OriginSource, stopped?.OriginLine ?? -1)), outcome, run.Commands, run.Wrote);
            }
            finally
            {
                state.GlobalState.HostData = null;
                state.Budget.End();
                if (reusable) _States.Return(state);
            }
        }

        #endregion

        #region Private-Methods

        private static ScriptResult Refuse(string message)
        {
            return new ScriptResult(CommandReply.Error(message), ScriptOutcomeEnum.Error);
        }

        private static CommandReply Error(string message)
        {
            return CommandReply.FromBytes(CommandReplyKindEnum.Error, ScriptReplies.Line(message));
        }

        private static LuaTable ToTable(IReadOnlyList<byte[]> values, LuaBudget budget)
        {
            LuaTable table = new LuaTable(values.Count, 0, budget);
            for (int i = 0; i < values.Count; i++)
            {
                budget.ChargeString(values[i].Length);
                table[i + 1] = Encoding.Latin1.GetString(values[i]);
            }
            return table;
        }

        // Redis prints the text of an error table as it is, and puts ERR before any other value.
        private static async Task<string> DescribeAsync(LuaState state, LuaRuntimeException error, CancellationToken token)
        {
            LuaValue value = error.GetErrorValue(state.Platform);
            error.Forget();
            if (value.TryRead(out LuaTable table))
            {
                LuaValue text;
                if (!table.TryGetValue("err", out text))
                {
                    try
                    {
                        text = await LuaVirtualMachine.ExecuteGetTableSlowPath(state, value, "err", token, true).ConfigureAwait(false);
                    }
                    catch (LuaRuntimeException e)
                    {
                        // An __index function of the error table failed. It has no text then.
                        e.Forget();
                        text = LuaValue.Nil;
                    }
                }
                if (text.Type == LuaValueType.String || text.Type == LuaValueType.Number) return text.ToLuaString(state.Platform.NumberFormat);
                return "ERR unknown error";
            }
            return "ERR " + value.ToLuaString(state.Platform.NumberFormat);
        }

        private static string Suffix(ScriptDefinition script, string? source, int line)
        {
            string suffix = " script: " + script.Sha;
            if (source == null) return suffix;
            return suffix + ", on " + source + ":" + line.ToString(CultureInfo.InvariantCulture) + ".";
        }

        private static string StopMessage(ScriptOutcomeEnum outcome, ScriptLimits limits)
        {
            switch (outcome)
            {
                case ScriptOutcomeEnum.CommandLimit:
                    return "ERR Script stopped: it called more than " + limits.MaxCommands.ToString(CultureInfo.InvariantCulture) + " commands.";
                case ScriptOutcomeEnum.MemoryLimit:
                    return "ERR Script stopped: it used more than " + limits.MaxMemoryBytes.ToString(CultureInfo.InvariantCulture) + " bytes of memory.";
                case ScriptOutcomeEnum.Killed:
                    return "ERR Script killed by user with SCRIPT KILL...";
                default:
                    return "ERR Script stopped: it ran longer than " + ((long)limits.MaxDuration.TotalMilliseconds).ToString(CultureInfo.InvariantCulture) + " ms.";
            }
        }

        #endregion
    }
}
