namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Text;
    using System.Text.RegularExpressions;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Exceptions;
    using Touchstone.Core;

    /// <summary>
    /// T-BIN-91 and T-BIN-93 (V020_PLAN.md Appendix A, M24-14): guards against a key turning into text outside
    /// <see cref="RedisKeyCodec"/>. T-BIN-91 scans the sources of <c>src/PepperX.Core</c> and <c>src/PepperX.Server</c>;
    /// T-BIN-93 takes every command of the parity fixtures, puts nasty-set keys at its key positions (from the reference
    /// Redis's <c>COMMAND</c> key specs), parses it with PepperX's command parser, and checks the parsed keys re-encode to
    /// exactly those bytes. Target independent: runs once.
    /// </summary>
    public static class BinaryKeyGuardSuite
    {
        #region Public-Members

        /// <summary>
        /// Suite identifier.
        /// </summary>
        public static string SuiteId => _SuiteId;

        /// <summary>
        /// The fewest distinct commands T-BIN-93 must check for the run to count (guards against a vacuous pass).
        /// </summary>
        public static int MinimumCheckedCommands { get; set; } = 150;

        #endregion

        #region Private-Members

        private static readonly string _SuiteId = "BinaryKeyGuards";

        private static readonly Regex _EncodingCall = new Regex(@"Encoding\.(UTF8|ASCII|Latin1)\.(GetBytes|GetString)\s*\(", RegexOptions.CultureInvariant);
        private static readonly Regex _ColumnRead = new Regex(@"GetString\s*\(", RegexOptions.CultureInvariant);
        private static readonly Regex _Identifier = new Regex(@"[A-Za-z_][A-Za-z0-9_]*", RegexOptions.CultureInvariant);
        private static readonly Regex _Literal = new Regex("@?\"(?:[^\"\\\\]|\\\\.)*\"|'(?:[^'\\\\]|\\\\.)'", RegexOptions.CultureInvariant);

        // Conversions the guard accepts, by file and a fragment of the call's arguments, with the reason. A new entry needs
        // a reason that says why the bytes are not a Redis key or why they are equal to the codec's bytes.
        private static readonly GuardException[] _Exceptions = new GuardException[]
        {
            new GuardException("PepperX.Core/DataTypes/KeyLockOrder.cs", "key, buffer.Slice(written)", "hot path: taken only when the key holds no codec escape, where UTF-8 equals the codec bytes (M24.2)"),
            new GuardException("PepperX.Core/DataTypes/Rdb/RdbJsonCbor.cs", "o.KeyAt(i)", "a JSON object member name, not a Redis key"),
            new GuardException("PepperX.Core/DataTypes/Search/Commands/SearchReplies.cs", "SortKeyNumber(", "a sort key number, not a Redis key"),
            new GuardException("PepperX.Core/DataTypes/Search/Engine/SearchInfoBuilder.cs", "e.Key.Bytes", "an FT.INFO map entry name, not a Redis key"),
            new GuardException("PepperX.Core/DataTypes/Search/Engine/SearchLoadedDocument.cs", "f.Key", "a hash field name, not a Redis key"),
            new GuardException("PepperX.Core/DataTypes/Search/Engine/SearchEngineBase.cs", "f.Key", "a hash field name, not a Redis key"),
            new GuardException("PepperX.Core/DataTypes/Search/Engine/SearchEngineBase.Query.cs", "f.Key", "a hash field name, not a Redis key"),
            new GuardException("PepperX.Core/DataTypes/Search/Engine/SearchSpellChecker.cs", "kv.Key", "a dictionary term, not a Redis key"),
            new GuardException("PepperX.Core/DataTypes/Search/Engine/SearchPipelineRunner.cs", "f.Key", "a hash field name, not a Redis key"),
            new GuardException("PepperX.Server/Analytics/AnalyticsHost.cs", "key", "analytics key attribution of S3 and REST object keys, which are text (S3 keys are UTF-8; REST ?key= is read decoded here, so ?key=%FF is attributed as U+FFFD): open item for the analytics owner, not a storage path"),
            new GuardException("PepperX.Core/S3/SigV4.cs", "secretKey", "an S3 secret access key for HMAC signing (moved from PepperX.Warden.Core in S00), not a Redis key"),
            new GuardException("PepperX.Core/Database/Postgresql/Converters.cs", "\"object_key\"", "multipart_uploads.object_key is an S3 key (text by the S3 rules; NUL refused); only extents, search_changes, and ts_rules hold codec bytes")
        };

        private static readonly byte[][] _NastyTails = new byte[][]
        {
            new byte[] { 0x00, 0x6B }, new byte[] { 0x6B, 0x00, 0x6B }, new byte[] { 0x6B, 0x00 }, new byte[] { 0x80 }, new byte[] { 0xFF },
            new byte[] { 0xEF, 0xBF, 0xBD }, new byte[] { 0xC0, 0x80 }, new byte[] { 0xED, 0xA0, 0x80 }, new byte[] { 0xE2, 0x82 },
            new byte[] { 0xC3, 0xA9 }, new byte[] { 0xE2, 0x82, 0xAC }, new byte[] { 0xF0, 0x9F, 0x98, 0x80 }, new byte[] { 0x0D, 0x0A, 0x09, 0x20 },
            new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF }
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            string? root = SourceRoot();
            string name91 = "T-BIN-91: No Encoding.UTF8/ASCII/Latin1 GetBytes or GetString of a key, and no GetString of object_key or destination_key, outside RedisKeyCodec in PepperX.Core and PepperX.Server";
            if (root == null) cases.Add(new TestCaseDescriptor(_SuiteId, "T-BIN-91", name91, _ => Task.CompletedTask, skipReason: "source tree not found above the test binaries"));
            else cases.Add(new TestCaseDescriptor(_SuiteId, "T-BIN-91", name91, _ =>
            {
                SourceGuard(root);
                return Task.CompletedTask;
            }));

            string name93 = "T-BIN-93: Every parity-fixture command with nasty-set keys at its COMMAND key-spec positions parses to exactly those key bytes";
            if (!RedisReference.IsAvailable()) cases.Add(new TestCaseDescriptor(_SuiteId, "T-BIN-93", name93, _ => Task.CompletedTask, skipReason: RedisReference.SkipReason));
            else cases.Add(new TestCaseDescriptor(_SuiteId, "T-BIN-93", name93, KeyPositionsAsync));

            return new TestSuiteDescriptor(_SuiteId, "Binary key guards (T-BIN-91, T-BIN-93)", cases);
        }

        #endregion

        #region Private-Methods: T-BIN-91

        private static string? SourceRoot()
        {
            DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                string src = Path.Combine(dir.FullName, "src");
                if (File.Exists(Path.Combine(src, "PepperX.Core", "PepperX.Core.csproj")) && Directory.Exists(Path.Combine(src, "PepperX.Server"))) return src;
                if (File.Exists(Path.Combine(dir.FullName, "PepperX.Core", "PepperX.Core.csproj"))) return dir.FullName;
                dir = dir.Parent;
            }
            return null;
        }

        private static void SourceGuard(string root)
        {
            List<string> findings = new List<string>();
            HashSet<GuardException> used = new HashSet<GuardException>();
            int files = 0;
            foreach (string project in new string[] { "PepperX.Core", "PepperX.Server" })
            {
                foreach (string path in Directory.EnumerateFiles(Path.Combine(root, project), "*.cs", SearchOption.AllDirectories))
                {
                    string relative = Path.GetRelativePath(root, path).Replace('\\', '/');
                    if (relative.Contains("/bin/", StringComparison.Ordinal) || relative.Contains("/obj/", StringComparison.Ordinal)) continue;
                    if (relative.EndsWith("/RedisKeyCodec.cs", StringComparison.Ordinal)) continue;
                    files++;
                    string text = StripComments(File.ReadAllText(path));
                    ScanFile(relative, text, findings, used);
                }
            }

            Check.True(files > 100, "the guard read only " + files + " source files under " + root);
            if (findings.Count > 0)
            {
                throw new Exception("T-BIN-91: key text conversions outside RedisKeyCodec (R1, R2; convert through RedisKeyCodec or, if the bytes are not a key, add an exception with its reason): "
                    + String.Join(" | ", findings));
            }
        }

        private static void ScanFile(string relative, string text, List<string> findings, HashSet<GuardException> used)
        {
            foreach (Match call in _EncodingCall.Matches(text))
            {
                string args = Arguments(text, call.Index + call.Length);
                string bare = _Literal.Replace(args, "\"\"");
                bool key = false;
                foreach (Match id in _Identifier.Matches(bare))
                {
                    if (id.Value.Contains("key", StringComparison.OrdinalIgnoreCase)) key = true;
                }
                if (!key) continue;
                Report(relative, text, call.Index, call.Value + args + ")", args, findings, used);
            }

            foreach (Match call in _ColumnRead.Matches(text))
            {
                string args = Arguments(text, call.Index + call.Length);
                if (!args.Contains("\"object_key\"", StringComparison.Ordinal) && !args.Contains("\"destination_key\"", StringComparison.Ordinal)) continue;
                Report(relative, text, call.Index, call.Value + args + ")", args, findings, used);
            }
        }

        private static void Report(string relative, string text, int index, string call, string args, List<string> findings, HashSet<GuardException> used)
        {
            foreach (GuardException exception in _Exceptions)
            {
                if (exception.File == relative && args.Contains(exception.Fragment, StringComparison.Ordinal))
                {
                    used.Add(exception);
                    return;
                }
            }
            int line = 1;
            for (int i = 0; i < index; i++) if (text[i] == '\n') line++;
            findings.Add(relative + ":" + line.ToString(CultureInfo.InvariantCulture) + " " + call);
        }

        private static string Arguments(string text, int start)
        {
            int depth = 1;
            int i = start;
            while (i < text.Length && depth > 0)
            {
                char c = text[i];
                if (c == '"')
                {
                    i++;
                    while (i < text.Length && text[i] != '"')
                    {
                        if (text[i] == '\\') i++;
                        i++;
                    }
                }
                else if (c == '(') depth++;
                else if (c == ')') depth--;
                if (depth > 0) i++;
            }
            return text.Substring(start, Math.Min(i, text.Length) - start);
        }

        private static string StripComments(string text)
        {
            // Line comments (XML docs included) are blanked, keeping line breaks so line numbers stay right. Text
            // inside string literals is kept.
            StringBuilder sb = new StringBuilder(text.Length);
            int i = 0;
            while (i < text.Length)
            {
                char c = text[i];
                if (c == '"')
                {
                    int end = i + 1;
                    while (end < text.Length && text[end] != '"' && text[end] != '\n')
                    {
                        if (text[end] == '\\') end++;
                        end++;
                    }
                    end = Math.Min(end + 1, text.Length);
                    sb.Append(text, i, end - i);
                    i = end;
                }
                else if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
                {
                    while (i < text.Length && text[i] != '\n') i++;
                }
                else
                {
                    sb.Append(c);
                    i++;
                }
            }
            return sb.ToString();
        }

        #endregion

        #region Private-Methods: T-BIN-93

        private static async Task KeyPositionsAsync(CancellationToken token)
        {
            // Building the registry creates every suite's scripts (the parity fixtures).
            IReadOnlyList<TestSuiteDescriptor> all = PepperXSuites.All;
            Check.True(all.Count > 0, "no suites registered");

            List<byte[][]> commands = new List<byte[][]>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (RedisScript script in RedisScript.Created)
            {
                foreach (RedisScriptStep step in script.Steps)
                {
                    byte[][] args = step.Resolve("g93:");
                    if (args.Length == 0) continue;
                    string id = String.Join("\u0001", args.Select(a => Convert.ToBase64String(a)));
                    if (seen.Add(id)) commands.Add(args);
                }
            }

            int checkedCount = 0;
            int notParsed = 0;
            int noKeys = 0;
            int specMismatch = 0;
            int deferred = 0;
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<string> failures = new List<string>();
            using (RawResp redis = await RawResp.ConnectAsync(RedisReference.Endpoint, token).ConfigureAwait(false))
            {
                Dictionary<string, List<KeySpec>> specs = await KeySpecsAsync(redis).ConfigureAwait(false);
                foreach (byte[][] original in commands)
                {
                    token.ThrowIfCancellationRequested();
                    string name = Encoding.Latin1.GetString(original[0]).ToLowerInvariant();
                    DataTypeCommandSpec? parserSpec;
                    if (!DataTypeCommandParser.TryGetSpec(name, out parserSpec)) continue;

                    List<KeySpec>? commandSpecs = null;
                    if (original.Length > 1) specs.TryGetValue(name + "|" + Encoding.Latin1.GetString(original[1]).ToLowerInvariant(), out commandSpecs);
                    if (commandSpecs == null && !specs.TryGetValue(name, out commandSpecs)) continue;

                    List<int> positions = Positions(commandSpecs, original);
                    if (positions.Count == 0)
                    {
                        noKeys++;
                        continue;
                    }

                    // The original must parse; a fixture that tests an error is not about key positions.
                    if (!Parses(original)) continue;

                    byte[][] replaced = new byte[original.Length][];
                    Array.Copy(original, replaced, original.Length);
                    HashSet<string> placed = new HashSet<string>(StringComparer.Ordinal);
                    for (int i = 0; i < positions.Count; i++)
                    {
                        byte[] key = NastyKey(i);
                        replaced[positions[i]] = key;
                        placed.Add(Encoding.Latin1.GetString(key));
                    }

                    // Redis must agree on the keys of the replaced command (key specs flagged INCOMPLETE, or commands with
                    // their own key extraction, may not).
                    HashSet<string>? redisKeys = await RedisKeysAsync(redis, replaced).ConfigureAwait(false);
                    if (redisKeys == null || !redisKeys.SetEquals(placed))
                    {
                        specMismatch++;
                        continue;
                    }

                    string display = Display(replaced);
                    DataTypeCommand parsed;
                    try
                    {
                        parsed = DataTypeCommandParser.Parse(replaced.Select(a => new ReadOnlyMemory<byte>(a)).ToList());
                    }
                    catch (CommandException ex)
                    {
                        notParsed++;
                        failures.Add(display + ": the original parses but with binary keys PepperX fails: " + ex.Message);
                        continue;
                    }

                    // A command answered without the engine (VRANDMEMBER k 0) or carrying a deferred argument error
                    // (CMS.MERGE with a bad WEIGHTS list) names only the keys it needs for that reply.
                    if (Deferred(parsed))
                    {
                        deferred++;
                        continue;
                    }

                    HashSet<string> actual = new HashSet<string>(StringComparer.Ordinal);
                    try
                    {
                        foreach (string key in parsed.Keys) actual.Add(Encoding.Latin1.GetString(RedisKeyCodec.Encode(key)));
                    }
                    catch (ArgumentException ex)
                    {
                        failures.Add(display + ": a parsed key does not re-encode (" + ex.Message + ")");
                        continue;
                    }

                    checkedCount++;
                    names.Add(name);
                    if (!actual.SetEquals(placed))
                    {
                        failures.Add(display + ": expected keys " + Show(placed) + " parsed " + Show(actual));
                    }
                }
            }

            Console.WriteLine("    T-BIN-93: " + commands.Count + " distinct fixture commands; " + checkedCount + " checked over " + names.Count
                + " command names; " + noKeys + " without key positions; " + specMismatch + " where Redis's GETKEYS disagreed with the key specs (skipped); "
                + deferred + " constant or deferred-error replies (skipped); " + notParsed + " failed to parse with binary keys");
            if (failures.Count > 0)
            {
                throw new Exception("T-BIN-93: " + failures.Count + " commands lost key bytes: " + String.Join(" | ", failures.Take(25)));
            }
            Check.True(checkedCount >= MinimumCheckedCommands, "T-BIN-93 checked only " + checkedCount + " commands (minimum " + MinimumCheckedCommands + ")");
        }

        private static bool Deferred(DataTypeCommand command)
        {
            object request = command.Request;
            if (request.GetType().Name == "EmptyRequest") return true;
            System.Reflection.PropertyInfo? error = request.GetType().GetProperty("ArgumentError");
            return error != null && error.GetValue(request) is string;
        }

        private static bool Parses(byte[][] args)
        {
            try
            {
                DataTypeCommandParser.Parse(args.Select(a => new ReadOnlyMemory<byte>(a)).ToList());
                return true;
            }
            catch (CommandException)
            {
                return false;
            }
        }

        private static byte[] NastyKey(int ordinal)
        {
            byte[] tail = _NastyTails[ordinal % _NastyTails.Length];
            byte[] suffix = Encoding.ASCII.GetBytes("#" + ordinal.ToString(CultureInfo.InvariantCulture));
            byte[] key = new byte[tail.Length + suffix.Length];
            Buffer.BlockCopy(tail, 0, key, 0, tail.Length);
            Buffer.BlockCopy(suffix, 0, key, tail.Length, suffix.Length);
            return key;
        }

        private static async Task<HashSet<string>?> RedisKeysAsync(RawResp redis, byte[][] args)
        {
            byte[][] request = new byte[args.Length + 2][];
            request[0] = Encoding.ASCII.GetBytes("COMMAND");
            request[1] = Encoding.ASCII.GetBytes("GETKEYS");
            Array.Copy(args, 0, request, 2, args.Length);
            RespWireNode reply = RespWireNode.Parse(await redis.CommandAsync(request).ConfigureAwait(false));
            if (!reply.IsAggregate) return null;
            HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (RespWireNode child in reply.Children) keys.Add(child.Text);
            return keys;
        }

        private static async Task<Dictionary<string, List<KeySpec>>> KeySpecsAsync(RawResp redis)
        {
            Dictionary<string, List<KeySpec>> specs = new Dictionary<string, List<KeySpec>>(StringComparer.OrdinalIgnoreCase);
            RespWireNode all = RespWireNode.Parse(await redis.CommandAsync("COMMAND").ConfigureAwait(false));
            foreach (RespWireNode command in all.Children) AddCommand(command, specs);
            return specs;
        }

        private static void AddCommand(RespWireNode command, Dictionary<string, List<KeySpec>> specs)
        {
            // RESP2 COMMAND entry: name, arity, flags, first, last, step, ACL categories, tips, key specs, subcommands.
            if (command.Children.Count < 9) return;
            string name = command.Children[0].Text.ToLowerInvariant();
            List<KeySpec> list = new List<KeySpec>();
            foreach (RespWireNode spec in command.Children[8].Children)
            {
                KeySpec? parsed = KeySpec.Parse(spec);
                if (parsed != null) list.Add(parsed);
            }
            specs[name] = list;
            if (command.Children.Count > 9)
            {
                foreach (RespWireNode sub in command.Children[9].Children) AddCommand(sub, specs);
            }
        }

        private static List<int> Positions(List<KeySpec> specs, byte[][] args)
        {
            SortedSet<int> positions = new SortedSet<int>();
            foreach (KeySpec spec in specs)
            {
                foreach (int p in spec.Positions(args)) positions.Add(p);
            }
            return positions.ToList();
        }

        private static string Display(byte[][] args)
        {
            StringBuilder sb = new StringBuilder();
            foreach (byte[] arg in args)
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(Show(Encoding.Latin1.GetString(arg)));
            }
            return sb.ToString();
        }

        private static string Show(IEnumerable<string> keys)
        {
            return "[" + String.Join(", ", keys.OrderBy(k => k, StringComparer.Ordinal).Select(Show)) + "]";
        }

        private static string Show(string latin1)
        {
            StringBuilder sb = new StringBuilder();
            foreach (char c in latin1)
            {
                if (c >= 0x20 && c < 0x7F) sb.Append(c);
                else sb.Append("\\x").Append(((int)c).ToString("x2", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        #endregion

        #region Private-Types

        private sealed class GuardException
        {
            public string File { get; }

            public string Fragment { get; }

            public string Reason { get; }

            public GuardException(string file, string fragment, string reason)
            {
                File = file;
                Fragment = fragment;
                Reason = reason;
            }
        }

        private sealed class KeySpec
        {
            public string BeginType { get; private set; } = String.Empty;

            public int Index { get; private set; }

            public string Keyword { get; private set; } = String.Empty;

            public int StartFrom { get; private set; }

            public string FindType { get; private set; } = String.Empty;

            public int LastKey { get; private set; }

            public int KeyStep { get; private set; } = 1;

            public int Limit { get; private set; }

            public int KeyNumIndex { get; private set; }

            public int FirstKey { get; private set; }

            public static KeySpec? Parse(RespWireNode node)
            {
                KeySpec spec = new KeySpec();
                for (int i = 0; i + 1 < node.Children.Count; i += 2)
                {
                    string field = node.Children[i].Text;
                    RespWireNode value = node.Children[i + 1];
                    if (field == "begin_search") spec.ReadBegin(value);
                    else if (field == "find_keys") spec.ReadFind(value);
                }
                if (spec.BeginType != "index" && spec.BeginType != "keyword") return null;
                if (spec.FindType != "range" && spec.FindType != "keynum") return null;
                return spec;
            }

            public List<int> Positions(byte[][] args)
            {
                // Redis's getKeysUsingKeySpecs.
                List<int> positions = new List<int>();
                int argc = args.Length;
                int first;
                if (BeginType == "index")
                {
                    first = Index;
                }
                else
                {
                    int start = StartFrom > 0 ? StartFrom : argc + StartFrom;
                    int end = StartFrom > 0 ? argc - 1 : 1;
                    first = -1;
                    for (int i = start; ; i = start <= end ? i + 1 : i - 1)
                    {
                        if (i >= argc || i < 1) break;
                        if (String.Equals(Encoding.Latin1.GetString(args[i]), Keyword, StringComparison.OrdinalIgnoreCase))
                        {
                            first = i + 1;
                            break;
                        }
                        if (i == end) break;
                    }
                    if (first < 0) return positions;
                }

                int last;
                int step = KeyStep;
                if (FindType == "range")
                {
                    if (LastKey >= 0) last = first + LastKey;
                    else if (Limit == 0) last = argc + LastKey;
                    else last = first + ((argc - first) / Limit + LastKey);
                }
                else
                {
                    if (first + KeyNumIndex >= argc) return positions;
                    long numKeys;
                    if (!Int64.TryParse(Encoding.Latin1.GetString(args[first + KeyNumIndex]), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out numKeys) || numKeys < 0) return positions;
                    first += FirstKey;
                    last = first + (int)numKeys - 1;
                }

                if (step < 1) step = 1;
                List<int> found = new List<int>();
                for (int i = first; i <= last; i += step)
                {
                    if (i >= argc || i < first || i < 1) return positions;
                    found.Add(i);
                }
                positions.AddRange(found);
                return positions;
            }

            private void ReadBegin(RespWireNode node)
            {
                for (int i = 0; i + 1 < node.Children.Count; i += 2)
                {
                    string field = node.Children[i].Text;
                    RespWireNode value = node.Children[i + 1];
                    if (field == "type") BeginType = value.Text;
                    else if (field == "spec")
                    {
                        for (int j = 0; j + 1 < value.Children.Count; j += 2)
                        {
                            string name = value.Children[j].Text;
                            string text = value.Children[j + 1].Text;
                            if (name == "index") Index = Int(text);
                            else if (name == "keyword") Keyword = text;
                            else if (name == "startfrom") StartFrom = Int(text);
                        }
                    }
                }
            }

            private void ReadFind(RespWireNode node)
            {
                for (int i = 0; i + 1 < node.Children.Count; i += 2)
                {
                    string field = node.Children[i].Text;
                    RespWireNode value = node.Children[i + 1];
                    if (field == "type") FindType = value.Text;
                    else if (field == "spec")
                    {
                        for (int j = 0; j + 1 < value.Children.Count; j += 2)
                        {
                            string name = value.Children[j].Text;
                            string text = value.Children[j + 1].Text;
                            if (name == "lastkey") LastKey = Int(text);
                            else if (name == "keystep") KeyStep = Int(text);
                            else if (name == "limit") Limit = Int(text);
                            else if (name == "keynumidx") KeyNumIndex = Int(text);
                            else if (name == "firstkey") FirstKey = Int(text);
                        }
                    }
                }
            }

            private static int Int(string text)
            {
                int value;
                return Int32.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value) ? value : 0;
            }
        }

        #endregion
    }
}
