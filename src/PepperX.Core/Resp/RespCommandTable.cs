namespace PepperX.Core.Resp
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Reflection;
    using System.Text;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;

    /// <summary>
    /// The RESP command table: every command PepperX answers over RESP, with the pinned Redis's metadata for it.
    /// It is the union of the shared data-type table (<see cref="DataTypeCommandParser.Specs"/>, so a command
    /// registered there is dispatched, counted, and listed by <c>COMMAND</c> with no other change) and the
    /// connection and server commands the RESP layer answers itself. <c>COMMAND</c>, <c>COMMAND INFO</c>,
    /// <c>COMMAND DOCS</c>, <c>COMMAND COUNT</c>, <c>COMMAND LIST</c>, <c>COMMAND GETKEYS</c>, arity errors, and
    /// the <c>denyoom</c> check all read it. Metadata comes from the <c>COMMAND INFO</c> and <c>COMMAND DOCS</c>
    /// replies of Redis 8.12.1, embedded as RESP3 wire bytes (<c>tests/resp/capture_command_table.py</c>).
    /// </summary>
    public sealed class RespCommandTable
    {
        #region Public-Members

        /// <summary>
        /// Top-level commands, in table order.
        /// </summary>
        public IReadOnlyList<RespCommandSpec> Commands => _Commands;

        /// <summary>
        /// Number of top-level commands (<c>COMMAND COUNT</c>).
        /// </summary>
        public int Count => _Commands.Count;

        #endregion

        #region Private-Members

        private static readonly Lazy<Dictionary<string, CommandReply>> _RedisInfo = new Lazy<Dictionary<string, CommandReply>>(LoadInfo);
        private static readonly Lazy<Dictionary<string, CommandReply>> _RedisDocs = new Lazy<Dictionary<string, CommandReply>>(LoadDocs);

        private readonly List<RespCommandSpec> _Commands = new List<RespCommandSpec>();
        private readonly Dictionary<string, RespCommandSpec> _ByName = new Dictionary<string, RespCommandSpec>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, RespCommandSpec>.AlternateLookup<ReadOnlySpan<char>> _ByNameLookup;
        private static readonly int _MaxStackNameLength = 64;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Build the table from the shared data-type table and the RESP layer's own commands.
        /// </summary>
        /// <param name="serverCommands">Connection and server commands the RESP layer answers, by lower-case name,
        /// each with its implemented subcommands (short lower-case names; empty for a plain command).</param>
        /// <param name="dataTypeSpecs">Data-type commands, normally <see cref="DataTypeCommandParser.Specs"/>.</param>
        /// <param name="excluded">Data-type commands not served over RESP yet (lower-case names), or null.</param>
        /// <param name="extensions">Metadata of server commands Redis does not ship (<c>PEPPERX.SELECT</c>), by
        /// lower-case name, or null. A server command with neither Redis metadata nor an entry here gets a generic
        /// entry (arity -1, no flags).</param>
        /// <exception cref="ArgumentNullException"><paramref name="serverCommands"/> or <paramref name="dataTypeSpecs"/> is null.</exception>
        public RespCommandTable(IReadOnlyDictionary<string, IReadOnlyList<string>> serverCommands, IReadOnlyList<DataTypeCommandSpec> dataTypeSpecs, ICollection<string>? excluded = null, IReadOnlyDictionary<string, RespExtensionCommand>? extensions = null)
        {
            if (serverCommands == null) throw new ArgumentNullException(nameof(serverCommands));
            if (dataTypeSpecs == null) throw new ArgumentNullException(nameof(dataTypeSpecs));

            foreach (DataTypeCommandSpec spec in dataTypeSpecs)
            {
                string name = spec.Name.ToLowerInvariant();
                if (excluded != null && excluded.Contains(name)) continue;
                if (_ByName.ContainsKey(name)) continue;
                List<string> subNames = new List<string>();
                foreach (DataTypeCommandSpec sub in spec.Subcommands)
                {
                    string full = sub.Name.ToLowerInvariant();
                    int bar = full.IndexOf('|');
                    subNames.Add(bar >= 0 ? full.Substring(bar + 1) : full);
                }
                Add(Build(name, subNames, spec));
            }

            foreach (KeyValuePair<string, IReadOnlyList<string>> entry in serverCommands)
            {
                string name = entry.Key.ToLowerInvariant();
                if (excluded != null && excluded.Contains(name)) continue;
                if (_ByName.ContainsKey(name)) continue;
                RespExtensionCommand? extension;
                if (extensions != null && !RedisHasCommand(name) && extensions.TryGetValue(name, out extension) && extension != null)
                {
                    Add(BuildExtension(extension));
                    continue;
                }
                Add(Build(name, entry.Value, null));
            }

            _ByNameLookup = _ByName.GetAlternateLookup<ReadOnlySpan<char>>();
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Find a top-level command or a subcommand (<c>client|info</c>), ignoring case.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <returns>The command, or null when PepperX does not implement it.</returns>
        public RespCommandSpec? Find(string name)
        {
            if (String.IsNullOrEmpty(name)) return null;
            RespCommandSpec? spec;
            if (_ByName.TryGetValue(name, out spec)) return spec;
            return null;
        }

        /// <summary>
        /// Find a top-level command or a subcommand (<c>client|info</c>) by its name's bytes, ignoring case, without
        /// allocating for an ASCII name of up to 64 bytes.
        /// </summary>
        /// <param name="name">Name bytes.</param>
        /// <returns>The command, or null when PepperX does not implement it.</returns>
        public RespCommandSpec? Find(ReadOnlySpan<byte> name)
        {
            if (name.Length == 0) return null;
            if (name.Length > _MaxStackNameLength) return Find(Encoding.UTF8.GetString(name));
            Span<char> chars = stackalloc char[name.Length];
            for (int i = 0; i < name.Length; i++)
            {
                if (name[i] >= 0x80) return Find(Encoding.UTF8.GetString(name));
                chars[i] = (char)name[i];
            }
            RespCommandSpec? spec;
            if (_ByNameLookup.TryGetValue(chars, out spec)) return spec;
            return null;
        }

        /// <summary>
        /// Every command name, top-level commands and their subcommands, lower case (<c>COMMAND LIST</c>).
        /// </summary>
        /// <returns>Names.</returns>
        public List<RespCommandSpec> AllWithSubcommands()
        {
            List<RespCommandSpec> all = new List<RespCommandSpec>();
            foreach (RespCommandSpec c in _Commands)
            {
                all.Add(c);
                foreach (RespCommandSpec s in c.Subcommands) all.Add(s);
            }
            return all;
        }

        /// <summary>
        /// Whether the pinned Redis ships a command (top-level or <c>parent|sub</c>), ignoring case.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <returns>True when Redis 8.12.1 knows the command.</returns>
        public static bool RedisHasCommand(string name)
        {
            if (String.IsNullOrEmpty(name)) return false;
            return _RedisInfo.Value.ContainsKey(name.ToLowerInvariant());
        }

        #endregion

        #region Private-Methods

        private void Add(RespCommandSpec spec)
        {
            _Commands.Add(spec);
            _ByName[spec.Name] = spec;
            foreach (RespCommandSpec sub in spec.Subcommands) _ByName[sub.Name] = sub;
        }

        private static RespCommandSpec Build(string name, IReadOnlyList<string> subNames, DataTypeCommandSpec? dataTypeSpec)
        {
            CommandReply? info;
            _RedisInfo.Value.TryGetValue(name, out info);
            CommandReply? docs;
            _RedisDocs.Value.TryGetValue(name, out docs);

            List<RespCommandSpec> subs = new List<RespCommandSpec>();
            HashSet<string> implemented = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string s in subNames) implemented.Add(name + "|" + s.ToLowerInvariant());

            if (info == null)
            {
                foreach (string s in subNames)
                {
                    DataTypeCommandSpec? subSpec = null;
                    if (dataTypeSpec != null)
                    {
                        foreach (DataTypeCommandSpec candidate in dataTypeSpec.Subcommands)
                        {
                            if (String.Equals(candidate.Name, name + "|" + s, StringComparison.OrdinalIgnoreCase)) subSpec = candidate;
                        }
                    }
                    subs.Add(Synthesize(name + "|" + s.ToLowerInvariant(), subSpec, Array.Empty<RespCommandSpec>()));
                }
                return Synthesize(name, dataTypeSpec, subs);
            }

            // Subcommands as Redis lists them, limited to the implemented ones.
            IReadOnlyList<CommandReply> infoItems = info.Items!;
            List<CommandReply> keptSubInfo = new List<CommandReply>();
            foreach (CommandReply subInfo in infoItems[9].Items ?? Array.Empty<CommandReply>())
            {
                string subName = subInfo.Items![0].AsString() ?? String.Empty;
                if (!implemented.Contains(subName)) continue;
                keptSubInfo.Add(subInfo);
                CommandReply? subDocs = FindSubDocs(docs, subName);
                DataTypeCommandSpec? subSpec = null;
                if (dataTypeSpec != null)
                {
                    foreach (DataTypeCommandSpec candidate in dataTypeSpec.Subcommands)
                    {
                        if (String.Equals(candidate.Name, subName, StringComparison.OrdinalIgnoreCase)) subSpec = candidate;
                    }
                }
                subs.Add(FromInfo(subName, subInfo, subDocs, subSpec ?? dataTypeSpec, Array.Empty<RespCommandSpec>()));
            }

            // Redis replies an empty set for a command without subcommands and an array otherwise.
            CommandReply filteredInfo = info;
            if (infoItems[9].Items != null && infoItems[9].Items!.Count > 0)
            {
                List<CommandReply> rebuilt = new List<CommandReply>(infoItems);
                rebuilt[9] = keptSubInfo.Count > 0 ? CommandReply.Arr(keptSubInfo) : CommandReply.SetOf(Array.Empty<CommandReply>());
                filteredInfo = CommandReply.Arr(rebuilt);
            }
            CommandReply? filteredDocs = docs == null ? null : FilterDocs(docs, implemented);
            return FromInfo(name, filteredInfo, filteredDocs, dataTypeSpec, subs);
        }

        private static RespCommandSpec FromInfo(string name, CommandReply info, CommandReply? docs, DataTypeCommandSpec? dataTypeSpec, IReadOnlyList<RespCommandSpec> subs)
        {
            IReadOnlyList<CommandReply> items = info.Items!;
            int arity = (int)items[1].Integer;
            List<string> flags = Strings(items[2]);
            List<string> acl = Strings(items[6]);
            List<RespKeySpec> keySpecs = new List<RespKeySpec>();
            foreach (CommandReply ks in items[8].Items ?? Array.Empty<CommandReply>()) keySpecs.Add(RespKeySpec.FromReply(ks));
            string? module = null;
            if (docs != null)
            {
                CommandReply? m = Lookup(docs, "module");
                if (m != null) module = m.AsString();
            }
            return new RespCommandSpec(name, arity, flags, acl, keySpecs, subs, info, docs, dataTypeSpec, true, module);
        }

        private static RespCommandSpec Synthesize(string name, DataTypeCommandSpec? dataTypeSpec, IReadOnlyList<RespCommandSpec> subs)
        {
            // A command the pinned Redis does not ship: the entry is generated from the data-type table.
            List<string> flags = new List<string>();
            int arity = -1;
            if (dataTypeSpec != null)
            {
                arity = dataTypeSpec.Arity;
                if (dataTypeSpec.IsWrite) flags.Add("write");
                if ((dataTypeSpec.Flags & DataTypeCommandFlagsEnum.ReadOnly) != 0) flags.Add("readonly");
                if ((dataTypeSpec.Flags & DataTypeCommandFlagsEnum.DenyOom) != 0) flags.Add("denyoom");
                if (dataTypeSpec.IsBlocking) flags.Add("blocking");
                if ((dataTypeSpec.Flags & DataTypeCommandFlagsEnum.Fast) != 0) flags.Add("fast");
                if ((dataTypeSpec.Flags & DataTypeCommandFlagsEnum.MovableKeys) != 0) flags.Add("movablekeys");
            }
            List<CommandReply> flagReplies = new List<CommandReply>();
            foreach (string f in flags) flagReplies.Add(CommandReply.Simple(f));
            List<CommandReply> subInfo = new List<CommandReply>();
            foreach (RespCommandSpec s in subs) subInfo.Add(s.Info);
            CommandReply info = CommandReply.Arr(
                CommandReply.Bulk(name),
                CommandReply.Int(arity),
                CommandReply.SetOf(flagReplies),
                CommandReply.Zero,
                CommandReply.Zero,
                CommandReply.Zero,
                CommandReply.SetOf(Array.Empty<CommandReply>()),
                CommandReply.SetOf(Array.Empty<CommandReply>()),
                CommandReply.EmptyArray,
                subInfo.Count > 0 ? CommandReply.Arr(subInfo) : CommandReply.SetOf(Array.Empty<CommandReply>()));
            return new RespCommandSpec(name, arity, flags, Array.Empty<string>(), Array.Empty<RespKeySpec>(), subs, info, null, dataTypeSpec, false, null);
        }

        private static RespCommandSpec BuildExtension(RespExtensionCommand extension)
        {
            // A PepperX command Redis does not ship: COMMAND INFO and COMMAND DOCS entries in Redis's shapes.
            List<CommandReply> flagReplies = new List<CommandReply>();
            foreach (string f in extension.Flags) flagReplies.Add(CommandReply.Simple(f));
            List<CommandReply> aclReplies = new List<CommandReply>();
            foreach (string a in extension.AclCategories) aclReplies.Add(CommandReply.Simple(a));
            CommandReply info = CommandReply.Arr(
                CommandReply.Bulk(extension.Name),
                CommandReply.Int(extension.Arity),
                CommandReply.SetOf(flagReplies),
                CommandReply.Zero,
                CommandReply.Zero,
                CommandReply.Zero,
                CommandReply.SetOf(aclReplies),
                CommandReply.SetOf(Array.Empty<CommandReply>()),
                CommandReply.EmptyArray,
                CommandReply.SetOf(Array.Empty<CommandReply>()));

            List<CommandReply> arguments = new List<CommandReply>();
            foreach (string argument in extension.Arguments)
            {
                arguments.Add(CommandReply.MapOf(new List<KeyValuePair<CommandReply, CommandReply>>
                {
                    DocsEntry("name", CommandReply.Bulk(argument)),
                    DocsEntry("type", CommandReply.Bulk("string")),
                    DocsEntry("display_text", CommandReply.Bulk(argument))
                }));
            }
            List<KeyValuePair<CommandReply, CommandReply>> docs = new List<KeyValuePair<CommandReply, CommandReply>>
            {
                DocsEntry("summary", CommandReply.Bulk(extension.Summary)),
                DocsEntry("group", CommandReply.Bulk(extension.Group)),
                DocsEntry("complexity", CommandReply.Bulk(extension.Complexity))
            };
            if (arguments.Count > 0) docs.Add(DocsEntry("arguments", CommandReply.Arr(arguments)));

            return new RespCommandSpec(extension.Name, extension.Arity, new List<string>(extension.Flags), new List<string>(extension.AclCategories), Array.Empty<RespKeySpec>(), Array.Empty<RespCommandSpec>(), info, CommandReply.MapOf(docs), null, false, null);
        }

        private static KeyValuePair<CommandReply, CommandReply> DocsEntry(string key, CommandReply value)
        {
            return new KeyValuePair<CommandReply, CommandReply>(CommandReply.Bulk(key), value);
        }

        private static CommandReply? FindSubDocs(CommandReply? docs, string subName)
        {
            if (docs == null) return null;
            CommandReply? subs = Lookup(docs, "subcommands");
            if (subs == null) return null;
            return Lookup(subs, subName);
        }

        private static CommandReply FilterDocs(CommandReply docs, HashSet<string> implemented)
        {
            List<KeyValuePair<CommandReply, CommandReply>> entries = new List<KeyValuePair<CommandReply, CommandReply>>();
            foreach (KeyValuePair<CommandReply, CommandReply> e in docs.Entries!)
            {
                if (e.Key.AsString() != "subcommands")
                {
                    entries.Add(e);
                    continue;
                }
                List<KeyValuePair<CommandReply, CommandReply>> subs = new List<KeyValuePair<CommandReply, CommandReply>>();
                foreach (KeyValuePair<CommandReply, CommandReply> s in e.Value.Entries!)
                {
                    if (implemented.Contains(s.Key.AsString() ?? String.Empty)) subs.Add(s);
                }
                entries.Add(new KeyValuePair<CommandReply, CommandReply>(e.Key, CommandReply.MapOf(subs)));
            }
            return CommandReply.MapOf(entries);
        }

        private static CommandReply? Lookup(CommandReply map, string key)
        {
            if (map.Entries == null) return null;
            foreach (KeyValuePair<CommandReply, CommandReply> e in map.Entries)
            {
                if (String.Equals(e.Key.AsString(), key, StringComparison.Ordinal)) return e.Value;
            }
            return null;
        }

        private static List<string> Strings(CommandReply reply)
        {
            List<string> list = new List<string>();
            foreach (CommandReply r in reply.Items ?? Array.Empty<CommandReply>()) list.Add(r.AsString() ?? String.Empty);
            return list;
        }

        private static Dictionary<string, CommandReply> LoadInfo()
        {
            Dictionary<string, CommandReply> map = new Dictionary<string, CommandReply>(StringComparer.OrdinalIgnoreCase);
            CommandReply all = RespReplyReader.Parse(ReadResource("PepperX.Core.Resp.command-info.resp3"));
            foreach (CommandReply entry in all.Items!)
            {
                if (entry.IsNull) continue;
                string name = entry.Items![0].AsString() ?? String.Empty;
                map[name] = entry;
                foreach (CommandReply sub in entry.Items[9].Items ?? Array.Empty<CommandReply>())
                {
                    map[sub.Items![0].AsString() ?? String.Empty] = sub;
                }
            }
            return map;
        }

        private static Dictionary<string, CommandReply> LoadDocs()
        {
            Dictionary<string, CommandReply> map = new Dictionary<string, CommandReply>(StringComparer.OrdinalIgnoreCase);
            CommandReply all = RespReplyReader.Parse(ReadResource("PepperX.Core.Resp.command-docs.resp3"));
            foreach (KeyValuePair<CommandReply, CommandReply> e in all.Entries!)
            {
                map[e.Key.AsString() ?? String.Empty] = e.Value;
            }
            return map;
        }

        private static byte[] ReadResource(string name)
        {
            Assembly assembly = typeof(RespCommandTable).Assembly;
            using (Stream? stream = assembly.GetManifestResourceStream(name))
            {
                if (stream == null) throw new InvalidOperationException("Embedded resource " + name + " is missing.");
                using (MemoryStream ms = new MemoryStream())
                {
                    stream.CopyTo(ms);
                    return ms.ToArray();
                }
            }
        }

        #endregion
    }
}
