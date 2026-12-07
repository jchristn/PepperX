namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Text.RegularExpressions;
    using System.Threading;
    using System.Threading.Tasks;
    using Touchstone.Core;

    /// <summary>
    /// A RESP3 command script run against a PepperX server and, when it is reachable, the reference Redis
    /// (database 15) at the same time. Every reply must equal its expectation (or match its pattern) on both
    /// servers, so the expectations are verified against Redis rather than assumed. Arguments may contain
    /// <c>{p}</c>, replaced by a unique key prefix per run; every key the script names is deleted on both servers
    /// afterwards. Sleep steps let lazy and active member expiry be observed on both servers.
    /// </summary>
    internal sealed class RespDiffScript
    {
        #region Private-Members

        private readonly List<string[]> _Args = new List<string[]>();
        private readonly List<string> _Expected = new List<string>();
        private readonly List<bool> _IsPattern = new List<bool>();
        private readonly List<int> _SleepMs = new List<int>();

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Add a step with an exact expected reply.
        /// </summary>
        /// <param name="expected">Expected wire reply.</param>
        /// <param name="args">Command and arguments.</param>
        /// <returns>This script.</returns>
        internal RespDiffScript Reply(string expected, params string[] args)
        {
            Add(expected, false, 0, args);
            return this;
        }

        /// <summary>
        /// Add a step whose reply must match a regular expression (anchored at both ends).
        /// </summary>
        /// <param name="pattern">Pattern.</param>
        /// <param name="args">Command and arguments.</param>
        /// <returns>This script.</returns>
        internal RespDiffScript Pattern(string pattern, params string[] args)
        {
            Add(pattern, true, 0, args);
            return this;
        }

        /// <summary>
        /// Add a pause.
        /// </summary>
        /// <param name="ms">Milliseconds.</param>
        /// <returns>This script.</returns>
        internal RespDiffScript Sleep(int ms)
        {
            Add(String.Empty, false, ms, Array.Empty<string>());
            return this;
        }

        /// <summary>
        /// Run against the PepperX server on a RESP port and, when available, the reference Redis.
        /// </summary>
        /// <param name="respPort">PepperX RESP port.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task RunAsync(int respPort, CancellationToken token)
        {
            string prefix = "sme-" + Guid.NewGuid().ToString("N").Substring(0, 10) + ":";
            Task<List<string>> pepperx = RunOneAsync("127.0.0.1:" + respPort, prefix, false, token);
            Task<List<string>>? redis = RedisReference.IsAvailable() ? RunOneAsync(RedisReference.Endpoint, prefix, true, token) : null;
            List<string> pxReplies = await pepperx.ConfigureAwait(false);
            List<string>? redisReplies = redis != null ? await redis.ConfigureAwait(false) : null;

            for (int i = 0; i < _Args.Count; i++)
            {
                if (_SleepMs[i] > 0) continue;
                string where = "step " + (i + 1) + " [" + String.Join(" ", _Args[i]).Replace("{p}", String.Empty) + "]";
                if (redisReplies != null) Check.True(Accepts(i, redisReplies[i]), "Redis " + where + ": expected " + Show(_Expected[i]) + ", Redis replied " + Show(redisReplies[i]));
                Check.True(Accepts(i, pxReplies[i]), "PepperX " + where + ": expected " + Show(_Expected[i]) + ", got " + Show(pxReplies[i]));
            }
        }

        #endregion

        #region Private-Methods

        private void Add(string expected, bool isPattern, int sleepMs, string[] args)
        {
            _Args.Add(args);
            _Expected.Add(expected);
            _IsPattern.Add(isPattern);
            _SleepMs.Add(sleepMs);
        }

        private bool Accepts(int index, string reply)
        {
            if (_IsPattern[index]) return Regex.IsMatch(reply, "^(?:" + _Expected[index] + ")$");
            return String.Equals(_Expected[index], reply, StringComparison.Ordinal);
        }

        private async Task<List<string>> RunOneAsync(string endpoint, string prefix, bool isRedis, CancellationToken token)
        {
            List<string> replies = new List<string>();
            HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
            using (RawResp client = await RawResp.ConnectAsync(endpoint, token).ConfigureAwait(false))
            {
                await client.CommandAsync("HELLO", "3").ConfigureAwait(false);
                if (isRedis) await client.CommandAsync("SELECT", "15").ConfigureAwait(false);
                try
                {
                    for (int i = 0; i < _Args.Count; i++)
                    {
                        if (_SleepMs[i] > 0)
                        {
                            await Task.Delay(_SleepMs[i], token).ConfigureAwait(false);
                            replies.Add(String.Empty);
                            continue;
                        }

                        string[] args = new string[_Args[i].Length];
                        for (int j = 0; j < args.Length; j++)
                        {
                            args[j] = _Args[i][j].Replace("{p}", prefix);
                            if (args[j].StartsWith(prefix, StringComparison.Ordinal)) keys.Add(args[j]);
                        }
                        replies.Add(await client.CommandAsync(args).ConfigureAwait(false));
                    }
                }
                finally
                {
                    if (keys.Count > 0)
                    {
                        List<string> del = new List<string> { "DEL" };
                        del.AddRange(keys);
                        await client.CommandAsync(del.ToArray()).ConfigureAwait(false);
                    }
                }
            }
            return replies;
        }

        private static string Show(string wire)
        {
            return wire.Replace("\r\n", "\\r\\n");
        }

        #endregion
    }
}
