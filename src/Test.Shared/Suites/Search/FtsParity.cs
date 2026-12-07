namespace Test.Shared.Suites.Search
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Text.RegularExpressions;
    using System.Threading;
    using System.Threading.Tasks;
    using Touchstone.Core;

    /// <summary>
    /// T-FTS parity: a script runs against the reference Redis 8.12.1 and the current PepperX target in database 0
    /// (the only database that holds search indexes in Redis), RESP2 then RESP3, and each reply must match after
    /// fractional numbers are rounded to six significant digits (scores compare to six significant digits). Every
    /// index and key carries the run's <c>{p}</c> prefix; afterwards the prefixed indexes are dropped and the keys
    /// deleted on both servers. Scripts create the index before writing documents, because Redis numbers documents
    /// in hash-table order when it indexes existing keys in the background.
    /// </summary>
    internal static class FtsParity
    {
        #region Private-Members

        private static readonly Regex _Resp2Number = new Regex("\\$\\d+\\r\\n(-?(?:\\d+\\.\\d+|\\d+(?:\\.\\d+)?e[-+]?\\d+))\\r\\n", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        private static readonly Regex _Resp3Number = new Regex(",(-?(?:\\d+\\.\\d+|\\d+(?:\\.\\d+)?e[-+]?\\d+))\\r\\n", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        private static readonly SemaphoreSlim _RedisGate = new SemaphoreSlim(2, 2);

        #endregion

        #region Internal-Methods

        /// <summary>
        /// A parity case.
        /// </summary>
        /// <param name="id">Case id.</param>
        /// <param name="name">Display name.</param>
        /// <param name="script">Script text (RedisScript syntax; <c>{p}</c> is the run prefix).</param>
        /// <returns>Case.</returns>
        internal static TestCaseDescriptor Case(string id, string name, string script)
        {
            RedisScript parsed = RedisScript.Parse(id, script);
            return Case(id, name, parsed);
        }

        /// <summary>
        /// A parity case over a built script.
        /// </summary>
        /// <param name="id">Case id.</param>
        /// <param name="name">Display name.</param>
        /// <param name="script">Script.</param>
        /// <returns>Case.</returns>
        internal static TestCaseDescriptor Case(string id, string name, RedisScript script)
        {
            return Case(FtsKit.Suite, id, name, script);
        }

        /// <summary>
        /// A parity case in another suite.
        /// </summary>
        /// <param name="suite">Suite id.</param>
        /// <param name="id">Case id.</param>
        /// <param name="name">Display name.</param>
        /// <param name="script">Script.</param>
        /// <returns>Case.</returns>
        internal static TestCaseDescriptor Case(string suite, string id, string name, RedisScript script)
        {
            if (!RedisReference.IsAvailable())
            {
                return new TestCaseDescriptor(suite, id, id + ": " + name, _ => Task.CompletedTask, skipReason: RedisReference.SkipReason);
            }
            return new TestCaseDescriptor(suite, id, id + ": " + name, ct => CheckAsync(script, ct));
        }

        /// <summary>
        /// Run a script on both servers and compare.
        /// </summary>
        /// <param name="script">Script.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal static async Task CheckAsync(RedisScript script, CancellationToken token)
        {
            RestTestServer server = await SharedServer.GetAsync(token).ConfigureAwait(false);
            string pepperx = "127.0.0.1:" + server.RespPort;
            foreach (int protocol in new int[] { 2, 3 })
            {
                string prefix = "fts" + Guid.NewGuid().ToString("N").Substring(0, 10) + ":";
                List<string> redisReplies;
                List<string> pxReplies;
                await _RedisGate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    redisReplies = await RunAsync(RedisReference.Endpoint, script, prefix, protocol, token).ConfigureAwait(false);
                }
                finally
                {
                    await CleanAsync(RedisReference.Endpoint, prefix, token).ConfigureAwait(false);
                    _RedisGate.Release();
                }
                try
                {
                    pxReplies = await RunAsync(pepperx, script, prefix, protocol, token).ConfigureAwait(false);
                }
                finally
                {
                    await CleanAsync(pepperx, prefix, token).ConfigureAwait(false);
                }
                int r = 0;
                foreach (RedisScriptStep step in script.Steps)
                {
                    if (step.OnlyProtocol != 0 && step.OnlyProtocol != protocol) continue;
                    string expected = Normalize(redisReplies[r]);
                    string actual = Normalize(pxReplies[r]);
                    r++;
                    if (!RedisParityRunner.Matches(step, expected, actual))
                    {
                        throw new Exception("Assertion failed: " + script.Name + " RESP" + protocol + " step " + r + " [" + step.Line + "]: Redis "
                            + RedisParityRunner.Escape(expected) + " PepperX " + RedisParityRunner.Escape(actual));
                    }
                }
            }
        }

        /// <summary>
        /// Round fractional numbers in a raw reply to six significant digits.
        /// </summary>
        /// <param name="wire">Raw reply.</param>
        /// <returns>Normalized reply.</returns>
        internal static string Normalize(string wire)
        {
            string a = _Resp2Number.Replace(wire, m => "$#\r\n" + Round(m.Groups[1].Value) + "\r\n");
            return _Resp3Number.Replace(a, m => "," + Round(m.Groups[1].Value) + "\r\n");
        }

        #endregion

        #region Private-Methods

        private static string Round(string text)
        {
            double d;
            if (!Double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return text;
            return d.ToString("G6", CultureInfo.InvariantCulture);
        }

        private static async Task<List<string>> RunAsync(string endpoint, RedisScript script, string prefix, int protocol, CancellationToken token)
        {
            List<string> replies = new List<string>();
            using (RawResp client = await RawResp.ConnectAsync(endpoint, token).ConfigureAwait(false))
            {
                if (protocol == 3) await client.CommandAsync("HELLO", "3").ConfigureAwait(false);
                await client.CommandAsync("SELECT", "0").ConfigureAwait(false);
                foreach (RedisScriptStep step in script.Steps)
                {
                    if (step.OnlyProtocol != 0 && step.OnlyProtocol != protocol) continue;
                    byte[][] args = step.Resolve(prefix);
                    string reply = await client.CommandAsync(args).ConfigureAwait(false);
                    replies.Add(reply);
                    string verb = Encoding.UTF8.GetString(args[0]).ToUpperInvariant();
                    if ((verb == "FT.CREATE" || verb == "FT.ALTER" || verb == "FT.SYNUPDATE") && reply.StartsWith("+OK", StringComparison.Ordinal))
                    {
                        // Redis scans the whole database in the background after FT.CREATE and FT.ALTER; a document
                        // written while that scan runs can be indexed twice (its term counts then include the stale
                        // copy until GC), so wait for the scan before the next step.
                        string name = Encoding.UTF8.GetString(args[1]);
                        await TestWait.UntilAsync(async () =>
                        {
                            string info = await client.CommandAsync("FT.INFO", name).ConfigureAwait(false);
                            return info.Contains("indexing\r\n:0\r\n", StringComparison.Ordinal);
                        }, token, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
                    }
                }
            }
            return replies;
        }

        private static async Task CleanAsync(string endpoint, string prefix, CancellationToken token)
        {
            try
            {
                using (RawResp client = await RawResp.ConnectAsync(endpoint, token).ConfigureAwait(false))
                {
                    await client.CommandAsync("SELECT", "0").ConfigureAwait(false);
                    foreach (string name in Items(await client.CommandAsync("FT._LIST").ConfigureAwait(false)))
                    {
                        if (name.StartsWith(prefix, StringComparison.Ordinal)) await client.CommandAsync("FT.DROPINDEX", name).ConfigureAwait(false);
                    }
                    string cursor = "0";
                    do
                    {
                        List<string> items = Items(await client.CommandAsync("SCAN", cursor, "MATCH", prefix + "*", "COUNT", "1000").ConfigureAwait(false));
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
                    }
                    while (cursor != "0");
                    foreach (string dict in new string[] { prefix + "d1", prefix + "d2" })
                    {
                        List<string> terms = Items(await client.CommandAsync("FT.DICTDUMP", dict).ConfigureAwait(false));
                        if (terms.Count == 0) continue;
                        List<string> del = new List<string> { "FT.DICTDEL", dict };
                        del.AddRange(terms);
                        await client.CommandAsync(del.ToArray()).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception)
            {
                // Cleanup is best effort; every name carries a unique prefix.
            }
        }

        private static List<string> Items(string wire)
        {
            List<string> items = new List<string>();
            string[] lines = wire.Split("\r\n");
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line.Length == 0) continue;
                char t = line[0];
                if ((t == '$' || t == '=') && i + 1 < lines.Length && line != "$-1")
                {
                    items.Add(lines[i + 1]);
                    i++;
                }
                else if (t == '+')
                {
                    items.Add(line.Substring(1));
                }
            }
            return items;
        }

        #endregion
    }
}
