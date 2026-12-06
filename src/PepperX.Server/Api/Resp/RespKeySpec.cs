namespace PepperX.Server.Api.Resp
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;

    /// <summary>
    /// One Redis key specification (the <c>key_specs</c> element of <c>COMMAND INFO</c>): where the search for keys
    /// begins (an argument index or a keyword) and how keys are found from there (a range or a key count). Used for
    /// <c>COMMAND GETKEYS</c> and <c>COMMAND GETKEYSANDFLAGS</c>, following Redis's <c>getKeysUsingKeySpecs</c>.
    /// Immutable.
    /// </summary>
    public sealed class RespKeySpec
    {
        #region Public-Members

        /// <summary>
        /// Key flags as Redis reports them (<c>RW</c>, <c>access</c>, <c>update</c>, ...).
        /// </summary>
        public IReadOnlyList<string> Flags { get; }

        /// <summary>
        /// Begin-search type: <c>index</c>, <c>keyword</c>, or <c>unknown</c>.
        /// </summary>
        public string BeginSearchType { get; }

        /// <summary>
        /// For <c>index</c>: the argument index of the first key.
        /// </summary>
        public int BeginIndex { get; }

        /// <summary>
        /// For <c>keyword</c>: the keyword that precedes the keys.
        /// </summary>
        public string Keyword { get; }

        /// <summary>
        /// For <c>keyword</c>: where the keyword search starts (negative counts from the end, searching backwards).
        /// </summary>
        public int StartFrom { get; }

        /// <summary>
        /// Find-keys type: <c>range</c>, <c>keynum</c>, or <c>unknown</c>.
        /// </summary>
        public string FindKeysType { get; }

        /// <summary>
        /// For <c>range</c>: index of the last key relative to the first (negative counts from the end).
        /// </summary>
        public int LastKey { get; }

        /// <summary>
        /// Step between keys.
        /// </summary>
        public int KeyStep { get; }

        /// <summary>
        /// For <c>range</c> with a negative last key: divides the remaining arguments (for example 2 for
        /// <c>MSET</c>'s key and value pairs).
        /// </summary>
        public int Limit { get; }

        /// <summary>
        /// For <c>keynum</c>: index of the key count relative to the begin-search result.
        /// </summary>
        public int KeyNumIndex { get; }

        /// <summary>
        /// For <c>keynum</c>: index of the first key relative to the begin-search result.
        /// </summary>
        public int FirstKey { get; }

        /// <summary>
        /// Whether Redis marks the spec incomplete (the command's own key extraction is needed).
        /// </summary>
        public bool Incomplete => HasFlag("incomplete");

        #endregion

        #region Constructors-and-Factories

        private RespKeySpec(IReadOnlyList<string> flags, string beginType, int beginIndex, string keyword, int startFrom, string findType, int lastKey, int keyStep, int limit, int keyNumIndex, int firstKey)
        {
            Flags = flags;
            BeginSearchType = beginType;
            BeginIndex = beginIndex;
            Keyword = keyword;
            StartFrom = startFrom;
            FindKeysType = findType;
            LastKey = lastKey;
            KeyStep = keyStep;
            Limit = limit;
            KeyNumIndex = keyNumIndex;
            FirstKey = firstKey;
        }

        /// <summary>
        /// Read a key spec from its <c>COMMAND INFO</c> map.
        /// </summary>
        /// <param name="map">The key spec reply (a map).</param>
        /// <returns>Key spec.</returns>
        public static RespKeySpec FromReply(CommandReply map)
        {
            if (map == null) throw new ArgumentNullException(nameof(map));
            List<string> flags = new List<string>();
            string beginType = "unknown";
            int beginIndex = 0;
            string keyword = String.Empty;
            int startFrom = 0;
            string findType = "unknown";
            int lastKey = 0;
            int keyStep = 1;
            int limit = 0;
            int keyNumIndex = 0;
            int firstKey = 0;

            foreach (KeyValuePair<CommandReply, CommandReply> entry in Entries(map))
            {
                string name = entry.Key.AsString() ?? String.Empty;
                if (name == "flags")
                {
                    foreach (CommandReply f in entry.Value.Items ?? Array.Empty<CommandReply>()) flags.Add(f.AsString() ?? String.Empty);
                }
                else if (name == "begin_search")
                {
                    Dictionary<string, CommandReply> begin = ToDictionary(entry.Value);
                    beginType = begin["type"].AsString() ?? "unknown";
                    Dictionary<string, CommandReply> spec = ToDictionary(begin["spec"]);
                    if (beginType == "index") beginIndex = (int)spec["index"].Integer;
                    else if (beginType == "keyword")
                    {
                        keyword = spec["keyword"].AsString() ?? String.Empty;
                        startFrom = (int)spec["startfrom"].Integer;
                    }
                }
                else if (name == "find_keys")
                {
                    Dictionary<string, CommandReply> find = ToDictionary(entry.Value);
                    findType = find["type"].AsString() ?? "unknown";
                    Dictionary<string, CommandReply> spec = ToDictionary(find["spec"]);
                    if (findType == "range")
                    {
                        lastKey = (int)spec["lastkey"].Integer;
                        keyStep = (int)spec["keystep"].Integer;
                        limit = (int)spec["limit"].Integer;
                    }
                    else if (findType == "keynum")
                    {
                        keyNumIndex = (int)spec["keynumidx"].Integer;
                        firstKey = (int)spec["firstkey"].Integer;
                        keyStep = (int)spec["keystep"].Integer;
                    }
                }
            }

            return new RespKeySpec(flags, beginType, beginIndex, keyword, startFrom, findType, lastKey, keyStep, limit, keyNumIndex, firstKey);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether the spec carries a flag.
        /// </summary>
        /// <param name="flag">Flag, as Redis spells it.</param>
        /// <returns>True when present.</returns>
        public bool HasFlag(string flag)
        {
            foreach (string f in Flags)
            {
                if (String.Equals(f, flag, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>
        /// Find the argument indexes of the keys this spec describes, as Redis's <c>getKeysUsingKeySpecs</c> does.
        /// </summary>
        /// <param name="args">The full command (index 0 is the name).</param>
        /// <param name="indexes">Receives key indexes.</param>
        /// <returns>False when the arguments do not satisfy the spec (Redis's invalid-arguments case).</returns>
        public bool TryFindKeys(IReadOnlyList<byte[]> args, List<int> indexes)
        {
            if (args == null) throw new ArgumentNullException(nameof(args));
            if (indexes == null) throw new ArgumentNullException(nameof(indexes));
            int argc = args.Count;
            int first;

            if (BeginSearchType == "index")
            {
                first = BeginIndex;
            }
            else if (BeginSearchType == "keyword")
            {
                // Redis's loop: forward from startfrom up to (not including) the last argument, or backward from
                // argc + startfrom down to (not including) index 1.
                int start = StartFrom > 0 ? StartFrom : argc + StartFrom;
                int end = StartFrom > 0 ? argc - 1 : 1;
                first = -1;
                for (int i = start; i != end; i = start <= end ? i + 1 : i - 1)
                {
                    if (i >= argc || i < 1) break;
                    if (String.Equals(Encoding.UTF8.GetString(args[i]), Keyword, StringComparison.OrdinalIgnoreCase))
                    {
                        first = i + 1;
                        break;
                    }
                }
                if (first < 0) return true;
            }
            else
            {
                return true;
            }

            int last;
            int keyStep;
            if (FindKeysType == "range")
            {
                if (LastKey >= 0) last = first + LastKey;
                else if (Limit == 0) last = argc + LastKey;
                else last = first + ((argc - first) / Limit + LastKey);
                keyStep = KeyStep;
            }
            else if (FindKeysType == "keynum")
            {
                int countIndex = first + KeyNumIndex;
                if (countIndex >= argc) return false;
                long count;
                if (!Int64.TryParse(Encoding.UTF8.GetString(args[countIndex]), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out count) || count < 0) return false;
                first += FirstKey;
                last = first + (int)count - 1;
                keyStep = KeyStep;
            }
            else
            {
                return true;
            }

            if (keyStep <= 0) keyStep = 1;
            for (int i = first; i <= last; i += keyStep)
            {
                if (i >= argc || i < first) return false;
                indexes.Add(i);
            }
            return true;
        }

        #endregion

        #region Private-Methods

        private static IReadOnlyList<KeyValuePair<CommandReply, CommandReply>> Entries(CommandReply reply)
        {
            if (reply.Kind == CommandReplyKindEnum.Map) return reply.Entries!;
            List<KeyValuePair<CommandReply, CommandReply>> pairs = new List<KeyValuePair<CommandReply, CommandReply>>();
            IReadOnlyList<CommandReply> items = reply.Items ?? Array.Empty<CommandReply>();
            for (int i = 0; i + 1 < items.Count; i += 2) pairs.Add(new KeyValuePair<CommandReply, CommandReply>(items[i], items[i + 1]));
            return pairs;
        }

        private static Dictionary<string, CommandReply> ToDictionary(CommandReply reply)
        {
            Dictionary<string, CommandReply> d = new Dictionary<string, CommandReply>(StringComparer.Ordinal);
            foreach (KeyValuePair<CommandReply, CommandReply> e in Entries(reply)) d[e.Key.AsString() ?? String.Empty] = e.Value;
            return d;
        }

        #endregion
    }
}
