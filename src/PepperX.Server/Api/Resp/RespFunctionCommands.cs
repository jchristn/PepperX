namespace PepperX.Server.Api.Resp
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Resp;
    using PepperX.Core.Scripting.Functions;
    using PepperX.Core.Scripting.Host;

    /// <summary>
    /// <c>FUNCTION</c> and its subcommands.
    /// </summary>
    internal sealed class RespFunctionCommands
    {
        #region Private-Members

        private static readonly TimeSpan _MaxListTime = TimeSpan.FromSeconds(5);

        private readonly RespProtocolHandler _Handler;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="handler">RESP handler.</param>
        internal RespFunctionCommands(RespProtocolHandler handler)
        {
            _Handler = handler ?? throw new ArgumentNullException(nameof(handler));
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Run a command.
        /// </summary>
        /// <param name="spec">Command.</param>
        /// <param name="args">Arguments, index 0 being the command name.</param>
        /// <param name="state">Connection.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Reply.</returns>
        internal async Task<CommandReply> ExecuteAsync(RespCommandSpec spec, IReadOnlyList<byte[]> args, RespConnectionState state, CancellationToken token)
        {
            ScriptAccess access = _Handler.ScriptAccessFor(state);
            ScriptService service = access.Service;
            switch (spec.Name)
            {
                case "function|kill":
                    DataTypeContainer container = await _Handler.CurrentContainerAsync(state, token).ConfigureAwait(false);
                    return RespScriptCommands.KillReply(await service.KillAsync(access, container.Id, true, token).ConfigureAwait(false));
                case "function|help":
                    return Help();
                case "function":
                    return CommandReply.Error(RedisErrors.WrongArgumentCount("function"));
            }

            using (ScriptSlot slot = await service.EnterAsync(access, token).ConfigureAwait(false))
            {
                ScriptLimits limits = service.Limits(access);
                switch (spec.Name)
                {
                    case "function|stats":
                        return Stats(await service.Functions.CurrentAsync(access.Scope, token).ConfigureAwait(false), service.RunningFunction(access.Scope));
                    case "function|list":
                        return await ListAsync(access, args, limits, MemoryOf(state), token).ConfigureAwait(false);
                    case "function|dump":
                        byte[] payload = FunctionPayload.Encode((await service.Functions.CurrentAsync(access.Scope, token).ConfigureAwait(false)).Libraries.Values);
                        MemoryOf(state).Add(service.Admission, payload.Length);
                        return CommandReply.Bulk(payload);
                    default:
                        FunctionCatalog current = await service.Functions.CurrentAsync(access.Scope, token).ConfigureAwait(false);
                        FunctionEdit edit = await EditAsync(access, spec.Name, args, current, MemoryOf(state), token).ConfigureAwait(false);
                        await service.Functions.ChangeAsync(access.Scope, edit.Apply, token).ConfigureAwait(false);
                        return edit.Reply;
                }
            }
        }

        /// <summary>
        /// Apply a queued <c>FUNCTION</c> command to the libraries that later commands of the same transaction see. The command
        /// itself runs when its turn comes. The caller has a script slot.
        /// </summary>
        /// <param name="access">Caller.</param>
        /// <param name="name">Command name, or null.</param>
        /// <param name="args">Arguments, index 0 being the command name.</param>
        /// <param name="batch">The transaction.</param>
        /// <param name="memory">Counts what the command needs until the transaction has ended.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="CommandException">The command will fail.</exception>
        internal async Task PrepareAsync(ScriptAccess access, string? name, IReadOnlyList<byte[]> args, ScriptBatch batch, ScriptReplyMemory memory, CancellationToken token)
        {
            if (name != "function|load" && name != "function|delete" && name != "function|flush" && name != "function|restore") return;
            FunctionCatalog current = batch.Functions ?? await access.Service.Functions.CurrentAsync(access.Scope, token).ConfigureAwait(false);
            batch.Functions = current;
            FunctionCatalog changed = (await EditAsync(access, name, args, current, memory, token).ConfigureAwait(false)).Apply(current);
            foreach (FunctionLibrary library in changed.Libraries.Values)
            {
                if (current.Libraries.GetValueOrDefault(library.Name) != library && library.Code != null) batch.Count(library.Code);
            }
            batch.Functions = changed;
        }

        #endregion

        #region Private-Methods

        private static ScriptReplyMemory MemoryOf(RespConnectionState state)
        {
            return state.ScriptReplies ??= new ScriptReplyMemory();
        }

        private static bool Is(byte[] argument, string word)
        {
            return String.Equals(Encoding.UTF8.GetString(argument), word, StringComparison.OrdinalIgnoreCase);
        }

        private static CommandException Syntax(string subcommand)
        {
            return new CommandException("ERR unknown subcommand or wrong number of arguments for '" + subcommand + "'. Try FUNCTION HELP.");
        }

        private static async Task<FunctionEdit> EditAsync(ScriptAccess access, string name, IReadOnlyList<byte[]> args, FunctionCatalog current, ScriptReplyMemory memory, CancellationToken token)
        {
            ScriptService service = access.Service;
            ScriptLimits limits = service.Limits(access);
            switch (name)
            {
                case "function|load":
                    bool replace = false;
                    for (int i = 2; i < args.Count - 1; i++)
                    {
                        if (!Is(args[i], "replace")) throw new CommandException("ERR Unknown option given: " + Encoding.UTF8.GetString(args[i]));
                        replace = true;
                    }
                    byte[] source = args[args.Count - 1];
                    string library = FunctionLibraryHeader.Parse(source).Name;
                    if (!replace && current.Libraries.ContainsKey(library)) throw FunctionService.Exists(library);
                    List<FunctionLibrary> one = new List<FunctionLibrary> { await service.Functions.CompileAsync(source, limits, token).ConfigureAwait(false) };
                    return new FunctionEdit(CommandReply.Bulk(library), catalog => !replace && catalog.Libraries.ContainsKey(library) ? throw FunctionService.Exists(library) : catalog.With(one, replace));
                case "function|delete":
                    string doomed = Encoding.Latin1.GetString(args[2]);
                    return new FunctionEdit(CommandReply.Ok, catalog => catalog.Without(doomed));
                case "function|flush":
                    if (args.Count > 3) throw Syntax(Encoding.UTF8.GetString(args[1]));
                    if (args.Count == 3 && !Is(args[2], "sync") && !Is(args[2], "async")) throw new CommandException("ERR FUNCTION FLUSH only supports SYNC|ASYNC option");
                    return new FunctionEdit(CommandReply.Ok, catalog => catalog.Cleared());
                case "function|restore":
                    if (args.Count > 4) throw Syntax(Encoding.UTF8.GetString(args[1]));
                    FunctionRestorePolicyEnum policy = FunctionRestorePolicyEnum.Append;
                    if (args.Count == 4)
                    {
                        if (Is(args[3], "flush")) policy = FunctionRestorePolicyEnum.Flush;
                        else if (Is(args[3], "replace")) policy = FunctionRestorePolicyEnum.Replace;
                        else if (!Is(args[3], "append")) throw new CommandException("ERR Wrong restore policy given, value should be either FLUSH, APPEND or REPLACE.");
                    }
                    List<FunctionLibrary> restored = await service.Functions.DecodeAsync(args[2], limits, memory, service.Admission, token).ConfigureAwait(false);
                    return new FunctionEdit(CommandReply.Ok, catalog => FunctionService.Restored(catalog, restored, policy));
                default:
                    throw new ArgumentOutOfRangeException(nameof(name));
            }
        }

        private static async Task<CommandReply> ListAsync(ScriptAccess access, IReadOnlyList<byte[]> args, ScriptLimits limits, ScriptReplyMemory memory, CancellationToken token)
        {
            bool withCode = false;
            byte[]? pattern = null;
            for (int i = 2; i < args.Count; i++)
            {
                if (!withCode && Is(args[i], "withcode"))
                {
                    withCode = true;
                }
                else if (pattern == null && Is(args[i], "libraryname"))
                {
                    if (++i == args.Count) throw new CommandException("ERR library name argument was not given");
                    pattern = args[i];
                }
                else
                {
                    throw new CommandException("ERR Unknown argument " + Encoding.UTF8.GetString(args[i]));
                }
            }

            FunctionCatalog catalog = await access.Service.Functions.CurrentAsync(access.Scope, token).ConfigureAwait(false);
            List<CommandReply> libraries = new List<CommandReply>();
            long start = Stopwatch.GetTimestamp();
            foreach (FunctionLibrary stored in catalog.Libraries.Values)
            {
                if (pattern != null && !GlobPattern.IsMatch(pattern, Encoding.Latin1.GetBytes(stored.Name), true)) continue;
                FunctionLibrary library = stored;
                List<CommandReply> functions = new List<CommandReply>();
                if (library.Code == null && Stopwatch.GetElapsedTime(start) < _MaxListTime)
                {
                    try
                    {
                        library = await access.Service.Functions.CompiledAsync(access.Scope, stored, limits, token).ConfigureAwait(false);
                    }
                    catch (CommandException)
                    {
                        // Listed below with what the store knows, so that it can be found and deleted.
                    }
                }
                if (library.Code == null)
                {
                    foreach (string name in library.FunctionNames) functions.Add(Map("name", CommandReply.Bulk(name), "description", CommandReply.Nil, "flags", CommandReply.SetOf(new List<CommandReply>())));
                }
                memory.Add(access.Service.Admission, library.Size);
                foreach (ScriptDefinition script in library.Functions.Values)
                {
                    FunctionDefinition function = script.Function!;
                    functions.Add(Map(
                        "name", CommandReply.Bulk(function.Name),
                        "description", function.Description == null ? CommandReply.Nil : CommandReply.Bulk(Encoding.Latin1.GetBytes(function.Description)),
                        "flags", CommandReply.SetOf(FlagNames(function.Flags))));
                }
                libraries.Add(withCode
                    ? Map("library_name", CommandReply.Bulk(library.Name), "engine", CommandReply.Bulk("LUA"), "functions", CommandReply.Arr(functions), "library_code", CommandReply.Bulk(library.Source))
                    : Map("library_name", CommandReply.Bulk(library.Name), "engine", CommandReply.Bulk("LUA"), "functions", CommandReply.Arr(functions)));
            }
            return CommandReply.Arr(libraries);
        }

        private static List<CommandReply> FlagNames(ScriptFlagsEnum flags)
        {
            List<CommandReply> names = new List<CommandReply>();
            if ((flags & ScriptFlagsEnum.NoWrites) != 0) names.Add(CommandReply.Simple("no-writes"));
            if ((flags & ScriptFlagsEnum.AllowOom) != 0) names.Add(CommandReply.Simple("allow-oom"));
            if ((flags & ScriptFlagsEnum.AllowStale) != 0) names.Add(CommandReply.Simple("allow-stale"));
            if ((flags & ScriptFlagsEnum.NoCluster) != 0) names.Add(CommandReply.Simple("no-cluster"));
            if ((flags & ScriptFlagsEnum.AllowCrossSlotKeys) != 0) names.Add(CommandReply.Simple("allow-cross-slot-keys"));
            return names;
        }

        private static CommandReply Map(params object[] pairs)
        {
            List<KeyValuePair<CommandReply, CommandReply>> entries = new List<KeyValuePair<CommandReply, CommandReply>>(pairs.Length / 2);
            for (int i = 0; i < pairs.Length; i += 2) entries.Add(new KeyValuePair<CommandReply, CommandReply>(CommandReply.Bulk((string)pairs[i]), (CommandReply)pairs[i + 1]));
            return CommandReply.MapOf(entries);
        }

        private static CommandReply Stats(FunctionCatalog catalog, ScriptControl? running)
        {
            CommandReply current = CommandReply.Nil;
            if (running != null)
            {
                List<CommandReply> command = new List<CommandReply>(running.Command.Count);
                foreach (byte[] argument in running.Command) command.Add(CommandReply.Bulk(argument));
                current = Map("name", CommandReply.Bulk(running.FunctionName!), "command", CommandReply.Arr(command), "duration_ms", CommandReply.Int((long)running.Elapsed.TotalMilliseconds));
            }
            return Map(
                "running_script", current,
                "engines", Map("LUA", Map("libraries_count", CommandReply.Int(catalog.Libraries.Count), "functions_count", CommandReply.Int(catalog.FunctionCount))));
        }

        /// <summary>
        /// The reply to <c>HELP</c>. Needs no connection, so a script can ask for it.
        /// </summary>
        /// <returns>Reply.</returns>
        internal static CommandReply Help()
        {
            return DataTypeCommandParser.HelpReply("FUNCTION", new string[]
            {
                "LOAD [REPLACE] <FUNCTION CODE>",
                "    Create a new library with the given library name and code.",
                "DELETE <LIBRARY NAME>",
                "    Delete the given library.",
                "LIST [LIBRARYNAME PATTERN] [WITHCODE]",
                "    Return general information on all the libraries:",
                "    * Library name",
                "    * The engine used to run the Library",
                "    * Functions list",
                "    * Library code (if WITHCODE is given)",
                "    It also possible to get only function that matches a pattern using LIBRARYNAME argument.",
                "STATS",
                "    Return information about the current function running:",
                "    * Function name",
                "    * Command used to run the function",
                "    * Duration in MS that the function is running",
                "    If no function is running, return nil",
                "    In addition, returns a list of available engines.",
                "KILL",
                "    Kill the current running function.",
                "FLUSH [ASYNC|SYNC]",
                "    Delete all the libraries.",
                "    When called without the optional mode argument, the behavior is determined by the",
                "    lazyfree-lazy-user-flush configuration directive. Valid modes are:",
                "    * ASYNC: Asynchronously flush the libraries.",
                "    * SYNC: Synchronously flush the libraries.",
                "DUMP",
                "    Return a serialized payload representing the current libraries, can be restored using FUNCTION RESTORE command",
                "RESTORE <PAYLOAD> [FLUSH|APPEND|REPLACE]",
                "    Restore the libraries represented by the given payload, it is possible to give a restore policy to",
                "    control how to handle existing libraries (default APPEND):",
                "    * FLUSH: delete all existing libraries.",
                "    * APPEND: appends the restored libraries to the existing libraries. On collision, abort.",
                "    * REPLACE: appends the restored libraries to the existing libraries, On collision, replace the old",
                "      libraries with the new libraries (notice that even on this option there is a chance of failure",
                "      in case of functions name collision with another library)."
            });
        }

        #endregion
    }
}
