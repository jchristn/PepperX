namespace Test.Performance
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// The Lua script workloads of archive/EVAL_SUPPORT_PLAN.md E13. They are part of <see cref="WorkloadCatalog.All"/> and run
    /// unchanged on PepperX and on Redis; <c>bench/scripts.sh</c> runs them against the targets of the plan.
    /// </summary>
    public static class ScriptWorkloadCatalog
    {
        #region Private-Members

        private const int _Queues = 8;
        private const int _ComputeIterations = 20000;
        private const int _LongIterations = 100000;
        private const int _NeighborConnections = 16;
        private const double _NeighborRate = 1000;
        private const double _NeighborDurableRate = 200;
        private const int _CommandSets = 50;
        private const long _WorkerKeySpace = 10000000;
        private const int _CompletedToKeep = 100;
        private static readonly string _JobData = "{\"payload\":\"" + new string('x', 100) + "\"}";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Every script workload.
        /// </summary>
        /// <returns>Workloads.</returns>
        public static List<Workload> All()
        {
            List<Workload> list = new List<Workload>();
            list.Add(CompareAndDelete("script-cad-evalsha", "EVALSHA", ScriptInvocationEnum.EvalSha));
            list.Add(CompareAndDelete("script-cad-eval", "EVAL with the whole source", ScriptInvocationEnum.Eval));
            list.Add(CompareAndDelete("script-cad-fcall", "FCALL of the same body", ScriptInvocationEnum.FCall));
            list.Add(CompareAndDeleteMismatch());
            list.Add(TokenBucket());
            list.Add(JobQueue());
            list.Add(Compute());
            list.Add(ScriptOfCommands(5));
            list.Add(TransactionOfCommands(5));
            list.Add(ScriptOfCommands(20));
            list.Add(TransactionOfCommands(20));
            list.Add(Neighbor("script-neighbor-idle", "no script runs (the reference for the other three)", null));
            list.Add(Neighbor("script-neighbor-shared", "4 other connections run compare-and-delete scripts on other keys of the same database", NeighborShortScriptsAsync));
            list.Add(Neighbor("script-neighbor-exclusive", "another connection runs long scripts without a pause in the same database", (ctx, t) => NeighborLongScriptsAsync(ctx, 0, t)));
            list.Add(Neighbor("script-neighbor-other-db", "another connection runs long scripts without a pause in another database", (ctx, t) => NeighborLongScriptsAsync(ctx, 1, t)));
            return list;
        }

        #endregion

        #region Private-Methods

        private static Workload CompareAndDelete(string name, string how, ScriptInvocationEnum invocation)
        {
            // A lock as applications use it. Each worker has its own keys, so every release must succeed. The SET is in
            // the same write as the script, and both count as one operation: one lock cycle.
            return new Workload
            {
                Name = name,
                Description = "Lock cycle, many keys: SET PX, then compare-and-delete by " + how + ", in one write; 1 op = 1 cycle",
                Unit = "cycles",
                SetupAsync = (ctx, t) => LoadScriptsAsync(ctx, t, BenchScripts.CompareAndDelete),
                OperationAsync = async (ctx, w, t) =>
                {
                    long id = w.Index * _WorkerKeySpace + w.Uniform(Math.Max(10, ctx.Scaled(100000, 1000) / 50));
                    RespBenchConnection c = w.Connection!;
                    byte[] key = ctx.Key("lock");
                    c.Builder.Begin(5).Arg("SET").Key(key, id).Arg(w.Iteration).Arg("PX").Arg(60000);
                    BenchScripts.CompareAndDelete.Begin(c.Builder, invocation, 1, 1).Key(key, id).Arg(w.Iteration);
                    await c.FlushAsync(t).ConfigureAwait(false);
                    w.Errors += await c.SkipRepliesAsync(1, t).ConfigureAwait(false);
                    RespBenchReply reply = await c.ReadReplyAsync(t).ConfigureAwait(false);
                    if (reply.IsError || reply.Integer != 1) w.Errors++;
                    return 1;
                }
            };
        }

        private static Workload CompareAndDeleteMismatch()
        {
            return new Workload
            {
                Name = "script-cad-mismatch",
                Description = "Compare-and-delete by EVALSHA with another holder's token, many keys: nothing but the script call",
                SetupAsync = async (ctx, t) =>
                {
                    await LoadScriptsAsync(ctx, t, BenchScripts.CompareAndDelete).ConfigureAwait(false);
                    await ctx.LoadAsync(ctx.Scaled(100000, 1000), (b, i) =>
                    {
                        b.Begin(3).Arg("SET").Key(ctx.Key("held"), i).Arg("token-of-another-holder");
                        return 1;
                    }, t).ConfigureAwait(false);
                },
                OperationAsync = async (ctx, w, t) =>
                {
                    RespBenchConnection c = w.Connection!;
                    BenchScripts.CompareAndDelete.Begin(c.Builder, ScriptInvocationEnum.EvalSha, 1, 1).Key(ctx.Key("held"), w.Uniform(ctx.Scaled(100000, 1000))).Arg("token-of-this-caller-xx");
                    await c.FlushAsync(t).ConfigureAwait(false);
                    RespBenchReply reply = await c.ReadReplyAsync(t).ConfigureAwait(false);
                    if (reply.IsError || reply.Integer != 0) w.Errors++;
                    return 1;
                }
            };
        }

        private static Workload TokenBucket()
        {
            return new Workload
            {
                Name = "script-token-bucket",
                Description = "Token bucket by EVALSHA (HMGET, HSET, PEXPIRE), 10 tokens/s, capacity 20, skewed over 100,000 clients",
                SetupAsync = (ctx, t) => LoadScriptsAsync(ctx, t, BenchScripts.TokenBucket),
                OperationAsync = async (ctx, w, t) =>
                {
                    RespBenchConnection c = w.Connection!;
                    BenchScripts.TokenBucket.Begin(c.Builder, ScriptInvocationEnum.EvalSha, 1, 4).Key(ctx.Key("tb"), w.Skewed(ctx.Scaled(100000, 1000)))
                        .Arg(10).Arg(20).Arg(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()).Arg(1);
                    await c.FlushAsync(t).ConfigureAwait(false);
                    RespBenchReply reply = await c.ReadReplyAsync(t).ConfigureAwait(false);
                    if (reply.IsError || reply.Integer < 0 || reply.Integer > 1) w.Errors++;
                    else ctx.Add(reply.Integer == 1 ? "allowed" : "refused", 1);
                    return 1;
                },
                VerifyAsync = (ctx, t) =>
                {
                    ctx.Metrics["allowed_percent"] = 100.0 * ctx.Get("allowed") / Math.Max(1, ctx.Get("allowed") + ctx.Get("refused"));
                    return Task.FromResult(ctx.Get("allowed") > 0 ? null : "no request was allowed");
                }
            };
        }

        private static Workload JobQueue()
        {
            return new Workload
            {
                Name = "script-bullmq",
                Description = "BullMQ-like job: add, take, and finish, one EVALSHA each (lists, hashes, streams, sorted set, lock), 8 queues; 1 op = 1 job",
                Unit = "jobs",
                SetupAsync = (ctx, t) => LoadScriptsAsync(ctx, t, BenchScripts.JobAdd, BenchScripts.JobTake, BenchScripts.JobFinish),
                OperationAsync = async (ctx, w, t) =>
                {
                    // Not canceled between the steps, so that at the end every job added is also finished.
                    RespBenchConnection c = w.Connection!;
                    int queue = w.Index % _Queues;
                    string prefix = ctx.KeyText("job", queue) + ":";
                    long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

                    BenchScripts.JobAdd.Begin(c.Builder, ScriptInvocationEnum.EvalSha, 3, 3).Key(ctx.Key("id"), queue).Key(ctx.Key("wait"), queue).Key(ctx.Key("events"), queue)
                        .Arg(prefix).Arg(_JobData).Arg(now);
                    await c.FlushAsync(CancellationToken.None).ConfigureAwait(false);
                    RespBenchReply added = await c.ReadReplyAsync(CancellationToken.None).ConfigureAwait(false);
                    if (added.IsError || added.Integer < 1)
                    {
                        w.Errors++;
                        return 0;
                    }

                    BenchScripts.JobTake.Begin(c.Builder, ScriptInvocationEnum.EvalSha, 3, 4).Key(ctx.Key("wait"), queue).Key(ctx.Key("active"), queue).Key(ctx.Key("events"), queue)
                        .Arg(prefix).Arg(w.Index).Arg(30000).Arg(now);
                    await c.FlushAsync(CancellationToken.None).ConfigureAwait(false);
                    RespBenchReply taken = await c.ReadReplyAsync(CancellationToken.None).ConfigureAwait(false);
                    if (taken.Elements == null || taken.Elements.Count != 2 || taken.Elements[0].Bytes == null || taken.Elements[1].Elements == null || taken.Elements[1].Elements!.Count != 16)
                    {
                        w.Errors++;
                        return 0;
                    }

                    BenchScripts.JobFinish.Begin(c.Builder, ScriptInvocationEnum.EvalSha, 3, 6).Key(ctx.Key("active"), queue).Key(ctx.Key("completed"), queue).Key(ctx.Key("events"), queue)
                        .Arg(prefix).Arg(taken.Elements[0].Bytes).Arg(w.Index).Arg(now).Arg("\"done\"").Arg(_CompletedToKeep);
                    await c.FlushAsync(CancellationToken.None).ConfigureAwait(false);
                    RespBenchReply finished = await c.ReadReplyAsync(CancellationToken.None).ConfigureAwait(false);
                    if (finished.IsError || finished.Integer != 1)
                    {
                        w.Errors++;
                        return 0;
                    }
                    ctx.Add("jobs", 1);
                    return 1;
                },
                VerifyAsync = async (ctx, t) =>
                {
                    long ids = 0;
                    long left = 0;
                    await using (RespBenchConnection c = await ctx.ConnectAsync(t).ConfigureAwait(false))
                    {
                        for (int q = 0; q < _Queues; q++)
                        {
                            ids += (await c.CommandAsync("GET", ctx.KeyText("id", q)).ConfigureAwait(false)).Integer;
                            left += (await c.CommandAsync("LLEN", ctx.KeyText("wait", q)).ConfigureAwait(false)).Integer;
                            left += (await c.CommandAsync("LLEN", ctx.KeyText("active", q)).ConfigureAwait(false)).Integer;
                        }
                    }
                    long jobs = ctx.Get("jobs");
                    return ids == jobs && left == 0 ? null : ids + " jobs added, " + jobs + " finished, " + left + " left in the lists";
                }
            };
        }

        private static Workload Compute()
        {
            long expected = ComputeResult(_ComputeIterations);
            return new Workload
            {
                Name = "script-compute",
                Description = "Compute-heavy script without commands by EVALSHA: " + _ComputeIterations.ToString(CultureInfo.InvariantCulture) + " iterations of arithmetic and table writes",
                SetupAsync = (ctx, t) => LoadScriptsAsync(ctx, t, BenchScripts.Compute),
                OperationAsync = async (ctx, w, t) =>
                {
                    RespBenchConnection c = w.Connection!;
                    BenchScripts.Compute.Begin(c.Builder, ScriptInvocationEnum.EvalSha, 0, 1).Arg(_ComputeIterations);
                    await c.FlushAsync(t).ConfigureAwait(false);
                    RespBenchReply reply = await c.ReadReplyAsync(t).ConfigureAwait(false);
                    if (reply.IsError || reply.Integer != expected) w.Errors++;
                    return 1;
                }
            };
        }

        private static Workload ScriptOfCommands(int commands)
        {
            return new Workload
            {
                Name = "script-cmds-" + commands.ToString(CultureInfo.InvariantCulture),
                Description = "EVALSHA of a script that runs INCR on its " + commands.ToString(CultureInfo.InvariantCulture) + " keys; 1 op = 1 script",
                Unit = "scripts",
                SetupAsync = (ctx, t) => LoadScriptsAsync(ctx, t, BenchScripts.IncrementAll),
                OperationAsync = async (ctx, w, t) =>
                {
                    RespBenchConnection c = w.Connection!;
                    long first = FirstKey(w, commands);
                    BenchScripts.IncrementAll.Begin(c.Builder, ScriptInvocationEnum.EvalSha, commands, 0);
                    for (int i = 0; i < commands; i++) c.Builder.Key(ctx.Key("n"), first + i);
                    await c.FlushAsync(t).ConfigureAwait(false);
                    RespBenchReply reply = await c.ReadReplyAsync(t).ConfigureAwait(false);
                    if (reply.IsError || reply.Integer != commands) w.Errors++;
                    return 1;
                }
            };
        }

        private static Workload TransactionOfCommands(int commands)
        {
            return new Workload
            {
                Name = "multi-cmds-" + commands.ToString(CultureInfo.InvariantCulture),
                Description = "MULTI, INCR on " + commands.ToString(CultureInfo.InvariantCulture) + " keys, EXEC, in one write: the reference for script-cmds-" + commands.ToString(CultureInfo.InvariantCulture),
                Unit = "transactions",
                OperationAsync = async (ctx, w, t) =>
                {
                    RespBenchConnection c = w.Connection!;
                    long first = FirstKey(w, commands);
                    c.Builder.Begin(1).Arg("MULTI");
                    for (int i = 0; i < commands; i++) c.Builder.Begin(2).Arg("INCR").Key(ctx.Key("n"), first + i);
                    c.Builder.Begin(1).Arg("EXEC");
                    await c.FlushAsync(t).ConfigureAwait(false);
                    w.Errors += await c.SkipRepliesAsync(commands + 1, t).ConfigureAwait(false);
                    RespBenchReply reply = await c.ReadReplyAsync(t).ConfigureAwait(false);
                    if (reply.Elements == null || reply.Elements.Count != commands) w.Errors++;
                    return 1;
                }
            };
        }

        private static Workload Neighbor(string name, string background, Func<WorkloadContext, CancellationToken, Task>? scripts)
        {
            // Open loop, so that the time a command spends behind a script counts in full. The rate is far below what a
            // node can do, because a queue that grows would measure the length of the run.
            return new Workload
            {
                Name = name,
                Description = "Latency of SET and GET at a fixed rate while " + background,
                Connections = _NeighborConnections,
                Rate = target => target.Mode == "durable" ? _NeighborDurableRate : _NeighborRate,
                SetupAsync = async (ctx, t) =>
                {
                    await LoadScriptsAsync(ctx, t, BenchScripts.CompareAndDelete, BenchScripts.Compute).ConfigureAwait(false);
                    await ctx.LoadAsync(1000, (b, i) =>
                    {
                        b.Begin(3).Arg("SET").Key(ctx.Key("nb"), i).Arg("value");
                        return 1;
                    }, t).ConfigureAwait(false);
                },
                OperationAsync = async (ctx, w, t) =>
                {
                    RespBenchConnection c = w.Connection!;
                    if ((w.Iteration & 1) == 0) c.Builder.Begin(3).Arg("SET").Key(ctx.Key("nb"), w.Uniform(1000)).Arg("value");
                    else c.Builder.Begin(2).Arg("GET").Key(ctx.Key("nb"), w.Uniform(1000));
                    await c.FlushAsync(t).ConfigureAwait(false);
                    w.Errors += await c.SkipRepliesAsync(1, t).ConfigureAwait(false);
                    return 1;
                },
                BackgroundAsync = scripts,
                VerifyAsync = (ctx, t) =>
                {
                    if (scripts == null) return Task.FromResult<string?>(null);
                    ctx.Metrics["background_scripts"] = ctx.Get("scripts");
                    return Task.FromResult(ctx.Get("scripts") > 0 ? null : "no background script finished");
                }
            };
        }

        private static async Task NeighborShortScriptsAsync(WorkloadContext ctx, CancellationToken token)
        {
            List<Task> loops = new List<Task>();
            for (int i = 0; i < 4; i++)
            {
                int index = i;
                loops.Add(Task.Run(() => BackgroundLoopAsync(ctx, 0, async c =>
                {
                    byte[] key = ctx.Key("bg");
                    c.Builder.Begin(5).Arg("SET").Key(key, index).Arg("t").Arg("PX").Arg(60000);
                    BenchScripts.CompareAndDelete.Begin(c.Builder, ScriptInvocationEnum.EvalSha, 1, 1).Key(key, index).Arg("t");
                    await c.FlushAsync(CancellationToken.None).ConfigureAwait(false);
                    return await c.SkipRepliesAsync(2, CancellationToken.None).ConfigureAwait(false);
                }, token), CancellationToken.None));
            }
            await Task.WhenAll(loops).ConfigureAwait(false);
        }

        private static Task NeighborLongScriptsAsync(WorkloadContext ctx, int database, CancellationToken token)
        {
            return BackgroundLoopAsync(ctx, database, async c =>
            {
                BenchScripts.Compute.Begin(c.Builder, ScriptInvocationEnum.EvalSha, 0, 1).Arg(_LongIterations);
                await c.FlushAsync(CancellationToken.None).ConfigureAwait(false);
                return await c.SkipRepliesAsync(1, CancellationToken.None).ConfigureAwait(false);
            }, token);
        }

        private static async Task BackgroundLoopAsync(WorkloadContext ctx, int database, Func<RespBenchConnection, Task<int>> step, CancellationToken token)
        {
            await using (RespBenchConnection c = await ctx.ConnectAsync(CancellationToken.None).ConfigureAwait(false))
            {
                if (database != 0)
                {
                    RespBenchReply selected = await c.CommandAsync("SELECT", database.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
                    if (selected.IsError) throw new InvalidOperationException("SELECT: " + selected.Text);
                }
                while (!token.IsCancellationRequested)
                {
                    int errors = await step(c).ConfigureAwait(false);
                    if (errors > 0) ctx.BackgroundError(c.LastError);
                    else ctx.Add("scripts", 1);
                }
            }
        }

        private static async Task LoadScriptsAsync(WorkloadContext ctx, CancellationToken token, params BenchScript[] scripts)
        {
            await using (RespBenchConnection c = await ctx.ConnectAsync(token).ConfigureAwait(false))
            {
                foreach (BenchScript script in scripts) await script.LoadAsync(c, token).ConfigureAwait(false);
            }
        }

        private static long FirstKey(WorkerState w, int commands)
        {
            // Keys of this worker only: the pair compares the cost of the two forms, not how they wait for each other.
            return w.Index * _WorkerKeySpace + w.Uniform(_CommandSets) * commands;
        }

        private static long ComputeResult(int iterations)
        {
            long a = 0;
            for (int i = 1; i <= iterations; i++) a = (a * 31 + i) % 1000003;
            return a;
        }

        #endregion
    }
}
