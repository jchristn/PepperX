namespace Test.Shared.Suites.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.DataTypes.Probabilistic;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Memory;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using PepperX.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// Cases that run the probabilistic families through the real engines (M11B-03): the Memory engine over a fresh
    /// store and the Durable engine over a fresh database, commands parsed by <see cref="DataTypeCommandParser"/>.
    /// Cases marked "(both)" run on both targets in turn.
    /// </summary>
    internal static class SketchEngineCases
    {
        #region Internal-Methods

        /// <summary>
        /// The cases every family shares, in order: TYPE and keyspace commands, protocol paths (skipped), Durable
        /// dirty pages, transactions and events, accounting, envelopes with COPY, RENAME, and expiry, and the vector
        /// replays.
        /// </summary>
        internal static void AddCommon(List<TestCaseDescriptor> cases, string suite, SketchFamily f, ref int number)
        {
            cases.Add(Both(suite, f, ref number, "TYPE " + f.TypeName + ", OBJECT ENCODING, SCAN TYPE, and MEMORY USAGE", (s, ct) => TypeAsync(s, f)));
            cases.Add(SketchSuiteCases.Case(suite, f.Code, ref number, "Commands over RESP, REST, WebSocket, and MCP reach the " + f.Display + " engine (both targets)", ct => ProtocolsAsync(f, ct)));
            if (f.BigCreate.Length > 0)
            {
                cases.Add(DurableOnly(suite, f, ref number, "Durable: sketch_meta and sketch_pages hold the sketch; a write rewrites only its dirty pages", (s, ct) => DirtyPagesAsync(s, f)));
            }
            cases.Add(Both(suite, f, ref number, "MULTI/EXEC through the transaction engine; Modified events carry the command names", (s, ct) => TransactionAsync(s, f, ct)));
            cases.Add(Both(suite, f, ref number, "Accounting: Memory charges allocated bytes + 128 and releases on DEL; Durable member and container bytes", (s, ct) => AccountingAsync(s, f, ct)));
            cases.Add(Both(suite, f, ref number, "Envelope export and replace, COPY, RENAME, DEL, and expiry through the engine", (s, ct) => KeyspaceAsync(s, f, ct)));
            cases.Add(VectorCase(suite, f, ref number));
            cases.Add(SnapshotCase(suite, f, ref number));
        }

        /// <summary>
        /// Durable: a structured snapshot of a sketch built through the engine, rebuilt into an empty database by
        /// rehydration, answers as it did when the snapshot was taken.
        /// </summary>
        internal static TestCaseDescriptor SnapshotCase(string suite, SketchFamily f, ref int number)
        {
            const string name = "Durable: a structured snapshot of the sketch rebuilds it by rehydration";
            if (!PostgresTestFixture.IsAvailable())
            {
                string id = "T-" + f.Code + "-" + (number++).ToString("D2", CultureInfo.InvariantCulture);
                return new TestCaseDescriptor(suite, id, id + ": " + name, _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable");
            }
            return SketchSuiteCases.Case(suite, f.Code, ref number, name, ct => DurableTestHelper.WithFreshStackAsync((stack, root) => SnapshotAsync(stack, root, f, ct), ct));
        }

        /// <summary>
        /// The trailing skipped cases every family shares.
        /// </summary>
        internal static void AddLater(List<TestCaseDescriptor> cases, string suite, SketchFamily f, ref int number)
        {
            cases.Add(NotificationCase(suite, f, ref number));
            cases.Add(Both(suite, f, ref number, "DUMP/RESTORE of a " + f.Display + " value: the copy answers as the original, and Redis restores the payload to the same answers", (s, ct) => DumpRestoreAsync(s, f, ct)));
        }

        /// <summary>
        /// DUMP a sketch, RESTORE it under another key (and, when the reference Redis is reachable, into Redis under
        /// a test prefix), and compare the reads.
        /// </summary>
        internal static async Task DumpRestoreAsync(SketchEngineScope s, SketchFamily f, CancellationToken token)
        {
            await BuildAsync(s, f, "d").ConfigureAwait(false);
            string dump = await s.RunAsync("DUMP", "d").ConfigureAwait(false);
            Check.True(dump.StartsWith("$", StringComparison.Ordinal), "DUMP of a " + f.Display + " on " + s.Target + ": " + dump.TrimEnd());
            int nl = dump.IndexOf("\r\n", StringComparison.Ordinal);
            int length = Int32.Parse(dump.Substring(1, nl - 1), CultureInfo.InvariantCulture);
            byte[] payload = System.Text.Encoding.Latin1.GetBytes(dump.Substring(nl + 2, length));
            byte[] restoreArgs0 = System.Text.Encoding.UTF8.GetBytes("RESTORE");
            Check.Equal("+OK\r\n", await s.RunBytesAsync(new byte[][] { restoreArgs0, System.Text.Encoding.UTF8.GetBytes("d2"), System.Text.Encoding.UTF8.GetBytes("0"), payload }, token).ConfigureAwait(false), "RESTORE on " + s.Target);
            string expected = await ReadsAsync(s, f, "d", false).ConfigureAwait(false);
            Check.Equal(expected, await ReadsAsync(s, f, "d2", false).ConfigureAwait(false), "restored " + f.Display + " answers as the original on " + s.Target);
            Check.Equal("+" + f.TypeName + "\r\n", await s.RunAsync("TYPE", "d2").ConfigureAwait(false), "TYPE of the copy");

            if (!RedisReference.IsAvailable()) return;
            string key = "teng:m11f:" + f.Code + ":" + Guid.NewGuid().ToString("N").Substring(0, 8);
            using (RawResp redis = await RawResp.ConnectAsync(RedisReference.Endpoint, token).ConfigureAwait(false))
            {
                await redis.CommandAsync("HELLO", "3").ConfigureAwait(false);
                await redis.CommandAsync("SELECT", "15").ConfigureAwait(false);
                try
                {
                    Check.Equal("+OK\r\n", await redis.CommandAsync(new byte[][] { restoreArgs0, System.Text.Encoding.UTF8.GetBytes(key), System.Text.Encoding.UTF8.GetBytes("0"), payload }).ConfigureAwait(false), "Redis restores the " + s.Target + " payload");
                    List<string> parts = new List<string>();
                    foreach (string[] c in SketchFamily.At(f.Reads, key)) parts.Add(await redis.CommandAsync(c).ConfigureAwait(false));
                    Check.Equal(expected, String.Join("|", parts), "Redis answers as " + s.Target + " for the restored " + f.Display);
                }
                finally
                {
                    await redis.CommandAsync("DEL", key).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// A case that runs on the Memory target and then the Durable target.
        /// </summary>
        internal static TestCaseDescriptor Both(string suite, SketchFamily f, ref int number, string name, Func<SketchEngineScope, CancellationToken, Task> body)
        {
            return SketchSuiteCases.Case(suite, f.Code, ref number, "Engine (both): " + name, ct => BothAsync(body, ct));
        }

        /// <summary>
        /// A case that runs on the Durable target only.
        /// </summary>
        internal static TestCaseDescriptor DurableOnly(string suite, SketchFamily f, ref int number, string name, Func<SketchEngineScope, CancellationToken, Task> body)
        {
            if (!PostgresTestFixture.IsAvailable())
            {
                string id = "T-" + f.Code + "-" + (number++).ToString("D2", CultureInfo.InvariantCulture);
                return new TestCaseDescriptor(suite, id, id + ": " + name, _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable");
            }
            return SketchSuiteCases.Case(suite, f.Code, ref number, name, ct => DurableAsync(body, ct));
        }

        /// <summary>
        /// Keyspace notifications over RESP on Memory and Durable servers: as in Redis 8.12.1, a RedisBloom value
        /// notifies only <c>new</c> when created (with the <c>n</c> class), nothing for later writes, and <c>del</c>.
        /// </summary>
        internal static TestCaseDescriptor NotificationCase(string suite, SketchFamily f, ref int number)
        {
            string id = "T-" + f.Code + "-" + (number++).ToString("D2", CultureInfo.InvariantCulture);
            return new TestCaseDescriptor(suite, id, id + ": Keyspace notifications for " + f.Display + " writes (Memory and Durable)", async ct =>
            {
                await KeyspaceProbe.OnBothTargetsAsync(async (port, token) =>
                {
                    await using (KeyspaceProbe p = await KeyspaceProbe.StartAsync(port, 0, "KEAn", token).ConfigureAwait(false))
                    {
                        List<string> seen = new List<string>();
                        foreach (string[] command in SketchFamily.At(f.Build, "sk")) seen.AddRange(await p.RunAsync(command).ConfigureAwait(false));
                        seen.AddRange(await p.RunAsync(SketchFamily.At(f.Write, "sk")).ConfigureAwait(false));
                        Check.Equal("KS sk new | KE new sk", String.Join(" | ", seen), "only new while building and writing");
                        Check.Equal("KS sk del | KE del sk", String.Join(" | ", await p.RunAsync("DEL", "sk").ConfigureAwait(false)), "del");
                    }
                }, ct).ConfigureAwait(false);
            });
        }

        internal static TestCaseDescriptor Skip(string suite, SketchFamily f, ref int number, string name, string reason)
        {
            string id = "T-" + f.Code + "-" + (number++).ToString("D2", CultureInfo.InvariantCulture);
            return new TestCaseDescriptor(suite, id, id + ": " + name, _ => Task.CompletedTask, skipReason: reason);
        }

        internal static async Task ProtocolsAsync(SketchFamily f, CancellationToken token)
        {
            Redis8.Redis8Sample sample = Redis8.Redis8Sample.For(f.ValueType.ToString());
            await TestTarget.RunAsAsync(TestTargetEnum.Memory, () => Redis8.Redis8ProtocolSuite.ReachAsync(sample, token)).ConfigureAwait(false);
            if (PostgresTestFixture.IsAvailable()) await TestTarget.RunAsAsync(TestTargetEnum.Durable, () => Redis8.Redis8ProtocolSuite.ReachAsync(sample, token)).ConfigureAwait(false);
        }

        internal static async Task BothAsync(Func<SketchEngineScope, CancellationToken, Task> body, CancellationToken token)
        {
            using (SketchEngineScope memory = SketchEngineScope.Memory())
            {
                await body(memory, token).ConfigureAwait(false);
            }
            if (PostgresTestFixture.IsAvailable()) await DurableAsync(body, token).ConfigureAwait(false);
        }

        internal static Task DurableAsync(Func<SketchEngineScope, CancellationToken, Task> body, CancellationToken token)
        {
            return DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
            {
                using (SketchEngineScope durable = await SketchEngineScope.DurableAsync(stack, token).ConfigureAwait(false))
                {
                    await body(durable, token).ConfigureAwait(false);
                }
            }, token);
        }

        /// <summary>
        /// Build the family's sketch at a key.
        /// </summary>
        internal static async Task BuildAsync(SketchEngineScope s, SketchFamily f, string key)
        {
            foreach (string[] c in SketchFamily.At(f.Build, key)) await s.OkAsync(c).ConfigureAwait(false);
        }

        /// <summary>
        /// The replies of the family's read commands at a key, joined.
        /// </summary>
        internal static async Task<string> ReadsAsync(SketchEngineScope s, SketchFamily f, string key, bool fresh)
        {
            List<string> parts = new List<string>();
            foreach (string[] c in SketchFamily.At(f.Reads, key))
            {
                parts.Add(fresh ? await s.RunFreshAsync(c).ConfigureAwait(false) : await s.RunAsync(c).ConfigureAwait(false));
            }
            return String.Join("|", parts);
        }

        /// <summary>
        /// Run commands concurrently and require all of them to finish within a bound (no deadlock).
        /// </summary>
        internal static async Task<List<string>> ConcurrentAsync(SketchEngineScope s, List<string[]> commands, int seconds)
        {
            List<Task<string>> tasks = new List<Task<string>>();
            foreach (string[] c in commands)
            {
                string[] command = c;
                tasks.Add(Task.Run(() => s.RunAsync(command)));
            }
            Task all = Task.WhenAll(tasks);
            Task done = await Task.WhenAny(all, Task.Delay(TimeSpan.FromSeconds(seconds))).ConfigureAwait(false);
            Check.True(done == all, "all " + commands.Count + " commands finished within " + seconds + " s on " + s.Target);
            List<string> replies = new List<string>();
            foreach (Task<string> t in tasks) replies.Add(await t.ConfigureAwait(false));
            return replies;
        }

        /// <summary>
        /// The Modified events published for a key since the last drain, as command names.
        /// </summary>
        internal static async Task<List<string>> ModifiedAsync(SketchEngineScope s, string key, int expected)
        {
            List<string> names = new List<string>();
            for (int attempt = 0; attempt < 50; attempt++)
            {
                foreach (ObjectEvent e in s.DrainEvents())
                {
                    if (e.Key == key && e.EventType == ObjectEventTypeEnum.Modified) names.Add(e.Command ?? "(null)");
                }
                if (names.Count >= expected) break;
                await Task.Delay(20).ConfigureAwait(false);
            }
            return names;
        }

        /// <summary>
        /// Page number to row version of a sketch's pages (Durable).
        /// </summary>
        internal static async Task<Dictionary<string, string>> PageVersionsAsync(SketchEngineScope s, string extentId, CancellationToken token)
        {
            object? text = await DurableTestHelper.ScalarAsync(s.Driver!,
                "SELECT coalesce(string_agg(page_number::text || ':' || xmin::text, ',' ORDER BY page_number), '') FROM sketch_pages WHERE extent_id::text = @p0", token, extentId).ConfigureAwait(false);
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.Ordinal);
            string all = text as string ?? String.Empty;
            if (all.Length == 0) return map;
            foreach (string pair in all.Split(','))
            {
                int colon = pair.IndexOf(':');
                map[pair.Substring(0, colon)] = pair.Substring(colon + 1);
            }
            return map;
        }

        internal static async Task<long> RowsAsync(SketchEngineScope s, string table, string extentId, CancellationToken token)
        {
            object? n = await DurableTestHelper.ScalarAsync(s.Driver!, "SELECT count(*) FROM " + table + " WHERE extent_id::text = @p0", token, extentId).ConfigureAwait(false);
            return Convert.ToInt64(n, CultureInfo.InvariantCulture);
        }

        #endregion

        #region Private-Methods

        private static async Task SnapshotAsync(ServiceStack stack, string root, SketchFamily f, CancellationToken token)
        {
            string expected;
            string extentId;
            byte[] encoded;
            DataTypeContainer container;
            using (SketchEngineScope s = await SketchEngineScope.DurableAsync(stack, token).ConfigureAwait(false))
            {
                container = s.Context.Container;
                await BuildAsync(s, f, "k").ConfigureAwait(false);
                await s.OkAsync(SketchFamily.At(f.Write, "k")).ConfigureAwait(false);
                await ReadsAsync(s, f, "k", false).ConfigureAwait(false);
                expected = await ReadsAsync(s, f, "k", false).ConfigureAwait(false);
                Check.Equal(":1\r\n", await s.RunAsync("EXPIRE", "k", "100000").ConfigureAwait(false), "EXPIRE");
                extentId = (await s.ExtentIdAsync("k").ConfigureAwait(false))!;
                using (StructuredSnapshotWriter writer = DurableTestHelper.Writer(stack, 0))
                {
                    Check.True(await writer.WriteSnapshotAsync(extentId, token).ConfigureAwait(false), "snapshot written");
                }
                encoded = (await DurableTestHelper.EncodedAsync(stack.Db, extentId, token).ConfigureAwait(false))!;
                Check.NotNull(encoded, "encoded");

                // A change after the snapshot is not in it.
                await s.OkAsync(SketchFamily.At(f.Write, "k")).ConfigureAwait(false);
                await s.OkAsync(SketchFamily.At(f.Write, "k")).ConfigureAwait(false);
            }

            await DurableTestHelper.WithFreshDriverAsync(async fresh =>
            {
                RehydrationReport report = await new RehydrationService(fresh, stack.Storage).RehydrateAsync(RehydrationModeEnum.Rebuild, token).ConfigureAwait(false);
                Check.Equal(1L, report.StructuredRestored, "restored: " + String.Join(" | ", report.Drift));
                Extent restored = (await fresh.Extents.ReadByIdAsync(extentId, token).ConfigureAwait(false))!;
                Check.Equal(f.ValueType, restored.ValueType, "value type");
                Check.Equal(1L, restored.MemberCount, "member count");
                Check.True(restored.ExpiresUtc.HasValue, "expiry restored");
                byte[] actual = (await DurableTestHelper.EncodedAsync(fresh, extentId, token).ConfigureAwait(false))!;
                Check.True(DurableTestHelper.Same(encoded, actual), "the rebuilt sketch equals the snapshot");
                using (ServiceStack rebuilt = await ServiceStack.CreateAsync(fresh, root, DeleteCoordinationModeEnum.Cluster, null, token).ConfigureAwait(false))
                using (SketchEngineScope s = SketchEngineScope.Existing(rebuilt, container))
                {
                    Check.Equal(expected, await ReadsAsync(s, f, "k", false).ConfigureAwait(false), "the rebuilt sketch answers as of the snapshot");
                    Check.Equal("+" + f.TypeName + "\r\n", await s.RunAsync("TYPE", "k").ConfigureAwait(false), "TYPE");
                    await s.OkAsync(SketchFamily.At(f.Write, "k")).ConfigureAwait(false);
                }
            }, token).ConfigureAwait(false);
        }

        private static async Task TypeAsync(SketchEngineScope s, SketchFamily f)
        {
            await BuildAsync(s, f, "k").ConfigureAwait(false);
            await s.OkAsync("SET", "str", "x").ConfigureAwait(false);
            Check.Equal("+" + f.TypeName + "\r\n", await s.RunAsync("TYPE", "k").ConfigureAwait(false), "TYPE on " + s.Target);
            Check.Equal("$3\r\nraw\r\n", await s.RunAsync("OBJECT", "ENCODING", "k").ConfigureAwait(false), "OBJECT ENCODING on " + s.Target);
            Check.Equal(":1\r\n", await s.RunAsync("EXISTS", "k").ConfigureAwait(false), "EXISTS on " + s.Target);
            string scan = await s.RunAsync("SCAN", "0", "COUNT", "1000", "TYPE", f.TypeName).ConfigureAwait(false);
            Check.True(scan.Contains("$1\r\nk\r\n", StringComparison.Ordinal) && !scan.Contains("str", StringComparison.Ordinal), "SCAN TYPE " + f.TypeName + " on " + s.Target + ": " + scan);
            string other = await s.RunAsync("SCAN", "0", "COUNT", "1000", "TYPE", "string").ConfigureAwait(false);
            Check.True(!other.Contains("$1\r\nk\r\n", StringComparison.Ordinal), "SCAN TYPE string leaves the sketch out on " + s.Target);
            string usage = await s.RunAsync("MEMORY", "USAGE", "k").ConfigureAwait(false);
            Check.True(usage.StartsWith(":", StringComparison.Ordinal) && Int64.Parse(usage.Substring(1).TrimEnd(), CultureInfo.InvariantCulture) > 0, "MEMORY USAGE on " + s.Target + ": " + usage);
            Check.Equal("+string\r\n", await s.RunAsync("TYPE", "str").ConfigureAwait(false), "a string stays a string");
        }

        private static async Task DirtyPagesAsync(SketchEngineScope s, SketchFamily f)
        {
            int saved = SketchPageTracker.DefaultPageSizeBytes;
            SketchPageTracker.DefaultPageSizeBytes = 65536;
            try
            {
                await s.OkAsync(SketchFamily.At(f.BigCreate, "k")).ConfigureAwait(false);
                string extent = (await s.ExtentIdAsync("k").ConfigureAwait(false))!;
                Check.NotNull(extent, "created");
                Check.Equal(1L, await RowsAsync(s, "sketch_meta", extent, CancellationToken.None).ConfigureAwait(false), "one sketch_meta row");
                Dictionary<string, string> before = await PageVersionsAsync(s, extent, CancellationToken.None).ConfigureAwait(false);
                Check.True(before.Count > f.BigMaxPages * 2, "the sketch spans many pages (" + before.Count + ")");
                await s.OkAsync(SketchFamily.At(f.BigWrite, "k")).ConfigureAwait(false);
                Dictionary<string, string> after = await PageVersionsAsync(s, extent, CancellationToken.None).ConfigureAwait(false);
                Check.Equal(before.Count, after.Count, "page count unchanged");
                int rewritten = 0;
                foreach (KeyValuePair<string, string> p in after) if (!String.Equals(before[p.Key], p.Value, StringComparison.Ordinal)) rewritten++;
                Check.True(rewritten >= 1 && rewritten <= f.BigMaxPages, "pages rewritten by one write: " + rewritten);
                Extent row = (await s.Driver!.Extents.ReadByIdAsync(extent).ConfigureAwait(false))!;
                object? total = await DurableTestHelper.ScalarAsync(s.Driver!, "SELECT total_bytes FROM sketch_meta WHERE extent_id::text = @p0", CancellationToken.None, extent).ConfigureAwait(false);
                Check.Equal(row.MemberBytes, Convert.ToInt64(total, CultureInfo.InvariantCulture), "member bytes equal the image length");
                Check.Equal(1L, row.MemberCount, "member count 1");
                string live = await ReadsAsync(s, f, "k", false).ConfigureAwait(false);
                Check.Equal(live, await ReadsAsync(s, f, "k", true).ConfigureAwait(false), "a second engine reads the same sketch from the pages");
            }
            finally
            {
                SketchPageTracker.DefaultPageSizeBytes = saved;
            }
        }

        private static async Task TransactionAsync(SketchEngineScope s, SketchFamily f, CancellationToken token)
        {
            s.DrainEvents();
            await BuildAsync(s, f, "k").ConfigureAwait(false);
            List<string> built = await ModifiedAsync(s, "k", f.BuildEvents.Length).ConfigureAwait(false);
            Check.Equal(String.Join(",", f.BuildEvents), String.Join(",", built), "Modified events of the build on " + s.Target);
            string reads = await ReadsAsync(s, f, "k", false).ConfigureAwait(false);
            Check.Equal(0, (await ModifiedAsync(s, "k", 0).ConfigureAwait(false)).Count, "reads publish nothing on " + s.Target);

            DataTypeTransactionRequest request = new DataTypeTransactionRequest();
            request.Entries.Add(new DataTypeTransactionEntry(s.Context, DataTypeCommandParser.Parse(SketchFamily.At(f.Write, "k"))));
            request.Entries.Add(new DataTypeTransactionEntry(s.Context, DataTypeCommandParser.Parse("SET", "str", "x")));
            request.Entries.Add(new DataTypeTransactionEntry(s.Context, DataTypeCommandParser.Parse(SketchFamily.At(f.Write, "str"))));
            request.Entries.Add(new DataTypeTransactionEntry(s.Context, DataTypeCommandParser.Parse(SketchFamily.At(f.Reads[0], "k"))));
            DataTypeTransactionResult result = await s.Engine.TransactionExecuteAsync(s.Context, request, token).ConfigureAwait(false);
            Check.True(result.Executed, "executed");
            Check.Equal(4, result.Replies.Count, "four replies");
            string wrongType = CommandReplyWire.Render(result.Replies[2], s.Context.ReplyProtocol);
            Check.True(wrongType.StartsWith("-WRONGTYPE", StringComparison.Ordinal), "the write on a string fails inside EXEC: " + wrongType);
            string info = CommandReplyWire.Render(result.Replies[3], s.Context.ReplyProtocol);
            Check.Equal(await s.RunAsync(SketchFamily.At(f.Reads[0], "k")).ConfigureAwait(false), info, "the read in EXEC sees the write before it");
            List<string> written = await ModifiedAsync(s, "k", 1).ConfigureAwait(false);
            Check.Equal(f.WriteEvent, String.Join(",", written), "Modified event of the write in EXEC on " + s.Target);
            Check.True(reads.Length > 0, "reads ran");
        }

        private static async Task AccountingAsync(SketchEngineScope s, SketchFamily f, CancellationToken token)
        {
            if (s.Target == TestTargetEnum.Memory)
            {
                long baseline = s.Store!.Accountant.UsedBytes;
                await BuildAsync(s, f, "k").ConfigureAwait(false);
                MemoryEntry entry = s.Entry("k")!;
                Check.NotNull(entry, "entry");
                ProbabilisticSketch sketch = (ProbabilisticSketch)((MemorySketchValue)entry.Value).Sketch!;
                Check.Equal(sketch.AllocatedBytes + 128, entry.ChargedValueBytes, "charged bytes after build");
                await s.OkAsync(SketchFamily.At(f.Write, "k")).ConfigureAwait(false);
                entry = s.Entry("k")!;
                sketch = (ProbabilisticSketch)((MemorySketchValue)entry.Value).Sketch!;
                Check.Equal(sketch.AllocatedBytes + 128, entry.ChargedValueBytes, "charged bytes after a write");
                Check.True(s.Store.Accountant.UsedBytes > baseline + sketch.AllocatedBytes, "the store counts the sketch");
                Check.Equal(":1\r\n", await s.RunAsync("DEL", "k").ConfigureAwait(false), "DEL");
                Check.Equal(baseline, s.Store.Accountant.UsedBytes, "DEL releases every byte");
                return;
            }
            await BuildAsync(s, f, "k").ConfigureAwait(false);
            await s.OkAsync(SketchFamily.At(f.Write, "k")).ConfigureAwait(false);
            string extent = (await s.ExtentIdAsync("k").ConfigureAwait(false))!;
            ValueReadResult read = await s.Engine.ValueReadAsync(s.Context, new ValueReadRequest { Key = "k" }, token).ConfigureAwait(false);
            long image = ((SketchEnvelope)read.Envelope!).Sketch.ImageLength;
            Extent row = (await s.Driver!.Extents.ReadByIdAsync(extent, token).ConfigureAwait(false))!;
            Check.Equal(image, row.MemberBytes, "member bytes equal the image length");
            Check.Equal(1L, row.MemberCount, "member count 1");
            Container container = (await s.Driver.Containers.ReadByIdAsync(s.Context.Container.Id, token).ConfigureAwait(false))!;
            Check.Equal(image, container.TotalBytes, "container bytes");
            Check.Equal(":1\r\n", await s.RunAsync("DEL", "k").ConfigureAwait(false), "DEL");
            Check.Equal(0L, await RowsAsync(s, "sketch_meta", extent, token).ConfigureAwait(false), "sketch_meta row removed");
            Check.Equal(0L, await RowsAsync(s, "sketch_pages", extent, token).ConfigureAwait(false), "sketch_pages rows removed");
            container = (await s.Driver.Containers.ReadByIdAsync(s.Context.Container.Id, token).ConfigureAwait(false))!;
            Check.Equal(0L, container.TotalBytes, "container bytes released");
        }

        private static async Task KeyspaceAsync(SketchEngineScope s, SketchFamily f, CancellationToken token)
        {
            await BuildAsync(s, f, "k").ConfigureAwait(false);
            string expected = await ReadsAsync(s, f, "k", false).ConfigureAwait(false);

            // Envelope export, then replace into another key.
            ValueReadResult read = await s.Engine.ValueReadAsync(s.Context, new ValueReadRequest { Key = "k" }, token).ConfigureAwait(false);
            Check.True(read.Exists && read.Envelope is SketchEnvelope, "envelope export on " + s.Target);
            Check.Equal(f.ValueType, read.ValueType, "value type");
            SketchEnvelope envelope = (SketchEnvelope)read.Envelope!;
            await s.Engine.ValueReplaceAsync(s.Context, new ValueReplaceRequest { Key = "env", Envelope = envelope }, token).ConfigureAwait(false);
            Check.Equal(expected, await ReadsAsync(s, f, "env", false).ConfigureAwait(false), "replaced value answers the same on " + s.Target);
            Check.Equal("+" + f.TypeName + "\r\n", await s.RunAsync("TYPE", "env").ConfigureAwait(false), "replaced type");
            await s.OkAsync(SketchFamily.At(f.Write, "env")).ConfigureAwait(false);
            Check.Equal(expected, await ReadsAsync(s, f, "k", false).ConfigureAwait(false), "the source is independent of the replaced copy");

            // An empty sketch still replaces (it is never treated as an empty value).
            ValueReadResult again = await s.Engine.ValueReadAsync(s.Context, new ValueReadRequest { Key = "k" }, token).ConfigureAwait(false);
            await s.Engine.ValueReplaceAsync(s.Context, new ValueReplaceRequest { Key = "env", Envelope = again.Envelope }, token).ConfigureAwait(false);
            Check.Equal(expected, await ReadsAsync(s, f, "env", false).ConfigureAwait(false), "replace overwrites on " + s.Target);

            // Redis refuses COPY of a RedisBloom type; PepperX copies it whole, and the copy is independent of its source.
            // RENAME moves the sketch.
            Check.Equal(":1\r\n", await s.RunAsync("COPY", "k", "c").ConfigureAwait(false), "COPY");
            Check.Equal("+" + f.TypeName + "\r\n", await s.RunAsync("TYPE", "c").ConfigureAwait(false), "the copy's type");
            Check.Equal(expected, await ReadsAsync(s, f, "c", true).ConfigureAwait(false), "the copy answers as the source, read fresh, on " + s.Target);
            await s.OkAsync(SketchFamily.At(f.Write, "c")).ConfigureAwait(false);
            Check.Equal(expected, await ReadsAsync(s, f, "k", false).ConfigureAwait(false), "writing the copy leaves the source alone on " + s.Target);
            Check.Equal(":0\r\n", await s.RunAsync("COPY", "k", "c").ConfigureAwait(false), "COPY onto an existing key without REPLACE");
            Check.Equal(":1\r\n", await s.RunAsync("COPY", "k", "c", "REPLACE").ConfigureAwait(false), "COPY REPLACE");
            Check.Equal(expected, await ReadsAsync(s, f, "c", false).ConfigureAwait(false), "COPY REPLACE puts the source's sketch back on " + s.Target);
            Check.Equal(":1\r\n", await s.RunAsync("DEL", "c").ConfigureAwait(false), "drop the copy");
            await BuildAsync(s, f, "c").ConfigureAwait(false);
            await s.OkAsync(SketchFamily.At(f.Write, "c")).ConfigureAwait(false);
            // An envelope copy is the supported way to duplicate a sketch.
            await s.Engine.ValueReplaceAsync(s.Context, new ValueReplaceRequest { Key = "c", Envelope = again.Envelope }, token).ConfigureAwait(false);
            Check.Equal(expected, await ReadsAsync(s, f, "c", true).ConfigureAwait(false), "an envelope copy answers the same on " + s.Target);
            await s.OkAsync(SketchFamily.At(f.Write, "c")).ConfigureAwait(false);
            Check.Equal(expected, await ReadsAsync(s, f, "k", true).ConfigureAwait(false), "writing the envelope copy leaves the source alone");
            // The engine keeps no reference to a replaced envelope, so writing "c" left it alone and it restores the
            // source's sketch again.
            await s.Engine.ValueReplaceAsync(s.Context, new ValueReplaceRequest { Key = "c", Envelope = again.Envelope }, token).ConfigureAwait(false);
            Check.Equal(expected, await ReadsAsync(s, f, "c", true).ConfigureAwait(false), "a second replace with the same envelope restores the source's sketch on " + s.Target);
            Check.Equal("+OK\r\n", await s.RunAsync("RENAME", "c", "r").ConfigureAwait(false), "RENAME");
            Check.Equal(":0\r\n", await s.RunAsync("EXISTS", "c").ConfigureAwait(false), "renamed away");
            Check.Equal(expected, await ReadsAsync(s, f, "r", true).ConfigureAwait(false), "the renamed key answers the same on " + s.Target);

            // Expiry: a TTL survives writes; an expired sketch is gone.
            Check.Equal(":1\r\n", await s.RunAsync("EXPIRE", "r", "100").ConfigureAwait(false), "EXPIRE");
            await s.OkAsync(SketchFamily.At(f.Write, "r")).ConfigureAwait(false);
            string ttl = await s.RunAsync("TTL", "r").ConfigureAwait(false);
            Check.True(ttl == ":100\r\n" || ttl == ":99\r\n", "a write keeps the TTL on " + s.Target + ": " + ttl);
            Check.Equal(":1\r\n", await s.RunAsync("PEXPIRE", "r", "1").ConfigureAwait(false), "PEXPIRE");
            // Durable expiry is judged on the PostgreSQL clock: wait for the state rather than sleep a fixed time.
            Check.True(await TestWait.UntilAsync(async () => await s.RunAsync("EXISTS", "r").ConfigureAwait(false) == ":0\r\n", token).ConfigureAwait(false), "expired on " + s.Target);
            string gone = await s.RunAsync(f.Reads[0][0], "r").ConfigureAwait(false);
            Check.True(gone.StartsWith("-", StringComparison.Ordinal), "an expired sketch is missing: " + gone);

            // DEL.
            Check.Equal(":2\r\n", await s.RunAsync("DEL", "k", "env").ConfigureAwait(false), "DEL");
            Check.Equal(":0\r\n", await s.RunAsync("EXISTS", "k", "env").ConfigureAwait(false), "deleted");
        }

        private static TestCaseDescriptor VectorCase(string suite, SketchFamily f, ref int number)
        {
            return SketchSuiteCases.Case(suite, f.Code, ref number, "Engine (both): the captured Redis vectors replayed through both engines, RESP2 and RESP3", async ct =>
            {
                foreach (SketchVectors.VectorScript script in SketchVectors.ForFamily(f.Code))
                {
                    SketchVectors.VectorScript sc = script;
                    await BothAsync(async (s, token) =>
                    {
                        await ReplayAsync(s, sc, ReplyProtocolEnum.Resp2, token).ConfigureAwait(false);
                        await s.RunAsync(Keys(sc)).ConfigureAwait(false);
                        await ReplayAsync(s, sc, ReplyProtocolEnum.Resp3, token).ConfigureAwait(false);
                    }, ct).ConfigureAwait(false);
                }
            });
        }

        private static string[] Keys(SketchVectors.VectorScript script)
        {
            List<string> keys = new List<string> { "DEL" };
            foreach (SketchVectors.VectorStep step in script.Steps)
            {
                if (step.Args.Length < 2) continue;
                string key = System.Text.Encoding.UTF8.GetString(step.Args[1]);
                if (key.StartsWith("px11b:", StringComparison.Ordinal) && !keys.Contains(key)) keys.Add(key);
                string name = System.Text.Encoding.ASCII.GetString(step.Args[0]).ToUpperInvariant();
                if (name.EndsWith(".MERGE", StringComparison.Ordinal))
                {
                    for (int i = 2; i < step.Args.Length; i++)
                    {
                        string other = System.Text.Encoding.UTF8.GetString(step.Args[i]);
                        if (other.StartsWith("px11b:", StringComparison.Ordinal) && !keys.Contains(other)) keys.Add(other);
                    }
                }
            }
            if (keys.Count == 1) keys.Add("px11b:none");
            return keys.ToArray();
        }

        private static async Task ReplayAsync(SketchEngineScope s, SketchVectors.VectorScript script, ReplyProtocolEnum protocol, CancellationToken token)
        {
            s.Context.ReplyProtocol = protocol;
            try
            {
                for (int i = 0; i < script.Steps.Count; i++)
                {
                    SketchVectors.VectorStep step = script.Steps[i];
                    string expected = protocol == ReplyProtocolEnum.Resp3 ? step.Resp3 : step.Resp2;
                    string actual = await s.RunBytesAsync(step.Args, token).ConfigureAwait(false);
                    if (!String.Equals(expected, actual, StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException(script.Id + " step " + (i + 1) + " (" + s.Target + " engine, " + protocol + ") "
                            + System.Text.Encoding.Latin1.GetString(step.Args[0]) + ": expected " + CommandReplyWire.Escape(Trim(expected)) + " got " + CommandReplyWire.Escape(Trim(actual)));
                    }
                }
            }
            finally
            {
                s.Context.ReplyProtocol = ReplyProtocolEnum.Resp3;
            }
        }

        private static string Trim(string s)
        {
            return s.Length > 400 ? s.Substring(0, 400) + "..." : s;
        }

        #endregion
    }
}
