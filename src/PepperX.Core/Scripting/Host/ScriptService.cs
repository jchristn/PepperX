namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Scripting.Cache;
    using PepperX.Core.Scripting.Functions;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;
    using PepperX.Core.Telemetry;

    /// <summary>
    /// The scripts of a node: finds and stores them, waits for a slot, runs them, and stops them. Thread-safe.
    /// </summary>
    internal sealed class ScriptService
    {
        #region Internal-Members

        /// <summary>Reply to a SHA-1 that is not known.</summary>
        internal const string NoScript = "NOSCRIPT No matching script. Please use EVAL.";

        /// <summary>Compiled scripts.</summary>
        internal ScriptCache Cache { get; }

        /// <summary>Function libraries.</summary>
        internal FunctionService Functions { get; }

        /// <summary>Running and waiting scripts.</summary>
        internal ScriptAdmission Admission { get; }

        /// <summary>
        /// How long this node uses a script without telling the shared store. The store needs to know which scripts are in use,
        /// and the node notices then that another one has flushed them. Default: 5 minutes. Minimum: 0.
        /// </summary>
        internal TimeSpan StoreInterval
        {
            get
            {
                return _StoreInterval;
            }
            set
            {
                ArgumentOutOfRangeException.ThrowIfLessThan(value, TimeSpan.Zero, nameof(StoreInterval));
                _StoreInterval = value;
            }
        }

        #endregion

        #region Private-Members

        private readonly ScriptHost _Host;
        private readonly ScriptingSettings _Settings;
        private readonly IScriptMethods? _Store;
        private readonly ConcurrentDictionary<ScriptControl, bool> _Running = new ConcurrentDictionary<ScriptControl, bool>();
        private readonly ScriptCluster? _Cluster;
        private TimeSpan _StoreInterval = TimeSpan.FromMinutes(5);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="host">Compiles and runs scripts.</param>
        /// <param name="settings">Settings. Changes apply to the next script.</param>
        /// <param name="store">Scripts of all nodes, or null when this process has the only copy.</param>
        /// <param name="cluster">The other nodes, or null when there are none. This object does not dispose it.</param>
        /// <param name="functions">Function libraries of all nodes, or null when this process has the only copy.</param>
        /// <param name="storage">Extent storage, which gets a copy of the function libraries, or null.</param>
        internal ScriptService(ScriptHost host, ScriptingSettings settings, IScriptMethods? store, ScriptCluster? cluster, IFunctionMethods? functions = null, IExtentStorageDriver? storage = null)
        {
            _Host = host ?? throw new ArgumentNullException(nameof(host));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Store = store;
            _Cluster = cluster;
            Cache = new ScriptCache(store == null);
            Functions = new FunctionService(host, settings, functions, storage);
            Admission = new ScriptAdmission(Concurrency(settings), settings.MaxTotalMemoryBytes);
            if (_Cluster != null)
            {
                _Cluster.Flushed = Cache.Flush;
                _Cluster.Kill = KillLocal;
            }
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Wait for the right to run scripts. A transaction takes one slot for all its scripts, before its locks.
        /// </summary>
        /// <param name="access">Caller.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The slot.</returns>
        /// <exception cref="ScriptBusyException">No slot became free within the busy threshold.</exception>
        internal Task<ScriptSlot> EnterAsync(ScriptAccess access, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(access);
            Admission.MaxConcurrent = Concurrency(_Settings);
            return Admission.EnterAsync(access.Scope, access.Context?.MaxConcurrent ?? 0, Lua.Runtime.LuaBudget.FirstReservation(_Settings.MaxMemoryBytes), TimeSpan.FromMilliseconds(_Settings.BusyReplyThresholdMs), token);
        }

        /// <summary>
        /// Run a script for a caller.
        /// </summary>
        /// <param name="engine">Engine, or its view inside a transaction.</param>
        /// <param name="context">The caller's context.</param>
        /// <param name="command">Command.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Reply.</returns>
        /// <exception cref="CommandException">The script did not start.</exception>
        internal async Task<CommandReply> RunAsync(IDataTypeEngine engine, DataTypeContext context, ScriptCommand command, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(engine);
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(command);
            ScriptAccess access = context.Scripts ?? throw new CommandException("ERR scripts cannot run here");
            long created = Stopwatch.GetTimestamp();
            if (command.Prepared != null) return await RunAsync(engine, context, command, command.Prepared, null, created, token).ConfigureAwait(false);
            using (CancellationTokenSource waiting = CancellationTokenSource.CreateLinkedTokenSource(token, context.Closing))
            using (ScriptSlot slot = await EnterAsync(access, waiting.Token).ConfigureAwait(false))
            {
                ScriptDefinition script = await ResolveAsync(access, command, null, waiting.Token).ConfigureAwait(false);
                return await RunAsync(engine, context, command, script, slot, created, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Run a transaction with scripts for an engine that can undo it. From here to the commit a kill ends it, and the time limit of
        /// its scripts ends its waits for locks, whichever attempt it is at.
        /// </summary>
        /// <typeparam name="T">Result type.</typeparam>
        /// <param name="request">The transaction. Its scripts have been resolved.</param>
        /// <param name="work">Runs all attempts.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        /// <exception cref="ScriptLimitException">It was killed, or its time is over. It has been undone.</exception>
        internal async Task<T> RunBatchAsync<T>(DataTypeTransactionRequest request, Func<ScriptBatchRun, Task<T>> work, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(work);
            long created = Stopwatch.GetTimestamp();
            ScriptBatch? batch = null;
            ScriptLimits limits = Limits(null);
            List<ScriptControl> controls = new List<ScriptControl>();
            foreach (DataTypeTransactionEntry entry in request.Entries)
            {
                if (!(entry.Command is ScriptCommand command) || command.Prepared == null || command.Batch == null) continue;
                if (batch == null) limits = Limits(entry.Context.Scripts);
                batch = command.Batch;
                command.Control = new ScriptControl(entry.Context.Scripts!.Scope, entry.Context.Container.Id, command.Prepared.Function?.Name, command.Command, true, created)
                {
                    ReachesOtherDatabases = command.ReachesOtherDatabases,
                    Batch = batch
                };
                controls.Add(command.Control);
            }

            using ScriptBatchRun run = new ScriptBatchRun(controls, limits.MaxDuration, token);
            if (batch != null)
            {
                batch.Run = run;
                batch.Remaining(limits.MaxDuration);
            }
            foreach (ScriptControl control in controls) _Running[control] = true;
            try
            {
                return await work(run).ConfigureAwait(false);
            }
            catch (OperationCanceledException e) when (!(e is ScriptLimitException) && run.WaitToken.IsCancellationRequested && !token.IsCancellationRequested)
            {
                ScriptOutcomeEnum outcome = run.IsKilled ? ScriptOutcomeEnum.Killed : ScriptOutcomeEnum.TimeLimit;
                throw new ScriptLimitException(new ScriptResult(CommandReply.Error(ScriptHost.StopMessage(outcome, limits)), outcome), e);
            }
            finally
            {
                foreach (ScriptControl control in controls) _Running.TryRemove(control, out bool _);
                if (batch != null) batch.Run = null;
                run.Effects.Show();
            }
        }

        /// <summary>
        /// Find or compile the script of a command. The caller has a slot.
        /// </summary>
        /// <param name="access">Caller.</param>
        /// <param name="command">Command.</param>
        /// <param name="batch">Scripts that earlier commands of the same transaction load, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Script.</returns>
        /// <exception cref="CommandException">The script is not valid or not known.</exception>
        internal async Task<ScriptDefinition> ResolveAsync(ScriptAccess access, ScriptCommand command, ScriptBatch? batch, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(access);
            ArgumentNullException.ThrowIfNull(command);
            ScriptDefinition script = await FindAsync(access, command, batch, token).ConfigureAwait(false);
            // Decided once: a transaction takes its locks by this before the script runs.
            command.ExclusiveReason = script.Code.ExclusiveReason ?? (_Settings.SharedPathEnabled ? ScriptSharingLimits.ExclusiveReason(script.Code, command.Script.Keys, command.Script.Arguments) : "Resp.Scripting.SharedPathEnabled is off");
            // In a transaction it cannot be stopped and run again, so only what the analysis bounds may share there.
            if (batch != null && command.ExclusiveReason == null && script.Code.BuildsTexts) command.ExclusiveReason = "it works on texts in a transaction";
            return script;
        }

        /// <summary>
        /// <c>SCRIPT LOAD</c>.
        /// </summary>
        /// <param name="access">Caller.</param>
        /// <param name="source">Source.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The script.</returns>
        /// <exception cref="CommandException">The script is not valid, or there is no room for it.</exception>
        internal async Task<ScriptDefinition> LoadAsync(ScriptAccess access, byte[] source, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(access);
            ArgumentNullException.ThrowIfNull(source);
            using (ScriptSlot slot = await EnterAsync(access, token).ConfigureAwait(false))
            {
                return await StoreAsync(access.Scope, source, true, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Compile a script without storing it. The caller has a slot.
        /// </summary>
        /// <param name="source">Source.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Script.</returns>
        /// <exception cref="CommandException">The script is not valid.</exception>
        internal ScriptDefinition Compile(byte[] source, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(source);
            if (source.Length > _Settings.MaxScriptBytes) throw new CommandException("ERR the script has " + source.Length + " bytes; the limit is " + _Settings.MaxScriptBytes + " (Resp.Scripting.MaxScriptBytes)");
            return _Host.Compile(source, Limits(null), token);
        }

        /// <summary>
        /// <c>SCRIPT EXISTS</c>.
        /// </summary>
        /// <param name="access">Caller.</param>
        /// <param name="shas">SHA-1s as the caller wrote them.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Whether each exists, in order.</returns>
        internal async Task<List<bool>> ExistsAsync(ScriptAccess access, IReadOnlyList<byte[]> shas, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(access);
            ArgumentNullException.ThrowIfNull(shas);
            List<string?> names = new List<string?>(shas.Count);
            HashSet<string> wanted = new HashSet<string>(StringComparer.Ordinal);
            foreach (byte[] text in shas)
            {
                string? sha = NormalizeSha(text);
                names.Add(sha);
                if (sha != null) wanted.Add(sha);
            }

            HashSet<string>? stored = _Store == null || wanted.Count == 0 ? null : await _Store.ExistingAsync(access.Scope, wanted, token).ConfigureAwait(false);
            List<bool> exist = new List<bool>(names.Count);
            foreach (string? sha in names) exist.Add(sha != null && (stored != null ? stored.Contains(sha) : Cache.Contains(access.Scope, sha)));
            return exist;
        }

        /// <summary>
        /// <c>SCRIPT FLUSH</c>.
        /// </summary>
        /// <param name="access">Caller.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task FlushAsync(ScriptAccess access, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(access);
            if (_Store != null) await _Store.FlushAsync(access.Scope, token).ConfigureAwait(false);
            Cache.Flush(access.Scope);
            if (_Cluster != null) await _Cluster.SendFlushAsync(access.Scope, token).ConfigureAwait(false);
        }

        /// <summary>
        /// <c>SCRIPT KILL</c> and <c>FUNCTION KILL</c>, on every node.
        /// </summary>
        /// <param name="access">Caller.</param>
        /// <param name="containerId">The container that the caller has selected.</param>
        /// <param name="functions">Whether to stop functions instead of scripts.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The most important result.</returns>
        internal async Task<ScriptKillResultEnum> KillAsync(ScriptAccess access, string containerId, bool functions, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(access);
            ScriptKillResultEnum here = KillLocal(access.Scope, containerId, functions);
            if (_Cluster == null) return here;
            ScriptKillResultEnum elsewhere = await _Cluster.KillAsync(access.Scope, containerId, functions, token).ConfigureAwait(false);
            return elsewhere > here ? elsewhere : here;
        }

        /// <summary>
        /// Stop the scripts of a scope that run in a container, or may reach it, and have passed the busy threshold.
        /// </summary>
        /// <param name="scope">Script scope.</param>
        /// <param name="containerId">Container.</param>
        /// <param name="functions">Whether to stop functions instead of scripts.</param>
        /// <returns>The most important result.</returns>
        internal ScriptKillResultEnum KillLocal(string scope, string containerId, bool functions)
        {
            ArgumentNullException.ThrowIfNull(scope);
            ArgumentNullException.ThrowIfNull(containerId);
            TimeSpan threshold = TimeSpan.FromMilliseconds(_Settings.BusyReplyThresholdMs);
            ScriptKillResultEnum result = ScriptKillResultEnum.None;
            foreach (KeyValuePair<ScriptControl, bool> entry in _Running)
            {
                ScriptControl script = entry.Key;
                if (!String.Equals(script.Scope, scope, StringComparison.Ordinal) || script.FunctionName != null != functions) continue;
                if (!script.ReachesOtherDatabases && !String.Equals(script.ContainerId, containerId, StringComparison.Ordinal)) continue;
                if (script.Elapsed < threshold) continue;
                ScriptKillResultEnum one = script.Kill();
                if (one > result) result = one;
            }
            return result;
        }

        /// <summary>
        /// The function of a scope that has run longest on this node, for <c>FUNCTION STATS</c>.
        /// </summary>
        /// <param name="scope">Script scope.</param>
        /// <returns>The function, or null when none runs.</returns>
        internal ScriptControl? RunningFunction(string scope)
        {
            ArgumentNullException.ThrowIfNull(scope);
            ScriptControl? longest = null;
            foreach (KeyValuePair<ScriptControl, bool> entry in _Running)
            {
                ScriptControl one = entry.Key;
                if (one.FunctionName == null || !one.IsActive || !String.Equals(one.Scope, scope, StringComparison.Ordinal)) continue;
                if (longest == null || one.Elapsed > longest.Elapsed) longest = one;
            }
            return longest;
        }

        /// <summary>
        /// Load every <c>.lua</c> file of a directory as a function library, in the order of their names.
        /// </summary>
        /// <param name="access">Caller.</param>
        /// <param name="directory">Directory.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>How many were loaded.</returns>
        /// <exception cref="InvalidOperationException">The directory does not exist, or a file is not a valid library. The message
        /// names it.</exception>
        internal async Task<int> LoadDirectoryAsync(ScriptAccess access, string directory, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(access);
            ArgumentException.ThrowIfNullOrEmpty(directory);
            if (!Directory.Exists(directory)) throw new InvalidOperationException("Resp.Scripting.FunctionDirectory '" + directory + "' does not exist.");
            string[] files = Directory.GetFiles(directory, "*.lua");
            Array.Sort(files, StringComparer.Ordinal);
            using (ScriptSlot slot = await EnterAsync(access, token).ConfigureAwait(false))
            {
                foreach (string file in files)
                {
                    try
                    {
                        List<FunctionLibrary> library = new List<FunctionLibrary> { await Functions.CompileAsync(await File.ReadAllBytesAsync(file, token).ConfigureAwait(false), Limits(access), token).ConfigureAwait(false) };
                        await Functions.ChangeAsync(access.Scope, catalog => catalog.With(library, false), token).ConfigureAwait(false);
                    }
                    catch (Exception e) when (e is CommandException || e is IOException || e is UnauthorizedAccessException)
                    {
                        throw new InvalidOperationException("The function library '" + file + "' could not be loaded: " + e.Message, e);
                    }
                }
            }
            return files.Length;
        }

        /// <summary>
        /// The limits of one script, from the settings and the caller's own.
        /// </summary>
        /// <param name="access">Caller, or null for the settings only.</param>
        /// <returns>Limits.</returns>
        internal ScriptLimits Limits(ScriptAccess? access)
        {
            TimeSpan duration = _Settings.MaxDurationMs == 0 ? TimeSpan.MaxValue : TimeSpan.FromMilliseconds(_Settings.MaxDurationMs);
            TimeSpan? own = access?.Context?.MaxDuration;
            return new ScriptLimits
            {
                MaxDuration = own < duration ? own.Value : duration,
                AllowLog = access?.Context?.AllowLog ?? true,
                MaxMemoryBytes = _Settings.MaxMemoryBytes,
                MaxCommands = _Settings.MaxCommandsPerScript,
                MaxReplyDepth = _Settings.MaxReplyDepth,
                Pool = Admission.Memory
            };
        }

        #endregion

        #region Private-Methods

        private static int Concurrency(ScriptingSettings settings)
        {
            return settings.MaxConcurrent == 0 ? Environment.ProcessorCount : settings.MaxConcurrent;
        }

        private static CommandException Unknown()
        {
            ScriptTelemetry.RecordLookup(ScriptTelemetry.LookupMiss);
            return new CommandException(NoScript);
        }

        private static string? NormalizeSha(byte[] text)
        {
            if (text.Length != 40) return null;
            foreach (byte b in text)
            {
                if (!Char.IsAsciiHexDigit((char)b)) return null;
            }
            return Encoding.ASCII.GetString(text).ToLowerInvariant();
        }

        private async Task<ScriptDefinition> FindAsync(ScriptAccess access, ScriptCommand command, ScriptBatch? batch, CancellationToken token)
        {
            byte[] text = command.Script.Script;
            if (command.IsFunction)
            {
                FunctionCatalog catalog = batch?.Functions ?? await Functions.CurrentAsync(access.Scope, token).ConfigureAwait(false);
                if (batch != null) batch.Functions = catalog;
                ScriptDefinition? function = await Functions.FindAsync(access.Scope, catalog, Encoding.Latin1.GetString(text), Limits(access), token).ConfigureAwait(false);
                if (function == null) throw new CommandException(FunctionService.NotFound);
                if (command.ArgumentError != null) throw command.ArgumentError;
                return function;
            }
            if (!command.IsSha)
            {
                ScriptDefinition evaluated = await StoreAsync(access.Scope, text, false, token).ConfigureAwait(false);
                batch?.Add(evaluated);
                return evaluated;
            }

            string? sha = NormalizeSha(text);
            if (sha == null) throw Unknown();
            ScriptDefinition? script = batch?.Find(sha);
            if (script != null) return script;
            if (batch != null && batch.IsFlushed) throw Unknown();

            script = Cache.Find(access.Scope, sha, _StoreInterval, out bool stale);
            if (script != null && (_Store == null || !stale))
            {
                ScriptTelemetry.RecordLookup(ScriptTelemetry.LookupHit);
                return script;
            }
            if (_Store == null) throw Unknown();
            byte[]? source = await _Store.ReadAsync(access.Scope, sha, token).ConfigureAwait(false);
            if (source == null)
            {
                Cache.Remove(access.Scope, sha);
                throw Unknown();
            }
            ScriptTelemetry.RecordLookup(ScriptTelemetry.LookupStored);
            script ??= Compile(source, token);
            Cache.Add(access.Scope, script, false, _Settings.MaxCachedScripts, _Settings.MaxCacheBytes);
            return script;
        }

        private async Task<ScriptDefinition> StoreAsync(string scope, byte[] source, bool loaded, CancellationToken token)
        {
            string sha = ScriptHost.Sha(source);
            ScriptDefinition? script = Cache.Find(scope, sha, _StoreInterval, out bool stale);
            if (script != null && !loaded && (_Store == null || !stale))
            {
                ScriptTelemetry.RecordLookup(ScriptTelemetry.LookupHit);
                return script;
            }
            ScriptTelemetry.RecordLookup(ScriptTelemetry.LookupStored);

            script ??= Compile(source, token);
            bool stored = _Store == null || await _Store.StoreAsync(scope, sha, source, loaded, _Settings.MaxCachedScripts, _Settings.MaxCacheBytes, token).ConfigureAwait(false);
            if (stored) stored = Cache.Add(scope, script, loaded, _Settings.MaxCachedScripts, _Settings.MaxCacheBytes);
            if (!stored) throw new CommandException("ERR there is no room for another script; the loaded scripts use " + _Settings.MaxCacheBytes + " bytes (Resp.Scripting.MaxCacheBytes). Use SCRIPT FLUSH");
            return script;
        }

        private async Task<CommandReply> RunAsync(IDataTypeEngine engine, DataTypeContext context, ScriptCommand command, ScriptDefinition script, ScriptSlot? slot, long created, CancellationToken token)
        {
            // A transaction has one for all its scripts.
            bool inTransaction = slot == null;
            ScriptLimits limits = Limits(context.Scripts!);
            if (command.Batch != null)
            {
                TimeSpan left = command.Batch.Remaining(limits.MaxDuration);
                if (command.Batch.IsKilled || left < TimeSpan.FromMilliseconds(1))
                {
                    ScriptOutcomeEnum skipped = command.Batch.IsKilled ? ScriptOutcomeEnum.Killed : ScriptOutcomeEnum.TimeLimit;
                    ScriptResult none = new ScriptResult(CommandReply.Error(ScriptHost.StopMessage(skipped, limits)), skipped);
                    if (engine.Mode == ServerModeEnum.Durable) throw new ScriptLimitException(none, new OperationCanceledException());
                    return none.Reply;
                }
                limits.NominalDuration = limits.MaxDuration;
                limits.MaxDuration = left;
            }
            using CancellationTokenSource abandoned = CancellationTokenSource.CreateLinkedTokenSource(token);
            ScriptControl control = command.Control ?? new ScriptControl(context.Scripts!.Scope, context.Container.Id, script.Function?.Name, command.Command, engine.Mode == ServerModeEnum.Durable, created)
            {
                ReachesOtherDatabases = script.Code.ReachReason != null,
                // In a transaction that cannot be undone, the commands after the script still have to run.
                Abandon = inTransaction && engine.Mode != ServerModeEnum.Durable ? null : () => _ = abandoned.CancelAsync()
            };
            ScriptCall call = new ScriptCall(script, context)
            {
                Keys = command.Script.Keys,
                Arguments = command.Script.Arguments,
                ReadOnly = command.IsReadOnly,
                Limits = limits,
                Policy = context.Scripts!.Policy,
                Control = control,
                InTransaction = inTransaction,
                Slot = slot,
                Effects = command.Batch?.Run?.Effects,
                IsShared = command.IsShared
            };
            using Activity? activity = PepperXTelemetry.StartActivity(ScriptTelemetry.SpanName);
            ScriptResult? result = null;
            string outcome = "failed";
            _Running[control] = true;
            if (command.Control != null) command.Batch!.Running = control;
            try
            {
                using (CancellationTokenRegistration closing = context.Closing.Register(control.Disconnect))
                {
                    result = await _Host.ExecuteAsync(engine, call, abandoned.Token).ConfigureAwait(false);
                }
                outcome = OutcomeName(result.Outcome, control);
                if (command.Batch != null && result.Outcome == ScriptOutcomeEnum.Killed && !control.IsDisconnected) command.Batch.IsKilled = true;
                context.ScriptReplies?.Add(Admission, context.Scripts!.Scope, result.ReplyBytes);
                return result.Reply;
            }
            catch (ScriptLimitException e)
            {
                result = e.Result;
                outcome = OutcomeName(result.Outcome, control);
                throw;
            }
            catch (ScriptBusyException)
            {
                outcome = "busy";
                throw;
            }
            catch (OperationCanceledException) when (control.IsDisconnected)
            {
                outcome = "disconnected";
                throw;
            }
            finally
            {
                // The whole transaction has put in the others, and removes them.
                if (command.Control != null) command.Batch!.Running = null;
                else _Running.TryRemove(control, out bool _);
                TimeSpan elapsed = Stopwatch.GetElapsedTime(created);
                if (call.Effects != null) call.Effects.AddRun(outcome, elapsed, result?.Commands ?? 0);
                else ScriptTelemetry.RecordRun(outcome, elapsed, control.Waited, result?.Commands ?? 0, result?.Attempts ?? 1);
                if (activity != null)
                {
                    activity.SetTag("pepperx.script.sha", script.Sha);
                    if (script.Function != null) activity.SetTag("pepperx.script.function", script.Function.Name);
                    if (engine.Mode != ServerModeEnum.Durable)
                    {
                        // Why it held the whole database, so that its author can change that.
                        string? reason = command.ExclusiveReason ?? call.ExclusiveReason;
                        activity.SetTag("pepperx.script.shared", reason == null);
                        if (reason != null) activity.SetTag("pepperx.script.exclusive_reason", reason);
                    }
                    activity.SetTag("pepperx.outcome", outcome);
                    activity.SetTag("pepperx.script.commands", result?.Commands ?? 0);
                    activity.SetTag("pepperx.script.attempts", result?.Attempts ?? 1);
                }
            }
        }

        private static string OutcomeName(ScriptOutcomeEnum outcome, ScriptControl control)
        {
            switch (outcome)
            {
                case ScriptOutcomeEnum.Completed: return "completed";
                case ScriptOutcomeEnum.Error: return "error";
                case ScriptOutcomeEnum.TimeLimit: return "time_limit";
                case ScriptOutcomeEnum.MemoryLimit: return "memory_limit";
                case ScriptOutcomeEnum.CommandLimit: return "command_limit";
                default: return control.IsDisconnected ? "disconnected" : "killed";
            }
        }

        #endregion
    }
}
