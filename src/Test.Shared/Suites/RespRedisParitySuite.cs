namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using StackExchange.Redis;
    using Touchstone.Core;

    /// <summary>
    /// RESP expiry commands against Redis semantics. One script of commands runs against PepperX and every
    /// reply is checked against the reply Redis documents. When a real Redis is reachable (the test compose
    /// starts one on port 6391; override with PEPPERX_TEST_REDIS), the same script also runs against it and
    /// the two servers' replies must agree, so the expectations themselves are verified, not assumed.
    /// </summary>
    public static class RespRedisParitySuite
    {
        private const string SuiteId = "RespRedisParity";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                ExpiryTestHelper.Case(SuiteId, "MatchesDocumentedReplies", "PepperX replies to the expiry command script exactly as Redis documents", async ct =>
                {
                    RestTestServer server = await SharedServer.GetAsync(ct);
                    using (ConnectionMultiplexer pepperx = await ConnectAsync("127.0.0.1:" + server.RespPort))
                    {
                        List<RespScriptStep> script = Script("px-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ":");
                        ScriptRun pepperxRun = await RunAsync(pepperx.GetDatabase(0), script, ct);
                        List<string> pepperxReplies = pepperxRun.Replies;
                        for (int i = 0; i < script.Count; i++)
                        {
                            Check.True(script[i].Accepts(pepperxReplies[i], pepperxRun.Elapsed[i]), "PepperX step " + (i + 1) + " [" + script[i].Display + "]: expected " + script[i].Expected + ", got " + pepperxReplies[i]);
                        }
                    }
                })
            };

            string redisEndpoint = Environment.GetEnvironmentVariable("PEPPERX_TEST_REDIS") ?? "127.0.0.1:6391";
            if (!PostgresTestFixture.IsAvailable() || !Reachable(redisEndpoint))
            {
                cases.Add(new TestCaseDescriptor(SuiteId, "MatchesRealRedis", "PepperX and a real Redis give the same replies to the expiry command script", _ => Task.CompletedTask,
                    skipReason: "No Redis at " + redisEndpoint + " (start it with docker compose -f docker/compose.test.yaml up -d --wait)"));
            }
            else
            {
                cases.Add(new TestCaseDescriptor(SuiteId, "MatchesRealRedis", "PepperX and a real Redis give the same replies to the expiry command script", async ct =>
                {
                    RestTestServer server = await SharedServer.GetAsync(ct);
                    using (ConnectionMultiplexer pepperx = await ConnectAsync("127.0.0.1:" + server.RespPort))
                    using (ConnectionMultiplexer redis = await ConnectAsync(redisEndpoint))
                    {
                        string prefix = "parity-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ":";
                        List<RespScriptStep> script = Script(prefix);
                        Task<ScriptRun> pxRun = RunAsync(pepperx.GetDatabase(0), script, ct);
                        Task<ScriptRun> redisRun = RunAsync(redis.GetDatabase(0), script, ct);
                        ScriptRun px = await pxRun;
                        ScriptRun real = await redisRun;
                        List<string> pxReplies = px.Replies;
                        List<string> redisReplies = real.Replies;

                        for (int i = 0; i < script.Count; i++)
                        {
                            string where = "step " + (i + 1) + " [" + script[i].Display + "]";
                            Check.True(script[i].Accepts(redisReplies[i], real.Elapsed[i]), "real Redis " + where + ": the script expects " + script[i].Expected + " but Redis replied " + redisReplies[i]);
                            if (script[i].Approximate)
                                Check.True(script[i].Accepts(pxReplies[i], px.Elapsed[i]), "PepperX " + where + ": Redis replied " + redisReplies[i] + ", PepperX " + pxReplies[i]);
                            else
                                Check.Equal(redisReplies[i], pxReplies[i], "PepperX " + where + " matches Redis");
                        }

                        await redis.GetDatabase(0).ExecuteAsync("DEL", prefix + "k", prefix + "c", prefix + "n", prefix + "s");
                    }
                }));
            }

            return new TestSuiteDescriptor(SuiteId, "RESP expiry vs Redis", cases);
        }

        private static List<RespScriptStep> Script(string p)
        {
            string k = p + "k";
            string c = p + "c";
            string n = p + "n";
            string s = p + "s";
            string m = p + "missing";
            long future = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 1000;
            long futureMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 2_000_000;
            long past = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 1000;
            long nowPlus100 = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 100;

            return new List<RespScriptStep>
            {
                new RespScriptStep("s:OK", "SET", k, "v"),
                new RespScriptStep("i:-1", "TTL", k),
                new RespScriptStep("i:-2", "TTL", m),
                new RespScriptStep("i:-2", "PTTL", m),
                new RespScriptStep("i:1", "EXPIRE", k, "100"),
                RespScriptStep.Near(100, 1, "TTL", k),
                new RespScriptStep("i:0", "EXPIRE", k, "50", "GT"),
                new RespScriptStep("i:1", "EXPIRE", k, "200", "GT"),
                new RespScriptStep("i:1", "EXPIRE", k, "100", "LT"),
                new RespScriptStep("i:0", "EXPIRE", k, "300", "LT"),
                new RespScriptStep("i:0", "EXPIRE", k, "10", "NX"),
                new RespScriptStep("i:1", "EXPIRE", k, "150", "XX"),
                RespScriptStep.Near(150, 1, "TTL", k),
                new RespScriptStep("i:1", "PERSIST", k),
                new RespScriptStep("i:0", "PERSIST", k),
                new RespScriptStep("i:0", "EXPIRE", k, "10", "XX"),
                new RespScriptStep("i:0", "EXPIRE", k, "10", "GT"),
                new RespScriptStep("i:1", "EXPIRE", k, "100", "LT"),
                new RespScriptStep("i:1", "PERSIST", k),
                new RespScriptStep("i:1", "EXPIRE", k, "100", "NX"),
                new RespScriptStep("e:ERR NX and XX, GT or LT options at the same time are not compatible", "EXPIRE", k, "10", "NX", "XX"),
                new RespScriptStep("e:ERR GT and LT options at the same time are not compatible", "EXPIRE", k, "10", "GT", "LT"),
                new RespScriptStep("e:ERR value is not an integer or out of range", "EXPIRE", k, "abc"),
                new RespScriptStep("e:ERR Unsupported option FOO", "EXPIRE", k, "10", "FOO"),
                new RespScriptStep("i:0", "EXPIRE", m, "10"),
                new RespScriptStep("i:0", "PERSIST", m),

                new RespScriptStep("s:OK", "SET", k, "v", "EX", "100"),
                RespScriptStep.Near(100, 1, "TTL", k),
                new RespScriptStep("s:OK", "SET", k, "v2"),
                new RespScriptStep("i:-1", "TTL", k),
                new RespScriptStep("s:OK", "SET", k, "v", "EX", "100"),
                new RespScriptStep("s:OK", "SET", k, "v3", "KEEPTTL"),
                RespScriptStep.Near(100, 1, "TTL", k),
                new RespScriptStep("b:v3", "GET", k),
                new RespScriptStep("e:ERR invalid expire time in 'set' command", "SET", k, "v", "EX", "0"),
                new RespScriptStep("e:ERR invalid expire time in 'set' command", "SET", k, "v", "EX", "-5"),
                new RespScriptStep("e:ERR invalid expire time in 'set' command", "SET", k, "v", "PX", "0"),
                new RespScriptStep("e:ERR syntax error", "SET", k, "v", "EX", "10", "KEEPTTL"),
                new RespScriptStep("e:ERR syntax error", "SET", k, "v", "EX", "10", "PX", "100"),
                new RespScriptStep("s:OK", "SET", k, "v", "PX", "100000"),
                RespScriptStep.Near(100000, 1000, "PTTL", k),

                new RespScriptStep("s:OK", "SET", c, "1", "EX", "100"),
                new RespScriptStep("i:2", "INCR", c),
                RespScriptStep.Near(100, 1, "TTL", c),
                new RespScriptStep("i:7", "INCRBY", c, "5"),
                new RespScriptStep("i:6", "DECR", c),
                RespScriptStep.Near(100, 1, "TTL", c),
                new RespScriptStep("b:6.5", "INCRBYFLOAT", c, "0.5"),
                RespScriptStep.Near(100, 1, "TTL", c),

                new RespScriptStep("s:OK", "SETEX", k, "100", "v"),
                RespScriptStep.Near(100, 1, "TTL", k),
                new RespScriptStep("e:ERR invalid expire time in 'setex' command", "SETEX", k, "0", "v"),
                new RespScriptStep("s:OK", "PSETEX", k, "100000", "v"),
                RespScriptStep.Near(100000, 1000, "PTTL", k),

                new RespScriptStep("b:v", "GETEX", k, "PERSIST"),
                new RespScriptStep("i:-1", "TTL", k),
                new RespScriptStep("b:v", "GETEX", k, "EX", "100"),
                RespScriptStep.Near(100, 1, "TTL", k),
                new RespScriptStep("b:v", "GETEX", k),
                RespScriptStep.Near(100, 1, "TTL", k),
                new RespScriptStep("nil", "GETEX", m, "EX", "10"),
                new RespScriptStep("e:ERR invalid expire time in 'getex' command", "GETEX", k, "EX", "0"),
                new RespScriptStep("e:ERR syntax error", "GETEX", k, "EX", "10", "PERSIST"),

                RespScriptStep.Near(nowPlus100, 2, "EXPIRETIME", k),
                new RespScriptStep("i:-2", "EXPIRETIME", m),
                new RespScriptStep("i:1", "PERSIST", k),
                new RespScriptStep("i:-1", "EXPIRETIME", k),
                new RespScriptStep("i:-1", "PEXPIRETIME", k),
                new RespScriptStep("i:1", "EXPIREAT", k, future.ToString(CultureInfo.InvariantCulture)),
                new RespScriptStep("i:" + future, "EXPIRETIME", k),
                new RespScriptStep("i:1", "PEXPIREAT", k, futureMs.ToString(CultureInfo.InvariantCulture)),
                new RespScriptStep("i:" + futureMs, "PEXPIRETIME", k),

                new RespScriptStep("i:1", "EXPIRE", k, "100"),
                new RespScriptStep("b:v", "GETSET", k, "w"),
                new RespScriptStep("i:-1", "TTL", k),
                new RespScriptStep("i:1", "EXPIRE", k, "100"),
                new RespScriptStep("s:OK", "MSET", k, "x"),
                new RespScriptStep("i:-1", "TTL", k),

                new RespScriptStep("i:1", "EXPIRE", k, "100"),
                new RespScriptStep("nil", "SET", k, "y", "NX", "EX", "100"),
                new RespScriptStep("b:x", "GET", k),
                new RespScriptStep("nil", "SET", n, "v", "XX", "EX", "100"),
                new RespScriptStep("i:0", "EXISTS", n),
                new RespScriptStep("b:x", "SET", k, "z", "EX", "50", "GET"),
                RespScriptStep.Near(50, 1, "TTL", k),

                new RespScriptStep("i:1", "EXPIRE", k, "0"),
                RespScriptStep.EventuallyStep("i:0", "EXISTS", k),
                new RespScriptStep("nil", "GET", k),
                new RespScriptStep("i:-2", "TTL", k),
                new RespScriptStep("i:0", "DEL", k),
                new RespScriptStep("i:1", "SETNX", k, "again"),
                new RespScriptStep("i:-1", "TTL", k),

                new RespScriptStep("i:1", "EXPIREAT", k, past.ToString(CultureInfo.InvariantCulture)),
                new RespScriptStep("i:0", "EXISTS", k),
                new RespScriptStep("s:OK", "SET", k, "v"),
                new RespScriptStep("i:1", "PEXPIRE", k, "-100"),
                RespScriptStep.EventuallyStep("i:0", "EXISTS", k),
                new RespScriptStep("s:OK", "SET", k, "v", "EXAT", past.ToString(CultureInfo.InvariantCulture)),
                new RespScriptStep("i:0", "EXISTS", k),
                new RespScriptStep("s:OK", "SET", s, "v", "PXAT", futureMs.ToString(CultureInfo.InvariantCulture)),
                new RespScriptStep("i:" + futureMs, "PEXPIRETIME", s),
                new RespScriptStep("i:1", "DEL", s)
            };
        }

        private static async Task<ScriptRun> RunAsync(IDatabase db, List<RespScriptStep> script, CancellationToken ct)
        {
            ScriptRun run = new ScriptRun();
            Stopwatch watch = Stopwatch.StartNew();
            foreach (RespScriptStep step in script)
            {
                string reply = await ExecuteAsync(db, step).ConfigureAwait(false);
                if (step.Eventual && !step.Accepts(reply))
                {
                    await TestWait.UntilAsync(async () =>
                    {
                        reply = await ExecuteAsync(db, step).ConfigureAwait(false);
                        return step.Accepts(reply);
                    }, ct).ConfigureAwait(false);
                }
                run.Replies.Add(reply);
                run.Elapsed.Add(watch.Elapsed);
            }
            return run;
        }

        private static async Task<string> ExecuteAsync(IDatabase db, RespScriptStep step)
        {
            try
            {
                object[] args = new object[step.Args.Length - 1];
                for (int i = 1; i < step.Args.Length; i++) args[i - 1] = step.Args[i];
                RedisResult result = await db.ExecuteAsync(step.Args[0], args).ConfigureAwait(false);
                return Normalize(result);
            }
            catch (RedisServerException ex)
            {
                return "e:" + ex.Message;
            }
        }

        private static string Normalize(RedisResult result)
        {
            if (result.IsNull) return "nil";
            switch (result.Resp2Type)
            {
                case ResultType.Integer: return "i:" + ((long)result).ToString(CultureInfo.InvariantCulture);
                case ResultType.SimpleString: return "s:" + result.ToString();
                case ResultType.BulkString: return "b:" + result.ToString();
                case ResultType.Error: return "e:" + result.ToString();
                default: return "?:" + result.ToString();
            }
        }

        private static async Task<ConnectionMultiplexer> ConnectAsync(string endpoint)
        {
            ConfigurationOptions options = ConfigurationOptions.Parse(endpoint);
            options.AbortOnConnectFail = false;
            options.ConnectTimeout = 15000;
            options.AllowAdmin = false;
            return await ConnectionMultiplexer.ConnectAsync(options).ConfigureAwait(false);
        }

        private static bool Reachable(string endpoint)
        {
            try
            {
                string[] parts = endpoint.Split(':');
                using (TcpClient client = new TcpClient())
                {
                    Task connect = client.ConnectAsync(parts[0], int.Parse(parts[1], CultureInfo.InvariantCulture));
                    return connect.Wait(1000) && client.Connected;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
