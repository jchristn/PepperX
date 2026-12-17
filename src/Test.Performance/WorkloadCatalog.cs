namespace Test.Performance
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// The M21-02 workloads. Each is written once against RESP (or REST) and runs unchanged on PepperX and the
    /// reference Redis. Dataset sizes follow Appendix B at <c>--scale 1</c>.
    /// </summary>
    public static class WorkloadCatalog
    {
        #region Private-Members

        private static readonly byte[] _Value64 = Filled(64);
        private static readonly byte[] _Value1K = Filled(1024);
        private static readonly byte[] _Value64K = Filled(65536);
        private static readonly int[] _SweepSizes = { 1024, 16384, 262144, 1048576 };
        private static readonly byte[][] _CacheValues = CacheValues();
        private const string _RestContainer = "resp0";
        private static readonly ConcurrentDictionary<string, string> _Datasets = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        private static readonly SemaphoreSlim _DatasetGate = new SemaphoreSlim(1, 1);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Every workload, in the order of V020_PLAN.md M21-02.
        /// </summary>
        /// <returns>Workloads.</returns>
        public static List<Workload> All()
        {
            List<Workload> list = new List<Workload>();
            list.Add(GetSetSmall());
            list.Add(SetLarge());
            list.Add(IncrHotKey());
            list.Add(GetHotKey());
            list.Add(Pipeline16());
            list.Add(HashSession());
            list.Add(HashFieldTtl());
            list.Add(ListQueue());
            list.Add(ZsetLeaderboard());
            list.Add(GeoSearch());
            list.Add(StreamConsumerGroup());
            list.Add(PfaddPfcount());
            list.Add(JsonGetSet());
            list.Add(JsonNumIncrBy());
            list.Add(BfAddExists());
            list.Add(TopkAdd());
            list.Add(TsAddRange());
            list.Add(TsMrange());
            list.Add(VsimKnn());
            list.Add(FtSearch("ft-search-text"));
            list.Add(FtSearch("ft-search-hybrid"));
            list.Add(FtSearch("ft-aggregate"));
            list.Add(PubsubFanout());
            list.Add(MultiExec());
            list.Add(CacheEviction());
            list.Add(RateLimitWindow());
            list.Add(CacheAsideRealistic());
            foreach (int size in _SweepSizes) list.Add(ValueSize(size));
            list.Add(RestCommand());
            list.Add(RestEnvelopeRead());
            list.Add(MixedProtocol());
            list.Add(RestPut());
            list.Add(S3Put());
            list.AddRange(ScriptWorkloadCatalog.All());
            return list;
        }

        /// <summary>
        /// Drop the shared datasets (search index and documents, vector set) loaded on a target.
        /// </summary>
        /// <param name="target">Target.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task DropDatasetsAsync(BenchTarget target, CancellationToken token)
        {
            List<string> keys = new List<string>(_Datasets.Keys);
            foreach (string key in keys)
            {
                if (!key.StartsWith(target.Name + "|", StringComparison.Ordinal)) continue;
                string prefix = _Datasets[key];
                WorkloadContext ctx = new WorkloadContext(target, new PerfOptions(), prefix);
                try
                {
                    if (key.EndsWith("|ft", StringComparison.Ordinal))
                    {
                        await using (RespBenchConnection c = await ctx.ConnectAsync(token).ConfigureAwait(false))
                        {
                            await c.CommandAsync("FT.DROPINDEX", prefix + "idx", "DD").ConfigureAwait(false);
                        }
                    }
                    await ctx.DeletePrefixAsync(token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("    dataset cleanup failed: " + ex.Message);
                }
                _Datasets.TryRemove(key, out string? _);
            }
        }

        #endregion

        #region Private-Methods-Core

        private static Workload GetSetSmall()
        {
            return new Workload
            {
                Name = "get-set-small",
                Description = "SET and GET alternating, 64-byte values, 100,000 keys, no pipelining",
                SetupAsync = (ctx, t) => LoadStrings(ctx, "k", ctx.Scaled(100000, 1000), t),
                OperationAsync = (ctx, w, t) =>
                {
                    long id = w.Uniform(ctx.Scaled(100000, 1000));
                    if ((w.Iteration & 1) == 0) w.Connection!.Builder.Begin(3).Arg("SET").Key(ctx.Key("k"), id).Arg(_Value64);
                    else w.Connection!.Builder.Begin(2).Arg("GET").Key(ctx.Key("k"), id);
                    return SendAsync(w, 1, t);
                }
            };
        }

        private static Workload Pipeline16()
        {
            return new Workload
            {
                Name = "pipeline-16",
                Description = "get-set-small with 16 commands per pipeline (8 SET, 8 GET)",
                SetupAsync = (ctx, t) => LoadStrings(ctx, "k", ctx.Scaled(100000, 1000), t),
                OperationAsync = (ctx, w, t) =>
                {
                    long keys = ctx.Scaled(100000, 1000);
                    for (int i = 0; i < 16; i++)
                    {
                        long id = w.Uniform(keys);
                        if ((i & 1) == 0) w.Connection!.Builder.Begin(3).Arg("SET").Key(ctx.Key("k"), id).Arg(_Value64);
                        else w.Connection!.Builder.Begin(2).Arg("GET").Key(ctx.Key("k"), id);
                    }
                    return SendAsync(w, 16, t);
                }
            };
        }

        private static Workload RateLimitWindow()
        {
            // The common fixed-window rate limiter: INCR the client's counter and give it a TTL the first time, in
            // one pipeline. Client ids follow a skewed (hot clients) distribution over 100,000.
            return new Workload
            {
                Name = "rate-limit-window",
                Description = "INCR + EXPIRE 60 NX pipelined per call, skewed over 100,000 client ids",
                OperationAsync = (ctx, w, t) =>
                {
                    long id = w.Skewed(ctx.Scaled(100000, 1000));
                    w.Connection!.Builder.Begin(2).Arg("INCR").Key(ctx.Key("rl"), id);
                    w.Connection!.Builder.Begin(4).Arg("EXPIRE").Key(ctx.Key("rl"), id).Arg("60").Arg("NX");
                    return SendAsync(w, 2, t);
                }
            };
        }

        private static Workload CacheAsideRealistic()
        {
            // Closer to a production cache than get-set-small: 90% reads, skewed keys, values from 100 B to 4 KiB.
            return new Workload
            {
                Name = "cache-aside-realistic",
                Description = "90% GET / 10% SET, skewed over 200,000 keys, values 100 B to 4 KiB (log-uniform)",
                SetupAsync = (ctx, t) => ctx.LoadAsync(ctx.Scaled(200000, 1000), (b, i) =>
                {
                    b.Begin(3).Arg("SET").Key(ctx.Key("ca"), i).Arg(_CacheValues[i % _CacheValues.Length]);
                    return 1;
                }, t),
                OperationAsync = (ctx, w, t) =>
                {
                    long id = w.Skewed(ctx.Scaled(200000, 1000));
                    if (w.Random.Next(10) == 0) w.Connection!.Builder.Begin(3).Arg("SET").Key(ctx.Key("ca"), id).Arg(_CacheValues[id % _CacheValues.Length]);
                    else w.Connection!.Builder.Begin(2).Arg("GET").Key(ctx.Key("ca"), id);
                    return SendAsync(w, 1, t);
                }
            };
        }

        private static Workload ValueSize(int size)
        {
            // The value-size sweep: where a large-value cliff begins. SET and GET alternate over 256 keys.
            byte[] value = Filled(size);
            string label = size >= 1048576 ? (size / 1048576) + "m" : (size / 1024) + "k";
            return new Workload
            {
                Name = "value-size-" + label,
                Description = "SET and GET alternating, " + label.ToUpperInvariant() + "iB values, 256 keys",
                SetupAsync = (ctx, t) => ctx.LoadAsync(256, (b, i) =>
                {
                    b.Begin(3).Arg("SET").Key(ctx.Key("vs"), i).Arg(value);
                    return 1;
                }, t, 4, 4),
                OperationAsync = (ctx, w, t) =>
                {
                    long id = w.Uniform(256);
                    if ((w.Iteration & 1) == 0) w.Connection!.Builder.Begin(3).Arg("SET").Key(ctx.Key("vs"), id).Arg(value);
                    else w.Connection!.Builder.Begin(2).Arg("GET").Key(ctx.Key("vs"), id);
                    return SendAsync(w, 1, t);
                }
            };
        }

        private static Workload SetLarge()
        {
            return new Workload
            {
                Name = "set-large",
                Description = "SET of 64 KiB values over 1,000 keys",
                OperationAsync = (ctx, w, t) =>
                {
                    w.Connection!.Builder.Begin(3).Arg("SET").Key(ctx.Key("big"), w.Uniform(1000)).Arg(_Value64K);
                    return SendAsync(w, 1, t);
                }
            };
        }

        private static Workload IncrHotKey()
        {
            return new Workload
            {
                Name = "incr-hot-key",
                Description = "INCR on one key from 200 connections; the final value must equal the INCRs acknowledged",
                Connections = 200,
                OperationAsync = async (ctx, w, t) =>
                {
                    w.Connection!.Builder.Begin(2).Arg("INCR").Key(ctx.Key("hot"), 0);
                    await w.Connection.FlushAsync(t).ConfigureAwait(false);
                    // The reply is always read, even after cancellation, so every applied INCR is counted.
                    int e = await w.Connection.SkipRepliesAsync(1, CancellationToken.None).ConfigureAwait(false);
                    w.Errors += e;
                    if (e == 0) ctx.Add("incr", 1);
                    return 1;
                },
                VerifyAsync = async (ctx, t) =>
                {
                    await using (RespBenchConnection c = await ctx.ConnectAsync(t).ConfigureAwait(false))
                    {
                        long value = (await c.CommandAsync("GET", ctx.KeyText("hot", 0)).ConfigureAwait(false)).Integer;
                        long expected = ctx.Get("incr");
                        return value == expected ? null : "counter is " + value + ", expected " + expected;
                    }
                }
            };
        }

        private static Workload GetHotKey()
        {
            // archive/WARDEN_PLAN.md PF5: reads of one key all map to one lock stripe, so they scale with connections only
            // when readers share the stripe.
            return new Workload
            {
                Name = "get-hot-key",
                Description = "GET of one 64-byte key from every connection (hot-key reads)",
                SetupAsync = (ctx, t) => LoadStrings(ctx, "hotread", 1, t),
                OperationAsync = (ctx, w, t) =>
                {
                    w.Connection!.Builder.Begin(2).Arg("GET").Key(ctx.Key("hotread"), 0);
                    return SendAsync(w, 1, t);
                }
            };
        }

        private static Workload HashSession()
        {
            return new Workload
            {
                Name = "hash-session",
                Description = "10,000 session hashes of 10 fields: 70% HGET, 20% HSET, 10% HGETALL",
                SetupAsync = (ctx, t) => LoadHashes(ctx, "sess", ctx.Scaled(10000, 100), t),
                OperationAsync = (ctx, w, t) =>
                {
                    long id = w.Uniform(ctx.Scaled(10000, 100));
                    int r = w.Random.Next(10);
                    RespCommandBuilder b = w.Connection!.Builder;
                    if (r < 7) b.Begin(3).Arg("HGET").Key(ctx.Key("sess"), id).Arg(Field(w.Random.Next(10)));
                    else if (r < 9) b.Begin(4).Arg("HSET").Key(ctx.Key("sess"), id).Arg(Field(w.Random.Next(10))).Arg(_Value64);
                    else b.Begin(2).Arg("HGETALL").Key(ctx.Key("sess"), id);
                    return SendAsync(w, 1, t);
                }
            };
        }

        private static Workload HashFieldTtl()
        {
            return new Workload
            {
                Name = "hash-field-ttl",
                Description = "10,000 hashes: HSET a field, HEXPIRE it (300 s), HGET it, in rotation",
                SetupAsync = (ctx, t) => LoadHashes(ctx, "hft", ctx.Scaled(10000, 100), t),
                OperationAsync = (ctx, w, t) =>
                {
                    long id = w.Uniform(ctx.Scaled(10000, 100));
                    string field = Field(w.Random.Next(10));
                    RespCommandBuilder b = w.Connection!.Builder;
                    switch (w.Iteration % 3)
                    {
                        case 0: b.Begin(4).Arg("HSET").Key(ctx.Key("hft"), id).Arg(field).Arg(_Value64); break;
                        case 1: b.Begin(6).Arg("HEXPIRE").Key(ctx.Key("hft"), id).Arg(300).Arg("FIELDS").Arg(1).Arg(field); break;
                        default: b.Begin(3).Arg("HGET").Key(ctx.Key("hft"), id).Arg(field); break;
                    }
                    return SendAsync(w, 1, t);
                }
            };
        }

        private static Workload ListQueue()
        {
            return new Workload
            {
                Name = "list-queue",
                Description = "Producers LPUSH a timestamp to 8 queues, consumers BRPOP; end-to-end latency",
                EndToEnd = true,
                Unit = "items",
                Connections = 25,
                OperationAsync = async (ctx, w, t) =>
                {
                    await ctx.PaceAsync(50, t).ConfigureAwait(false);
                    ctx.Produce(1);
                    w.Connection!.Builder.Begin(3).Arg("LPUSH").Key(ctx.Key("q"), w.Index % 8).Arg(Stopwatch.GetTimestamp());
                    return await SendAsync(w, 1, t).ConfigureAwait(false);
                },
                BackgroundAsync = (ctx, t) => RunConsumersAsync(ctx, 25, t, async (c, index, histogram, token) =>
                {
                    c.Builder.Begin(3).Arg("BRPOP").Key(ctx.Key("q"), index % 8).Arg(1);
                    await c.FlushAsync(token).ConfigureAwait(false);
                    RespBenchReply reply = await c.ReadReplyAsync(token).ConfigureAwait(false);
                    if (reply.IsError) ctx.BackgroundError(reply.Text);
                    else if (reply.Elements != null && reply.Elements.Count == 2) ctx.Deliver(histogram, reply.Elements[1].Integer);
                })
            };
        }

        private static Workload ZsetLeaderboard()
        {
            return new Workload
            {
                Name = "zset-leaderboard",
                Description = "One 100,000-member leaderboard: 50% ZINCRBY, 30% ZREVRANGE top 10 WITHSCORES, 20% ZREVRANK",
                SetupAsync = (ctx, t) => ctx.LoadAsync(ctx.Scaled(100000, 1000), (b, i) =>
                {
                    b.Begin(4).Arg("ZADD").Key(ctx.Key("lb"), 0).Arg(i % 10007).Key(ctx.Key("m"), i);
                    return 1;
                }, t),
                OperationAsync = (ctx, w, t) =>
                {
                    long member = w.Uniform(ctx.Scaled(100000, 1000));
                    int r = w.Random.Next(10);
                    RespCommandBuilder b = w.Connection!.Builder;
                    if (r < 5) b.Begin(4).Arg("ZINCRBY").Key(ctx.Key("lb"), 0).Arg(1).Key(ctx.Key("m"), member);
                    else if (r < 8) b.Begin(5).Arg("ZREVRANGE").Key(ctx.Key("lb"), 0).Arg(0).Arg(9).Arg("WITHSCORES");
                    else b.Begin(3).Arg("ZREVRANK").Key(ctx.Key("lb"), 0).Key(ctx.Key("m"), member);
                    return SendAsync(w, 1, t);
                }
            };
        }

        private static Workload GeoSearch()
        {
            return new Workload
            {
                Name = "geo-search",
                Description = "100,000 points in a 1-degree square: GEOSEARCH FROMLONLAT BYRADIUS 5 km ASC COUNT 10",
                SetupAsync = (ctx, t) => ctx.LoadAsync(ctx.Scaled(100000, 1000), (b, i) =>
                {
                    Random r = new Random((int)i);
                    b.Begin(5).Arg("GEOADD").Key(ctx.Key("geo"), 0).Arg(-122.5 + r.NextDouble()).Arg(37.0 + r.NextDouble()).Key(ctx.Key("p"), i);
                    return 1;
                }, t),
                OperationAsync = (ctx, w, t) =>
                {
                    w.Connection!.Builder.Begin(11).Arg("GEOSEARCH").Key(ctx.Key("geo"), 0).Arg("FROMLONLAT")
                        .Arg(-122.45 + w.Random.NextDouble() * 0.9).Arg(37.05 + w.Random.NextDouble() * 0.9)
                        .Arg("BYRADIUS").Arg(5).Arg("km").Arg("ASC").Arg("COUNT").Arg(10);
                    return SendAsync(w, 1, t);
                }
            };
        }

        private static Workload StreamConsumerGroup()
        {
            return new Workload
            {
                Name = "stream-consumer-group",
                Description = "Producers XADD a timestamp to 4 streams; consumers XREADGROUP COUNT 10 BLOCK and XACK; end-to-end latency",
                EndToEnd = true,
                Unit = "entries",
                Connections = 25,
                SetupAsync = async (ctx, t) =>
                {
                    await using (RespBenchConnection c = await ctx.ConnectAsync(t).ConfigureAwait(false))
                    {
                        for (int s = 0; s < 4; s++)
                        {
                            RespBenchReply r = await c.CommandAsync("XGROUP", "CREATE", ctx.KeyText("s", s), "g", "$", "MKSTREAM").ConfigureAwait(false);
                            if (r.IsError) throw new InvalidOperationException("XGROUP CREATE: " + r.Text);
                        }
                    }
                },
                OperationAsync = async (ctx, w, t) =>
                {
                    await ctx.PaceAsync(100, t).ConfigureAwait(false);
                    ctx.Produce(1);
                    w.Connection!.Builder.Begin(8).Arg("XADD").Key(ctx.Key("s"), w.Index % 4).Arg("MAXLEN").Arg("~").Arg(100000).Arg("*").Arg("ts").Arg(Stopwatch.GetTimestamp());
                    return await SendAsync(w, 1, t).ConfigureAwait(false);
                },
                BackgroundAsync = (ctx, t) => RunConsumersAsync(ctx, 24, t, async (c, index, histogram, token) =>
                {
                    c.Builder.Begin(11).Arg("XREADGROUP").Arg("GROUP").Arg("g").Arg("c" + index).Arg("COUNT").Arg(10).Arg("BLOCK").Arg(1000).Arg("STREAMS").Key(ctx.Key("s"), index % 4).Arg(">");
                    await c.FlushAsync(token).ConfigureAwait(false);
                    RespBenchReply reply = await c.ReadReplyAsync(token).ConfigureAwait(false);
                    if (reply.IsError)
                    {
                        ctx.BackgroundError(reply.Text);
                        return;
                    }
                    List<RespBenchReply>? entries = StreamEntries(reply);
                    if (entries == null || entries.Count == 0) return;
                    c.Builder.Begin(3 + entries.Count).Arg("XACK").Key(ctx.Key("s"), index % 4).Arg("g");
                    foreach (RespBenchReply entry in entries)
                    {
                        c.Builder.Arg(entry.Elements![0].Bytes!);
                        List<RespBenchReply>? fields = entry.Elements[1].Elements;
                        if (fields != null && fields.Count >= 2) ctx.Deliver(histogram, fields[1].Integer);
                    }
                    await c.FlushAsync(token).ConfigureAwait(false);
                    if (await c.SkipRepliesAsync(1, token).ConfigureAwait(false) > 0) ctx.BackgroundError(c.LastError);
                })
            };
        }

        private static Workload PfaddPfcount()
        {
            return new Workload
            {
                Name = "pfadd-pfcount",
                Description = "100 HyperLogLogs: 75% PFADD of a random element, 25% PFCOUNT",
                OperationAsync = (ctx, w, t) =>
                {
                    long id = w.Uniform(100);
                    if (w.Random.Next(4) < 3) w.Connection!.Builder.Begin(3).Arg("PFADD").Key(ctx.Key("hll"), id).Arg(w.Uniform(1000000000));
                    else w.Connection!.Builder.Begin(2).Arg("PFCOUNT").Key(ctx.Key("hll"), id);
                    return SendAsync(w, 1, t);
                }
            };
        }

        private static Workload PubsubFanout()
        {
            return new Workload
            {
                Name = "pubsub-fanout",
                Description = "4 publishers, 100 subscribers on one channel; deliveries per second and delivery latency",
                EndToEnd = true,
                Unit = "msgs",
                Connections = 4,
                SetupAsync = async (ctx, t) =>
                {
                    List<RespBenchConnection> subscribers = new List<RespBenchConnection>();
                    for (int i = 0; i < 100; i++)
                    {
                        RespBenchConnection c = await ctx.ConnectAsync(t).ConfigureAwait(false);
                        RespBenchReply r = await c.CommandAsync("SUBSCRIBE", ctx.Prefix + "ch").ConfigureAwait(false);
                        if (r.IsError) throw new InvalidOperationException("SUBSCRIBE: " + r.Text);
                        subscribers.Add(c);
                    }
                    ctx.State["subscribers"] = subscribers;
                },
                OperationAsync = async (ctx, w, t) =>
                {
                    await ctx.PaceAsync(400, t).ConfigureAwait(false);
                    w.Connection!.Builder.Begin(3).Arg("PUBLISH").Arg(ctx.Prefix + "ch").Arg(Stopwatch.GetTimestamp());
                    await w.Connection.FlushAsync(t).ConfigureAwait(false);
                    RespBenchReply r = await w.Connection.ReadReplyAsync(CancellationToken.None).ConfigureAwait(false);
                    if (r.IsError) w.Errors++;
                    else ctx.Produce(r.Integer);
                    return 1;
                },
                BackgroundAsync = async (ctx, t) =>
                {
                    List<RespBenchConnection> subscribers = (List<RespBenchConnection>)ctx.State["subscribers"];
                    List<Task> loops = new List<Task>();
                    foreach (RespBenchConnection c in subscribers)
                    {
                        RespBenchConnection conn = c;
                        loops.Add(Task.Run(async () =>
                        {
                            LatencyHistogram h = ctx.NewHistogram();
                            try
                            {
                                while (!t.IsCancellationRequested)
                                {
                                    RespBenchReply m = await conn.ReadReplyAsync(t).ConfigureAwait(false);
                                    if (m.Elements != null && m.Elements.Count == 3) ctx.Deliver(h, m.Elements[2].Integer);
                                }
                            }
                            catch (OperationCanceledException)
                            {
                            }
                            catch (Exception ex)
                            {
                                if (!t.IsCancellationRequested) ctx.BackgroundError(ex.Message);
                            }
                        }));
                    }
                    await Task.WhenAll(loops).ConfigureAwait(false);
                },
                CleanupAsync = async (ctx, t) =>
                {
                    if (ctx.State.TryGetValue("subscribers", out object? value))
                    {
                        foreach (RespBenchConnection c in (List<RespBenchConnection>)value) await c.DisposeAsync().ConfigureAwait(false);
                    }
                }
            };
        }

        private static Workload MultiExec()
        {
            return new Workload
            {
                Name = "multi-exec",
                Description = "MULTI, INCR, SET, EXEC over 1,000 counters; the counters must sum to the EXECs acknowledged",
                OperationAsync = async (ctx, w, t) =>
                {
                    long id = w.Uniform(1000);
                    RespCommandBuilder b = w.Connection!.Builder;
                    b.Begin(1).Arg("MULTI");
                    b.Begin(2).Arg("INCR").Key(ctx.Key("tx"), id);
                    b.Begin(3).Arg("SET").Key(ctx.Key("txv"), id).Arg(_Value64);
                    b.Begin(1).Arg("EXEC");
                    await w.Connection.FlushAsync(t).ConfigureAwait(false);
                    int e = await w.Connection.SkipRepliesAsync(4, CancellationToken.None).ConfigureAwait(false);
                    w.Errors += e;
                    if (e == 0) ctx.Add("exec", 1);
                    return 1;
                },
                VerifyAsync = async (ctx, t) =>
                {
                    await using (RespBenchConnection c = await ctx.ConnectAsync(t).ConfigureAwait(false))
                    {
                        c.Builder.Begin(1001).Arg("MGET");
                        for (int i = 0; i < 1000; i++) c.Builder.Key(ctx.Key("tx"), i);
                        await c.FlushAsync(t).ConfigureAwait(false);
                        RespBenchReply r = await c.ReadReplyAsync(t).ConfigureAwait(false);
                        long sum = 0;
                        if (r.Elements != null) foreach (RespBenchReply e in r.Elements) sum += e.Integer;
                        long expected = ctx.Get("exec");
                        return sum == expected ? null : "counters sum to " + sum + ", expected " + expected;
                    }
                }
            };
        }

        private static Workload CacheEviction()
        {
            return new Workload
            {
                Name = "cache-eviction",
                Description = "64 MiB limit, allkeys-lru, 200,000 keys of 1 KiB read with a skewed distribution; a miss sets the key",
                MemoryOnly = true,
                NeedsEmptyServer = true,
                Unit = "gets",
                SetupAsync = async (ctx, t) =>
                {
                    await using (RespBenchConnection c = await ctx.ConnectAsync(t).ConfigureAwait(false))
                    {
                        RespBenchReply mm = await c.CommandAsync("CONFIG", "GET", "maxmemory").ConfigureAwait(false);
                        RespBenchReply pol = await c.CommandAsync("CONFIG", "GET", "maxmemory-policy").ConfigureAwait(false);
                        ctx.State["maxmemory"] = mm.Elements != null && mm.Elements.Count == 2 ? mm.Elements[1].Text ?? "0" : "0";
                        ctx.State["policy"] = pol.Elements != null && pol.Elements.Count == 2 ? pol.Elements[1].Text ?? "noeviction" : "noeviction";
                        RespBenchReply used = await c.CommandAsync("INFO", "memory").ConfigureAwait(false);
                        long baseline = InfoField(used.Text, "used_memory");
                        long limit = baseline + 64L * 1024 * 1024;
                        ctx.State["limit"] = limit;
                        RespBenchReply r1 = await c.CommandAsync("CONFIG", "SET", "maxmemory-policy", "allkeys-lru").ConfigureAwait(false);
                        RespBenchReply r2 = await c.CommandAsync("CONFIG", "SET", "maxmemory", limit.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
                        if (r1.IsError || r2.IsError) throw new InvalidOperationException("CONFIG SET: " + (r1.IsError ? r1.Text : r2.Text));
                    }
                    await ctx.LoadAsync(200000, (b, i) =>
                    {
                        b.Begin(3).Arg("SET").Key(ctx.Key("c"), i).Arg(_Value1K);
                        return 1;
                    }, t).ConfigureAwait(false);
                },
                OperationAsync = async (ctx, w, t) =>
                {
                    long id = w.Skewed(200000);
                    w.Connection!.Builder.Begin(2).Arg("GET").Key(ctx.Key("c"), id);
                    await w.Connection.FlushAsync(t).ConfigureAwait(false);
                    w.Errors += await w.Connection.SkipRepliesAsync(1, t).ConfigureAwait(false);
                    bool miss = w.Connection.LastWasNull;
                    if (ctx.Measuring) ctx.Add(miss ? "miss" : "hit", 1);
                    if (miss)
                    {
                        w.Connection.Builder.Begin(3).Arg("SET").Key(ctx.Key("c"), id).Arg(_Value1K);
                        await w.Connection.FlushAsync(t).ConfigureAwait(false);
                        w.Errors += await w.Connection.SkipRepliesAsync(1, t).ConfigureAwait(false);
                    }
                    return 1;
                },
                VerifyAsync = (ctx, t) =>
                {
                    long hits = ctx.Get("hit");
                    long misses = ctx.Get("miss");
                    if (hits + misses > 0) ctx.Metrics["hit_rate"] = Math.Round(100.0 * hits / (hits + misses), 2);
                    return Task.FromResult<string?>(null);
                },
                CleanupAsync = async (ctx, t) =>
                {
                    await ctx.DeletePrefixAsync(t).ConfigureAwait(false);
                    await using (RespBenchConnection c = await ctx.ConnectAsync(t).ConfigureAwait(false))
                    {
                        if (ctx.State.TryGetValue("maxmemory", out object? mm)) await c.CommandAsync("CONFIG", "SET", "maxmemory", (string)mm).ConfigureAwait(false);
                        if (ctx.State.TryGetValue("policy", out object? pol)) await c.CommandAsync("CONFIG", "SET", "maxmemory-policy", (string)pol).ConfigureAwait(false);
                    }
                }
            };
        }

        #endregion

        #region Private-Methods-Modules

        private static Workload JsonGetSet()
        {
            return new Workload
            {
                Name = "json-get-set",
                Description = "10,000 small JSON documents: 50% JSON.GET $.name, 50% JSON.SET $.age",
                SetupAsync = (ctx, t) => LoadJson(ctx, ctx.Scaled(10000, 100), t),
                OperationAsync = (ctx, w, t) =>
                {
                    long id = w.Uniform(ctx.Scaled(10000, 100));
                    if ((w.Iteration & 1) == 0) w.Connection!.Builder.Begin(3).Arg("JSON.GET").Key(ctx.Key("doc"), id).Arg("$.name");
                    else w.Connection!.Builder.Begin(4).Arg("JSON.SET").Key(ctx.Key("doc"), id).Arg("$.age").Arg(w.Uniform(100));
                    return SendAsync(w, 1, t);
                }
            };
        }

        private static Workload JsonNumIncrBy()
        {
            return new Workload
            {
                Name = "json-numincrby",
                Description = "10,000 small JSON documents: JSON.NUMINCRBY $.counter 1",
                SetupAsync = (ctx, t) => LoadJson(ctx, ctx.Scaled(10000, 100), t),
                OperationAsync = (ctx, w, t) =>
                {
                    w.Connection!.Builder.Begin(4).Arg("JSON.NUMINCRBY").Key(ctx.Key("doc"), w.Uniform(ctx.Scaled(10000, 100))).Arg("$.counter").Arg(1);
                    return SendAsync(w, 1, t);
                }
            };
        }

        private static Workload BfAddExists()
        {
            return new Workload
            {
                Name = "bf-add-exists",
                Description = "16 Bloom filters (0.01, 1,000,000): 50% BF.ADD, 50% BF.EXISTS",
                SetupAsync = async (ctx, t) =>
                {
                    await using (RespBenchConnection c = await ctx.ConnectAsync(t).ConfigureAwait(false))
                    {
                        for (int i = 0; i < 16; i++) Expect(await c.CommandAsync("BF.RESERVE", ctx.KeyText("bf", i), "0.01", "1000000").ConfigureAwait(false), "BF.RESERVE");
                    }
                },
                OperationAsync = (ctx, w, t) =>
                {
                    long id = w.Uniform(16);
                    long item = w.Uniform(10000000);
                    if ((w.Iteration & 1) == 0) w.Connection!.Builder.Begin(3).Arg("BF.ADD").Key(ctx.Key("bf"), id).Arg(item);
                    else w.Connection!.Builder.Begin(3).Arg("BF.EXISTS").Key(ctx.Key("bf"), id).Arg(item);
                    return SendAsync(w, 1, t);
                }
            };
        }

        private static Workload TopkAdd()
        {
            return new Workload
            {
                Name = "topk-add",
                Description = "4 Top-K sketches (k 50): TOPK.ADD of a skewed item",
                SetupAsync = async (ctx, t) =>
                {
                    await using (RespBenchConnection c = await ctx.ConnectAsync(t).ConfigureAwait(false))
                    {
                        for (int i = 0; i < 4; i++) Expect(await c.CommandAsync("TOPK.RESERVE", ctx.KeyText("tk", i), "50").ConfigureAwait(false), "TOPK.RESERVE");
                    }
                },
                OperationAsync = (ctx, w, t) =>
                {
                    w.Connection!.Builder.Begin(3).Arg("TOPK.ADD").Key(ctx.Key("tk"), w.Uniform(4)).Arg(w.Skewed(100000));
                    return SendAsync(w, 1, t);
                }
            };
        }

        private static Workload TsAddRange()
        {
            return new Workload
            {
                Name = "ts-add-range",
                Description = "100 series: 75% TS.ADD * (DUPLICATE_POLICY LAST), 25% TS.REVRANGE - + COUNT 10",
                SetupAsync = async (ctx, t) =>
                {
                    await using (RespBenchConnection c = await ctx.ConnectAsync(t).ConfigureAwait(false))
                    {
                        for (int i = 0; i < 100; i++) Expect(await c.CommandAsync("TS.CREATE", ctx.KeyText("ts", i), "DUPLICATE_POLICY", "LAST").ConfigureAwait(false), "TS.CREATE");
                    }
                },
                OperationAsync = (ctx, w, t) =>
                {
                    long id = w.Uniform(100);
                    if (w.Random.Next(4) < 3) w.Connection!.Builder.Begin(4).Arg("TS.ADD").Key(ctx.Key("ts"), id).Arg("*").Arg(w.Random.NextDouble() * 100);
                    else w.Connection!.Builder.Begin(6).Arg("TS.REVRANGE").Key(ctx.Key("ts"), id).Arg("-").Arg("+").Arg("COUNT").Arg(10);
                    return SendAsync(w, 1, t);
                }
            };
        }

        private static Workload TsMrange()
        {
            return new Workload
            {
                Name = "ts-mrange",
                Description = "1,000 labelled series of 100 samples: TS.MRANGE - + COUNT 10 FILTER over 100 series",
                SetupAsync = async (ctx, t) =>
                {
                    long series = ctx.Scaled(1000, 10);
                    string run = RunLabel(ctx);
                    await ctx.LoadAsync(series, (b, i) =>
                    {
                        b.Begin(9).Arg("TS.CREATE").Key(ctx.Key("tsm"), i).Arg("LABELS").Arg("run").Arg(run).Arg("sensor").Arg(i).Arg("grp").Arg(i % 10);
                        return 1;
                    }, t).ConfigureAwait(false);
                    await ctx.LoadAsync(series * 100, (b, i) =>
                    {
                        b.Begin(4).Arg("TS.ADD").Key(ctx.Key("tsm"), i / 100).Arg(1700000000000L + (i % 100) * 1000).Arg(i % 977);
                        return 1;
                    }, t).ConfigureAwait(false);
                },
                OperationAsync = (ctx, w, t) =>
                {
                    string run = RunLabel(ctx);
                    w.Connection!.Builder.Begin(8).Arg("TS.MRANGE").Arg("-").Arg("+").Arg("COUNT").Arg(10).Arg("FILTER").Arg("run=" + run).Arg("grp=" + w.Uniform(10).ToString(CultureInfo.InvariantCulture));
                    return SendAsync(w, 1, t);
                }
            };
        }

        private static Workload VsimKnn()
        {
            return new Workload
            {
                Name = "vsim-knn",
                Description = "100,000 vectors of 384 dimensions, Q8: VSIM FP32 COUNT 10",
                SetupAsync = async (ctx, t) =>
                {
                    string prefix = await DatasetAsync(ctx, "vec", async (dsPrefix, token) =>
                    {
                        WorkloadContext ds = new WorkloadContext(ctx.Target, ctx.Options, dsPrefix);
                        long count = ctx.Scaled(100000, 1000);
                        byte[] key = ds.Key("vs");
                        await ds.LoadAsync(count, (b, i) =>
                        {
                            byte[] blob = Vector((int)i + 1, 384);
                            b.Begin(6).Arg("VADD").Key(key, 0).Arg("FP32").Arg(blob).Key(ds.Key("e"), i).Arg("Q8");
                            return 1;
                        }, token, 8, 50).ConfigureAwait(false);
                    }, t).ConfigureAwait(false);
                    ctx.State["ds"] = prefix;
                    List<byte[]> queries = new List<byte[]>();
                    for (int i = 0; i < 256; i++) queries.Add(Vector(1000000 + i, 384));
                    ctx.State["queries"] = queries;
                },
                OperationAsync = (ctx, w, t) =>
                {
                    WorkloadContext ds = DatasetContext(ctx);
                    List<byte[]> queries = (List<byte[]>)ctx.State["queries"];
                    w.Connection!.Builder.Begin(6).Arg("VSIM").Key(ds.Key("vs"), 0).Arg("FP32").Arg(queries[(int)w.Uniform(queries.Count)]).Arg("COUNT").Arg(10);
                    return SendAsync(w, 1, t);
                },
                CleanupAsync = (ctx, t) => Task.CompletedTask
            };
        }

        private static Workload FtSearch(string name)
        {
            string description = name switch
            {
                "ft-search-text" => "1,000,000 hash documents: FT.SEARCH of one term (1,000 matches) LIMIT 0 10",
                "ft-search-hybrid" => "1,000,000 hash documents: tag and numeric prefilter with KNN 10 over a 16-dimension FLAT vector",
                _ => "1,000,000 hash documents: FT.AGGREGATE of one term, GROUPBY a non-sortable tag, COUNT, SORTBY, MAX 5"
            };
            return new Workload
            {
                Name = name,
                Description = description,
                SetupAsync = async (ctx, t) =>
                {
                    string prefix = await DatasetAsync(ctx, "ft", LoadSearchDatasetAsync(ctx), t).ConfigureAwait(false);
                    ctx.State["ds"] = prefix;
                    List<byte[]> queries = new List<byte[]>();
                    for (int i = 0; i < 256; i++) queries.Add(Vector(5000000 + i, 16));
                    ctx.State["queries"] = queries;
                },
                OperationAsync = (ctx, w, t) =>
                {
                    WorkloadContext ds = DatasetContext(ctx);
                    string index = ds.Prefix + "idx";
                    RespCommandBuilder b = w.Connection!.Builder;
                    long term = w.Uniform(SearchTerms(ctx));
                    if (name == "ft-search-text")
                    {
                        b.Begin(6).Arg("FT.SEARCH").Arg(index).Arg("w" + term.ToString(CultureInfo.InvariantCulture)).Arg("LIMIT").Arg(0).Arg(10);
                    }
                    else if (name == "ft-search-hybrid")
                    {
                        List<byte[]> queries = (List<byte[]>)ctx.State["queries"];
                        long low = w.Uniform(800);
                        string query = "(@category:{c" + w.Uniform(50).ToString(CultureInfo.InvariantCulture) + "} @price:[" + low.ToString(CultureInfo.InvariantCulture) + " " + (low + 200).ToString(CultureInfo.InvariantCulture) + "])=>[KNN 10 @vec $B]";
                        b.Begin(12).Arg("FT.SEARCH").Arg(index).Arg(query).Arg("PARAMS").Arg(2).Arg("B").Arg(queries[(int)w.Uniform(queries.Count)])
                            .Arg("RETURN").Arg(1).Arg("title").Arg("DIALECT").Arg(2);
                    }
                    else
                    {
                        b.Begin(17).Arg("FT.AGGREGATE").Arg(index).Arg("w" + term.ToString(CultureInfo.InvariantCulture)).Arg("GROUPBY").Arg(1).Arg("@brand")
                            .Arg("REDUCE").Arg("COUNT").Arg(0).Arg("AS").Arg("c").Arg("SORTBY").Arg(2).Arg("@c").Arg("DESC").Arg("MAX").Arg(5);
                    }
                    return SendAsync(w, 1, t);
                },
                CleanupAsync = (ctx, t) => Task.CompletedTask
            };
        }

        #endregion

        #region Private-Methods-Rest

        private static Workload RestCommand()
        {
            return new Workload
            {
                Name = "rest-command",
                Description = "POST /command: SET and GET alternating on 1,000 keys",
                RedisComparable = false,
                UsesRest = true,
                RestOnly = true,
                OperationAsync = async (ctx, w, t) =>
                {
                    string key = ctx.KeyText("rc", w.Uniform(1000));
                    string body = (w.Iteration & 1) == 0
                        ? "{\"Command\":\"SET\",\"Arguments\":[\"" + new string('x', 64) + "\"]}"
                        : "{\"Command\":\"GET\"}";
                    using (StringContent content = new StringContent(body, Encoding.UTF8, "application/json"))
                    using (HttpResponseMessage response = await ctx.Http!.PostAsync("/v1.0/containers/" + _RestContainer + "/command?key=" + Uri.EscapeDataString(key), content, t).ConfigureAwait(false))
                    {
                        await response.Content.ReadAsByteArrayAsync(t).ConfigureAwait(false);
                        if (!response.IsSuccessStatusCode) w.Errors++;
                    }
                    return 1;
                }
            };
        }

        private static Workload RestPut()
        {
            return new Workload
            {
                Name = "rest-put-1k",
                Description = "PUT /object of 1 KiB over 1,000 keys",
                RedisComparable = false,
                UsesRest = true,
                RestOnly = true,
                SetupAsync = (ctx, t) => LoadStrings(ctx, "first", 1, t), // The first write over RESP creates the container.
                OperationAsync = (ctx, w, t) => PutObjectAsync(ctx, w, "/v1.0/containers/" + _RestContainer + "/object?key=" + Uri.EscapeDataString(ctx.KeyText("rp", w.Uniform(1000))), t)
            };
        }

        private static Workload S3Put()
        {
            return new Workload
            {
                Name = "s3-put-1k",
                Description = "S3 PutObject (anonymous) of 1 KiB over 1,000 keys",
                RedisComparable = false,
                UsesS3 = true,
                RestOnly = true,
                SetupAsync = (ctx, t) => LoadStrings(ctx, "first", 1, t), // The first write over RESP creates the container.
                OperationAsync = (ctx, w, t) => PutObjectAsync(ctx, w, ctx.Target.S3BaseUrl + "/" + _RestContainer + "/" + Uri.EscapeDataString(ctx.KeyText("sp", w.Uniform(1000))), t)
            };
        }

        private static async Task<int> PutObjectAsync(WorkloadContext ctx, WorkerState w, string url, CancellationToken token)
        {
            using (ByteArrayContent content = new ByteArrayContent(_Value1K))
            using (HttpResponseMessage response = await ctx.Http!.PutAsync(url, content, token).ConfigureAwait(false))
            {
                await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) w.Errors++;
            }
            return 1;
        }

        private static Workload RestEnvelopeRead()
        {
            return new Workload
            {
                Name = "rest-envelope-read",
                Description = "GET /object of a 10-field hash: the JSON value envelope",
                RedisComparable = false,
                UsesRest = true,
                RestOnly = true,
                SetupAsync = (ctx, t) => LoadHashes(ctx, "env", 1000, t),
                OperationAsync = async (ctx, w, t) =>
                {
                    string key = ctx.KeyText("env", w.Uniform(1000));
                    using (HttpResponseMessage response = await ctx.Http!.GetAsync("/v1.0/containers/" + _RestContainer + "/object?key=" + Uri.EscapeDataString(key), t).ConfigureAwait(false))
                    {
                        await response.Content.ReadAsByteArrayAsync(t).ConfigureAwait(false);
                        if (!response.IsSuccessStatusCode) w.Errors++;
                    }
                    return 1;
                }
            };
        }

        private static Workload MixedProtocol()
        {
            return new Workload
            {
                Name = "mixed-protocol",
                Description = "One keyspace over two protocols: RESP HSET and HGET, REST /command HGET, REST envelope read",
                RedisComparable = false,
                UsesRest = true,
                SetupAsync = (ctx, t) => LoadHashes(ctx, "mix", 1000, t),
                OperationAsync = async (ctx, w, t) =>
                {
                    long id = w.Uniform(1000);
                    switch (w.Iteration % 4)
                    {
                        case 0:
                            w.Connection!.Builder.Begin(4).Arg("HSET").Key(ctx.Key("mix"), id).Arg(Field(w.Random.Next(10))).Arg(_Value64);
                            return await SendAsync(w, 1, t).ConfigureAwait(false);
                        case 1:
                            w.Connection!.Builder.Begin(3).Arg("HGET").Key(ctx.Key("mix"), id).Arg(Field(w.Random.Next(10)));
                            return await SendAsync(w, 1, t).ConfigureAwait(false);
                        case 2:
                            using (StringContent content = new StringContent("{\"Command\":\"HGET\",\"Arguments\":[\"" + Field(w.Random.Next(10)) + "\"]}", Encoding.UTF8, "application/json"))
                            using (HttpResponseMessage response = await ctx.Http!.PostAsync("/v1.0/containers/" + _RestContainer + "/command?key=" + Uri.EscapeDataString(ctx.KeyText("mix", id)), content, t).ConfigureAwait(false))
                            {
                                await response.Content.ReadAsByteArrayAsync(t).ConfigureAwait(false);
                                if (!response.IsSuccessStatusCode) w.Errors++;
                            }
                            return 1;
                        default:
                            using (HttpResponseMessage response = await ctx.Http!.GetAsync("/v1.0/containers/" + _RestContainer + "/object?key=" + Uri.EscapeDataString(ctx.KeyText("mix", id)), t).ConfigureAwait(false))
                            {
                                await response.Content.ReadAsByteArrayAsync(t).ConfigureAwait(false);
                                if (!response.IsSuccessStatusCode) w.Errors++;
                            }
                            return 1;
                    }
                }
            };
        }

        #endregion

        #region Private-Methods-Helpers

        private static async Task<int> SendAsync(WorkerState w, int commands, CancellationToken token)
        {
            RespBenchConnection c = w.Connection!;
            await c.FlushAsync(token).ConfigureAwait(false);
            w.Errors += await c.SkipRepliesAsync(commands, token).ConfigureAwait(false);
            return commands;
        }

        private static async Task RunConsumersAsync(WorkloadContext ctx, int count, CancellationToken token, Func<RespBenchConnection, int, LatencyHistogram, CancellationToken, Task> step)
        {
            List<Task> loops = new List<Task>();
            for (int i = 0; i < count; i++)
            {
                int index = i;
                loops.Add(Task.Run(async () =>
                {
                    LatencyHistogram h = ctx.NewHistogram();
                    RespBenchConnection c = await ctx.ConnectAsync(token).ConfigureAwait(false);
                    try
                    {
                        while (!token.IsCancellationRequested) await step(c, index, h, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                    }
                    catch (Exception ex)
                    {
                        if (!token.IsCancellationRequested) ctx.BackgroundError(ex.Message);
                    }
                    finally
                    {
                        await c.DisposeAsync().ConfigureAwait(false);
                    }
                }));
            }
            await Task.WhenAll(loops).ConfigureAwait(false);
        }

        private static List<RespBenchReply>? StreamEntries(RespBenchReply reply)
        {
            // RESP2: [[stream, [[id, [field, value, ...]], ...]]]; RESP3 would be a map, not used here.
            if (reply.IsNull || reply.Elements == null || reply.Elements.Count == 0) return null;
            RespBenchReply first = reply.Elements[0];
            if (first.Elements == null || first.Elements.Count < 2) return null;
            return first.Elements[1].Elements;
        }

        private static Task LoadStrings(WorkloadContext ctx, string family, long count, CancellationToken token)
        {
            return ctx.LoadAsync(count, (b, i) =>
            {
                b.Begin(3).Arg("SET").Key(ctx.Key(family), i).Arg(_Value64);
                return 1;
            }, token);
        }

        private static Task LoadHashes(WorkloadContext ctx, string family, long count, CancellationToken token)
        {
            return ctx.LoadAsync(count, (b, i) =>
            {
                b.Begin(22).Arg("HSET").Key(ctx.Key(family), i);
                for (int f = 0; f < 10; f++) b.Arg(Field(f)).Arg(_Value64);
                return 1;
            }, token);
        }

        private static Task LoadJson(WorkloadContext ctx, long count, CancellationToken token)
        {
            return ctx.LoadAsync(count, (b, i) =>
            {
                string doc = "{\"name\":\"user-" + i.ToString(CultureInfo.InvariantCulture) + "\",\"age\":30,\"tags\":[\"a\",\"b\",\"c\"],\"address\":{\"city\":\"Springfield\",\"zip\":\"12345\"},\"counter\":0}";
                b.Begin(4).Arg("JSON.SET").Key(ctx.Key("doc"), i).Arg("$").Arg(doc);
                return 1;
            }, token);
        }

        /// <summary>
        /// Distinct title terms in the search dataset: one per 1,000 documents, so a term matches 1,000 documents
        /// at every scale.
        /// </summary>
        private static long SearchTerms(WorkloadContext ctx)
        {
            return Math.Max(1, ctx.Scaled(1000000, 1000) / 1000);
        }

        private static Func<string, CancellationToken, Task> LoadSearchDatasetAsync(WorkloadContext ctx)
        {
            return async (dsPrefix, token) =>
            {
                WorkloadContext ds = new WorkloadContext(ctx.Target, ctx.Options, dsPrefix);
                long count = ctx.Scaled(1000000, 1000);
                long terms = SearchTerms(ctx);
                await using (RespBenchConnection c = await ds.ConnectAsync(token).ConfigureAwait(false))
                {
                    Expect(await c.CommandAsync("FT.CREATE", dsPrefix + "idx", "ON", "HASH", "PREFIX", "1", dsPrefix + "doc:", "SCHEMA",
                        "title", "TEXT", "category", "TAG", "brand", "TAG", "price", "NUMERIC",
                        "vec", "VECTOR", "FLAT", "6", "TYPE", "FLOAT32", "DIM", "16", "DISTANCE_METRIC", "L2").ConfigureAwait(false), "FT.CREATE");
                }
                byte[] key = ds.Key("doc");
                await ds.LoadAsync(count, (b, i) =>
                {
                    b.Begin(12).Arg("HSET").Key(key, i)
                        .Arg("title").Arg("w" + (i % terms).ToString(CultureInfo.InvariantCulture) + " x" + ((i / 1000) % 1000).ToString(CultureInfo.InvariantCulture))
                        .Arg("category").Arg("c" + (i % 50).ToString(CultureInfo.InvariantCulture))
                        .Arg("brand").Arg("b" + ((i * 7) % 200).ToString(CultureInfo.InvariantCulture))
                        .Arg("price").Arg((i * 7919) % 1000)
                        .Arg("vec").Arg(Vector((int)(i % 100000) + 1, 16));
                    return 1;
                }, token, 8, 500).ConfigureAwait(false);
                await using (RespBenchConnection c = await ds.ConnectAsync(token).ConfigureAwait(false))
                {
                    for (int i = 0; i < 3600; i++)
                    {
                        RespBenchReply info = await c.CommandAsync("FT.INFO", dsPrefix + "idx").ConfigureAwait(false);
                        string? indexing = InfoValue(info, "indexing");
                        string? docs = InfoValue(info, "num_docs");
                        if ((indexing == "0" || indexing == null) && docs == count.ToString(CultureInfo.InvariantCulture)) break;
                        await Task.Delay(500, token).ConfigureAwait(false);
                    }
                }
            };
        }

        private static async Task<string> DatasetAsync(WorkloadContext ctx, string name, Func<string, CancellationToken, Task> load, CancellationToken token)
        {
            string key = ctx.Target.Name + "|" + name;
            await _DatasetGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (_Datasets.TryGetValue(key, out string? existing)) return existing;
                string prefix = "m21:ds" + Guid.NewGuid().ToString("N").Substring(0, 6) + ":";
                Stopwatch sw = Stopwatch.StartNew();
                Console.WriteLine("    loading dataset '" + name + "' on " + ctx.Target.Name + " ...");
                await load(prefix, token).ConfigureAwait(false);
                Console.WriteLine("    dataset '" + name + "' loaded on " + ctx.Target.Name + " in " + sw.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture) + " s");
                _Datasets[key] = prefix;
                return prefix;
            }
            finally
            {
                _DatasetGate.Release();
            }
        }

        private static WorkloadContext DatasetContext(WorkloadContext ctx)
        {
            if (ctx.State.TryGetValue("dsctx", out object? existing)) return (WorkloadContext)existing;
            WorkloadContext ds = new WorkloadContext(ctx.Target, ctx.Options, (string)ctx.State["ds"]);
            ctx.State["dsctx"] = ds;
            return ds;
        }

        private static string? InfoValue(RespBenchReply info, string name)
        {
            if (info.Elements == null) return null;
            for (int i = 0; i + 1 < info.Elements.Count; i += 2)
            {
                if (info.Elements[i].Text == name) return info.Elements[i + 1].Text;
            }
            return null;
        }

        private static long InfoField(string? info, string name)
        {
            if (info == null) return 0;
            foreach (string line in info.Split('\n'))
            {
                string trimmed = line.TrimEnd('\r');
                if (trimmed.StartsWith(name + ":", StringComparison.Ordinal) && Int64.TryParse(trimmed.Substring(name.Length + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out long v)) return v;
            }
            return 0;
        }

        private static string RunLabel(WorkloadContext ctx)
        {
            return ctx.Prefix.Replace(":", String.Empty, StringComparison.Ordinal);
        }

        private static void Expect(RespBenchReply reply, string what)
        {
            if (reply.IsError) throw new InvalidOperationException(what + ": " + reply.Text);
        }

        private static readonly string[] _Fields = { "f0", "f1", "f2", "f3", "f4", "f5", "f6", "f7", "f8", "f9" };

        private static string Field(int i)
        {
            return _Fields[i];
        }

        private static byte[][] CacheValues()
        {
            // 64 values with sizes spread log-uniformly from 100 B to 4 KiB; a key's value is chosen by its id, so it
            // keeps one size.
            Random r = new Random(42);
            byte[][] values = new byte[64][];
            for (int i = 0; i < values.Length; i++)
            {
                int size = (int)Math.Round(100 * Math.Pow(4096.0 / 100, r.NextDouble()));
                values[i] = Filled(size);
            }
            return values;
        }

        private static byte[] Filled(int size)
        {
            byte[] b = new byte[size];
            for (int i = 0; i < size; i++) b[i] = (byte)('a' + (i % 26));
            return b;
        }

        private static byte[] Vector(int seed, int dims)
        {
            Random r = new Random(seed);
            byte[] blob = new byte[dims * 4];
            for (int i = 0; i < dims; i++)
            {
                float v = (float)(r.NextDouble() * 2 - 1);
                BitConverter.TryWriteBytes(new Span<byte>(blob, i * 4, 4), v);
            }
            return blob;
        }

        #endregion
    }
}
