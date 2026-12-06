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
    /// A parity script over several connections (pub/sub, blocking, and transactions), run against the reference
    /// Redis and PepperX in RESP2 and RESP3 and compared step by step. Each line names a connection (a single lower-case
    /// letter, connected on first use, database 9 selected) and what it does:
    /// <list type="bullet">
    /// <item><c>a SET {p}k v</c>: send a command and read one frame (the reply).</item>
    /// <item><c>a SEND BLPOP {p}k 0</c>: send without reading (a blocking command or a subscribe).</item>
    /// <item><c>a READ</c>: read the next frame (a reply or a push), or <c>(nothing)</c> after 5 seconds.</item>
    /// <item><c>a QUIET</c>: check that no frame arrives within 300 milliseconds (records the frame if one does).</item>
    /// <item><c>a CLOSE</c>: close the connection.</item>
    /// <item><c>SLEEP 100</c>: wait 100 milliseconds.</item>
    /// </list>
    /// <c>{p}</c> is a fresh key prefix per run; the comparison directives of <see cref="RedisScript"/>
    /// (<c>@ignore</c>, <c>@unordered</c>, <c>@resp2</c>, ...) go after the connection letter.
    /// </summary>
    public sealed class MultiConnectionScript
    {
        #region Public-Members

        /// <summary>
        /// Script name.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Database selected on each connection. Default 9.
        /// </summary>
        public int Database { get; set; } = 9;

        /// <summary>
        /// How long <c>READ</c> waits. Default 5 seconds.
        /// </summary>
        public TimeSpan ReadTimeout { get; set; } = TimeSpan.FromSeconds(5);

        /// <summary>
        /// How long <c>QUIET</c> listens. Default 300 milliseconds.
        /// </summary>
        public TimeSpan QuietWindow { get; set; } = TimeSpan.FromMilliseconds(300);

        #endregion

        #region Private-Members

        private readonly List<Line> _Lines = new List<Line>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="name">Name.</param>
        public MultiConnectionScript(string name)
        {
            Name = name ?? String.Empty;
        }

        /// <summary>
        /// Parse a script.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="text">Script text.</param>
        /// <returns>Script.</returns>
        /// <exception cref="FormatException">A line is malformed.</exception>
        public static MultiConnectionScript Parse(string name, string text)
        {
            if (text == null) throw new ArgumentNullException(nameof(text));
            MultiConnectionScript script = new MultiConnectionScript(name);
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                script.AddLine(line);
            }
            return script;
        }

        /// <summary>
        /// A test case comparing a script between Redis and PepperX (the shared server of the current target).
        /// </summary>
        /// <param name="suiteId">Suite id.</param>
        /// <param name="caseId">Case id.</param>
        /// <param name="displayName">Display name.</param>
        /// <param name="text">Script text.</param>
        /// <returns>Case.</returns>
        public static TestCaseDescriptor Case(string suiteId, string caseId, string displayName, string text)
        {
            MultiConnectionScript script = Parse(caseId, text);
            if (!RedisReference.IsAvailable()) return new TestCaseDescriptor(suiteId, caseId, displayName, _ => Task.CompletedTask, skipReason: RedisReference.SkipReason);
            // Built for the Durable target; TestTarget.Retarget lifts this skip for the Memory target.
            if (!PostgresTestFixture.IsAvailable()) return new TestCaseDescriptor(suiteId, caseId, displayName, _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable");
            return new TestCaseDescriptor(suiteId, caseId, displayName, async ct =>
            {
                await script.CheckAsync(ct).ConfigureAwait(false);
            });
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Add one line.
        /// </summary>
        /// <param name="text">Line.</param>
        /// <returns>This script.</returns>
        /// <exception cref="FormatException">The line is malformed.</exception>
        public MultiConnectionScript AddLine(string text)
        {
            if (String.IsNullOrWhiteSpace(text)) throw new FormatException("Empty script line");
            string trimmed = text.Trim();
            int space = trimmed.IndexOf(' ');
            string first = space < 0 ? trimmed : trimmed.Substring(0, space);
            string rest = space < 0 ? String.Empty : trimmed.Substring(space + 1).Trim();

            if (first == "SLEEP")
            {
                _Lines.Add(new Line(String.Empty, VerbEnum.Sleep, null, Int32.Parse(rest, CultureInfo.InvariantCulture), trimmed));
                return this;
            }
            if (first.Length != 1 || first[0] < 'a' || first[0] > 'z') throw new FormatException("A script line starts with a connection letter: " + text);
            if (rest.Length == 0) throw new FormatException("A script line needs an action: " + text);

            string verbText = rest;
            int verbEnd = rest.IndexOf(' ');
            string verbWord = verbEnd < 0 ? rest : rest.Substring(0, verbEnd);
            switch (verbWord)
            {
                case "READ":
                    _Lines.Add(new Line(first, VerbEnum.Read, Directives(rest.Substring(verbWord.Length)), 0, trimmed));
                    return this;
                case "QUIET":
                    _Lines.Add(new Line(first, VerbEnum.Quiet, null, 0, trimmed));
                    return this;
                case "CLOSE":
                    _Lines.Add(new Line(first, VerbEnum.Close, null, 0, trimmed));
                    return this;
                case "SEND":
                    verbText = rest.Substring(verbWord.Length).Trim();
                    _Lines.Add(new Line(first, VerbEnum.Send, Step(verbText), 0, trimmed));
                    return this;
                default:
                    _Lines.Add(new Line(first, VerbEnum.Command, Step(verbText), 0, trimmed));
                    return this;
            }
        }

        /// <summary>
        /// Run against the reference Redis and the shared PepperX server of the current target in RESP2 and RESP3,
        /// and compare every recorded frame.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="Exception">A frame differs.</exception>
        public async Task CheckAsync(CancellationToken token)
        {
            RestTestServer server = await SharedServer.GetAsync(token).ConfigureAwait(false);
            await CheckAsync(RedisReference.Endpoint, "127.0.0.1:" + server.RespPort.ToString(CultureInfo.InvariantCulture), token).ConfigureAwait(false);
        }

        /// <summary>
        /// Run against two endpoints in RESP2 and RESP3 and compare every recorded frame.
        /// </summary>
        /// <param name="redisEndpoint">Reference endpoint.</param>
        /// <param name="pepperxEndpoint">PepperX endpoint.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="Exception">A frame differs.</exception>
        public async Task CheckAsync(string redisEndpoint, string pepperxEndpoint, CancellationToken token)
        {
            foreach (int protocol in new int[] { 2, 3 })
            {
                string prefix = "mcs" + Guid.NewGuid().ToString("N").Substring(0, 10) + ":";
                List<Recorded> expected = await RunAsync(redisEndpoint, prefix, protocol, token).ConfigureAwait(false);
                List<Recorded> actual = await RunAsync(pepperxEndpoint, prefix, protocol, token).ConfigureAwait(false);
                if (expected.Count != actual.Count) throw new Exception("Assertion failed: " + Name + " RESP" + protocol + " recorded " + expected.Count + " frames on Redis and " + actual.Count + " on PepperX");
                for (int i = 0; i < expected.Count; i++)
                {
                    // Both sides use the same prefix, so frames compare as sent; it is shortened only for the message.
                    string e = expected[i].Frame;
                    string a = actual[i].Frame;
                    RedisScriptStep? step = expected[i].Source.Step;
                    bool same = step != null ? RedisParityRunner.Matches(step, e, a) : e == a;
                    if (!same)
                    {
                        throw new Exception("Assertion failed: " + Name + " RESP" + protocol + " [" + expected[i].Source.Text + "]: Redis " + RedisParityRunner.Escape(Unprefix(e, prefix)) + " PepperX " + RedisParityRunner.Escape(Unprefix(a, prefix)));
                    }
                }
            }
        }

        /// <summary>
        /// Run against one endpoint and return each recorded frame as <c>line =&gt; frame</c>.
        /// </summary>
        /// <param name="endpoint">Endpoint.</param>
        /// <param name="protocol">2 or 3.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Transcript.</returns>
        public async Task<List<string>> TranscriptAsync(string endpoint, int protocol, CancellationToken token)
        {
            string prefix = "mcs" + Guid.NewGuid().ToString("N").Substring(0, 10) + ":";
            List<string> lines = new List<string>();
            foreach (Recorded r in await RunAsync(endpoint, prefix, protocol, token).ConfigureAwait(false))
            {
                lines.Add(r.Source.Text + " => " + RedisParityRunner.Escape(Unprefix(r.Frame, prefix)));
            }
            return lines;
        }

        #endregion

        #region Private-Methods

        private async Task<List<Recorded>> RunAsync(string endpoint, string prefix, int protocol, CancellationToken token)
        {
            List<Recorded> recorded = new List<Recorded>();
            Dictionary<string, RespPushClient> clients = new Dictionary<string, RespPushClient>(StringComparer.Ordinal);
            try
            {
                foreach (Line line in _Lines)
                {
                    if (line.Verb == VerbEnum.Sleep)
                    {
                        await Task.Delay(line.Milliseconds, token).ConfigureAwait(false);
                        continue;
                    }
                    if (line.Step != null && line.Step.OnlyProtocol != 0 && line.Step.OnlyProtocol != protocol) continue;

                    RespPushClient client = await ClientAsync(clients, line.Who, endpoint, protocol, token).ConfigureAwait(false);
                    switch (line.Verb)
                    {
                        case VerbEnum.Command:
                            await client.SendAsync(line.Step!.Resolve(prefix)).ConfigureAwait(false);
                            recorded.Add(new Recorded(line, await client.ReadAsync(ReadTimeout, token).ConfigureAwait(false)));
                            break;
                        case VerbEnum.Send:
                            await client.SendAsync(line.Step!.Resolve(prefix)).ConfigureAwait(false);
                            break;
                        case VerbEnum.Read:
                            recorded.Add(new Recorded(line, await client.ReadAsync(ReadTimeout, token).ConfigureAwait(false)));
                            break;
                        case VerbEnum.Quiet:
                            recorded.Add(new Recorded(line, await client.ReadAsync(QuietWindow, token).ConfigureAwait(false)));
                            break;
                        case VerbEnum.Close:
                            client.Dispose();
                            clients.Remove(line.Who);
                            break;
                    }
                }
            }
            finally
            {
                foreach (RespPushClient c in clients.Values) c.Dispose();
                await CleanAsync(endpoint, prefix, token).ConfigureAwait(false);
            }
            return recorded;
        }

        private async Task<RespPushClient> ClientAsync(Dictionary<string, RespPushClient> clients, string who, string endpoint, int protocol, CancellationToken token)
        {
            RespPushClient? client;
            if (clients.TryGetValue(who, out client)) return client;
            client = await RespPushClient.ConnectAsync(endpoint, token).ConfigureAwait(false);
            if (protocol == 3) await client.CommandAsync("HELLO", "3").ConfigureAwait(false);
            await client.CommandAsync("SELECT", Database.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
            clients[who] = client;
            return client;
        }

        private async Task CleanAsync(string endpoint, string prefix, CancellationToken token)
        {
            try
            {
                using (RawResp client = await RawResp.ConnectAsync(endpoint, token).ConfigureAwait(false))
                {
                    await client.CommandAsync("SELECT", Database.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
                    string cursor = "0";
                    for (int round = 0; round < 1000; round++)
                    {
                        string reply = await client.CommandAsync("SCAN", cursor, "MATCH", prefix + "*", "COUNT", "1000").ConfigureAwait(false);
                        List<string> items = BulkItems(reply);
                        if (items.Count == 0) break;
                        cursor = items[0];
                        if (items.Count > 1)
                        {
                            // Replies are read as Latin-1 (one char per byte): send binary keys back as their bytes.
                            byte[][] del = new byte[items.Count][];
                            del[0] = Encoding.ASCII.GetBytes("DEL");
                            for (int i = 1; i < items.Count; i++) del[i] = Encoding.Latin1.GetBytes(items[i]);
                            await client.CommandAsync(del).ConfigureAwait(false);
                        }
                        if (cursor == "0") break;
                    }
                }
            }
            catch (Exception)
            {
                // Best effort: a leftover key under a random prefix harms nothing.
            }
        }

        private static List<string> BulkItems(string wire)
        {
            List<string> items = new List<string>();
            string[] parts = wire.Split("\r\n");
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i].StartsWith("$", StringComparison.Ordinal) && parts[i] != "$-1" && i + 1 < parts.Length) items.Add(parts[++i]);
            }
            return items;
        }

        private static string Unprefix(string frame, string prefix)
        {
            // For messages only: bulk lengths still count the full prefix.
            return frame.Replace(prefix, "{p}");
        }

        private static RedisScriptStep Step(string text)
        {
            RedisScript parsed = RedisScript.Parse("line", text);
            if (parsed.Steps.Count != 1) throw new FormatException("A script line holds one command: " + text);
            return parsed.Steps[0];
        }

        private static RedisScriptStep? Directives(string text)
        {
            string trimmed = text.Trim();
            if (trimmed.Length == 0) return null;
            // A READ with directives (@ignore, @unordered, ...) compares like a command step.
            RedisScript parsed = RedisScript.Parse("line", trimmed + " READ");
            return parsed.Steps[0];
        }

        #endregion

        #region Private-Classes

        private enum VerbEnum
        {
            Command,
            Send,
            Read,
            Quiet,
            Close,
            Sleep
        }

        private sealed class Line
        {
            internal string Who { get; }

            internal VerbEnum Verb { get; }

            internal RedisScriptStep? Step { get; }

            internal int Milliseconds { get; }

            internal string Text { get; }

            internal Line(string who, VerbEnum verb, RedisScriptStep? step, int milliseconds, string text)
            {
                Who = who;
                Verb = verb;
                Step = step;
                Milliseconds = milliseconds;
                Text = text;
            }
        }

        private sealed class Recorded
        {
            internal Line Source { get; }

            internal string Frame { get; }

            internal Recorded(Line source, string frame)
            {
                Source = source;
                Frame = frame;
            }
        }

        #endregion
    }
}
