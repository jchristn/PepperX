namespace Test.Performance
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Runtime;
    using System.Runtime.InteropServices;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Records the environment of a run (docs/REDIS_PERFORMANCE_COMPARISON.md rule 8) and checks that the reference
    /// Redis is configured as the scenario says (section 9.1 item 6), so a mislabelled run cannot happen.
    /// </summary>
    public static class BenchEnvironment
    {
        #region Public-Methods

        /// <summary>
        /// Describe the harness host, every <c>BENCH_*</c> variable the driver set, and each target's server facts.
        /// </summary>
        /// <param name="targets">Targets.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A dictionary for the results archive.</returns>
        public static async Task<Dictionary<string, object>> CaptureAsync(IEnumerable<BenchTarget> targets, CancellationToken token)
        {
            Dictionary<string, object> env = new Dictionary<string, object>(StringComparer.Ordinal);
            env["Harness"] = ".NET " + Environment.Version + ", server GC " + GCSettings.IsServerGC + ", "
                + Environment.ProcessorCount + " logical CPUs, " + RuntimeInformation.OSDescription + " " + RuntimeInformation.OSArchitecture;

            SortedDictionary<string, string> bench = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (DictionaryEntry e in Environment.GetEnvironmentVariables())
            {
                string key = e.Key?.ToString() ?? String.Empty;
                if (key.StartsWith("BENCH_", StringComparison.Ordinal)) bench[key] = e.Value?.ToString() ?? String.Empty;
            }
            env["Driver"] = bench;

            Dictionary<string, object> servers = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (BenchTarget t in targets)
            {
                Dictionary<string, string> facts = new Dictionary<string, string>(StringComparer.Ordinal);
                facts["Endpoint"] = t.Host + ":" + t.Port.ToString(CultureInfo.InvariantCulture);
                facts["InProcess"] = t.InProcess.ToString();
                try
                {
                    await using (RespBenchConnection c = await RespBenchConnection.ConnectAsync(t.Host, t.Port, token).ConfigureAwait(false))
                    {
                        string info = (await c.CommandAsync("INFO", "server").ConfigureAwait(false)).Text ?? String.Empty;
                        foreach (string name in new[] { "redis_version", "pepperx_version", "redis_mode", "os", "arch_bits", "server_time_usec", "io_threads_active" })
                        {
                            string? v = Field(info, name);
                            if (v != null) facts[name] = v;
                        }
                        if (!t.IsPepperX)
                        {
                            foreach (string p in new[] { "appendonly", "appendfsync", "save", "io-threads", "maxmemory", "maxmemory-policy" })
                            {
                                facts["config:" + p] = await ConfigGetAsync(c, p).ConfigureAwait(false) ?? "?";
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    facts["Error"] = ex.Message;
                }
                servers[t.Name] = facts;
            }
            env["Servers"] = servers;
            return env;
        }

        /// <summary>
        /// Check the reference Redis against a profile.
        /// </summary>
        /// <param name="target">The Redis target.</param>
        /// <param name="profile">Profile name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Null when it matches, otherwise the reason.</returns>
        public static async Task<string?> CheckRedisProfileAsync(BenchTarget target, string profile, CancellationToken token)
        {
            Dictionary<string, string> expected = new Dictionary<string, string>(StringComparer.Ordinal);
            switch (profile)
            {
                case "nopersist":
                    expected["appendonly"] = "no";
                    expected["save"] = String.Empty;
                    break;
                case "iothreads":
                    expected["appendonly"] = "no";
                    expected["save"] = String.Empty;
                    break;
                case "aof-everysec":
                    expected["appendonly"] = "yes";
                    expected["appendfsync"] = "everysec";
                    break;
                case "aof-always":
                    expected["appendonly"] = "yes";
                    expected["appendfsync"] = "always";
                    break;
                default:
                    return "unknown Redis profile " + profile + " (nopersist, iothreads, aof-everysec, aof-always)";
            }

            await using (RespBenchConnection c = await RespBenchConnection.ConnectAsync(target.Host, target.Port, token).ConfigureAwait(false))
            {
                foreach (KeyValuePair<string, string> kv in expected)
                {
                    string? actual = await ConfigGetAsync(c, kv.Key).ConfigureAwait(false);
                    if (!String.Equals(actual, kv.Value, StringComparison.Ordinal))
                    {
                        return "Redis " + kv.Key + " is '" + actual + "', profile " + profile + " expects '" + kv.Value + "'";
                    }
                }
                // Redis 8 bundles JSON, Search, TimeSeries, and Bloom as modules loaded by the image's entrypoint; a
                // server started without them answers every module command with an error, which looks like throughput.
                RespBenchReply modules = await c.CommandAsync("MODULE", "LIST").ConfigureAwait(false);
                string listed = modules.ToString() ?? String.Empty;
                foreach (string module in new[] { "search", "ReJSON", "timeseries", "bf" })
                {
                    if (listed.IndexOf(module, StringComparison.Ordinal) < 0) return "Redis has no " + module + " module loaded (start it through the image's entrypoint)";
                }
                if (profile == "iothreads")
                {
                    string? threads = await ConfigGetAsync(c, "io-threads").ConfigureAwait(false);
                    if (!Int32.TryParse(threads, out int n) || n < 2) return "Redis io-threads is '" + threads + "', profile iothreads expects 2 or more";
                }
                else
                {
                    string? threads = await ConfigGetAsync(c, "io-threads").ConfigureAwait(false);
                    if (Int32.TryParse(threads, out int n) && n > 1) return "Redis io-threads is " + n + ", profile " + profile + " expects 1 (use the iothreads profile)";
                }
            }
            return null;
        }

        #endregion

        #region Private-Methods

        private static async Task<string?> ConfigGetAsync(RespBenchConnection c, string name)
        {
            RespBenchReply reply = await c.CommandAsync("CONFIG", "GET", name).ConfigureAwait(false);
            if (reply.Elements == null || reply.Elements.Count < 2) return null;
            return reply.Elements[1].Text;
        }

        private static string? Field(string info, string name)
        {
            foreach (string line in info.Split('\n'))
            {
                string trimmed = line.TrimEnd('\r');
                if (trimmed.StartsWith(name + ":", StringComparison.Ordinal)) return trimmed.Substring(name.Length + 1);
            }
            return null;
        }

        #endregion
    }
}
