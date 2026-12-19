namespace Test.Shared.Suites.Search
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using PepperX.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// T-FTS-E34 to T-FTS-E36: an index created with SKIPINITIALSCAN keeps the keys written after it, also when the snapshot files of the
    /// values are written. A snapshot file has a row of its own in extents, with the key of the value.
    /// </summary>
    internal static class SearchSkipScanCases
    {
        #region Internal-Methods

        /// <summary>
        /// Add the cases.
        /// </summary>
        /// <param name="cases">Case list.</param>
        internal static void Add(List<TestCaseDescriptor> cases)
        {
            cases.Add(FtsEngineCases.DurableOnly("T-FTS-E34-Durable", "SKIPINITIALSCAN keeps its keys after their snapshots are written, on both nodes and after a restart: new, updated, deleted, written again, renamed, restored, and expired keys", LifecycleAsync));
            cases.Add(FtsEngineCases.DurableOnly("T-FTS-E35-Durable", "SKIPINITIALSCAN keeps its keys in a versioned container, and holds a version that is made current again", VersionedAsync));
            cases.Add(FtsEngineCases.DurableOnly("T-FTS-E36-Durable", "SKIPINITIALSCAN holds the hashes that a backup restores after FT.CREATE", BackupAsync));
        }

        /// <summary>
        /// Write the snapshot file of every live hash and JSON value of the container whose snapshot is stale, as a node does a few
        /// seconds after a write.
        /// </summary>
        /// <param name="env">Environment.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Snapshots written.</returns>
        internal static async Task<int> WriteSnapshotsAsync(FtsEnv env, CancellationToken token)
        {
            List<string> ids = new List<string>();
            await using (NpgsqlConnection conn = await ((PostgresqlDataTypeEngine)env.Engine).Pg.DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT id FROM extents WHERE container_id = @c AND state = 'Active' AND value_type IN (1, 6);", conn))
            {
                cmd.Parameters.AddWithValue("c", env.ContainerId);
                await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false);
                while (await reader.ReadAsync(token).ConfigureAwait(false)) ids.Add(reader.GetString(0));
            }
            int written = 0;
            using (StructuredSnapshotWriter writer = DurableTestHelper.Writer(env.Node!, 3600))
            {
                foreach (string id in ids)
                {
                    if (await writer.WriteSnapshotAsync(id, token).ConfigureAwait(false)) written++;
                }
            }
            return written;
        }

        #endregion

        #region Cases

        private static async Task LifecycleAsync(FtsEnv env, CancellationToken token)
        {
            List<string> problems = new List<string>();
            await env.OkAsync(token, "HSET", "sk:old1", "t", "a").ConfigureAwait(false);
            await env.OkAsync(token, "HSET", "sk:old2", "t", "a").ConfigureAwait(false);
            await WriteSnapshotsAsync(env, token).ConfigureAwait(false);
            await CreateAsync(env, token).ConfigureAwait(false);

            // The keys at each step are those of Redis 8.12.1.
            foreach (string key in new string[] { "sk:new", "sk:del", "sk:ren", "sk:exp" }) await env.OkAsync(token, "HSET", key, "t", "a").ConfigureAwait(false);
            await StepAsync(env, problems, "written", "sk:del,sk:exp,sk:new,sk:ren", 4, token).ConfigureAwait(false);
            await env.OkAsync(token, "HSET", "sk:new", "t", "b").ConfigureAwait(false);
            await StepAsync(env, problems, "updated", "sk:del,sk:exp,sk:new,sk:ren", 1, token).ConfigureAwait(false);
            await env.OkAsync(token, "DEL", "sk:del").ConfigureAwait(false);
            await StepAsync(env, problems, "deleted", "sk:exp,sk:new,sk:ren", 0, token).ConfigureAwait(false);
            await env.OkAsync(token, "HSET", "sk:del", "t", "c").ConfigureAwait(false);
            await StepAsync(env, problems, "written again", "sk:del,sk:exp,sk:new,sk:ren", 1, token).ConfigureAwait(false);
            await env.OkAsync(token, "RENAME", "sk:ren", "sk:ren2").ConfigureAwait(false);
            await StepAsync(env, problems, "renamed", "sk:del,sk:exp,sk:new,sk:ren2", 1, token).ConfigureAwait(false);

            // RESTORE of a new key and over an old one.
            CommandReply dump = await ExecuteAsync(env, token, Encoding.UTF8.GetBytes("DUMP"), Encoding.UTF8.GetBytes("sk:new")).ConfigureAwait(false);
            Check.True(dump.Bytes != null, "DUMP returns the value");
            byte[] payload = dump.Bytes!;
            CommandReply first = await ExecuteAsync(env, token, Encoding.UTF8.GetBytes("RESTORE"), Encoding.UTF8.GetBytes("sk:res"), Encoding.UTF8.GetBytes("0"), payload).ConfigureAwait(false);
            CommandReply second = await ExecuteAsync(env, token, Encoding.UTF8.GetBytes("RESTORE"), Encoding.UTF8.GetBytes("sk:old2"), Encoding.UTF8.GetBytes("0"), payload, Encoding.UTF8.GetBytes("REPLACE")).ConfigureAwait(false);
            Check.False(first.IsError || second.IsError, "RESTORE");
            await StepAsync(env, problems, "restored", "sk:del,sk:exp,sk:new,sk:old2,sk:ren2,sk:res", 2, token).ConfigureAwait(false);

            await env.OkAsync(token, "PEXPIRE", "sk:exp", "300").ConfigureAwait(false);
            await Task.Delay(600, token).ConfigureAwait(false);
            await StepAsync(env, problems, "expired", "sk:del,sk:new,sk:old2,sk:ren2,sk:res", -1, token).ConfigureAwait(false);
            await env.OkAsync(token, "HSET", "sk:exp", "t", "d").ConfigureAwait(false);
            await StepAsync(env, problems, "written after it expired", "sk:del,sk:exp,sk:new,sk:old2,sk:ren2,sk:res", 1, token).ConfigureAwait(false);
            await env.OkAsync(token, "EXPIRE", "sk:old1", "1000").ConfigureAwait(false);
            await StepAsync(env, problems, "an old key expires", "sk:del,sk:exp,sk:new,sk:old2,sk:ren2,sk:res", 1, token).ConfigureAwait(false);
            Check.Equal(String.Empty, String.Join("; ", problems), "keys of the index");
        }

        private static async Task VersionedAsync(FtsEnv env, CancellationToken token)
        {
            List<string> problems = new List<string>();
            await env.Node!.Containers.SetVersioningAsync(env.ContainerName, ContainerVersioningStateEnum.Enabled, token).ConfigureAwait(false);
            await env.OkAsync(token, "HSET", "sk:old", "t", "a").ConfigureAwait(false);
            await CreateAsync(env, token).ConfigureAwait(false);
            await env.OkAsync(token, "HSET", "sk:new", "t", "a").ConfigureAwait(false);
            await StepAsync(env, problems, "written", "sk:new", 2, token).ConfigureAwait(false);
            await env.OkAsync(token, "HSET", "sk:new", "t", "b").ConfigureAwait(false);
            await StepAsync(env, problems, "updated", "sk:new", 1, token).ConfigureAwait(false);
            await env.OkAsync(token, "DEL", "sk:new").ConfigureAwait(false);
            await StepAsync(env, problems, "deleted", "", 0, token).ConfigureAwait(false);

            ObjectVersion? marker = await env.Node.Reads.ReadLatestDeleteMarkerAsync(env.ContainerName, "sk:new", token).ConfigureAwait(false);
            await env.Node.Deletes.DeleteVersionAsync(env.ContainerName, "sk:new", marker!.VersionId, token).ConfigureAwait(false);
            await StepAsync(env, problems, "delete marker removed", "sk:new", -1, token).ConfigureAwait(false);
            Check.Equal(String.Empty, String.Join("; ", problems), "keys of the index");
        }

        private static async Task BackupAsync(FtsEnv env, CancellationToken token)
        {
            List<string> problems = new List<string>();
            ServiceStack node = env.Node!;
            await env.OkAsync(token, "HSET", "sk:old", "t", "a").ConfigureAwait(false);
            await CreateAsync(env, token).ConfigureAwait(false);
            await env.OkAsync(token, "HSET", "sk:gone", "t", "a").ConfigureAwait(false);
            await env.OkAsync(token, "HSET", "sk:live", "t", "a").ConfigureAwait(false);
            using (StructuredSnapshotWriter writer = DurableTestHelper.Writer(node, 3600))
            {
                BackupService backups = new BackupService(node.Db, node.Storage, node.Settings, node.Containers, node.Deletes, node.Cache, writer, node.Events, node.NodeId);
                Backup backup = await backups.CreateAsync(new BackupCreateRequest { Container = env.ContainerName }, token).ConfigureAwait(false);
                await StepAsync(env, problems, "backed up", "sk:gone,sk:live", -1, token).ConfigureAwait(false);
                await env.OkAsync(token, "DEL", "sk:gone").ConfigureAwait(false);
                await StepAsync(env, problems, "deleted", "sk:live", -1, token).ConfigureAwait(false);

                // The restore writes every key of the backup again, the old one too.
                BackupRestoreResult result = await backups.RestoreAsync(backup.Id, null, token).ConfigureAwait(false);
                Check.Equal(3L, result.ObjectsRestored, "objects restored");
                await StepAsync(env, problems, "restored", "sk:gone,sk:live,sk:old", -1, token).ConfigureAwait(false);
            }
            Check.Equal(String.Empty, String.Join("; ", problems), "keys of the index");
        }

        #endregion

        #region Private-Methods

        private static async Task CreateAsync(FtsEnv env, CancellationToken token)
        {
            await env.OkAsync(token, "FT.CREATE", "sk", "PREFIX", "1", "sk:", "SKIPINITIALSCAN", "SCHEMA", "t", "TEXT").ConfigureAwait(false);
        }

        private static async Task<CommandReply> ExecuteAsync(FtsEnv env, CancellationToken token, params byte[][] args)
        {
            List<ReadOnlyMemory<byte>> list = new List<ReadOnlyMemory<byte>>();
            foreach (byte[] arg in args) list.Add(arg);
            return await DataTypeCommandParser.Parse(new CommandArguments(list)).ExecuteAsync(env.Engine, env.Context(), token).ConfigureAwait(false);
        }

        // The keys of the index before and after the snapshots are written: on both nodes, and on a node that starts then.
        private static async Task StepAsync(FtsEnv env, List<string> problems, string step, string expected, int snapshots, CancellationToken token)
        {
            await CompareAsync(env, env.Engine, problems, step + ", node 1", expected, token).ConfigureAwait(false);
            int written = await WriteSnapshotsAsync(env, token).ConfigureAwait(false);
            if (snapshots >= 0) Check.Equal(snapshots, written, step + ": snapshots written");
            await CompareAsync(env, env.Engine, problems, step + ", node 1 after the snapshots", expected, token).ConfigureAwait(false);
            await CompareAsync(env, env.Other, problems, step + ", node 2 after the snapshots", expected, token).ConfigureAwait(false);
            using (PostgresqlDataTypeEngine restarted = env.Node!.CreateEngine())
            {
                await CompareAsync(env, restarted, problems, step + ", after a restart", expected, token).ConfigureAwait(false);
            }
        }

        private static async Task CompareAsync(FtsEnv env, IDataTypeEngine node, List<string> problems, string where, string expected, CancellationToken token)
        {
            List<string> keys = FtsKit.Keys(await FtsKit.OkAsync(node, env.Context(), token, "FT.SEARCH", "sk", "*", "NOCONTENT", "LIMIT", "0", "100").ConfigureAwait(false));
            keys.Sort(StringComparer.Ordinal);
            string actual = String.Join(",", keys);
            if (actual != expected) problems.Add(where + ": [" + actual + "], not [" + expected + "]");
        }

        #endregion
    }
}
