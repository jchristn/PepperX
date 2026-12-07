namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Touchstone.Core;

    /// <summary>
    /// T-FUZ (M20-05): differential fuzzing over RESP. Each case runs the commands <see cref="RespFuzzGenerator"/>
    /// derives from one fixed seed against the pinned Redis and the PepperX target, one command at a time, and fails at
    /// the first reply that differs, printing the seed, the protocol, the command's index, the command, both replies,
    /// and the commands before it. Odd-numbered cases use RESP2 and even-numbered RESP3. Built for the Durable target;
    /// <see cref="TestTarget.Retarget"/> runs it on Memory.
    /// <para>The default run is short: <see cref="DefaultCommands"/> commands per seed. Set
    /// <c>PEPPERX_FUZZ_COMMANDS</c> for long runs (the catalog's 10,000 per seed), and <c>PEPPERX_FUZZ_SEED</c> (with
    /// <c>PEPPERX_FUZZ_PROTOCOL</c>, 2 or 3) to add a case for one more seed, for example to reproduce a failure.
    /// <c>PEPPERX_FUZZ_KEYS=binary</c> switches every case to the binary key alphabet (M24-13): keys hold NUL, CR LF,
    /// and bytes that are not valid UTF-8, and arguments travel as raw bytes.</para>
    /// </summary>
    public static class RespDifferentialFuzzSuite
    {
        #region Public-Members

        /// <summary>
        /// Commands per seed when <c>PEPPERX_FUZZ_COMMANDS</c> is unset.
        /// </summary>
        public static int DefaultCommands { get; set; } = 25;

        /// <summary>
        /// The database the fuzzer runs in on both servers.
        /// </summary>
        public static int Database { get; set; } = 11;

        /// <summary>
        /// Commands sent bare for arity errors are left out when listed here, with the reason (reply divergences that
        /// are recorded deviations rather than fuzz findings).
        /// </summary>
        public static IReadOnlyDictionary<string, string> ArityExclusions { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        #endregion

        #region Private-Members

        private const string Suite = "RespDifferentialFuzz";
        private const int FixedSeeds = 20;
        private const int SeedBase = 20260;
        private static readonly SemaphoreSlim _ArityGate = new SemaphoreSlim(1, 1);
        private static List<string>? _ArityCommands;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            int commands = CommandsPerSeed();
            bool binary = BinaryKeysRequested();
            string keys = binary ? " with binary keys" : String.Empty;
            for (int i = 1; i <= FixedSeeds; i++)
            {
                int seed = SeedBase + i;
                int protocol = i % 2 == 1 ? 2 : 3;
                string id = "T-FUZ-" + i.ToString("00", CultureInfo.InvariantCulture);
                cases.Add(Case(id, "Seed " + seed + ": " + commands + " random commands" + keys + " match Redis (RESP" + protocol + ")", seed, protocol, commands, binary));
            }

            string? extra = Environment.GetEnvironmentVariable("PEPPERX_FUZZ_SEED");
            int extraSeed;
            if (!String.IsNullOrWhiteSpace(extra) && Int32.TryParse(extra.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out extraSeed))
            {
                string? protocolText = Environment.GetEnvironmentVariable("PEPPERX_FUZZ_PROTOCOL");
                int extraProtocol = protocolText != null && protocolText.Trim() == "3" ? 3 : 2;
                cases.Add(Case("T-FUZ-SEED", "Seed " + extraSeed + " from PEPPERX_FUZZ_SEED: " + commands + " random commands" + keys + " match Redis (RESP" + extraProtocol + ")", extraSeed, extraProtocol, commands, binary));
            }

            return new TestSuiteDescriptor(Suite, "RESP differential fuzzing against Redis", cases);
        }

        /// <summary>
        /// The fixed seeds of the suite, in case order (odd cases RESP2, even RESP3).
        /// </summary>
        /// <returns>Seeds.</returns>
        public static IReadOnlyList<int> Seeds()
        {
            List<int> seeds = new List<int>();
            for (int i = 1; i <= FixedSeeds; i++) seeds.Add(SeedBase + i);
            return seeds;
        }

        /// <summary>
        /// Run one seed against the pinned Redis and the current target's shared server, failing at the first reply
        /// that differs.
        /// </summary>
        /// <param name="seed">Seed.</param>
        /// <param name="protocol">2 or 3.</param>
        /// <param name="commands">Commands to send.</param>
        /// <param name="binaryKeys">Use the binary key alphabet.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static Task RunSeedAsync(int seed, int protocol, int commands, bool binaryKeys, CancellationToken token)
        {
            return RunAsync(seed, protocol, commands, binaryKeys, token);
        }

        /// <summary>
        /// Commands per seed: <c>PEPPERX_FUZZ_COMMANDS</c>, else <see cref="DefaultCommands"/>.
        /// </summary>
        /// <returns>Commands per seed.</returns>
        public static int CommandsPerSeed()
        {
            string? text = Environment.GetEnvironmentVariable("PEPPERX_FUZZ_COMMANDS");
            int value;
            if (!String.IsNullOrWhiteSpace(text) && Int32.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value > 0) return value;
            return DefaultCommands;
        }

        #endregion

        #region Private-Methods

        private static bool BinaryKeysRequested()
        {
            string? text = Environment.GetEnvironmentVariable("PEPPERX_FUZZ_KEYS");
            return text != null && String.Equals(text.Trim(), "binary", StringComparison.OrdinalIgnoreCase);
        }

        private static TestCaseDescriptor Case(string id, string name, int seed, int protocol, int commands, bool binaryKeys)
        {
            if (!RedisReference.IsAvailable()) return new TestCaseDescriptor(Suite, id, name, _ => Task.CompletedTask, skipReason: RedisReference.SkipReason);
            // Built for the Durable target; TestTarget.Retarget lifts this skip for the Memory target.
            if (!PostgresTestFixture.IsAvailable()) return new TestCaseDescriptor(Suite, id, name, _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable");
            return new TestCaseDescriptor(Suite, id, name, async ct =>
            {
                await RunAsync(seed, protocol, commands, binaryKeys, ct).ConfigureAwait(false);
            });
        }

        private static async Task RunAsync(int seed, int protocol, int commands, bool binaryKeys, CancellationToken token)
        {
            RestTestServer server = await SharedServer.GetAsync(token).ConfigureAwait(false);
            string pepperxEndpoint = "127.0.0.1:" + server.RespPort;
            string prefix = "fz" + Guid.NewGuid().ToString("N").Substring(0, 10) + ":";
            List<string> arity = await ArityCommandsAsync(pepperxEndpoint, token).ConfigureAwait(false);
            RespFuzzGenerator generator = new RespFuzzGenerator(seed, prefix, arity, binaryKeys);
            List<RespFuzzCommand> history = new List<RespFuzzCommand>();

            try
            {
                using (RawResp redis = await OpenAsync(RedisReference.Endpoint, protocol, token).ConfigureAwait(false))
                using (RawResp pepperx = await OpenAsync(pepperxEndpoint, protocol, token).ConfigureAwait(false))
                {
                    for (int i = 0; i < commands; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        RespFuzzCommand command = generator.Next();
                        history.Add(command);
                        byte[][] args = RespFuzzGenerator.Encode(command.Args, binaryKeys);
                        Task<string> redisReply = Task.Run(() => redis.CommandAsync(args), token);
                        Task<string> pepperxReply = Task.Run(() => pepperx.CommandAsync(args), token);
                        string expected = await redisReply.ConfigureAwait(false);
                        string actual = await pepperxReply.ConfigureAwait(false);
                        if (!Matches(command, expected, actual))
                        {
                            throw new Exception(Describe(seed, protocol, i, history, expected, actual, binaryKeys));
                        }
                    }
                }
            }
            finally
            {
                await CleanAsync(RedisReference.Endpoint, prefix, token).ConfigureAwait(false);
                await CleanAsync(pepperxEndpoint, prefix, token).ConfigureAwait(false);
            }
        }

        private static async Task<RawResp> OpenAsync(string endpoint, int protocol, CancellationToken token)
        {
            RawResp client = await RawResp.ConnectAsync(endpoint, token).ConfigureAwait(false);
            if (protocol == 3) await client.CommandAsync("HELLO", "3").ConfigureAwait(false);
            await client.CommandAsync("SELECT", Database.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
            return client;
        }

        private static string Describe(int seed, int protocol, int index, List<RespFuzzCommand> history, string expected, string actual, bool binaryKeys)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("Assertion failed: seed ").Append(seed).Append(" RESP").Append(protocol).Append(binaryKeys ? " binary keys" : String.Empty).Append(" command ").Append(index + 1)
                .Append(" [").Append(Show(history[index])).Append("]: Redis ").Append(RedisParityRunner.Escape(expected))
                .Append(" PepperX ").Append(RedisParityRunner.Escape(actual));
            sb.Append(" | before it:");
            // PEPPERX_FUZZ_TRACE=1 lists every command before the divergence instead of the last six.
            bool trace = !String.IsNullOrEmpty(Environment.GetEnvironmentVariable("PEPPERX_FUZZ_TRACE"));
            for (int j = trace ? 0 : Math.Max(0, index - 6); j < index; j++) sb.Append(" (").Append(j + 1).Append(") ").Append(Show(history[j])).Append(';');
            sb.Append(" | reproduce with PEPPERX_FUZZ_SEED=").Append(seed).Append(" PEPPERX_FUZZ_PROTOCOL=").Append(protocol)
                .Append(" PEPPERX_FUZZ_COMMANDS=").Append(index + 1);
            if (binaryKeys) sb.Append(" PEPPERX_FUZZ_KEYS=binary");
            return sb.ToString();
        }

        private static string Show(RespFuzzCommand command)
        {
            // Bytes outside printable ASCII as \xHH, as redis-cli shows them.
            string text = command.ToString();
            StringBuilder sb = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (c >= 0x20 && c < 0x7F) sb.Append(c);
                else sb.Append("\\x").Append(((int)c).ToString("x2", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        private static bool Matches(RespFuzzCommand command, string expected, string actual)
        {
            if (expected == actual) return true;
            switch (command.Compare)
            {
                case RespFuzzCompareEnum.Unordered:
                    return Canonical(expected, false) == Canonical(actual, false);
                case RespFuzzCompareEnum.UnorderedPairs:
                    return Canonical(expected, true) == Canonical(actual, true);
                case RespFuzzCompareEnum.Near:
                    return Near(RespWireNode.Parse(expected), RespWireNode.Parse(actual), command.Tolerance);
                default:
                    return false;
            }
        }

        private static string Canonical(string wire, bool pairs)
        {
            RespWireNode node = RespWireNode.Parse(wire);
            if (!node.IsAggregate) return wire;
            List<string> items = new List<string>();
            int group = node.Type == '%' || pairs ? 2 : 1;
            for (int i = 0; i + group - 1 < node.Children.Count; i += group)
            {
                string item = node.Children[i].Wire;
                if (group == 2) item += node.Children[i + 1].Wire;
                items.Add(item);
            }
            items.Sort(StringComparer.Ordinal);
            return node.Type + node.Children.Count.ToString(CultureInfo.InvariantCulture) + "|" + String.Join("|", items);
        }

        private static bool Near(RespWireNode expected, RespWireNode actual, double tolerance)
        {
            if (expected.Type != actual.Type) return false;
            if (expected.IsAggregate)
            {
                if (expected.Children.Count != actual.Children.Count) return false;
                for (int i = 0; i < expected.Children.Count; i++)
                {
                    if (!Near(expected.Children[i], actual.Children[i], tolerance)) return false;
                }
                return true;
            }

            if (expected.Wire == actual.Wire) return true;
            double a;
            double b;
            if (!expected.TryNumber(out a) || !actual.TryNumber(out b)) return false;
            return Math.Abs(a - b) <= tolerance;
        }

        private static async Task<List<string>> ArityCommandsAsync(string pepperxEndpoint, CancellationToken token)
        {
            await _ArityGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (_ArityCommands != null) return _ArityCommands;
                Dictionary<string, long> redis = await CommandAritiesAsync(RedisReference.Endpoint, token).ConfigureAwait(false);
                Dictionary<string, long> pepperx = await CommandAritiesAsync(pepperxEndpoint, token).ConfigureAwait(false);
                List<string> names = new List<string>();
                foreach (KeyValuePair<string, long> entry in redis)
                {
                    long other;
                    if (!pepperx.TryGetValue(entry.Key, out other) || other != entry.Value) continue;
                    // Only commands that need an argument: sent bare they must fail on arity and change nothing.
                    if (entry.Value >= 0 ? entry.Value < 2 : -entry.Value < 2) continue;
                    if (ArityExclusions.ContainsKey(entry.Key)) continue;
                    names.Add(entry.Key);
                }
                names.Sort(StringComparer.Ordinal);
                _ArityCommands = names;
                return names;
            }
            finally
            {
                _ArityGate.Release();
            }
        }

        private static async Task<Dictionary<string, long>> CommandAritiesAsync(string endpoint, CancellationToken token)
        {
            Dictionary<string, long> arities = new Dictionary<string, long>(StringComparer.Ordinal);
            using (RawResp client = await RawResp.ConnectAsync(endpoint, token).ConfigureAwait(false))
            {
                RespWireNode all = RespWireNode.Parse(await client.CommandAsync("COMMAND").ConfigureAwait(false));
                foreach (RespWireNode command in all.Children)
                {
                    if (command.Children.Count < 2) continue;
                    long arity;
                    if (!Int64.TryParse(command.Children[1].Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out arity)) continue;
                    arities[command.Children[0].Text.ToUpperInvariant()] = arity;
                }
            }
            return arities;
        }

        private static async Task CleanAsync(string endpoint, string prefix, CancellationToken token)
        {
            try
            {
                using (RawResp client = await RawResp.ConnectAsync(endpoint, token).ConfigureAwait(false))
                {
                    await client.CommandAsync("SELECT", Database.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
                    string cursor = "0";
                    do
                    {
                        RespWireNode page = RespWireNode.Parse(await client.CommandAsync("SCAN", cursor, "MATCH", prefix + "*", "COUNT", "1000").ConfigureAwait(false));
                        if (page.Children.Count < 2) break;
                        cursor = page.Children[0].Text;
                        RespWireNode keys = page.Children[1];
                        if (keys.Children.Count > 0)
                        {
                            // Replies are read as Latin-1, so each char is one key byte: send the keys back as those
                            // bytes (binary keys included).
                            byte[][] del = new byte[keys.Children.Count + 1][];
                            del[0] = Encoding.ASCII.GetBytes("DEL");
                            for (int i = 0; i < keys.Children.Count; i++) del[i + 1] = Encoding.Latin1.GetBytes(keys.Children[i].Text);
                            await client.CommandAsync(del).ConfigureAwait(false);
                        }
                    }
                    while (cursor != "0");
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
