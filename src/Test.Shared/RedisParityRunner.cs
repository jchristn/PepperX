namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Touchstone.Core;

    /// <summary>
    /// Runs a <see cref="RedisScript"/> against the pinned Redis (<see cref="RedisReference"/>) and a PepperX
    /// target (the shared server of <see cref="TestTarget.Current"/>), under RESP2 and RESP3, and requires the same
    /// reply from both for every step, compared as the step says (M20-03). Both servers get the same fresh key
    /// prefix per run and both are cleaned of it afterwards. Steps run in database 9 on both servers; a script that
    /// moves or copies keys to another database uses database 10, which is cleaned too. A script flagged with
    /// <see cref="RedisScript.KnownIncompatibility"/> (a key form PepperX refuses on purpose, F15) is not compared: its
    /// case is listed as skipped with the reason.
    /// </summary>
    public static class RedisParityRunner
    {
        #region Public-Members

        /// <summary>
        /// The database scripts run in on both servers.
        /// </summary>
        public static int Database { get; set; } = 9;

        /// <summary>
        /// The database empty-key scripts (<see cref="RedisScript.EmptyKey"/>) run in on both servers (M24.9 item 9).
        /// </summary>
        public static int EmptyKeyDatabase { get; set; } = 13;

        /// <summary>
        /// How long a run waits for the cross-run empty-key lock on the reference Redis before failing.
        /// </summary>
        public static TimeSpan EmptyKeyLockWait { get; set; } = TimeSpan.FromSeconds(120);

        #endregion

        #region Private-Members

        private static readonly SemaphoreSlim _EmptyKeyGate = new SemaphoreSlim(1, 1);
        private static readonly string _EmptyKeyLock = "pepperx-test:empty-key-lock";

        // The lock lives outside the empty-key database so that database holds only what the scripts write.
        private static readonly int _EmptyKeyLockDatabase = 14;

        #endregion

        #region Public-Methods

        /// <summary>
        /// A Touchstone case that runs scripts against Redis and the current target (skipped without Redis, and skipped
        /// as a known incompatibility when any script carries <see cref="RedisScript.KnownIncompatibility"/>).
        /// </summary>
        /// <param name="suiteId">Suite id.</param>
        /// <param name="caseId">Case id.</param>
        /// <param name="displayName">Display name.</param>
        /// <param name="scripts">Scripts.</param>
        /// <returns>Case.</returns>
        public static TestCaseDescriptor Case(string suiteId, string caseId, string displayName, params RedisScript[] scripts)
        {
            if (scripts == null) throw new ArgumentNullException(nameof(scripts));
            foreach (RedisScript script in scripts)
            {
                if (script.KnownIncompatibility != null) return KnownIncompatibility(suiteId, caseId, displayName, script.KnownIncompatibility);
            }
            if (!RedisReference.IsAvailable()) return new TestCaseDescriptor(suiteId, caseId, displayName, _ => Task.CompletedTask, skipReason: RedisReference.SkipReason);
            // Built for the Durable target; TestTarget.Retarget lifts this skip for the Memory target.
            if (!PostgresTestFixture.IsAvailable()) return new TestCaseDescriptor(suiteId, caseId, displayName, _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable");
            return new TestCaseDescriptor(suiteId, caseId, displayName, async ct =>
            {
                foreach (RedisScript script in scripts)
                {
                    if (script.MemoryOnly && TestTarget.Current == TestTargetEnum.Durable) continue;
                    await CheckAsync(script, ct).ConfigureAwait(false);
                }
            });
        }

        /// <summary>
        /// The skip reason of a parity case that is a known incompatibility: it names a key form PepperX refuses on
        /// purpose, because since 0.7.0 every key is a file path (archive/FILE_PROTOCOLS_PLAN.md F15; see the "Keys that are
        /// not file paths" section of docs/RESP_COMPATIBILITY.md). Redis accepts the key, PepperX answers
        /// <c>ERR invalid key '&lt;key&gt;': &lt;reason&gt;</c>, so the replies cannot agree.
        /// </summary>
        /// <param name="form">The key form, for example <c>the empty key</c> or <c>a key containing NUL</c>.</param>
        /// <returns>Reason text.</returns>
        public static string KnownIncompatibilityReason(string form)
        {
            if (String.IsNullOrEmpty(form)) throw new ArgumentNullException(nameof(form));
            return "Known incompatibility (F15): " + form + " is not a valid key in PepperX";
        }

        /// <summary>
        /// A parity case that is not run because it is a known incompatibility with Redis: it is listed and reported
        /// as skipped with the reason, never as a failure. The refusal itself is tested by PepperX-only cases
        /// (FsNamespace, T-BIN-13).
        /// </summary>
        /// <param name="suiteId">Suite id.</param>
        /// <param name="caseId">Case id.</param>
        /// <param name="displayName">Display name.</param>
        /// <param name="reason">Reason, normally from <see cref="KnownIncompatibilityReason"/>.</param>
        /// <returns>Case.</returns>
        public static TestCaseDescriptor KnownIncompatibility(string suiteId, string caseId, string displayName, string reason)
        {
            if (String.IsNullOrEmpty(reason)) throw new ArgumentNullException(nameof(reason));
            return new TestCaseDescriptor(suiteId, caseId, displayName, _ => Task.CompletedTask, skipReason: reason);
        }

        /// <summary>
        /// A case from script text.
        /// </summary>
        /// <param name="suiteId">Suite id.</param>
        /// <param name="caseId">Case id.</param>
        /// <param name="displayName">Display name.</param>
        /// <param name="text">Script text.</param>
        /// <returns>Case.</returns>
        public static TestCaseDescriptor Case(string suiteId, string caseId, string displayName, string text)
        {
            return Case(suiteId, caseId, displayName, RedisScript.Parse(caseId, text));
        }

        /// <summary>
        /// Run a script against Redis and the current PepperX target under both protocols; throws on the first
        /// mismatch, naming the step and both replies.
        /// </summary>
        /// <param name="script">Script.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task CheckAsync(RedisScript script, CancellationToken token)
        {
            if (script == null) throw new ArgumentNullException(nameof(script));
            if (script.KnownIncompatibility != null) throw new InvalidOperationException("Script " + script.Name + " is not compared with Redis: " + script.KnownIncompatibility);
            if (!script.EmptyKey)
            {
                await CheckUnlockedAsync(script, token).ConfigureAwait(false);
                return;
            }
            await WithEmptyKeyLockAsync(() => CheckUnlockedAsync(script, token), token).ConfigureAwait(false);
        }

        /// <summary>
        /// Run a body that uses the empty key on the reference Redis. The empty key cannot carry a run's prefix, so
        /// every such body is serialized in this process and, through a lock key on the reference Redis, across
        /// runs and machines sharing it.
        /// </summary>
        /// <param name="body">Body.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task WithEmptyKeyLockAsync(Func<Task> body, CancellationToken token)
        {
            if (body == null) throw new ArgumentNullException(nameof(body));
            await _EmptyKeyGate.WaitAsync(token).ConfigureAwait(false);
            string owner = Guid.NewGuid().ToString("N");
            try
            {
                await AcquireEmptyKeyLockAsync(owner, token).ConfigureAwait(false);
                try
                {
                    await body().ConfigureAwait(false);
                }
                finally
                {
                    await ReleaseEmptyKeyLockAsync(owner).ConfigureAwait(false);
                }
            }
            finally
            {
                _EmptyKeyGate.Release();
            }
        }

        private static async Task CheckUnlockedAsync(RedisScript script, CancellationToken token)
        {
            RestTestServer server = await SharedServer.GetAsync(token).ConfigureAwait(false);
            string pepperx = "127.0.0.1:" + server.RespPort;
            foreach (int protocol in new int[] { 2, 3 })
            {
                string prefix = "rps" + Guid.NewGuid().ToString("N").Substring(0, 10) + ":";
                if (script.EmptyKey)
                {
                    await DeleteEmptyKeyAsync(RedisReference.Endpoint, DatabaseOf(script), token).ConfigureAwait(false);
                    await DeleteEmptyKeyAsync(pepperx, DatabaseOf(script), token).ConfigureAwait(false);
                }
                Task<List<string>> redisRun = RunAsync(RedisReference.Endpoint, script, prefix, protocol, token);
                Task<List<string>> pxRun = RunAsync(pepperx, script, prefix, protocol, token);
                List<string> redisReplies;
                List<string> pxReplies;
                try
                {
                    redisReplies = await redisRun.ConfigureAwait(false);
                    pxReplies = await pxRun.ConfigureAwait(false);
                }
                finally
                {
                    await CleanAsync(RedisReference.Endpoint, prefix, DatabaseOf(script), token).ConfigureAwait(false);
                    await CleanAsync(pepperx, prefix, DatabaseOf(script), token).ConfigureAwait(false);
                    if (script.EmptyKey)
                    {
                        await DeleteEmptyKeyAsync(RedisReference.Endpoint, DatabaseOf(script), token).ConfigureAwait(false);
                        await DeleteEmptyKeyAsync(pepperx, DatabaseOf(script), token).ConfigureAwait(false);
                    }
                }

                int r = 0;
                foreach (RedisScriptStep step in script.Steps)
                {
                    if (step.OnlyProtocol != 0 && step.OnlyProtocol != protocol) continue;
                    string expected = redisReplies[r];
                    string actual = pxReplies[r];
                    r++;
                    if (!Matches(step, expected, actual))
                    {
                        throw new Exception("Assertion failed: " + script.Name + " RESP" + protocol + " step " + r + " [" + step.Line + "]: Redis " + Escape(expected) + " PepperX " + Escape(actual));
                    }
                }
            }
        }

        /// <summary>
        /// Run a script against one server and return the raw replies.
        /// </summary>
        /// <param name="endpoint">host:port.</param>
        /// <param name="script">Script.</param>
        /// <param name="prefix">Key prefix.</param>
        /// <param name="protocol">2 or 3.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Replies, one per step run under the protocol.</returns>
        public static async Task<List<string>> RunAsync(string endpoint, RedisScript script, string prefix, int protocol, CancellationToken token)
        {
            List<string> replies = new List<string>();
            using (RawResp client = await RawResp.ConnectAsync(endpoint, token).ConfigureAwait(false))
            {
                if (protocol == 3) await client.CommandAsync("HELLO", "3").ConfigureAwait(false);
                await client.CommandAsync("SELECT", DatabaseOf(script).ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
                foreach (RedisScriptStep step in script.Steps)
                {
                    if (step.OnlyProtocol != 0 && step.OnlyProtocol != protocol) continue;
                    replies.Add(await client.CommandAsync(step.Resolve(prefix)).ConfigureAwait(false));
                }
            }
            return replies;
        }

        /// <summary>
        /// Whether two raw replies agree under a step's comparison.
        /// </summary>
        /// <param name="step">Step.</param>
        /// <param name="expected">Redis's reply.</param>
        /// <param name="actual">PepperX's reply.</param>
        /// <returns>True when they agree.</returns>
        public static bool Matches(RedisScriptStep step, string expected, string actual)
        {
            if (step.MaskFields.Count > 0)
            {
                expected = Mask(expected, step.MaskFields);
                actual = Mask(actual, step.MaskFields);
            }
            if (step.DurableMaskFields.Count > 0 && TestTarget.Current == TestTargetEnum.Durable)
            {
                expected = Mask(expected, step.DurableMaskFields);
                actual = Mask(actual, step.DurableMaskFields);
            }
            switch (step.Mode)
            {
                case RedisCompareModeEnum.Ignore:
                    return true;
                case RedisCompareModeEnum.Exact:
                    return expected == actual;
                case RedisCompareModeEnum.Type:
                    return expected.Length > 0 && actual.Length > 0 && expected[0] == actual[0];
                case RedisCompareModeEnum.Length:
                    return FirstLine(expected) == FirstLine(actual);
                case RedisCompareModeEnum.Near:
                    long a;
                    long b;
                    if (!TryInteger(expected, out a) || !TryInteger(actual, out b)) return expected == actual;
                    return Math.Abs(a - b) <= step.Tolerance;
                case RedisCompareModeEnum.Unordered:
                    return Canonical(expected, 1) == Canonical(actual, 1);
                case RedisCompareModeEnum.UnorderedPairs:
                    return Canonical(expected, 2) == Canonical(actual, 2);
                case RedisCompareModeEnum.WithinOneUlp:
                    return expected == actual || Suites.Vectors.VectorKit.WithinOneUlp(expected, actual);
                case RedisCompareModeEnum.JsonMembers:
                    return expected == actual || Suites.JsonSuite.SameJsonMembers(expected, actual);
                default:
                    return expected == actual;
            }
        }

        /// <summary>
        /// Escape a raw reply for a message.
        /// </summary>
        /// <param name="wire">Wire text.</param>
        /// <returns>Escaped text.</returns>
        public static string Escape(string wire)
        {
            string text = wire.Replace("\r", "\\r").Replace("\n", "\\n");
            return text.Length > 600 ? text.Substring(0, 600) + "..." : text;
        }

        #endregion

        #region Private-Methods

        /// <summary>
        /// Replace the value after each string element named in <paramref name="fields"/> (at any depth) with a
        /// placeholder.
        /// </summary>
        /// <param name="wire">Wire text.</param>
        /// <param name="fields">Field names.</param>
        /// <returns>Masked wire text.</returns>
        public static string Mask(string wire, IReadOnlyList<string> fields)
        {
            if (String.IsNullOrEmpty(wire)) return wire;
            StringBuilder sb = new StringBuilder(wire.Length);
            int pos = 0;
            while (pos < wire.Length) pos = MaskElement(wire, pos, fields, sb);
            return sb.ToString();
        }

        private static int MaskElement(string wire, int pos, IReadOnlyList<string> fields, StringBuilder sb)
        {
            // Copy one element, masking the element that follows a named string inside an aggregate.
            int eol = wire.IndexOf("\r\n", pos, StringComparison.Ordinal);
            if (eol < 0)
            {
                sb.Append(wire, pos, wire.Length - pos);
                return wire.Length;
            }
            string line = wire.Substring(pos, eol - pos);
            char type = line.Length > 0 ? line[0] : ' ';
            int count;
            if ((type == '*' || type == '~' || type == '>' || type == '%' || type == '|') && Int32.TryParse(line.Substring(1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out count) && count >= 0)
            {
                sb.Append(line).Append("\r\n");
                int next = eol + 2;
                int elements = type == '%' || type == '|' ? count * 2 : count;
                bool maskNext = false;
                for (int i = 0; i < elements && next < wire.Length; i++)
                {
                    if (maskNext)
                    {
                        int end = Skip(wire, next);
                        sb.Append("+<masked>\r\n");
                        next = end;
                        maskNext = false;
                        continue;
                    }
                    string? name = StringAt(wire, next);
                    next = MaskElement(wire, next, fields, sb);
                    if (name != null)
                    {
                        foreach (string f in fields)
                        {
                            if (String.Equals(f, name, StringComparison.Ordinal)) maskNext = true;
                        }
                    }
                }
                if (type == '|' && next < wire.Length) next = MaskElement(wire, next, fields, sb);
                return next;
            }
            int finish = Skip(wire, pos);
            sb.Append(wire, pos, finish - pos);
            return finish;
        }

        private static string? StringAt(string wire, int pos)
        {
            int eol = wire.IndexOf("\r\n", pos, StringComparison.Ordinal);
            if (eol < 0) return null;
            string line = wire.Substring(pos, eol - pos);
            if (line.Length == 0) return null;
            if (line[0] == '+') return line.Substring(1);
            if (line[0] == '$')
            {
                int len;
                if (!Int32.TryParse(line.Substring(1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out len) || len < 0) return null;
                return wire.Substring(eol + 2, len);
            }
            return null;
        }

        /// <summary>
        /// Delete the keys a run left under its prefix. Best effort.
        /// </summary>
        /// <param name="endpoint">Host and port.</param>
        /// <param name="prefix">Key prefix.</param>
        /// <param name="scriptDatabase">The script's own database, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal static async Task CleanAsync(string endpoint, string prefix, int? scriptDatabase, CancellationToken token)
        {
            try
            {
                using (RawResp client = await RawResp.ConnectAsync(endpoint, token).ConfigureAwait(false))
                {
                    List<int> databases = new List<int> { Database, Database + 1 };
                    if (scriptDatabase != null && !databases.Contains(scriptDatabase.Value)) databases.Add(scriptDatabase.Value);
                    foreach (int db in databases)
                    {
                        await client.CommandAsync("SELECT", db.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
                        string cursor = "0";
                        do
                        {
                            string reply = await client.CommandAsync("SCAN", cursor, "MATCH", prefix + "*", "COUNT", "1000").ConfigureAwait(false);
                            List<string> items = BulkItems(reply);
                            if (items.Count == 0) break;
                            cursor = items[0];
                            if (items.Count > 1)
                            {
                                // Replies are read as Latin-1, so each char is one key byte: send the keys back as
                                // those bytes (binary keys included).
                                byte[][] del = new byte[items.Count][];
                                del[0] = Encoding.ASCII.GetBytes("DEL");
                                for (int i = 1; i < items.Count; i++) del[i] = Encoding.Latin1.GetBytes(items[i]);
                                await client.CommandAsync(del).ConfigureAwait(false);
                            }
                        }
                        while (cursor != "0");
                    }
                }
            }
            catch (Exception)
            {
                // Cleanup is best effort.
            }
        }

        private static int DatabaseOf(RedisScript script)
        {
            if (script.Database != null) return script.Database.Value;
            return script.EmptyKey ? EmptyKeyDatabase : Database;
        }

        internal static async Task DeleteEmptyKeyAsync(string endpoint, int database, CancellationToken token)
        {
            using (RawResp client = await RawResp.ConnectAsync(endpoint, token).ConfigureAwait(false))
            {
                await client.CommandAsync("SELECT", database.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
                await client.CommandAsync(new byte[][] { Encoding.ASCII.GetBytes("DEL"), Array.Empty<byte>() }).ConfigureAwait(false);
            }
        }

        private static async Task AcquireEmptyKeyLockAsync(string owner, CancellationToken token)
        {
            DateTime deadline = DateTime.UtcNow + EmptyKeyLockWait;
            using (RawResp client = await RawResp.ConnectAsync(RedisReference.Endpoint, token).ConfigureAwait(false))
            {
                await client.CommandAsync("SELECT", _EmptyKeyLockDatabase.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
                while (true)
                {
                    // The lock expires on its own, so a run that dies never blocks the next one for long.
                    string reply = await client.CommandAsync("SET", _EmptyKeyLock, owner, "NX", "PX", "120000").ConfigureAwait(false);
                    if (reply.StartsWith("+OK", StringComparison.Ordinal)) return;
                    if (DateTime.UtcNow > deadline) throw new TimeoutException("The empty-key lock " + _EmptyKeyLock + " on the reference Redis stayed taken for " + EmptyKeyLockWait + ".");
                    await Task.Delay(200, token).ConfigureAwait(false);
                }
            }
        }

        private static async Task ReleaseEmptyKeyLockAsync(string owner)
        {
            try
            {
                using (RawResp client = await RawResp.ConnectAsync(RedisReference.Endpoint, CancellationToken.None).ConfigureAwait(false))
                {
                    await client.CommandAsync("SELECT", _EmptyKeyLockDatabase.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
                    string held = await client.CommandAsync("GET", _EmptyKeyLock).ConfigureAwait(false);
                    if (held.EndsWith("\r\n" + owner + "\r\n", StringComparison.Ordinal)) await client.CommandAsync("DEL", _EmptyKeyLock).ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                // The lock expires on its own.
            }
        }

        private static List<string> BulkItems(string wire)
        {
            // The bulk strings of a SCAN reply, in order: the cursor, then the keys.
            List<string> items = new List<string>();
            int i = 0;
            while (i < wire.Length)
            {
                int eol = wire.IndexOf("\r\n", i, StringComparison.Ordinal);
                if (eol < 0) break;
                string line = wire.Substring(i, eol - i);
                i = eol + 2;
                if (line.Length > 0 && line[0] == '$')
                {
                    int len = Int32.Parse(line.Substring(1), CultureInfo.InvariantCulture);
                    if (len < 0) continue;
                    items.Add(wire.Substring(i, len));
                    i += len + 2;
                }
            }
            return items;
        }

        private static string FirstLine(string wire)
        {
            int eol = wire.IndexOf("\r\n", StringComparison.Ordinal);
            return eol < 0 ? wire : wire.Substring(0, eol);
        }

        private static bool TryInteger(string wire, out long value)
        {
            value = 0;
            if (wire.Length < 2 || wire[0] != ':') return false;
            return Int64.TryParse(FirstLine(wire).Substring(1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
        }

        private static string Canonical(string wire, int group)
        {
            // Split the top-level aggregate into its elements, group them (pairs for maps and field/value arrays),
            // and sort the groups, so order does not matter.
            int pos = 0;
            string header = FirstLine(wire);
            if (header.Length == 0 || "*~%>".IndexOf(header[0]) < 0) return wire;
            if (header[0] == '%' && group < 2) group = 2;
            pos = header.Length + 2;
            List<string> elements = new List<string>();
            while (pos < wire.Length)
            {
                int end = Skip(wire, pos);
                elements.Add(wire.Substring(pos, end - pos));
                pos = end;
            }
            List<string> groups = new List<string>();
            for (int i = 0; i < elements.Count; i += group)
            {
                StringBuilder sb = new StringBuilder();
                for (int j = 0; j < group && i + j < elements.Count; j++) sb.Append(elements[i + j]);
                groups.Add(sb.ToString());
            }
            groups.Sort(StringComparer.Ordinal);
            return header + "\r\n" + String.Concat(groups);
        }

        private static int Skip(string wire, int pos)
        {
            int eol = wire.IndexOf("\r\n", pos, StringComparison.Ordinal);
            string line = wire.Substring(pos, eol - pos);
            int next = eol + 2;
            char type = line[0];
            if (type == '$' || type == '=' || type == '!')
            {
                int len = Int32.Parse(line.Substring(1), CultureInfo.InvariantCulture);
                return len < 0 ? next : next + len + 2;
            }
            if (type == '*' || type == '~' || type == '>')
            {
                int count = Int32.Parse(line.Substring(1), CultureInfo.InvariantCulture);
                for (int i = 0; i < count; i++) next = Skip(wire, next);
                return next;
            }
            if (type == '%' || type == '|')
            {
                int count = Int32.Parse(line.Substring(1), CultureInfo.InvariantCulture);
                for (int i = 0; i < count * 2; i++) next = Skip(wire, next);
                if (type == '|') next = Skip(wire, next);
                return next;
            }
            return next;
        }

        #endregion
    }
}
