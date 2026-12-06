namespace Test.Shared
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
    /// Stream parity scripts whose replies carry clock readings (pending idle times, delivery and seen times,
    /// consumer idle and inactive times): a line starting with <c>@mask</c> is compared after those readings are
    /// replaced on both sides, so the rest of the reply (ids, counts, consumers, order, shape) must still match
    /// Redis byte for byte. Every other line is compared as <see cref="RedisParityRunner"/> compares it.
    /// </summary>
    public static class StreamParity
    {
        #region Private-Members

        private static readonly Regex _Timestamp = new Regex(":1\\d{12}\\r\\n", RegexOptions.Compiled);
        private static readonly Regex _IdleField = new Regex("(\\$(?:4\\r\\nidle|8\\r\\ninactive)\\r\\n):-?\\d+\\r\\n", RegexOptions.Compiled);
        private static readonly Regex _PendingEntry = new Regex("(\\*4\\r\\n\\$\\d+\\r\\n\\d+-\\d+\\r\\n\\$\\d+\\r\\n[^\\r]*\\r\\n):\\d+(\\r\\n:\\d+\\r\\n)", RegexOptions.Compiled);

        #endregion

        #region Public-Methods

        /// <summary>
        /// A parity case whose script may hold <c>@mask</c> lines.
        /// </summary>
        /// <param name="suiteId">Suite id.</param>
        /// <param name="caseId">Case id.</param>
        /// <param name="displayName">Display name.</param>
        /// <param name="text">Script text.</param>
        /// <returns>Case.</returns>
        public static TestCaseDescriptor Case(string suiteId, string caseId, string displayName, string text)
        {
            HashSet<int> masked = new HashSet<int>();
            StringBuilder plain = new StringBuilder();
            int step = 0;
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                if (line.StartsWith("@mask ", StringComparison.Ordinal))
                {
                    masked.Add(step);
                    line = line.Substring(6);
                }
                plain.Append(line).Append('\n');
                step++;
            }

            RedisScript script = RedisScript.Parse(caseId, plain.ToString());
            if (!RedisReference.IsAvailable()) return new TestCaseDescriptor(suiteId, caseId, displayName, _ => Task.CompletedTask, skipReason: RedisReference.SkipReason);
            if (!PostgresTestFixture.IsAvailable()) return new TestCaseDescriptor(suiteId, caseId, displayName, _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable");
            return new TestCaseDescriptor(suiteId, caseId, displayName, async ct =>
            {
                await CheckAsync(script, masked, ct).ConfigureAwait(false);
            });
        }

        /// <summary>
        /// Replace clock readings in a raw reply.
        /// </summary>
        /// <param name="wire">Raw reply.</param>
        /// <returns>Masked reply.</returns>
        public static string Mask(string wire)
        {
            string text = _IdleField.Replace(wire, "$1:<idle>\r\n");
            text = _PendingEntry.Replace(text, "$1:<idle>$2");
            text = _Timestamp.Replace(text, ":<time>\r\n");
            return text;
        }

        #endregion

        #region Private-Methods

        private static async Task CheckAsync(RedisScript script, HashSet<int> masked, CancellationToken token)
        {
            RestTestServer server = await SharedServer.GetAsync(token).ConfigureAwait(false);
            string pepperx = "127.0.0.1:" + server.RespPort;
            foreach (int protocol in new int[] { 2, 3 })
            {
                string prefix = "rps" + Guid.NewGuid().ToString("N").Substring(0, 10) + ":";
                List<string> redisReplies;
                List<string> pxReplies;
                try
                {
                    redisReplies = await RedisParityRunner.RunAsync(RedisReference.Endpoint, script, prefix, protocol, token).ConfigureAwait(false);
                    pxReplies = await RedisParityRunner.RunAsync(pepperx, script, prefix, protocol, token).ConfigureAwait(false);
                }
                finally
                {
                    await CleanAsync(RedisReference.Endpoint, prefix, token).ConfigureAwait(false);
                    await CleanAsync(pepperx, prefix, token).ConfigureAwait(false);
                }

                int r = 0;
                for (int i = 0; i < script.Steps.Count; i++)
                {
                    RedisScriptStep step = script.Steps[i];
                    if (step.OnlyProtocol != 0 && step.OnlyProtocol != protocol) continue;
                    string expected = redisReplies[r];
                    string actual = pxReplies[r];
                    r++;
                    bool ok = masked.Contains(i) ? Mask(expected) == Mask(actual) : RedisParityRunner.Matches(step, expected, actual);
                    if (!ok)
                    {
                        throw new Exception("Assertion failed: " + script.Name + " RESP" + protocol + " step " + r + " [" + step.Line + "]: Redis "
                            + Escape(expected, actual) + " PepperX " + Escape(actual, expected));
                    }
                }
            }
        }

        private static string Escape(string wire, string other)
        {
            // From a little before the first difference, so long replies show where they part.
            int same = 0;
            while (same < wire.Length && same < other.Length && wire[same] == other[same]) same++;
            int start = Math.Max(0, same - 120);
            string text = (start > 0 ? "..." : String.Empty) + wire.Substring(start);
            text = text.Replace("\r", "\\r").Replace("\n", "\\n");
            return text.Length > 600 ? text.Substring(0, 600) + "..." : text;
        }

        private static async Task CleanAsync(string endpoint, string prefix, CancellationToken token)
        {
            try
            {
                using (RawResp client = await RawResp.ConnectAsync(endpoint, token).ConfigureAwait(false))
                {
                    await client.CommandAsync("SELECT", RedisParityRunner.Database.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
                    string reply = await client.CommandAsync("KEYS", prefix + "*").ConfigureAwait(false);
                    foreach (Match m in Regex.Matches(reply, "\\$\\d+\\r\\n([^\\r]*)\\r\\n"))
                    {
                        await client.CommandAsync("DEL", m.Groups[1].Value).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception)
            {
                // Cleanup is best effort.
            }
        }

        #endregion
    }
}
