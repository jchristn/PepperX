namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Test.Shared.Scripting;
    using Touchstone.Core;

    /// <summary>
    /// T-SCAT: every command of the catalog called directly and from a script. The command lines are those of every parity
    /// script of the other suites (<see cref="RedisScript.Created"/>), and those of <c>Fixtures/scripting/catalog.txt</c>. A command that
    /// is added to the catalog without any line that succeeds fails T-SCAT-03.
    /// </summary>
    public static class RespScriptCatalogSuite
    {
        #region Private-Members

        private const string Suite = "RespScriptCatalog";
        private const string Refusal = "-ERR This Redis command is not allowed from script\r\n";

        // Parity scripts with these are left out: they change the connection or the server, or run scripts of their own.
        private static readonly HashSet<string> _Left = new HashSet<string>(StringComparer.Ordinal)
        {
            "multi", "exec", "discard", "hello", "reset", "quit", "subscribe", "psubscribe", "ssubscribe", "unsubscribe", "punsubscribe", "sunsubscribe", "auth", "pepperx.scriptcontext",
            "eval", "evalsha", "eval_ro", "evalsha_ro", "fcall", "fcall_ro", "function", "script", "config", "shutdown", "debug", "monitor"
        };

        // Commands that no line calls with success, and why.
        private static readonly Dictionary<string, string> _Uncovered = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "flushall", "would empty both servers; E5.8-FlushAll and T-SCTX-02 call it in a script" },
            { "flushdb", "would empty a database that other scripts use; ScriptHost calls it in a script" },
            { "select", "does not change the caller's database, so the replies after it could not be compared; T-EVAL-09" },
            { "object|freq", "needs an LFU policy" },
            { "ft.synadd", "always an error, in Redis too" },
            { "ft.sugadd", "PepperX answers that it is not supported" },
            { "ft.sugdel", "PepperX answers that it is not supported" },
            { "ft.sugget", "PepperX answers that it is not supported" },
            { "ft.suglen", "PepperX answers that it is not supported" },
            { "ft.cursor|read", "needs the number of a cursor" },
            { "ft.cursor|del", "needs the number of a cursor" }
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(Suite, "RESP: every command from a script", new List<TestCaseDescriptor>
            {
                Case("T-SCAT-01", "Every command and subcommand with the flag noscript is refused in a script, and no other", RefusedAsync),
                Case("T-SCAT-02", "Every command with too few and too many arguments answers in a script as Redis does", ArityAsync),
                Case("T-SCAT-03", "Every command gives the same reply directly and from a script, under RESP2 and RESP3", RepliesAsync)
            });
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string id, string name, Func<string, RawResp, RawResp, CancellationToken, Task> body)
        {
            string? skip = !RedisReference.IsAvailable() ? RedisReference.SkipReason : PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            return new TestCaseDescriptor(Suite, id, id + ": " + name, async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                string endpoint = "127.0.0.1:" + server.RespPort.ToString(CultureInfo.InvariantCulture);
                using RawResp redis = await RawResp.ConnectAsync(RedisReference.Endpoint, ct).ConfigureAwait(false);
                using RawResp pepperx = await RawResp.ConnectAsync(endpoint, ct).ConfigureAwait(false);
                await body(endpoint, redis, pepperx, ct).ConfigureAwait(false);
            }, skipReason: skip);
        }

        private static async Task RefusedAsync(string endpoint, RawResp redis, RawResp pepperx, CancellationToken token)
        {
            CommandCatalog catalog = await CommandCatalog.ReadAsync(pepperx).ConfigureAwait(false);
            CommandCatalog reference = await CommandCatalog.ReadAsync(redis).ConfigureAwait(false);
            List<string> failures = new List<string>();
            int refused = 0;
            foreach (string name in catalog.Names)
            {
                token.ThrowIfCancellationRequested();
                if (reference.Contains(name) && catalog.IsRefused(name) != reference.IsRefused(name)) failures.Add(name + ": noscript is " + catalog.IsRefused(name) + ", Redis says " + reference.IsRefused(name));
                // Without a command that PepperX adds, so that nothing is hidden behind the refusal of an unknown command.
                bool own = name.StartsWith("pepperx.", StringComparison.Ordinal);
                if (!catalog.IsRefused(name) && !own) continue;
                refused++;
                string[] line = catalog.Line(name, Math.Abs(catalog.Arity(name)));
                string actual = await ScriptAsync(pepperx, line, 2).ConfigureAwait(false);
                if (actual != Refusal) failures.Add(name + ": " + RedisParityRunner.Escape(actual));
                if (!reference.Contains(name)) continue;
                string expected = await ScriptAsync(redis, line, 2).ConfigureAwait(false);
                if (actual != expected) failures.Add(name + ": Redis " + RedisParityRunner.Escape(expected) + " PepperX " + RedisParityRunner.Escape(actual));
            }
            Check.True(refused > 40, "only " + refused + " commands are refused");
            Report(failures);
        }

        private static async Task ArityAsync(string endpoint, RawResp redis, RawResp pepperx, CancellationToken token)
        {
            CommandCatalog catalog = await CommandCatalog.ReadAsync(pepperx).ConfigureAwait(false);
            CommandCatalog reference = await CommandCatalog.ReadAsync(redis).ConfigureAwait(false);
            List<string> failures = new List<string>();
            int compared = 0;
            foreach (string name in catalog.Names)
            {
                token.ThrowIfCancellationRequested();
                if (!reference.Contains(name) || catalog.Arity(name) != reference.Arity(name)) continue;
                int arity = catalog.Arity(name);
                int words = name.Split('|').Length;
                List<int> counts = new List<int>();
                if (Math.Abs(arity) > words) counts.Add(Math.Abs(arity) - 1);
                if (arity > 0) counts.Add(arity + 1);
                foreach (int count in counts)
                {
                    string[] line = catalog.Line(name, count);
                    string expected = await ScriptAsync(redis, line, 2).ConfigureAwait(false);
                    string actual = await ScriptAsync(pepperx, line, 2).ConfigureAwait(false);
                    compared++;
                    if (actual != expected) failures.Add(String.Join(" ", line) + ": Redis " + RedisParityRunner.Escape(expected) + " PepperX " + RedisParityRunner.Escape(actual));
                }
            }
            Check.True(compared > 400, "only " + compared + " command lines");
            Report(failures);
        }

        private static async Task RepliesAsync(string endpoint, RawResp redis, RawResp pepperx, CancellationToken token)
        {
            CommandCatalog catalog = await CommandCatalog.ReadAsync(pepperx).ConfigureAwait(false);
            ScriptCatalogRun run = new ScriptCatalogRun(catalog, _Left, endpoint);
            Check.True(PepperXSuites.All.Count > 0, "building the suites creates their parity scripts");
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            List<RedisScript> scripts = RedisScript.Created.Where(s => s.Name != RespKeyspaceSuite.FixtureScript).ToList();
            foreach (string part in Encoding.UTF8.GetString(ScriptFixtures.Read("catalog.txt")).ReplaceLineEndings("\n").Split("\n\n"))
            {
                RedisScript script = RedisScript.Parse("catalog.txt", part);
                // Redis has search indexes in database 0 only.
                if (part.Contains("FT.CREATE", StringComparison.Ordinal)) script.Database = 0;
                await run.CompareAsync(script, true, token).ConfigureAwait(false);
            }
            // Every line takes PostgreSQL several transactions, so a short Durable run takes a sample that still has every command.
            bool all = TestTarget.Current == TestTargetEnum.Memory || Environment.GetEnvironmentVariable("LUA_FUZZ_SECONDS") != null;
            int number = 0;
            foreach (RedisScript script in scripts)
            {
                if (!seen.Add(String.Join("\n", script.Steps.Select(s => s.Line)))) continue;
                // The Durable sweeper may trim a series at any moment, and a raised retention shows whether it has.
                if (TestTarget.Current != TestTargetEnum.Memory && script.Steps.Any(s => s.Line.StartsWith("TS.ALTER", StringComparison.OrdinalIgnoreCase) && s.Line.Contains("RETENTION", StringComparison.OrdinalIgnoreCase))) continue;
                if (all || number++ % 12 == 0 || script.Steps.Any(s => IsNew(catalog, run, s.Line))) await run.CompareAsync(script, false, token).ConfigureAwait(false);
            }

            List<string> missing = catalog.Names.Where(n => !catalog.IsRefused(n) && !n.StartsWith("pepperx.", StringComparison.Ordinal) && !run.Succeeded.Contains(n) && !_Uncovered.ContainsKey(n)).ToList();
            if (missing.Count > 0) run.Failures.Add("no line that succeeds (add one to Fixtures/scripting/catalog.txt): " + String.Join(", ", missing));
            Console.WriteLine("T-SCAT-03: " + run.Compared + " command lines compared with the direct reply, " + run.ComparedWithRedis + " also with Redis");
            Report(run.Failures);
        }

        private static bool IsNew(CommandCatalog catalog, ScriptCatalogRun run, string line)
        {
            string lower = line.ToLowerInvariant();
            return catalog.Names.Any(n => !run.Succeeded.Contains(n) && !_Uncovered.ContainsKey(n) && !catalog.IsRefused(n) && lower.StartsWith(n.Replace('|', ' '), StringComparison.Ordinal));
        }

        private static Task<string> ScriptAsync(RawResp client, string[] line, int protocol)
        {
            return client.CommandAsync(ScriptCatalogRun.Script(line.Select(Encoding.UTF8.GetBytes).ToArray(), protocol));
        }

        private static void Report(List<string> failures)
        {
            Check.True(failures.Count == 0, failures.Count + " differences:" + String.Join(String.Empty, failures.Take(200).Select(f => Environment.NewLine + "  " + f)));
        }

        #endregion
    }
}
