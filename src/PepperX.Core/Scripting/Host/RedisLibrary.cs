namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Resp;
    using PepperX.Core.Scripting.Lua;
    using PepperX.Core.Scripting.Lua.Internal;
    using PepperX.Core.Scripting.Lua.Runtime;

    /// <summary>
    /// The global table <c>redis</c>. Its functions work on the <see cref="ScriptRun"/> that the host puts in
    /// <see cref="LuaGlobalState.HostData"/>.
    /// </summary>
    internal sealed class RedisLibrary
    {
        #region Private-Members

        private const string _NoArguments = "ERR Please specify at least one argument for this redis lib call";
        private const string _BadArgument = "ERR Lua redis lib command arguments must be strings or integers";
        private const int _MaxLogLength = 1024;
        private const int _ReplicationFlags = 3;

        private readonly string _Version;
        private readonly int _VersionNumber;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="redisVersion">The version that <c>INFO</c> reports, such as <c>8.12.1</c>.</param>
        internal RedisLibrary(string redisVersion)
        {
            Version version = Version.Parse(redisVersion);
            _Version = redisVersion;
            _VersionNumber = (version.Major << 16) | (version.Minor << 8) | version.Build;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Add the table to a new state, before its globals become read-only.
        /// </summary>
        /// <param name="state">Lua state.</param>
        internal void Open(LuaState state)
        {
            ArgumentNullException.ThrowIfNull(state);
            LuaTable table = new LuaTable();
            Add(table, "call", (LuaFunctionExecutionContext context, CancellationToken token) => CallAsync(context, true, token));
            Add(table, "pcall", (LuaFunctionExecutionContext context, CancellationToken token) => CallAsync(context, false, token));
            Add(table, "error_reply", (LuaFunctionExecutionContext context, CancellationToken token) => ReplyTable(context, "err"));
            Add(table, "status_reply", (LuaFunctionExecutionContext context, CancellationToken token) => ReplyTable(context, "ok"));
            Add(table, "sha1hex", Sha1Hex);
            Add(table, "log", Log);
            Add(table, "setresp", SetResp);
            Add(table, "set_repl", SetReplication);
            Add(table, "replicate_commands", (LuaFunctionExecutionContext context, CancellationToken token) => new ValueTask<int>(context.Return(true)));
            Add(table, "breakpoint", (LuaFunctionExecutionContext context, CancellationToken token) => new ValueTask<int>(context.Return(false)));
            Add(table, "debug", (LuaFunctionExecutionContext context, CancellationToken token) => new ValueTask<int>(context.Return()));
            Add(table, "acl_check_cmd", CheckCommand);
            table["LOG_DEBUG"] = 0;
            table["LOG_VERBOSE"] = 1;
            table["LOG_NOTICE"] = 2;
            table["LOG_WARNING"] = 3;
            table["REPL_NONE"] = 0;
            table["REPL_AOF"] = 1;
            table["REPL_SLAVE"] = 2;
            table["REPL_REPLICA"] = 2;
            table["REPL_ALL"] = _ReplicationFlags;
            table["REDIS_VERSION"] = _Version;
            table["REDIS_VERSION_NUM"] = _VersionNumber;
            state.Environment["redis"] = table;
        }

        #endregion

        #region Private-Methods

        private static void Add(LuaTable table, string name, Func<LuaFunctionExecutionContext, CancellationToken, ValueTask<int>> function)
        {
            table[name] = new LuaFunction(name, function);
        }

        private static ScriptRun Run(LuaFunctionExecutionContext context)
        {
            return context.State.GlobalState.HostData as ScriptRun ?? throw new InvalidOperationException("No script is running on this state.");
        }

        private static LuaRuntimeException Raise(LuaFunctionExecutionContext context, string message)
        {
            // Redis raises a table, so the text gets no position. Level 0 says so.
            return new LuaRuntimeException(context.State, ScriptReplies.Single("err", message, context.State.Budget), 0);
        }

        private static async ValueTask<int> CallAsync(LuaFunctionExecutionContext context, bool raise, CancellationToken token)
        {
            ScriptRun run = Run(context);
            LuaBudget budget = context.State.Budget;
            string? problem;
            long held;
            List<byte[]>? args = Arguments(context, out problem, out held);
            if (args == null)
            {
                if (raise) throw Raise(context, problem!);
                return context.Return(ScriptReplies.Single("err", problem!, budget));
            }

            CommandReply reply = await run.ExecuteAsync(args, token).ConfigureAwait(false);
            budget.Release(held);
            LuaValue value = ScriptReplies.ToLua(reply, run.Resp3, budget);
            if (!reply.IsError) return context.Return(value);
            value.Read<LuaTable>()["ignore_error_stats_update"] = true;
            if (raise) throw new LuaRuntimeException(context.State, value, 0);
            return context.Return(value);
        }

        private static List<byte[]>? Arguments(LuaFunctionExecutionContext context, out string? problem, out long held)
        {
            held = 0;
            ReadOnlySpan<LuaValue> values = context.Arguments;
            problem = _NoArguments;
            if (values.Length == 0) return null;
            problem = _BadArgument;
            List<byte[]> args = new List<byte[]>(values.Length);
            foreach (LuaValue value in values)
            {
                // One call can pass the same long string many times, and each time is a copy. An error ends the run or is caught by
                // the script, so release what is held before it returns.
                long size = 32 + (value.TryReadString(out string text) ? text.Length : 0);
                held += size;
                context.State.Budget.Hold(size);
                if (!ScriptReplies.TryEncode(value, out byte[] bytes))
                {
                    context.State.Budget.Release(held);
                    return null;
                }
                args.Add(bytes);
            }
            problem = null;
            return args;
        }

        private static ValueTask<int> ReplyTable(LuaFunctionExecutionContext context, string field)
        {
            LuaBudget budget = context.State.Budget;
            if (context.ArgumentCount != 1 || !context.Arguments[0].TryReadString(out string text))
                return new ValueTask<int>(context.Return(ScriptReplies.Single("err", "ERR wrong number or type of arguments", budget)));
            if (field == "err")
            {
                // The first word of an error is its code. A leading '-' belongs to the protocol.
                if (text.StartsWith('-')) text = text.Substring(1);
                if (!text.Contains(' ')) text = "ERR " + text;
                budget.ChargeString(text.Length);
            }
            return new ValueTask<int>(context.Return(ScriptReplies.Single(field, text, budget)));
        }

        private static ValueTask<int> Sha1Hex(LuaFunctionExecutionContext context, CancellationToken token)
        {
            if (context.ArgumentCount != 1) throw Raise(context, "ERR wrong number of arguments");
            LuaValue value = context.Arguments[0];
            string text = value.Type == LuaValueType.String || value.Type == LuaValueType.Number ? value.ToLuaString(context.State.Platform.NumberFormat) : String.Empty;
            context.State.Budget.Charge(64 + text.Length);
            return new ValueTask<int>(context.Return(Convert.ToHexStringLower(SHA1.HashData(Encoding.Latin1.GetBytes(text)))));
        }

        private static ValueTask<int> Log(LuaFunctionExecutionContext context, CancellationToken token)
        {
            if (context.ArgumentCount < 2) throw Raise(context, "ERR redis.log() requires two arguments or more.");
            if (!TryNumber(context.Arguments[0], out double level)) throw Raise(context, "ERR First argument must be a number (log level).");
            int number = LuaNumber.ToInt32(level);
            if (number < 0 || number > 3) throw Raise(context, "ERR Invalid log level.");

            StringBuilder message = new StringBuilder();
            for (int i = 1; i < context.ArgumentCount && message.Length < _MaxLogLength; i++)
            {
                LuaValue value = context.Arguments[i];
                if (value.Type != LuaValueType.String && value.Type != LuaValueType.Number) continue;
                if (message.Length > 0) message.Append(' ');
                AppendEscaped(message, value.ToLuaString(context.State.Platform.NumberFormat));
            }
            context.State.Budget.Spend(_MaxLogLength);
            ScriptRun run = Run(context);
            run.Server.Log(number, run.Script.Sha, message.ToString());
            return new ValueTask<int>(context.Return());
        }

        private static void AppendEscaped(StringBuilder message, string text)
        {
            foreach (char c in text)
            {
                if (message.Length >= _MaxLogLength)
                {
                    message.Append("...");
                    return;
                }
                // One character is one byte here. Other bytes than printable ASCII could forge a line or confuse a terminal.
                if (c >= ' ' && c <= '~' && c != '\\') message.Append(c);
                else message.Append("\\x").Append(((int)c).ToString("x2", CultureInfo.InvariantCulture));
            }
        }

        private static ValueTask<int> SetResp(LuaFunctionExecutionContext context, CancellationToken token)
        {
            if (context.ArgumentCount != 1) throw Raise(context, "ERR redis.setresp() requires one argument.");
            int version = TryNumber(context.Arguments[0], out double number) ? LuaNumber.ToInt32(number) : 0;
            if (version != 2 && version != 3) throw Raise(context, "ERR RESP version must be 2 or 3.");
            Run(context).Resp3 = version == 3;
            return new ValueTask<int>(context.Return());
        }

        private static ValueTask<int> SetReplication(LuaFunctionExecutionContext context, CancellationToken token)
        {
            if (context.ArgumentCount != 1) throw Raise(context, "ERR redis.set_repl() requires one argument.");
            int flags = TryNumber(context.Arguments[0], out double number) ? LuaNumber.ToInt32(number) : 0;
            if ((flags & ~_ReplicationFlags) != 0) throw Raise(context, "ERR Invalid replication flags. Use REPL_AOF, REPL_REPLICA, REPL_ALL or REPL_NONE.");
            return new ValueTask<int>(context.Return());
        }

        private static ValueTask<int> CheckCommand(LuaFunctionExecutionContext context, CancellationToken token)
        {
            List<byte[]>? args = Arguments(context, out string? problem, out long held);
            if (args == null) throw Raise(context, problem!);
            context.State.Budget.Release(held);
            ScriptRun run = Run(context);
            RespCommandSpec? spec = run.Find(args);
            if (spec == null) throw Raise(context, "ERR Invalid command passed to redis.acl_check_cmd()");
            if (!spec.AcceptsArgumentCount(args.Count)) throw Raise(context, "ERR Wrong number of args for redis.acl_check_cmd()");
            return new ValueTask<int>(context.Return(run.IsAllowed(spec)));
        }

        private static bool TryNumber(LuaValue value, out double number)
        {
            return value.TryReadDouble(out number);
        }

        #endregion
    }
}
