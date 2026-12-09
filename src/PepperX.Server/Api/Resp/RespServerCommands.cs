namespace PepperX.Server.Api.Resp
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;

    /// <summary>
    /// The connection and server commands the RESP layer answers itself: <c>PING</c>, <c>ECHO</c>, <c>HELLO</c>,
    /// <c>AUTH</c>, <c>SELECT</c>, <c>QUIT</c>, <c>RESET</c>, <c>TIME</c>, <c>LASTSAVE</c>, <c>INFO</c>,
    /// <c>CLIENT</c>, <c>COMMAND</c>, and <c>CONFIG</c>, with Redis 8.12.1's replies and error texts, and PepperX's
    /// own <c>PEPPERX.SELECT</c>. Every other command goes through the shared data-type parser and the engine.
    /// </summary>
    public sealed class RespServerCommands
    {
        #region Public-Members

        /// <summary>
        /// The commands answered here, each with its implemented subcommands (empty for a plain command).
        /// </summary>
        public static IReadOnlyDictionary<string, IReadOnlyList<string>> Names => _Names;

        /// <summary>
        /// Metadata of the commands answered here that Redis does not ship (<c>PEPPERX.SELECT</c>), by lower-case
        /// name, for the command table.
        /// </summary>
        public static IReadOnlyDictionary<string, RespExtensionCommand> Extensions => _Extensions;

        /// <summary>
        /// The error <c>PEPPERX.SELECT</c> replies for a name that breaks the container naming rules.
        /// </summary>
        internal const string InvalidContainerName = "ERR invalid container name: use 3 to 63 lowercase letters, digits, or hyphens, starting and ending with a letter or digit";

        #endregion

        #region Private-Members

        private static readonly Dictionary<string, IReadOnlyList<string>> _Names = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            { "ping", Array.Empty<string>() },
            { "echo", Array.Empty<string>() },
            { "hello", Array.Empty<string>() },
            { "auth", Array.Empty<string>() },
            { "select", Array.Empty<string>() },
            { "quit", Array.Empty<string>() },
            { "reset", Array.Empty<string>() },
            { "time", Array.Empty<string>() },
            { "lastsave", Array.Empty<string>() },
            { "info", Array.Empty<string>() },
            { "client", new string[] { "id", "getname", "setname", "info", "list", "no-evict", "no-touch", "setinfo", "unblock", "help" } },
            { "command", new string[] { "count", "docs", "info", "list", "getkeys", "getkeysandflags", "help" } },
            { "config", new string[] { "get", "set", "resetstat", "help" } },
            { "multi", Array.Empty<string>() },
            { "exec", Array.Empty<string>() },
            { "discard", Array.Empty<string>() },
            { "watch", Array.Empty<string>() },
            { "unwatch", Array.Empty<string>() },
            { "subscribe", Array.Empty<string>() },
            { "psubscribe", Array.Empty<string>() },
            { "ssubscribe", Array.Empty<string>() },
            { "unsubscribe", Array.Empty<string>() },
            { "punsubscribe", Array.Empty<string>() },
            { "sunsubscribe", Array.Empty<string>() },
            { "publish", Array.Empty<string>() },
            { "spublish", Array.Empty<string>() },
            { "pubsub", new string[] { "channels", "numsub", "numpat", "shardchannels", "shardnumsub", "help" } },
            { "pepperx.select", Array.Empty<string>() }
        };

        private static readonly Dictionary<string, RespExtensionCommand> _Extensions = new Dictionary<string, RespExtensionCommand>(StringComparer.Ordinal)
        {
            {
                "pepperx.select",
                new RespExtensionCommand(
                    "pepperx.select",
                    2,
                    new string[] { "loading", "stale", "fast" },
                    new string[] { "@fast", "@connection" },
                    "Changes the selected container to a named PepperX container.",
                    "connection",
                    "O(1)",
                    new string[] { "container" })
            }
        };

        private readonly RespProtocolHandler _Handler;
        private readonly RespConfigCommands _Config;
        private readonly RespInfoBuilder _Info;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="handler">The RESP handler.</param>
        internal RespServerCommands(RespProtocolHandler handler)
        {
            _Handler = handler ?? throw new ArgumentNullException(nameof(handler));
            _Config = new RespConfigCommands(handler);
            _Info = new RespInfoBuilder(handler);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Run a server command (arity and subcommand already checked by dispatch).
        /// </summary>
        /// <param name="spec">The command or subcommand.</param>
        /// <param name="args">Arguments, index 0 being the command name.</param>
        /// <param name="state">Connection.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Reply.</returns>
        public async Task<CommandReply> ExecuteAsync(RespCommandSpec spec, IReadOnlyList<byte[]> args, RespConnectionState state, CancellationToken token)
        {
            switch (spec.Name)
            {
                case "ping":
                    if (args.Count > 2) return CommandReply.Error(PepperX.Core.DataTypes.Engine.RedisErrors.WrongArgumentCount("ping"));
                    return args.Count > 1 ? CommandReply.Bulk(args[1]) : CommandReply.Simple("PONG");
                case "echo":
                    return CommandReply.Bulk(args[1]);
                case "hello":
                    return Hello(args, state);
                case "auth":
                    return Auth(args);
                case "select":
                    return Select(args, state);
                case "pepperx.select":
                    return SelectContainer(args, state);
                case "quit":
                    state.CloseRequested = true;
                    return CommandReply.Ok;
                case "reset":
                    state.Reset();
                    return CommandReply.Simple("RESET");
                case "time":
                    return Time();
                case "lastsave":
                    return CommandReply.Int(new DateTimeOffset(_Handler.StartedUtc).ToUnixTimeSeconds());
                case "info":
                    return await _Info.InfoAsync(args, state, token).ConfigureAwait(false);
                case "config|get":
                    return _Config.Get(args);
                case "config|set":
                    return _Config.Set(args);
                case "config|resetstat":
                    _Handler.Statistics.Reset();
                    _Handler.Store?.Statistics.Reset();
                    return CommandReply.Ok;
                case "config|help":
                    return RespConfigCommands.Help();
                case "command":
                    return AllInfo();
                case "command|count":
                    return CommandReply.Int(_Handler.Table.Count);
                case "command|info":
                    return CommandInfo(args);
                case "command|docs":
                    return CommandDocs(args);
                case "command|list":
                    return CommandList(args);
                case "command|getkeys":
                    return GetKeys(args, false);
                case "command|getkeysandflags":
                    return GetKeys(args, true);
                case "command|help":
                    return CommandHelp();
                case "client|id":
                    return CommandReply.Int(state.Id);
                case "client|getname":
                    return state.Name.Length == 0 ? CommandReply.Nil : CommandReply.Bulk(state.Name);
                case "client|setname":
                    return SetName(Text(args[2]), state);
                case "client|info":
                    return Verbatim(RespClientLine.Format(state, _Handler.Mode) );
                case "client|list":
                    return ClientList(args, state);
                case "client|no-evict":
                    return OnOff(args, (bool on) => state.NoEvict = on);
                case "client|no-touch":
                    return OnOff(args, (bool on) => state.NoTouch = on);
                case "client|setinfo":
                    return SetInfo(args, state);
                case "client|help":
                    return ClientHelp();
                default:
                    throw new CommandException(RedisErrors.UnknownCommand(spec.Name, Array.Empty<string>()));
            }
        }

        #endregion

        #region Private-Methods-Connection

        private CommandReply Hello(IReadOnlyList<byte[]> args, RespConnectionState state)
        {
            bool? resp3 = null;
            string? setName = null;
            if (args.Count > 1)
            {
                long version;
                if (!Int64.TryParse(Text(args[1]), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out version)) return CommandReply.Error("ERR Protocol version is not an integer or out of range");
                if (version < 2 || version > 3) return CommandReply.Error("NOPROTO unsupported protocol version");
                resp3 = version == 3;

                for (int i = 2; i < args.Count; i++)
                {
                    string option = Text(args[i]);
                    int remaining = args.Count - i - 1;
                    if (String.Equals(option, "AUTH", StringComparison.OrdinalIgnoreCase) && remaining >= 2)
                    {
                        CommandReply? authError = CheckCredentials(Text(args[i + 1]));
                        if (authError != null) return authError;
                        i += 2;
                    }
                    else if (String.Equals(option, "SETNAME", StringComparison.OrdinalIgnoreCase) && remaining >= 1)
                    {
                        setName = Text(args[i + 1]);
                        if (!ValidName(setName)) return CommandReply.Error("ERR Client names cannot contain spaces, newlines or special characters.");
                        i += 1;
                    }
                    else
                    {
                        return CommandReply.Error("ERR Syntax error in HELLO option '" + option + "'");
                    }
                }
            }

            if (resp3.HasValue) state.Resp3 = resp3.Value;
            if (setName != null) state.Name = setName;

            List<KeyValuePair<CommandReply, CommandReply>> map = new List<KeyValuePair<CommandReply, CommandReply>>
            {
                Pair("server", CommandReply.Bulk("redis")),
                Pair("version", CommandReply.Bulk(RespInfoBuilder.RedisVersion)),
                Pair("proto", CommandReply.Int(state.Resp3 ? 3 : 2)),
                Pair("id", CommandReply.Int(state.Id)),
                Pair("mode", CommandReply.Bulk("standalone")),
                Pair("role", CommandReply.Bulk("master")),
                Pair("modules", CommandReply.EmptyArray)
            };
            return CommandReply.MapOf(map);
        }

        private static CommandReply Auth(IReadOnlyList<byte[]> args)
        {
            // PepperX's RESP listener has no password: Redis's default user with nopass, which accepts any password
            // for "default" and refuses other users.
            if (args.Count == 2) return CommandReply.Error("ERR AUTH <password> called without any password configured for the default user. Are you sure your configuration is correct?");
            if (args.Count > 3) return CommandReply.Error(RedisErrors.Syntax);
            CommandReply? error = CheckCredentials(Text(args[1]));
            return error ?? CommandReply.Ok;
        }

        private static CommandReply? CheckCredentials(string user)
        {
            if (String.Equals(user, "default", StringComparison.Ordinal)) return null;
            return CommandReply.Error("WRONGPASS invalid username-password pair or user is disabled.");
        }

        private CommandReply Select(IReadOnlyList<byte[]> args, RespConnectionState state)
        {
            long index;
            if (!Int64.TryParse(Text(args[1]), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out index)) return CommandReply.Error(RedisErrors.NotInteger);
            if (index < 0 || index >= _Handler.Settings.Resp.DatabaseCount) return CommandReply.Error(RedisErrors.DatabaseIndexOutOfRange);
            state.DatabaseIndex = (int)index;
            state.ContainerName = null;
            return CommandReply.Ok;
        }

        private static CommandReply SelectContainer(IReadOnlyList<byte[]> args, RespConnectionState state)
        {
            // The container is not looked up here: like SELECT n, it is created on the first command that uses it.
            string name = Text(args[1]);
            if (!Container.IsValidName(name)) return CommandReply.Error(InvalidContainerName);
            // Keeping the instance for a repeated name keeps the connection's resolved container cached.
            if (!String.Equals(state.ContainerName, name, StringComparison.Ordinal)) state.ContainerName = name;
            return CommandReply.Ok;
        }

        private static CommandReply Time()
        {
            long micros = (DateTime.UtcNow.Ticks - DateTime.UnixEpoch.Ticks) / 10;
            return CommandReply.Arr(
                CommandReply.Bulk((micros / 1_000_000).ToString(CultureInfo.InvariantCulture)),
                CommandReply.Bulk((micros % 1_000_000).ToString(CultureInfo.InvariantCulture)));
        }

        #endregion

        #region Private-Methods-Client

        private static CommandReply SetName(string name, RespConnectionState state)
        {
            if (!ValidName(name)) return CommandReply.Error("ERR Client names cannot contain spaces, newlines or special characters.");
            state.Name = name;
            return CommandReply.Ok;
        }

        private CommandReply ClientList(IReadOnlyList<byte[]> args, RespConnectionState state)
        {
            HashSet<long>? ids = null;
            for (int i = 2; i < args.Count; i++)
            {
                string option = Text(args[i]);
                if (String.Equals(option, "TYPE", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
                {
                    string type = Text(args[i + 1]).ToLowerInvariant();
                    if (type != "normal" && type != "master" && type != "replica" && type != "slave" && type != "pubsub") return CommandReply.Error("ERR Unknown client type '" + Text(args[i + 1]) + "'");
                    if (type != "normal") return Verbatim(String.Empty);
                    i++;
                }
                else if (String.Equals(option, "ID", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
                {
                    ids = new HashSet<long>();
                    for (int j = i + 1; j < args.Count; j++)
                    {
                        long id;
                        if (!Int64.TryParse(Text(args[j]), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out id) || id <= 0) return CommandReply.Error("ERR Invalid client ID");
                        ids.Add(id);
                    }
                    break;
                }
                else
                {
                    return CommandReply.Error(RedisErrors.Syntax);
                }
            }

            List<RespConnectionState> all = new List<RespConnectionState>(_Handler.Connections);
            all.Sort((RespConnectionState a, RespConnectionState b) => a.Id.CompareTo(b.Id));
            StringBuilder sb = new StringBuilder();
            foreach (RespConnectionState c in all)
            {
                if (ids != null && !ids.Contains(c.Id)) continue;
                sb.Append(RespClientLine.Format(c, _Handler.Mode));
            }
            return Verbatim(sb.ToString());
        }

        private static CommandReply OnOff(IReadOnlyList<byte[]> args, Action<bool> apply)
        {
            string value = Text(args[2]);
            if (String.Equals(value, "on", StringComparison.OrdinalIgnoreCase)) apply(true);
            else if (String.Equals(value, "off", StringComparison.OrdinalIgnoreCase)) apply(false);
            else return CommandReply.Error(RedisErrors.Syntax);
            return CommandReply.Ok;
        }

        private static CommandReply SetInfo(IReadOnlyList<byte[]> args, RespConnectionState state)
        {
            string attribute = Text(args[2]);
            string value = Text(args[3]);
            bool isName = String.Equals(attribute, "lib-name", StringComparison.OrdinalIgnoreCase);
            bool isVersion = String.Equals(attribute, "lib-ver", StringComparison.OrdinalIgnoreCase);
            if (!isName && !isVersion) return CommandReply.Error("ERR Unrecognized option '" + attribute + "'");
            if (!ValidName(value)) return CommandReply.Error("ERR " + attribute.ToLowerInvariant() + " cannot contain spaces, newlines or special characters.");
            if (isName) state.LibraryName = value;
            else state.LibraryVersion = value;
            return CommandReply.Ok;
        }

        private static CommandReply ClientHelp()
        {
            return DataTypeCommandParser.HelpReply("CLIENT", new string[]
            {
                "GETNAME",
                "    Return the name of the current connection.",
                "ID",
                "    Return the ID of the current connection.",
                "INFO",
                "    Return information about the current client connection.",
                "LIST [options ...]",
                "    Return information about client connections. Options:",
                "    * TYPE (NORMAL|MASTER|REPLICA|PUBSUB)",
                "      Return clients of specified type.",
                "    * ID <client-id> [<client-id> ...]",
                "      Return clients of specified IDs only.",
                "SETNAME <name>",
                "    Assign the name <name> to the current connection.",
                "SETINFO <option> <value>",
                "    Set client meta attr. Options are:",
                "    * LIB-NAME: the client lib name.",
                "    * LIB-VER: the client lib version.",
                "NO-EVICT (ON|OFF)",
                "    Protect current client connection from eviction.",
                "NO-TOUCH (ON|OFF)",
                "    Will not touch LRU/LFU stats when this mode is on."
            });
        }

        #endregion

        #region Private-Methods-Command

        private CommandReply AllInfo()
        {
            List<CommandReply> items = new List<CommandReply>();
            foreach (RespCommandSpec c in _Handler.Table.Commands) items.Add(c.Info);
            return CommandReply.Arr(items);
        }

        private CommandReply CommandInfo(IReadOnlyList<byte[]> args)
        {
            if (args.Count == 2) return AllInfo();
            List<CommandReply> items = new List<CommandReply>();
            for (int i = 2; i < args.Count; i++)
            {
                RespCommandSpec? c = _Handler.Table.Find(Text(args[i]));
                items.Add(c == null ? CommandReply.Nil : c.Info);
            }
            return CommandReply.Arr(items);
        }

        private CommandReply CommandDocs(IReadOnlyList<byte[]> args)
        {
            List<KeyValuePair<CommandReply, CommandReply>> entries = new List<KeyValuePair<CommandReply, CommandReply>>();
            if (args.Count == 2)
            {
                foreach (RespCommandSpec c in _Handler.Table.Commands)
                {
                    if (c.Docs != null) entries.Add(new KeyValuePair<CommandReply, CommandReply>(CommandReply.Bulk(c.RedisName), c.Docs));
                }
                return CommandReply.MapOf(entries);
            }
            for (int i = 2; i < args.Count; i++)
            {
                RespCommandSpec? c = _Handler.Table.Find(Text(args[i]));
                if (c == null || c.Docs == null) continue;
                entries.Add(new KeyValuePair<CommandReply, CommandReply>(CommandReply.Bulk(c.RedisName), c.Docs));
            }
            return CommandReply.MapOf(entries);
        }

        private CommandReply CommandList(IReadOnlyList<byte[]> args)
        {
            string? filter = null;
            string? value = null;
            if (args.Count > 2)
            {
                if (args.Count != 5 || !String.Equals(Text(args[2]), "FILTERBY", StringComparison.OrdinalIgnoreCase)) return CommandReply.Error(RedisErrors.Syntax);
                filter = Text(args[3]).ToUpperInvariant();
                value = Text(args[4]);
                if (filter != "MODULE" && filter != "ACLCAT" && filter != "PATTERN") return CommandReply.Error(RedisErrors.Syntax);
            }

            List<CommandReply> names = new List<CommandReply>();
            foreach (RespCommandSpec c in _Handler.Table.AllWithSubcommands())
            {
                if (filter == "MODULE" && !String.Equals(c.Module, value, StringComparison.Ordinal)) continue;
                if (filter == "ACLCAT" && !HasCategory(c, value!)) continue;
                if (filter == "PATTERN" && !GlobPattern.IsMatch(Encoding.UTF8.GetBytes(value!), Encoding.UTF8.GetBytes(c.Name), true)) continue;
                names.Add(CommandReply.Bulk(c.RedisName));
            }
            return CommandReply.Arr(names);
        }

        private static bool HasCategory(RespCommandSpec spec, string category)
        {
            string wanted = "@" + category;
            foreach (string c in spec.AclCategories)
            {
                if (String.Equals(c, wanted, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private CommandReply GetKeys(IReadOnlyList<byte[]> args, bool withFlags)
        {
            List<byte[]> command = new List<byte[]>();
            for (int i = 2; i < args.Count; i++) command.Add(args[i]);
            RespCommandSpec? spec = _Handler.Table.Find(Text(command[0]));
            if (spec == null) return CommandReply.Error("ERR Invalid command specified");
            if (spec.Subcommands.Count > 0 && command.Count >= 2)
            {
                RespCommandSpec? sub = spec.FindSubcommand(Text(command[1]));
                if (sub != null) spec = sub;
            }
            if (!spec.AcceptsArgumentCount(command.Count)) return CommandReply.Error("ERR Invalid number of arguments specified for command");
            if (spec.KeySpecs.Count == 0 && !spec.HasFlag("movablekeys")) return CommandReply.Error("ERR The command has no key arguments");

            // Key specs in order. A complete spec finds its keys itself; an incomplete or unknown one (Redis
            // then runs the command's own key extraction) takes the parsed command's keys no complete spec found,
            // with that spec's flags. When a complete spec fails, everything comes from the parsed command.
            List<CommandReply> keys = new List<CommandReply>();
            List<string>? parsedKeys = null;
            HashSet<string> found = new HashSet<string>(StringComparer.Ordinal);
            bool fallback = spec.KeySpecs.Count == 0;
            List<RespKeySpec> order = new List<RespKeySpec>();
            List<List<int>?> located = new List<List<int>?>();
            foreach (RespKeySpec ks in spec.KeySpecs)
            {
                order.Add(ks);
                if (ks.Incomplete || ks.BeginSearchType == "unknown" || ks.FindKeysType == "unknown")
                {
                    located.Add(null);
                    continue;
                }
                List<int> positions = new List<int>();
                if (!ks.TryFindKeys(command, positions))
                {
                    fallback = true;
                    break;
                }
                foreach (int p in positions) found.Add(RedisKeyCodec.Decode(command[p]));
                located.Add(positions);
            }

            if (fallback || located.Contains(null)) parsedKeys = ParsedKeys(command);

            if (fallback)
            {
                IReadOnlyList<string> flags = spec.KeySpecs.Count > 0 ? spec.KeySpecs[0].Flags : Array.Empty<string>();
                foreach (string k in parsedKeys ?? new List<string>()) keys.Add(KeyEntry(RedisKeyCodec.Encode(k), flags, withFlags));
            }
            else
            {
                for (int n = 0; n < order.Count; n++)
                {
                    List<int>? positions = located[n];
                    if (positions != null)
                    {
                        foreach (int p in positions) keys.Add(KeyEntry(command[p], order[n].Flags, withFlags));
                        continue;
                    }
                    foreach (string k in parsedKeys ?? new List<string>())
                    {
                        if (found.Contains(k)) continue;
                        found.Add(k);
                        keys.Add(KeyEntry(RedisKeyCodec.Encode(k), order[n].Flags, withFlags));
                    }
                }
            }

            if (keys.Count == 0) return CommandReply.Error("ERR Invalid arguments specified for command");
            IReadOnlyList<string>? variable = VariableFlags(spec.Name, command);
            if (withFlags && variable != null)
            {
                List<CommandReply> resolved = new List<CommandReply>();
                foreach (CommandReply entry in keys) resolved.Add(KeyEntry(entry.Items![0].Bytes!, variable, true));
                keys = resolved;
            }
            return CommandReply.Arr(keys);
        }

        private static List<string>? ParsedKeys(IReadOnlyList<byte[]> command)
        {
            // Redis falls back to the command's own key extraction; PepperX parses the command and asks it.
            try
            {
                List<ReadOnlyMemory<byte>> memory = new List<ReadOnlyMemory<byte>>();
                foreach (byte[] a in command) memory.Add(a);
                DataTypeCommand parsed = DataTypeCommandParser.Parse(memory);
                return new List<string>(parsed.Keys);
            }
            catch (CommandException)
            {
                return null;
            }
        }

        private static IReadOnlyList<string>? VariableFlags(string name, IReadOnlyList<byte[]> command)
        {
            // Commands whose key flags carry variable_flags: Redis resolves them from the arguments.
            if (name == "set")
            {
                for (int i = 3; i < command.Count; i++)
                {
                    if (String.Equals(Text(command[i]), "get", StringComparison.OrdinalIgnoreCase)) return new string[] { "RW", "access", "update" };
                }
                return new string[] { "OW", "update" };
            }
            if (name == "bitfield")
            {
                for (int i = 2; i < command.Count; i++)
                {
                    string word = Text(command[i]);
                    if (String.Equals(word, "set", StringComparison.OrdinalIgnoreCase) || String.Equals(word, "incrby", StringComparison.OrdinalIgnoreCase)) return new string[] { "RW", "access", "update" };
                }
                return new string[] { "RO", "access" };
            }
            return null;
        }

        private static CommandReply KeyEntry(byte[] key, IReadOnlyList<string> flags, bool withFlags)
        {
            if (!withFlags) return CommandReply.Bulk(key);
            List<CommandReply> f = new List<CommandReply>();
            foreach (string flag in flags)
            {
                // Spec-level flags that describe the search, not the key, are not reported per key.
                if (flag == "incomplete" || flag == "variable_flags") continue;
                f.Add(CommandReply.Simple(flag));
            }
            return CommandReply.Arr(CommandReply.Bulk(key), CommandReply.SetOf(f));
        }

        private static CommandReply CommandHelp()
        {
            return DataTypeCommandParser.HelpReply("COMMAND", new string[]
            {
                "(no subcommand)",
                "    Return details about all Redis commands.",
                "COUNT",
                "    Return the total number of commands in this Redis server.",
                "LIST",
                "    Return a list of all commands in this Redis server.",
                "INFO [<command-name> ...]",
                "    Return details about multiple Redis commands.",
                "    If no command names are given, documentation details for all",
                "    commands are returned.",
                "DOCS [<command-name> ...]",
                "    Return documentation details about multiple Redis commands.",
                "    If no command names are given, documentation details for all",
                "    commands are returned.",
                "GETKEYS <full-command>",
                "    Return the keys from a full Redis command.",
                "GETKEYSANDFLAGS <full-command>",
                "    Return the keys and the access flags from a full Redis command."
            });
        }

        #endregion

        #region Private-Methods-Helpers

        private static KeyValuePair<CommandReply, CommandReply> Pair(string key, CommandReply value)
        {
            return new KeyValuePair<CommandReply, CommandReply>(CommandReply.Bulk(key), value);
        }

        private static CommandReply Verbatim(string text)
        {
            return CommandReply.Verbatim("txt", text);
        }

        private static string Text(byte[] bytes)
        {
            return Encoding.UTF8.GetString(bytes);
        }

        private static bool ValidName(string name)
        {
            // Redis allows printable ASCII from '!' to '~' only.
            foreach (char c in name)
            {
                if (c < '!' || c > '~') return false;
            }
            return true;
        }

        #endregion
    }
}
