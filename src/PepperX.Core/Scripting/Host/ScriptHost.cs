namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Linq;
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
    using PepperX.Core.Scripting.Functions;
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
        private const string _LibraryChunkName = "user_function";
        private static readonly TimeSpan _LoadDuration = TimeSpan.FromMilliseconds(500);
        // Another node has accepted the library already. This one may be slower or busier.
        private static readonly TimeSpan _StoredLoadDuration = TimeSpan.FromSeconds(5);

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
        /// The error of a script that the host has stopped.
        /// </summary>
        /// <param name="outcome">Why.</param>
        /// <param name="limits">Its limits.</param>
        /// <returns>Error text.</returns>
        internal static string StopMessage(ScriptOutcomeEnum outcome, ScriptLimits limits)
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
                    return "ERR Script stopped: it ran longer than " + ((long)limits.NominalDuration.TotalMilliseconds).ToString(CultureInfo.InvariantCulture) + " ms.";
            }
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
                HashSet<string> commands = new HashSet<string>(StringComparer.Ordinal);
                CompiledScript code = _States.Compile(source.Slice(shebang?.Length ?? 0), _ChunkName, limits.MaxMemoryBytes, limits.MaxDuration, token, limits.Pool, commands: commands);
                ScriptTelemetry.RecordCompile(Stopwatch.GetElapsedTime(start));
                return new ScriptDefinition(Sha(source), code, shebang) { NeedsMemory = shebang != null || code.ReachReason != null || commands.Any(NeedsMemory) };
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
        /// Compile a library and run it once, to learn its functions.
        /// </summary>
        /// <param name="source">Source.</param>
        /// <param name="header">Its first line.</param>
        /// <param name="limits">Limits. The time limit is 500 ms at most, as in Redis.</param>
        /// <param name="stored">Whether it comes from the store. It gets more time then, and logs nothing.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The library.</returns>
        /// <exception cref="CommandException">The library is not valid, with Redis's text.</exception>
        internal async Task<FunctionLibrary> CompileLibraryAsync(byte[] source, FunctionLibraryHeader header, ScriptLimits limits, bool stored, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(source);
            ArgumentNullException.ThrowIfNull(header);
            ArgumentNullException.ThrowIfNull(limits);
            TimeSpan most = stored ? _StoredLoadDuration : _LoadDuration;
            TimeSpan duration = limits.MaxDuration < most ? limits.MaxDuration : most;
            CompiledScript code;
            try
            {
                long start = Stopwatch.GetTimestamp();
                code = _States.Compile(source.AsSpan(header.Length), _LibraryChunkName, limits.MaxMemoryBytes, limits.MaxDuration, token, limits.Pool, "it is a function of a library");
                ScriptTelemetry.RecordCompile(Stopwatch.GetElapsedTime(start));
            }
            catch (LuaCompileException e)
            {
                throw new CommandException("ERR Error compiling function: " + e.Message);
            }
            catch (LuaAbortException e) when (e.Reason != LuaAbortReason.Requested)
            {
                throw new CommandException("ERR Error compiling function: the library is too large to compile");
            }

            const string failed = "ERR Error registering functions: ";
            LuaState state = _States.Rent();
            bool reusable = false;
            try
            {
                state.Budget.Start(limits.MaxMemoryBytes, duration, token, limits.Pool);
                FunctionLoader loader = await LoadAsync(state, header.Name, code, limits.AllowLog && !stored, token).ConfigureAwait(false);
                reusable = true;
                if (loader.Functions.Count == 0) throw new CommandException("ERR No functions registered");
                return new FunctionLibrary(header.Name, source, code, loader.Functions.Values);
            }
            catch (LuaRuntimeException e)
            {
                string message = await DescribeAsync(state, e, token).ConfigureAwait(false);
                reusable = true;
                throw new CommandException(failed + message);
            }
            catch (OperationCanceledException)
            {
                token.ThrowIfCancellationRequested();
                if (state.Budget.Reason == LuaAbortReason.Memory) throw new CommandException(failed + "ERR the library uses more than " + limits.MaxMemoryBytes.ToString(CultureInfo.InvariantCulture) + " bytes of memory");
                throw new CommandException(failed + "ERR FUNCTION LOAD timeout");
            }
            finally
            {
                // Cleaning up must not run into the limits of the run. A state that is not used again needs none.
                state.Budget.End();
                state.GlobalState.HostData = null;
                if (reusable)
                {
                    Forget(state);
                    _States.Return(state);
                }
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

            bool reaches = request.Script.Code.ReachReason != null;
            ScriptResult? result = null;
            int attempts = 0;
            bool durable = engine.Mode == ServerModeEnum.Durable;
            ScriptEffects? effects = null;
            request.IsDurable = durable;
            if (durable && request.Effects == null)
            {
                effects = new ScriptEffects();
                request.Effects = effects;
            }

            // One time limit for all attempts, and for what they wait for. The engine undoes the script when it passes.
            using CancellationTokenSource whole = CancellationTokenSource.CreateLinkedTokenSource(token);
            long began = 0;
            ScriptExecutionRequest execution = new ScriptExecutionRequest(async (session, _) =>
            {
                result = null;
                attempts++;
                effects?.Clear();
                TimeSpan left = request.Limits.MaxDuration;
                if (began != 0 && left != TimeSpan.MaxValue)
                {
                    left -= Stopwatch.GetElapsedTime(began);
                    if (left < TimeSpan.FromMilliseconds(1)) left = TimeSpan.FromMilliseconds(1);
                }
                ScriptResult run = await RunLimitedAsync(request, session, left, whole.Token, token).ConfigureAwait(false);
                run.Attempts = attempts;
                result = run;
                // A script that raised an error keeps what it wrote. One that was stopped is undone where the engine can do that.
                if (run.Outcome != ScriptOutcomeEnum.Completed && run.Outcome != ScriptOutcomeEnum.Error) throw session.Abort(new OperationCanceledException(run.Reply.AsString()));
                return run.Reply;
            })
            {
                Keys = keys,
                ScriptId = request.Script.Library == null ? request.Script.Sha : request.Script.Sha + ":" + request.Script.Label,
                ReachesOtherDatabases = reaches,
                Containers = reaches ? await ContainersAsync(request.Context, token).ConfigureAwait(false) : null,
                TouchesOnlyKeys = request.IsShared && ScriptSharingLimits.ExclusiveReason(request.Script.Code, request.Keys, request.Arguments) == null,
                ReadsWholeValues = request.Script.Code.ReadsWholeValues,
                ReadsElements = request.Script.Code.ReadsElements,
                Writes = request.Script.Code.Writes,
                TextBytes = ScriptSharingLimits.TextBytes(request.Script.Code, request.Arguments),
                NeedsMemory = request.Script.NeedsMemory,
                Slot = request.Slot,
                ReadOnly = request.ReadOnly || (request.Script.Flags & ScriptFlagsEnum.NoWrites) != 0,
                IsFunction = request.Script.Library != null,
                AllowOom = (request.Script.Flags & ScriptFlagsEnum.AllowOom) != 0
            };
            if (durable && !request.InTransaction)
            {
                execution.Starting = () =>
                {
                    began = Stopwatch.GetTimestamp();
                    if (request.Limits.MaxDuration != TimeSpan.MaxValue) whole.CancelAfter(request.Limits.MaxDuration);
                    request.Control?.Begin(() => _ = whole.CancelAsync());
                };
                if (request.Control != null)
                {
                    execution.Committing = request.Control.TryCommit;
                    execution.CommitFailed = request.Control.CommitFailed;
                }
            }
            try
            {
                await engine.ScriptExecuteAsync(request.Context, execution, whole.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException e) when ((result != null || whole.IsCancellationRequested) && !token.IsCancellationRequested)
            {
                // Stopped at a limit: the result says which, unless the script's code did not run at that moment.
                if (result == null || result.Outcome == ScriptOutcomeEnum.Completed || result.Outcome == ScriptOutcomeEnum.Error)
                {
                    ScriptOutcomeEnum outcome = request.Control != null && request.Control.IsKilled ? ScriptOutcomeEnum.Killed : ScriptOutcomeEnum.TimeLimit;
                    result = new ScriptResult(Error(StopMessage(outcome, request.Limits) + Suffix(request.Script, null, -1)), outcome, result?.Commands ?? 0, result?.Wrote ?? false) { Attempts = Math.Max(1, attempts) };
                }
                if (request.InTransaction && durable) throw new ScriptLimitException(result, e);
            }
            finally
            {
                // Before the source that a kill cancels is gone.
                if (!request.InTransaction) request.Control?.End();
                if (effects != null)
                {
                    request.Effects = null;
                    effects.Show();
                }
            }
            request.ExclusiveReason = execution.ExclusiveReason;
            return result!;
        }

        /// <summary>
        /// Run a script in a session that an engine has opened.
        /// </summary>
        /// <param name="request">The call.</param>
        /// <param name="session">Session.</param>
        /// <param name="token">Cancellation token. It stops the script, and the caller then gets an <see cref="OperationCanceledException"/>.</param>
        /// <returns>Reply and outcome. Errors of the script are replies, not exceptions.</returns>
        internal Task<ScriptResult> RunAsync(ScriptCall request, IScriptSession session, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            return RunLimitedAsync(request, session, request.Limits.MaxDuration, token, token);
        }

        #endregion

        #region Private-Methods

        // The limit token stops a command that waits, when the script was killed or its time is over. The caller's token also ends the
        // call without a result.
        private async Task<ScriptResult> RunLimitedAsync(ScriptCall request, IScriptSession session, TimeSpan duration, CancellationToken limit, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(request);
            token.ThrowIfCancellationRequested();
            ScriptDefinition script = request.Script;
            if (script.HasShebang)
            {
                ScriptFlagsEnum flags = script.Flags;
                bool noWrites = (flags & ScriptFlagsEnum.NoWrites) != 0;
                if (request.ReadOnly && !noWrites) return Refuse("ERR Can not execute a script with write flag using *_ro command.");
                if (!noWrites && (flags & ScriptFlagsEnum.AllowOom) == 0 && session.IsOverMemoryLimit) return Refuse(RedisErrors.OutOfMemory);
            }

            LuaState state = _States.Rent();
            bool isBuiltIn = false;
            ScriptRun run = new ScriptRun(request, session, _Table, _Server, state.Budget);
            bool reusable = false;
            bool restarts = false;
            state.GlobalState.HostData = run;
            run.CommandBudget.Enter();
            try
            {
                // The budget stops Lua code. This stops a command that waits, such as one on a database lock.
                using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(limit);
                if (duration != TimeSpan.MaxValue) deadline.CancelAfter(duration);
                state.Budget.Start(request.Limits.MaxMemoryBytes, duration, token, request.Limits.Pool);
                session.Memory?.Enter(state.Budget, request.Limits);
                if (session.CanRestart) state.Budget.Preempt(ScriptSharingLimits.MaxDuration);
                request.Control?.Start(() =>
                {
                    state.Budget.RequestAbort();
                    _ = deadline.CancelAsync();
                });
                try
                {
                    LuaValue[] values;
                    if (script.Library == null)
                    {
                        ScriptSandbox.SetArguments(state, ToTable(request.Keys, state.Budget), ToTable(request.Arguments, state.Budget));
                        values = await state.ExecuteAsync(new LuaClosure(state, script.Code.Prototype), deadline.Token).ConfigureAwait(false);
                    }
                    else
                    {
                        FunctionLoader loader = await LoadAsync(state, script.Library.Name, script.Code, false, deadline.Token).ConfigureAwait(false);
                        LuaFunction function = loader.Find(script.Label).Read<LuaFunction>();
                        isBuiltIn = !(function is LuaClosure);
                        state.GlobalState.HostData = run;
                        state.Push(ToTable(request.Keys, state.Budget));
                        state.Push(ToTable(request.Arguments, state.Budget));
                        values = await state.ExecuteAsync(function, 2, deadline.Token).ConfigureAwait(false);
                    }
                    long held = state.Budget.HeldBytes;
                    CommandReply reply = ScriptReplies.ToReply(values.Length == 0 ? LuaValue.Nil : values[0], run.Resp3, request.Limits.MaxReplyDepth, state.Budget);
                    reusable = true;
                    request.Control?.EndRun();
                    // Whoever killed it has been told so.
                    if (request.Control != null && request.Control.IsKilled) throw new OperationCanceledException();
                    run.Settle();
                    return new ScriptResult(reply, ScriptOutcomeEnum.Completed, run.Commands, run.Wrote) { ReplyBytes = state.Budget.HeldBytes - held };
                }
                catch (LuaRuntimeException e)
                {
                    string message = await DescribeAsync(state, e, deadline.Token).ConfigureAwait(false);
                    reusable = true;
                    run.Settle();
                    CommandReply error = Error(isBuiltIn ? message : message + Suffix(script, e.OriginSource, e.OriginLine));
                    return new ScriptResult(error, ScriptOutcomeEnum.Error, run.Commands, run.Wrote) { ReplyBytes = error.Bytes!.Length };
                }
                finally
                {
                    // Before the state serves another script.
                    restarts = run.Failure == null && !token.IsCancellationRequested && state.Budget.Reason == LuaAbortReason.Preempted && (request.Control == null || request.Control.Restart());
                    if (!restarts) request.Control?.EndRun();
                }
            }
            catch (OperationCanceledException e)
            {
                if (restarts) throw new ScriptRestartException();
                run.Settle();
                if (run.Failure != null) ExceptionDispatchInfo.Throw(run.Failure);
                token.ThrowIfCancellationRequested();
                LuaCanceledException? stopped = e as LuaCanceledException;
                ScriptOutcomeEnum outcome = run.Stopped ?? (request.Control != null && request.Control.IsKilled ? ScriptOutcomeEnum.Killed : state.Budget.Reason == LuaAbortReason.Memory ? ScriptOutcomeEnum.MemoryLimit : ScriptOutcomeEnum.TimeLimit);
                return new ScriptResult(Error(StopMessage(outcome, request.Limits) + Suffix(script, stopped?.OriginSource, stopped?.OriginLine ?? -1)), outcome, run.Commands, run.Wrote);
            }
            finally
            {
                run.CommandBudget.Leave();
                session.Memory?.Leave();
                // Cleaning up must not run into the limits of the run. A state that is not used again needs none.
                state.Budget.End();
                state.GlobalState.HostData = null;
                if (reusable)
                {
                    Forget(state);
                    _States.Return(state);
                }
            }
        }

        // A proxy such as PepperX.Warden lists the databases of a tenant. Then a script blocks those and no others.
        private static async Task<IReadOnlyList<DataTypeContainer>?> ContainersAsync(DataTypeContext context, CancellationToken token)
        {
            IDataTypeContainerResolver? resolver = context.Scripts?.Resolver;
            if (resolver == null) return null;
            List<DataTypeContainer> containers = new List<DataTypeContainer> { context.Container };
            containers.AddRange(await resolver.ListDatabasesAsync(token).ConfigureAwait(false));
            return containers;
        }

        private bool NeedsMemory(string command)
        {
            RespCommandSpec? spec = _Table.Find(command);
            return spec != null && (spec.IsDenyOom || spec.Subcommands.Any(s => s.IsDenyOom));
        }

        private static void Forget(LuaState state)
        {
            state.Registry[FunctionLoader.CallbacksKey] = LuaValue.Nil;
            ScriptSandbox.ClearArguments(state, ScriptSandbox.ScriptRedisKey);
        }

        // The functions share the variable that holds the globals with the code around them. So they see the full set of globals
        // once it changes, and the code at the top of the library never does.
        private async Task<FunctionLoader> LoadAsync(LuaState state, string library, CompiledScript code, bool allowLog, CancellationToken token)
        {
            FunctionLoader loader = new FunctionLoader(state, library, _Server) { AllowLog = allowLog };
            state.GlobalState.HostData = loader;
            LuaClosure chunk = new LuaClosure(state, code.Prototype, state.Registry[ScriptSandbox.LoadEnvironmentKey].Read<LuaTable>());
            await state.ExecuteAsync(chunk, token).ConfigureAwait(false);
            ScriptSandbox.ClearArguments(state, ScriptSandbox.FunctionRedisKey);
            chunk.SetEnvironment(state.Environment);
            return loader;
        }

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
                if (text.Type == LuaValueType.String || text.Type == LuaValueType.Number) return ScriptReplies.UntilNul(text.ToLuaString(state.Platform.NumberFormat));
                return "ERR unknown error";
            }
            return "ERR " + ScriptReplies.UntilNul(value.ToLuaString(state.Platform.NumberFormat));
        }

        private static string Suffix(ScriptDefinition script, string? source, int line)
        {
            string suffix = " script: " + script.Label;
            if (source == null) return suffix;
            return suffix + ", on " + source + ":" + line.ToString(CultureInfo.InvariantCulture) + ".";
        }

        #endregion
    }
}
