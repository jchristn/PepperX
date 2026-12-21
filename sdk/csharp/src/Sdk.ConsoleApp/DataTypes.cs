namespace PepperX.Sdk.ConsoleApp
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk;
    using PepperX.Sdk.Models;

    /// <summary>
    /// Walks through the data types against a live node in either mode: a leaderboard, a session hash with field
    /// expiry, a job queue on a stream, an atomic transfer, a JSON document, a Bloom filter, a time series, vector
    /// similarity, backups, and snapshots. Run it with <c>dotnet run -- datatypes</c>.
    /// </summary>
    public static class DataTypes
    {
        #region Public-Methods

        /// <summary>
        /// Run the walkthrough.
        /// </summary>
        /// <param name="restUrl">REST base URL.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Exit code.</returns>
        public static async Task<int> RunAsync(string restUrl, CancellationToken token = default)
        {
            string c = "sdktypes" + Guid.NewGuid().ToString("N").Substring(0, 12);
            using (PepperXRestClient client = new PepperXRestClient(restUrl))
            {
                ServerModeEnum mode = await client.ServerModeAsync(token).ConfigureAwait(false);
                Console.WriteLine("PepperX C# SDK data types walkthrough");
                Console.WriteLine("  Node: " + restUrl + " (" + mode + " mode)");
                Console.WriteLine("  Container: " + c);
                Console.WriteLine();

                try
                {
                    await LeaderboardAsync(client, c, token).ConfigureAwait(false);
                    await SessionAsync(client, c, token).ConfigureAwait(false);
                    await JobQueueAsync(client, c, token).ConfigureAwait(false);
                    await TransferAsync(client, c, token).ConfigureAwait(false);
                    await DocumentAsync(client, c, token).ConfigureAwait(false);
                    await BloomAsync(client, c, token).ConfigureAwait(false);
                    await TimeSeriesAsync(client, c, token).ConfigureAwait(false);
                    await VectorsAsync(client, c, token).ConfigureAwait(false);
                    await BackupsAsync(client, c, mode, token).ConfigureAwait(false);
                    await SnapshotsAsync(client, c, mode, token).ConfigureAwait(false);

                    Console.WriteLine();
                    Console.WriteLine("Data types walkthrough complete.");
                    return 0;
                }
                catch (PepperXException ex)
                {
                    Console.WriteLine();
                    Console.WriteLine("PepperX returned an error: " + ex.ErrorType + " (" + ex.StatusCode + ") " + ex.Message);
                    return 1;
                }
                finally
                {
                    try { await client.DeleteContainerAsync(c, true, token).ConfigureAwait(false); } catch (PepperXException) { }
                    try { await client.DeleteContainerAsync(c + "restored", true, token).ConfigureAwait(false); } catch (PepperXException) { }
                    try { await client.DeleteContainerAsync(c + "clone", true, token).ConfigureAwait(false); } catch (PepperXException) { }
                }
            }
        }

        #endregion

        #region Private-Methods

        private static async Task LeaderboardAsync(PepperXRestClient client, string c, CancellationToken token)
        {
            Step("Leaderboard (sorted set)");
            await client.SortedSetAddAsync(c, "leaderboard", new Dictionary<string, double> { { "ada", 120 }, { "grace", 99.5 }, { "alan", 80 } }, token).ConfigureAwait(false);
            double score = await client.SortedSetIncrementByAsync(c, "leaderboard", "alan", 45, token).ConfigureAwait(false);
            Console.WriteLine("  alan scores 45 more, now " + score);
            List<SortedSetEntry> top = await client.SortedSetRangeAsync(c, "leaderboard", 0, 2, true, token).ConfigureAwait(false);
            for (int i = 0; i < top.Count; i++) Console.WriteLine("  #" + (i + 1) + " " + top[i].Member + " " + top[i].Score);

            SortedSetValue whole = (await client.ReadValueAsync<SortedSetValue>(c, "leaderboard", null, null, token).ConfigureAwait(false))!;
            Console.WriteLine("  read as a typed value: " + whole.Entries.Count + " entries, lowest " + whole.Entries[0].Member);
        }

        private static async Task SessionAsync(PepperXRestClient client, string c, CancellationToken token)
        {
            Step("Session (hash with field expiry)");
            await client.HashSetAsync(c, "session:42", new Dictionary<string, string> { { "user", "ada" }, { "csrf", "f00d" }, { "visits", "1" } }, token).ConfigureAwait(false);
            long visits = await client.HashIncrementByAsync(c, "session:42", "visits", 1, token).ConfigureAwait(false);
            Console.WriteLine("  visits: " + visits);
            CommandReply expire = await client.ExecuteCommandAsync(c, "session:42", "HEXPIRE", 300, "FIELDS", 1, "csrf").ConfigureAwait(false);
            Console.WriteLine("  csrf expires in 300 s (HEXPIRE reply " + expire.AsArray()[0].AsInteger() + ")");
            HashValue session = (await client.ReadValueAsync<HashValue>(c, "session:42", null, null, token).ConfigureAwait(false))!;
            foreach (KeyValuePair<string, DateTime> field in session.FieldExpiresUtc)
                Console.WriteLine("  field " + field.Key + " expires " + field.Value.ToString("O"));
        }

        private static async Task JobQueueAsync(PepperXRestClient client, string c, CancellationToken token)
        {
            Step("Job queue (stream and consumer group)");
            await client.StreamCreateGroupAsync(c, "jobs", "workers", "$", true, token).ConfigureAwait(false);
            for (int i = 1; i <= 3; i++)
            {
                string id = await client.StreamAddAsync(c, "jobs", new Dictionary<string, string> { { "job", "resize-" + i } }, "*", token).ConfigureAwait(false);
                Console.WriteLine("  queued " + id);
            }
            List<StreamEntry> batch = await client.StreamReadGroupAsync(c, "jobs", "workers", "worker-1", 2, ">", token).ConfigureAwait(false);
            List<string> done = new List<string>();
            foreach (StreamEntry entry in batch)
            {
                Console.WriteLine("  worker-1 handles " + entry.FieldMap()["job"]);
                done.Add(entry.Id);
            }
            long acked = await client.StreamAckAsync(c, "jobs", "workers", done, token).ConfigureAwait(false);
            StreamValue stream = (await client.ReadValueAsync<StreamValue>(c, "jobs", null, null, token).ConfigureAwait(false))!;
            Console.WriteLine("  acknowledged " + acked + "; group pending " + stream.Groups[0].Pending);
        }

        private static async Task TransferAsync(PepperXRestClient client, string c, CancellationToken token)
        {
            Step("Atomic transfer (transaction with watch)");
            await client.ExecuteCommandAsync(c, "account:a", "SET", 100).ConfigureAwait(false);
            await client.ExecuteCommandAsync(c, "account:b", "SET", 0).ConfigureAwait(false);
            ValueReadResult a = (await client.ReadValueAsync(c, "account:a", null, null, token).ConfigureAwait(false))!;

            TransactionRequest transfer = new TransactionRequest()
                .WatchKey("account:a", a.Version)
                .Add("account:a", "DECRBY", 30)
                .Add("account:b", "INCRBY", 30);
            TransactionResult first = await client.ExecuteTransactionAsync(c, transfer, token).ConfigureAwait(false);
            Console.WriteLine("  first attempt executed: " + first.Executed + ", balances " + first.Replies![0].AsInteger() + " and " + first.Replies[1].AsInteger());

            TransactionResult replay = await client.ExecuteTransactionAsync(c, transfer, token).ConfigureAwait(false);
            Console.WriteLine("  replay with the old version executed: " + replay.Executed + " (account:a changed since it was read)");
        }

        private static async Task DocumentAsync(PepperXRestClient client, string c, CancellationToken token)
        {
            Step("JSON document");
            await client.JsonSetAsync(c, "user:ada", new Dictionary<string, object> { { "name", "Ada" }, { "langs", new[] { "en" } }, { "age", 36 } }, "$", token).ConfigureAwait(false);
            await client.ExecuteCommandAsync(c, "user:ada", "JSON.ARRAPPEND", "$.langs", "\"fr\"").ConfigureAwait(false);
            await client.ExecuteCommandAsync(c, "user:ada", "JSON.NUMINCRBY", "$.age", 1).ConfigureAwait(false);
            JsonNode? doc = await client.JsonGetAsync(c, "user:ada", null, token).ConfigureAwait(false);
            Console.WriteLine("  " + doc!.ToJsonString());
        }

        private static async Task BloomAsync(PepperXRestClient client, string c, CancellationToken token)
        {
            Step("Bloom filter");
            await client.BloomReserveAsync(c, "seen-emails", 0.01, 10000, token).ConfigureAwait(false);
            await client.BloomAddAsync(c, "seen-emails", "ada@example.com", token).ConfigureAwait(false);
            bool seen = await client.BloomExistsAsync(c, "seen-emails", "ada@example.com", token).ConfigureAwait(false);
            bool unseen = await client.BloomExistsAsync(c, "seen-emails", "grace@example.com", token).ConfigureAwait(false);
            Console.WriteLine("  ada seen: " + seen + ", grace seen: " + unseen);
            BloomFilterValue filter = (await client.ReadValueAsync<BloomFilterValue>(c, "seen-emails", null, null, token).ConfigureAwait(false))!;
            Console.WriteLine("  capacity " + filter.Capacity + ", items " + filter.ItemsInserted);
        }

        private static async Task TimeSeriesAsync(PepperXRestClient client, string c, CancellationToken token)
        {
            Step("Time series");
            await client.TimeSeriesCreateAsync(c, "temp:lab", 86400000, new Dictionary<string, string> { { "room", "lab" } }, token).ConfigureAwait(false);
            double[] readings = new double[] { 20.5, 21.0, 21.5, 22.5 };
            for (int i = 0; i < readings.Length; i++)
                await client.TimeSeriesAddAsync(c, "temp:lab", readings[i], 1000 + (i * 30000L), token).ConfigureAwait(false);
            List<TimeSeriesSample> perMinute = await client.TimeSeriesRangeAsync(c, "temp:lab", null, null, "avg", 60000, token).ConfigureAwait(false);
            foreach (TimeSeriesSample sample in perMinute) Console.WriteLine("  minute starting " + sample.Timestamp + " averages " + sample.Value);
        }

        private static async Task VectorsAsync(PepperXRestClient client, string c, CancellationToken token)
        {
            Step("Vector similarity");
            await client.VectorAddAsync(c, "docs", "cats", new float[] { 0.9f, 0.1f, 0.0f }, new Dictionary<string, object> { { "topic", "pets" } }, token).ConfigureAwait(false);
            await client.VectorAddAsync(c, "docs", "dogs", new float[] { 0.8f, 0.2f, 0.1f }, new Dictionary<string, object> { { "topic", "pets" } }, token).ConfigureAwait(false);
            await client.VectorAddAsync(c, "docs", "stocks", new float[] { 0.0f, 0.1f, 0.9f }, new Dictionary<string, object> { { "topic", "finance" } }, token).ConfigureAwait(false);
            List<VectorMatch> matches = await client.VectorSimilarAsync(c, "docs", new float[] { 1.0f, 0.0f, 0.0f }, 2, token).ConfigureAwait(false);
            foreach (VectorMatch match in matches) Console.WriteLine("  " + match.Element + " similarity " + match.Score.ToString("F3"));
        }

        private static async Task BackupsAsync(PepperXRestClient client, string c, ServerModeEnum mode, CancellationToken token)
        {
            Step("Backups");
            if (mode == ServerModeEnum.Memory)
            {
                Console.WriteLine("  skipped: backups apply to Durable mode only");
                return;
            }

            Backup backup = await client.CreateBackupAsync(new BackupCreateRequest { Name = "walkthrough", Container = c }, false, token).ConfigureAwait(false);
            Console.WriteLine("  backup " + backup.Id + " " + backup.State + ", " + backup.ObjectCount + " objects");
            await client.ExecuteCommandAsync(c, "leaderboard", "DEL").ConfigureAwait(false);
            BackupRestoreResult restored = await client.RestoreBackupAsync(backup.Id, new BackupRestoreRequest { TargetContainer = c + "restored" }, token).ConfigureAwait(false);
            Console.WriteLine("  restored " + restored.ObjectsRestored + " objects into " + c + "restored");
            List<SortedSetEntry> top = await client.SortedSetRangeAsync(c + "restored", "leaderboard", 0, 0, true, token).ConfigureAwait(false);
            Console.WriteLine("  restored leaderboard leader: " + top[0].Member);
            await client.DeleteBackupAsync(backup.Id, token).ConfigureAwait(false);
            Console.WriteLine("  backup deleted");
        }

        private static async Task SnapshotsAsync(PepperXRestClient client, string c, ServerModeEnum mode, CancellationToken token)
        {
            Step("Snapshots and clones");
            if (mode == ServerModeEnum.Memory)
            {
                Console.WriteLine("  skipped: snapshots apply to Durable mode only");
                return;
            }

            Snapshot snapshot = await client.CreateSnapshotAsync(c, new SnapshotCreateRequest { Name = "walkthrough" }, token).ConfigureAwait(false);
            Console.WriteLine("  snapshot " + snapshot.Id + " " + snapshot.State + ", " + snapshot.ObjectCount + " objects, writers waited " + snapshot.CaptureStallMs.ToString("F1") + " ms");
            await client.ExecuteCommandAsync(c, "leaderboard", "DEL").ConfigureAwait(false);
            SnapshotRollbackResult rolled = await client.RollbackSnapshotAsync(c, "walkthrough", null, token).ConfigureAwait(false);
            Console.WriteLine("  rolled back: " + rolled.KeysRestored + " restored, " + rolled.KeysDeleted + " deleted; safety snapshot " + rolled.SafetySnapshotName);
            List<SortedSetEntry> top = await client.SortedSetRangeAsync(c, "leaderboard", 0, 0, true, token).ConfigureAwait(false);
            Console.WriteLine("  leaderboard leader after the rollback: " + top[0].Member);
            CloneRecord clone = await client.CloneSnapshotAsync(c, "walkthrough", new CloneCreateRequest { Name = c + "clone", Wait = true }, token).ConfigureAwait(false);
            Console.WriteLine("  clone " + clone.ContainerName + " " + clone.State + ", " + clone.CopiedObjects + " objects copied");
            await client.DeleteSnapshotAsync(c, "walkthrough", token).ConfigureAwait(false);
            if (rolled.SafetySnapshotId != null) await client.DeleteSnapshotByIdAsync(rolled.SafetySnapshotId, token).ConfigureAwait(false);
            Console.WriteLine("  snapshots deleted");
        }

        private static void Step(string title)
        {
            Console.WriteLine();
            Console.WriteLine("== " + title);
        }

        #endregion
    }
}
