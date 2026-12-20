namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.StorageNode.Core;
    using PepperX.StorageNode.Core.Clients;
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Format;
    using PepperX.StorageNode.Core.Models;
    using PepperX.StorageNode.Core.Security;
    using PepperX.StorageNode.Core.Services;
    using PepperX.StorageNode.Core.Settings;
    using PepperX.StorageNode.Server.Settings;
    using Touchstone.Core;

    /// <summary>
    /// ST2: the storage node. The cases of the contract run against a storage node in this process, one in memory, and one behind HTTP.
    /// </summary>
    public static class StorageNodeSuite
    {
        private const string _Suite = "StorageNode";
        private const int _Chunk = 65536;

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            foreach (string kind in new string[] { "Disk", "Memory", "Http" })
            {
                cases.Add(Case(kind, "RoundTrip", "Shards of every size come back whole and by chunk", RoundTripAsync));
                cases.Add(Case(kind, "CreateOnly", "A shard is never overwritten, and an unfinished one leaves nothing", CreateOnlyAsync));
                cases.Add(Case(kind, "BadChunk", "A chunk that was damaged on the way is refused and nothing is stored", BadChunkAsync));
                cases.Add(Case(kind, "Delete", "A deleted shard is gone, also while it is written, and deleting twice is fine", DeleteAsync));
                cases.Add(Case(kind, "Inventory", "The inventory is paged in order", InventoryAsync));
                cases.Add(Case(kind, "Flush", "A deferred flush answers for each shard", FlushAsync));
                if (kind != "Memory") cases.Add(Case(kind, "Damage", "A flipped bit is never served, and becomes a finding until it is acknowledged", DamageAsync));
                if (kind != "Memory") cases.Add(Case(kind, "Restart", "Shards survive a restart, torn ones are refused, and an unflushed one is not called flushed", RestartAsync));
            }
            cases.Add(Case("Disk", "Scrub", "A scrub finds damage and loss that nobody read", ScrubAsync));
            cases.Add(Case("Disk", "Volumes", "Volumes keep their identity, and an empty path does not pass for a lost disk", VolumesAsync));
            cases.Add(Case("Disk", "Gone", "A disk that goes away fails its volume and no other, and is used again when it returns", GoneAsync));
            cases.Add(Case("Http", "Gone", "A disk that goes away fails its volume and no other, and is used again when it returns", GoneAsync));
            cases.Add(Case("Http", "Signing", "Requests without a valid signature are refused", SigningAsync));
            cases.Add(Case("Http", "Raw", "Raw reads serve ranges, HEAD, and 416", RawAsync));
            cases.Add(Case("Http", "Invalid", "Bytes after the end frame and sizes that make no sense are refused, and nothing is stored", InvalidAsync));
            cases.Add(Case("Http", "Busy", "Requests over the limit get 429", BusyAsync));
            cases.Add(new TestCaseDescriptor(_Suite, "Vector", "The signature matches the documented test vector", ct =>
            {
                string signature = StorageRequestSigner.Sign("0123456789abcdef0123456789abcdef", "GET", "/v1.0/inventory", "maxResults=2", "2026-12-19T15:04:05Z", "6f1d2c3b4a59687786950a1b2c3d4e5f", "stn_mz1k4c2a_Qh7Tn2LxV9d", StorageRequestSigner.EmptySha256);
                Check.Equal("fe0f730b8b2e27beff1b5504b68f15477d4396955c972e8c11e32a2c0177c419", signature, "signature");
                Check.Equal(0xE3069283u, Crc32C.Compute(Encoding.ASCII.GetBytes("123456789")), "CRC32C check value");
                return Task.CompletedTask;
            }));
            cases.Add(new TestCaseDescriptor(_Suite, "Settings", "The environment overrides the file, and bad values stop the start", SettingsAsync));
            return new TestSuiteDescriptor(_Suite, "Storage node (ST2)", cases);
        }

        private static async Task RoundTripAsync(StorageNodeHarness node, CancellationToken ct)
        {
            int[] sizes = new int[] { 0, 1, _Chunk - 1, _Chunk, _Chunk + 1, 3 * _Chunk, 40 * _Chunk + 17 };
            foreach (int size in sizes)
            {
                byte[] body = RandomNumberGenerator.GetBytes(size);
                ShardHead head = Head("ext_size" + size, 0);
                ShardWriteResult result = await StorageNodeHarness.WriteAsync(node.Client, head, body, false, ct).ConfigureAwait(false);
                Check.Equal((long)size, result.BodySizeBytes, "size");
                Check.Equal(Convert.ToHexStringLower(SHA256.HashData(body)), result.BodySha256, "digest of " + size);
                Check.True(result.Flushed, "flushed");
                Same(body, await StorageNodeHarness.ReadAsync(node.Client, head.ToId(), 0, -1, ct).ConfigureAwait(false), size + " bytes");
                using (ShardContent content = await node.Client.OpenReadAsync(head.ToId(), 0, 0, true, ct).ConfigureAwait(false))
                {
                    Check.Equal((long)size, content.Description.BodyBytes, "described size");
                    Check.Equal(result.BodySha256, content.Description.BodySha256, "described digest");
                    Check.Equal((long)size, content.Description.ReadTrailer().ExtentSizeBytes, "trailer");
                    Check.Equal(result.VolumeId, content.Description.VolumeId, "volume");
                    Check.Equal(0, await content.Body.ReadAsync(new byte[1], ct).ConfigureAwait(false), "no chunks asked for");
                }
                if (size > 2 * _Chunk)
                {
                    Same(body.AsSpan(_Chunk, _Chunk).ToArray(), await StorageNodeHarness.ReadAsync(node.Client, head.ToId(), 1, 1, ct).ConfigureAwait(false), "second chunk");
                    Same(body.AsSpan(2 * _Chunk).ToArray(), await StorageNodeHarness.ReadAsync(node.Client, head.ToId(), 2, -1, ct).ConfigureAwait(false), "from the third chunk");
                }
            }
        }

        private static async Task CreateOnlyAsync(StorageNodeHarness node, CancellationToken ct)
        {
            ShardHead head = Head("ext_once", 1);
            byte[] body = RandomNumberGenerator.GetBytes(5 * _Chunk);
            await using (IShardWriter writer = await node.Client.OpenWriteAsync(head, null, false, ct).ConfigureAwait(false))
            {
                await writer.WriteChunkAsync(body.AsMemory(0, _Chunk), Crc32C.Compute(body.AsSpan(0, _Chunk)), ct).ConfigureAwait(false);
                await writer.WriteChunkAsync(body.AsMemory(_Chunk, _Chunk), Crc32C.Compute(body.AsSpan(_Chunk, _Chunk)), ct).ConfigureAwait(false);
            }
            await FailsAsync(StorageNodeErrorEnum.NotFound, () => StorageNodeHarness.ReadAsync(node.Client, head.ToId(), 0, -1, ct), "an unfinished shard").ConfigureAwait(false);
            // Over HTTP the storage node learns of the broken connection a moment later.
            await EventuallyAsync(async () =>
            {
                try
                {
                    await StorageNodeHarness.WriteAsync(node.Client, head, body, false, ct).ConfigureAwait(false);
                    return true;
                }
                catch (StorageNodeException)
                {
                    return false;
                }
            }, "the shard can be written after all", ct).ConfigureAwait(false);
            await FailsAsync(StorageNodeErrorEnum.Conflict, () => StorageNodeHarness.WriteAsync(node.Client, head, new byte[10], false, ct), "a second write").ConfigureAwait(false);
            Same(body, await StorageNodeHarness.ReadAsync(node.Client, head.ToId(), 0, -1, ct).ConfigureAwait(false), "the first write stays");
            if (!node.Settings.Backend.Equals(StorageBackendEnum.Memory)) Check.Equal(0, Directory.GetFiles(Path.Combine(node.Root, "volume0", "tmp")).Length, "temp files left");
        }

        private static async Task BadChunkAsync(StorageNodeHarness node, CancellationToken ct)
        {
            foreach (int size in new int[] { 100, _Chunk })
            {
                ShardHead head = Head("ext_bad" + size, 0);
                byte[] body = RandomNumberGenerator.GetBytes(size);
                await FailsAsync(StorageNodeErrorEnum.ChecksumMismatch, async () =>
                {
                    await using (IShardWriter writer = await node.Client.OpenWriteAsync(head, null, false, ct).ConfigureAwait(false))
                    {
                        await writer.WriteChunkAsync(body, Crc32C.Compute(body) ^ 1, ct).ConfigureAwait(false);
                        await writer.CompleteAsync(StorageNodeHarness.TrailerOf(body), ct).ConfigureAwait(false);
                    }
                }, "a damaged chunk of " + size).ConfigureAwait(false);
                await FailsAsync(StorageNodeErrorEnum.NotFound, () => StorageNodeHarness.ReadAsync(node.Client, head.ToId(), 0, -1, ct), "nothing stored").ConfigureAwait(false);
            }
        }

        private static async Task DeleteAsync(StorageNodeHarness node, CancellationToken ct)
        {
            ShardHead head = Head("ext_gone", 0);
            await StorageNodeHarness.WriteAsync(node.Client, head, new byte[1000], false, ct).ConfigureAwait(false);
            await node.Client.DeleteAsync(head.ToId(), ct).ConfigureAwait(false);
            await node.Client.DeleteAsync(head.ToId(), ct).ConfigureAwait(false);
            await FailsAsync(StorageNodeErrorEnum.NotFound, () => StorageNodeHarness.ReadAsync(node.Client, head.ToId(), 0, -1, ct), "deleted").ConfigureAwait(false);
            if (node.IsHttp) return;

            ShardHead late = Head("ext_late", 0);
            await FailsAsync(StorageNodeErrorEnum.Conflict, async () =>
            {
                await using (IShardWriter writer = await node.Client.OpenWriteAsync(late, null, false, ct).ConfigureAwait(false))
                {
                    await node.Client.DeleteAsync(late.ToId(), ct).ConfigureAwait(false);
                    await writer.CompleteAsync(StorageNodeHarness.TrailerOf(Array.Empty<byte>()), ct).ConfigureAwait(false);
                }
            }, "deleted while written").ConfigureAwait(false);
            Check.Equal(0L, node.Service.GetStatus().Volumes[0].ShardCount, "shards left");
        }

        private static async Task InventoryAsync(StorageNodeHarness node, CancellationToken ct)
        {
            List<string> expected = new List<string>();
            for (int i = 0; i < 7; i++)
            {
                for (int generation = 1; generation <= 2; generation++)
                {
                    ShardHead head = Head("ext_" + (char)('a' + i), i % 3);
                    head.Generation = generation;
                    await StorageNodeHarness.WriteAsync(node.Client, head, new byte[10], false, ct).ConfigureAwait(false);
                    expected.Add(head.ToId().ToString());
                }
            }
            List<string> found = new List<string>();
            ShardInventoryQuery query = new ShardInventoryQuery { MaxResults = 4 };
            while (true)
            {
                ShardInventoryPage page = await node.Client.ListInventoryAsync(query, ct).ConfigureAwait(false);
                found.AddRange(page.Objects.Select(o => o.ToId().ToString()));
                Check.Equal((long)(expected.Count - found.Count), page.RecordsRemaining, "remaining");
                Check.Equal(page.EndOfResults, page.ContinuationToken == null, "token only when there is more");
                if (page.EndOfResults) break;
                query.ContinuationToken = page.ContinuationToken;
            }
            Check.Equal(String.Join(",", expected), String.Join(",", found), "inventory");
            StorageNodeStatus status = await node.Client.GetStatusAsync(ct).ConfigureAwait(false);
            Check.Equal(14L, status.Volumes[0].ShardCount, "shard count");
            Check.True(status.Volumes[0].UsedBytes > 140, "used bytes");
            Check.True(status.InventoryReady, "ready");
            ShardInventoryPage old = await node.Client.ListInventoryAsync(new ShardInventoryQuery { CreatedBeforeUtc = DateTime.UtcNow.AddMinutes(-5) }, ct).ConfigureAwait(false);
            Check.Equal(0, old.Objects.Count, "nothing is that old");
        }

        private static async Task FlushAsync(StorageNodeHarness node, CancellationToken ct)
        {
            List<ShardId> ids = new List<ShardId>();
            for (int i = 0; i < 20; i++)
            {
                ShardHead head = Head("ext_flush" + i, 0);
                await StorageNodeHarness.WriteAsync(node.Client, head, new byte[i * 100], true, ct).ConfigureAwait(false);
                ids.Add(head.ToId());
            }
            ids.Add(new ShardId("ext_nothere", 0, 1));
            for (int round = 0; round < 2; round++)
            {
                List<ShardFlushResult> results = await node.Client.FlushAsync(ids, ct).ConfigureAwait(false);
                Check.Equal(21, results.Count, "one result each");
                Check.True(results.Take(20).All(r => r.Outcome == ShardFlushOutcomeEnum.Flushed), "flushed, also the second time");
                Check.Equal(ShardFlushOutcomeEnum.Missing, results[20].Outcome, "missing");
            }
        }

        private static async Task DamageAsync(StorageNodeHarness node, CancellationToken ct)
        {
            ShardHead head = Head("ext_rot", 0);
            byte[] body = RandomNumberGenerator.GetBytes(30 * _Chunk);
            await StorageNodeHarness.WriteAsync(node.Client, head, body, false, ct).ConfigureAwait(false);
            Flip(node.FileOf(head.ToId())!, 25 * _Chunk + 1000);
            Same(body.AsSpan(0, 10 * _Chunk).ToArray(), await StorageNodeHarness.ReadAsync(node.Client, head.ToId(), 0, 10, ct).ConfigureAwait(false), "undamaged chunks are still served");
            await FailsAsync(StorageNodeErrorEnum.ShardCorrupt, () => StorageNodeHarness.ReadAsync(node.Client, head.ToId(), 0, -1, ct), "damage in a long answer").ConfigureAwait(false);
            await FailsAsync(StorageNodeErrorEnum.ShardCorrupt, () => StorageNodeHarness.ReadAsync(node.Client, head.ToId(), 25, 1, ct), "damage in a short answer").ConfigureAwait(false);

            StorageNodeStatus status = await node.Client.GetStatusAsync(ct).ConfigureAwait(false);
            Check.Equal(1, status.Findings.Count, "one finding for one shard");
            Check.Equal(FindingKindEnum.Corrupt, status.Findings[0].Kind, "kind");
            Check.Equal(head.ExtentId, status.Findings[0].ExtentId, "extent");
            Check.Equal(1, await node.Client.AcknowledgeFindingsAsync(new List<string> { status.Findings[0].Id, "fnd_unknown" }, ct).ConfigureAwait(false), "acknowledged");
            Check.Equal(0, (await node.Client.GetStatusAsync(ct).ConfigureAwait(false)).Findings.Count, "no findings left");

            List<ShardVerifyResult> results = await node.Client.VerifyAsync(new List<ShardId> { head.ToId(), new ShardId("ext_none", 0, 1) }, ct).ConfigureAwait(false);
            Check.Equal(ShardVerifyOutcomeEnum.Corrupt, results[0].Outcome, "verify finds it");
            Check.Equal("25", String.Join(",", results[0].BadChunks), "bad chunks");
            Check.Equal(ShardVerifyOutcomeEnum.Missing, results[1].Outcome, "missing");
        }

        private static async Task RestartAsync(StorageNodeHarness node, CancellationToken ct)
        {
            string nodeId = node.Service.StorageNodeId;
            string volumeId = node.Service.GetStatus().Volumes[0].Id;
            byte[] body = RandomNumberGenerator.GetBytes(3 * _Chunk + 5);
            ShardHead good = Head("ext_good", 0);
            await StorageNodeHarness.WriteAsync(node.Client, good, body, true, ct).ConfigureAwait(false);
            List<ShardId> torn = new List<ShardId>();
            // A crash can leave a file cut short at any point, or with a hole where pages were never written.
            foreach (int cut in new int[] { 1, 60, 1000, 2 * _Chunk })
            {
                ShardHead head = Head("ext_torn" + cut, 0);
                await StorageNodeHarness.WriteAsync(node.Client, head, body, true, ct).ConfigureAwait(false);
                torn.Add(head.ToId());
                using (FileStream file = new FileStream(node.FileOf(head.ToId())!, FileMode.Open)) file.SetLength(file.Length - cut);
            }
            ShardHead hole = Head("ext_hole", 0);
            await StorageNodeHarness.WriteAsync(node.Client, hole, body, true, ct).ConfigureAwait(false);
            using (FileStream file = new FileStream(node.FileOf(hole.ToId())!, FileMode.Open))
            {
                file.Position = _Chunk;
                file.Write(new byte[4096]);
            }
            torn.Add(hole.ToId());
            File.WriteAllText(Path.Combine(node.Root, "volume0", "tmp", "left.tmp"), "x");

            node.Stop();
            await node.StartAsync(ct).ConfigureAwait(false);
            Check.Equal(nodeId, node.Service.StorageNodeId, "storage node");
            Check.Equal(volumeId, node.Service.GetStatus().Volumes[0].Id, "volume");
            Check.Equal(0, Directory.GetFiles(Path.Combine(node.Root, "volume0", "tmp")).Length, "temp files are removed");
            Same(body, await StorageNodeHarness.ReadAsync(node.Client, good.ToId(), 0, -1, ct).ConfigureAwait(false), "after the restart");
            foreach (ShardId id in torn) await FailsAsync(StorageNodeErrorEnum.ShardCorrupt, () => StorageNodeHarness.ReadAsync(node.Client, id, 0, -1, ct), id.ToString()).ConfigureAwait(false);
            List<ShardFlushResult> results = await node.Client.FlushAsync(new List<ShardId> { good.ToId() }, ct).ConfigureAwait(false);
            Check.Equal(ShardFlushOutcomeEnum.Failed, results[0].Outcome, "a flush after a restart proves nothing");
        }

        private static async Task ScrubAsync(StorageNodeHarness node, CancellationToken ct)
        {
            List<ShardId> ids = new List<ShardId>();
            for (int i = 0; i < 5; i++)
            {
                ShardHead head = Head("ext_scrub" + i, 0);
                await StorageNodeHarness.WriteAsync(node.Client, head, RandomNumberGenerator.GetBytes(2 * _Chunk), false, ct).ConfigureAwait(false);
                ids.Add(head.ToId());
            }
            Flip(node.FileOf(ids[1])!, 20);
            Flip(node.FileOf(ids[2])!, _Chunk + 5000);
            File.Delete(node.FileOf(ids[3])!);
            await node.Service.ScrubAsync(ct).ConfigureAwait(false);
            StorageNodeStatus status = node.Service.GetStatus();
            Check.Equal("ext_scrub1:Corrupt,ext_scrub2:Corrupt,ext_scrub3:Missing", String.Join(",", status.Findings.OrderBy(f => f.ExtentId).Select(f => f.ExtentId + ":" + f.Kind)), "findings");
            Check.NotNull(status.Volumes[0].Scrub.CompletedUtc, "completed");
            Check.Equal(null, status.Volumes[0].Scrub.StartedUtc, "no longer running");
            node.Stop();
            await node.StartAsync(ct).ConfigureAwait(false);
            Check.NotNull(node.Service.GetStatus().Volumes[0].Scrub.CompletedUtc, "remembered over a restart");
        }

        private static async Task VolumesAsync(StorageNodeHarness node, CancellationToken ct)
        {
            string id = node.Service.StorageNodeId;
            string first = node.Service.GetStatus().Volumes[0].Id;
            Check.Throws<InvalidOperationException>(() => new StorageNodeService(node.Settings).Dispose(), "a volume in use");
            node.Stop();

            // A second disk joins.
            StorageVolumeSettings added = new StorageVolumeSettings { Path = Path.Combine(node.Root, "volume1"), ReservedBytes = 0 };
            node.Settings.Volumes.Add(added);
            await node.StartAsync(ct).ConfigureAwait(false);
            Check.Equal(id, node.Service.StorageNodeId, "same storage node");
            Check.Equal(2, node.Service.GetStatus().Volumes.Count, "two volumes");
            for (int i = 0; i < 40; i++) await StorageNodeHarness.WriteAsync(node.Client, Head("ext_spread" + i, 0), new byte[10], false, ct).ConfigureAwait(false);
            Check.True(node.Service.GetStatus().Volumes.All(v => v.ShardCount > 0), "both are used");
            node.Stop();

            // Its disk does not mount: the path is an empty directory.
            Directory.Move(added.Path, added.Path + ".unmounted");
            Directory.CreateDirectory(added.Path);
            Check.Throws<InvalidOperationException>(() => new StorageNodeService(node.Settings).Dispose(), "an empty path in place of a lost volume");
            added.Initialize = true;
            await node.StartAsync(ct).ConfigureAwait(false);
            StorageNodeStatus status = node.Service.GetStatus();
            Check.Equal(first, status.Volumes[0].Id, "the first volume stays");
            Check.Equal(0L, status.Volumes[1].ShardCount, "the second is new");
            node.Stop();

            string label = Path.Combine(node.Settings.Volumes[0].Path, "volume.json");
            byte[] good = await File.ReadAllBytesAsync(label, ct).ConfigureAwait(false);
            await File.WriteAllTextAsync(label, "{", ct).ConfigureAwait(false);
            List<StorageVolumeSettings> all = node.Settings.Volumes;
            node.Settings.Volumes = new List<StorageVolumeSettings> { all[0] };
            Check.Throws<InvalidOperationException>(() => new StorageNodeService(node.Settings).Dispose(), "a damaged label");
            node.Settings.Volumes = all;
            await File.WriteAllBytesAsync(label, good, ct).ConfigureAwait(false);

            node.Settings.StorageNodeId = "stn_other";
            Check.Throws<InvalidOperationException>(() => new StorageNodeService(node.Settings).Dispose(), "volumes of another storage node");
            node.Settings.StorageNodeId = null;
            await node.StartAsync(ct).ConfigureAwait(false);
        }

        private static async Task GoneAsync(StorageNodeHarness node, CancellationToken ct)
        {
            node.Stop();
            string path = Path.Combine(node.Root, "volume1");
            node.Settings.Volumes.Add(new StorageVolumeSettings { Path = path, ReservedBytes = 0 });
            await node.StartAsync(ct).ConfigureAwait(false);
            for (int i = 0; i < 40; i++) await StorageNodeHarness.WriteAsync(node.Client, Head("ext_gone" + i, 0), new byte[10], false, ct).ConfigureAwait(false);
            ShardId held = new ShardId("ext_gone" + Enumerable.Range(0, 40).First(i => node.FileOf(new ShardId("ext_gone" + i, 0, 1))!.StartsWith(path, StringComparison.Ordinal)), 0, 1);

            Directory.Move(path, path + ".away");
            // The directory that a disk was mounted on stays.
            Directory.CreateDirectory(path);
            await FailsAsync(StorageNodeErrorEnum.Unavailable, () => StorageNodeHarness.ReadAsync(node.Client, held, 0, 1, ct), "a shard on the missing disk").ConfigureAwait(false);
            StorageNodeStatus status = await node.Client.GetStatusAsync(ct).ConfigureAwait(false);
            Check.Equal("Healthy Failed", status.Volumes[0].Health + " " + status.Volumes[1].Health, "health");
            Check.True(status.Volumes[1].HealthReason!.Contains(path, StringComparison.Ordinal) && status.Volumes[1].TotalBytes == 0, "the reason names the path: " + status.Volumes[1].HealthReason);
            Check.True(status.Volumes[1].ShardCount > 0, "its shards are not forgotten");
            Directory.Delete(path);
            Check.Equal(VolumeHealthEnum.Failed, (await node.Client.GetStatusAsync(ct).ConfigureAwait(false)).Volumes[1].Health, "health without the directory");
            for (int i = 0; i < 10; i++) await StorageNodeHarness.WriteAsync(node.Client, Head("ext_other" + i, 0), new byte[10], false, ct).ConfigureAwait(false);

            Directory.Move(path + ".away", path);
            status = await node.Client.GetStatusAsync(ct).ConfigureAwait(false);
            Check.Equal("Healthy", status.Volumes[1].Health + (status.Volumes[1].HealthReason ?? String.Empty), "health when it is back");
            Check.Equal(10, (await StorageNodeHarness.ReadAsync(node.Client, held, 0, 1, ct).ConfigureAwait(false)).Length, "the shard is there again");
            Check.Equal(0, status.Findings.Count, "no shard was called missing");
        }

        private static async Task SigningAsync(StorageNodeHarness node, CancellationToken ct)
        {
            string id = node.Service.StorageNodeId;
            await FailsAsync(StorageNodeErrorEnum.NotAuthorized, () => node.NewHttpClient(id, "ffffffffffffffffffffffffffffffff").GetStatusAsync(ct), "another key").ConfigureAwait(false);
            await FailsAsync(StorageNodeErrorEnum.WrongStorageNode, () => node.NewHttpClient("stn_other", StorageNodeHarness.ClusterKey).GetStatusAsync(ct), "another storage node").ConfigureAwait(false);
            Check.Equal(id, (await node.NewHttpClient("*", StorageNodeHarness.ClusterKey).GetStatusAsync(ct).ConfigureAwait(false)).StorageNodeId, "any storage node, for the status");
            await FailsAsync(StorageNodeErrorEnum.WrongStorageNode, () => node.NewHttpClient("*", StorageNodeHarness.ClusterKey).DeleteAsync(new ShardId("ext_a", 0, 1), ct), "any storage node, for a delete").ConfigureAwait(false);

            node.Settings.Auth.PreviousClusterKey = "ffffffffffffffffffffffffffffffff";
            Check.Equal(ClusterKeyMatchEnum.Previous, (await node.NewHttpClient(id, "ffffffffffffffffffffffffffffffff").GetStatusAsync(ct).ConfigureAwait(false)).ClusterKeyMatch, "the previous key during a rotation");
            Check.Equal(ClusterKeyMatchEnum.Current, (await node.Client.GetStatusAsync(ct).ConfigureAwait(false)).ClusterKeyMatch, "the current key");

            string url = "http://127.0.0.1:" + node.Settings.Rest.Port;
            string path = StorageNodeHttp.ShardsPath + "ext_a/0/1";
            using (HttpClient http = new HttpClient())
            {
                using (HttpResponseMessage health = await http.GetAsync(url + StorageNodeHttp.HealthPath, ct).ConfigureAwait(false)) Check.Equal(HttpStatusCode.OK, health.StatusCode, "liveness is not signed");
                using (HttpResponseMessage status = await http.GetAsync(url + StorageNodeHttp.StatusPath, ct).ConfigureAwait(false)) Check.Equal(HttpStatusCode.Unauthorized, status.StatusCode, "no signature");
                Dictionary<string, string> headers = StorageRequestSigner.CreateHeaders(StorageNodeHarness.ClusterKey, "DELETE", path, String.Empty, id, StorageRequestSigner.EmptySha256);
                Check.Equal(HttpStatusCode.NoContent, await SendAsync(http, HttpMethod.Delete, url + path, headers, ct).ConfigureAwait(false), "a signed delete");
                Check.Equal(HttpStatusCode.Unauthorized, await SendAsync(http, HttpMethod.Delete, url + path, headers, ct).ConfigureAwait(false), "the same nonce again");
                headers = StorageRequestSigner.CreateHeaders(StorageNodeHarness.ClusterKey, "DELETE", path, String.Empty, id, StorageRequestSigner.EmptySha256);
                Check.Equal(HttpStatusCode.Unauthorized, await SendAsync(http, HttpMethod.Delete, url + StorageNodeHttp.ShardsPath + "ext_b/0/1", headers, ct).ConfigureAwait(false), "a signature for another path");

                ShardHead head = Head("ext_signed", 0);
                byte[] chunk = RandomNumberGenerator.GetBytes(100);
                byte[] shard = ShardFrame.Create(ShardFrameTypeEnum.Head, StorageNodeJson.Serialize(head)).Concat(ShardFrame.Create(ShardFrameTypeEnum.Data, chunk))
                    .Concat(ShardFrame.Create(ShardFrameTypeEnum.Trailer, StorageNodeHarness.TrailerOf(chunk))).Concat(ShardFrame.Create(ShardFrameTypeEnum.End, ReadOnlySpan<byte>.Empty)).ToArray();
                string shardPath = StorageNodeHttp.ShardsPath + "ext_signed/0/1";
                foreach (string digest in new string[] { StorageRequestSigner.EmptySha256, Convert.ToHexStringLower(SHA256.HashData(shard)) })
                {
                    using (HttpRequestMessage put = new HttpRequestMessage(HttpMethod.Put, url + shardPath) { Content = new ByteArrayContent(shard) })
                    {
                        put.Content.Headers.TryAddWithoutValidation("Content-Type", StorageNodeConstants.ShardMediaType);
                        foreach (KeyValuePair<string, string> header in StorageRequestSigner.CreateHeaders(StorageNodeHarness.ClusterKey, "PUT", shardPath, String.Empty, id, digest)) put.Headers.TryAddWithoutValidation(header.Key, header.Value);
                        using (HttpResponseMessage answer = await http.SendAsync(put, ct).ConfigureAwait(false))
                            Check.Equal(digest == StorageRequestSigner.EmptySha256 ? HttpStatusCode.Unauthorized : HttpStatusCode.Created, answer.StatusCode, "a shard with the digest " + digest);
                    }
                }
                string date = DateTime.UtcNow.AddHours(-1).ToString("yyyy-MM-ddTHH:mm:ssZ");
                headers[StorageRequestSigner.DateHeader] = date;
                headers[StorageRequestSigner.SignatureHeader] = StorageRequestSigner.Sign(StorageNodeHarness.ClusterKey, "DELETE", path, String.Empty, date, headers[StorageRequestSigner.NonceHeader], id, StorageRequestSigner.EmptySha256);
                Check.Equal(HttpStatusCode.Unauthorized, await SendAsync(http, HttpMethod.Delete, url + path, headers, ct).ConfigureAwait(false), "an old signature");
            }
        }

        private static async Task InvalidAsync(StorageNodeHarness node, CancellationToken ct)
        {
            byte[] chunk = RandomNumberGenerator.GetBytes(100);
            ShardHead coded = Head("ext_invalid", 0);
            coded.Scheme = ShardSchemeEnum.ErasureCoding;
            coded.DataShards = 4;
            coded.ParityShards = 2;
            ShardHead none = Head("ext_invalid", 0);
            none.ShardCount = 0;
            ShardHead small = Head("ext_invalid", 0);
            small.ChunkBytes = 1024;
            ShardHead good = Head("ext_invalid", 0);
            using (HttpClient http = new HttpClient())
            {
                await PutAsync(node, http, good, chunk, new byte[] { 7 }, false, "more bytes follow the end frame", ct).ConfigureAwait(false);
                await PutAsync(node, http, good, chunk, new byte[] { 7 }, true, "more bytes follow the end frame", ct).ConfigureAwait(false);
                await PutAsync(node, http, none, chunk, Array.Empty<byte>(), false, "ShardCount is 0", ct).ConfigureAwait(false);
                await PutAsync(node, http, small, chunk, Array.Empty<byte>(), false, "ChunkBytes is 1024", ct).ConfigureAwait(false);
                await PutAsync(node, http, coded, chunk, Array.Empty<byte>(), false, "ShardCount is 3", ct).ConfigureAwait(false);
                Check.Equal(0L, (await node.Client.GetStatusAsync(ct).ConfigureAwait(false)).Volumes.Sum(volume => volume.ShardCount), "nothing is stored");
                await PutAsync(node, http, good, chunk, Array.Empty<byte>(), false, null, ct).ConfigureAwait(false);
            }
        }

        private static async Task PutAsync(StorageNodeHarness node, HttpClient http, ShardHead head, byte[] chunk, byte[] after, bool signed, string? refusal, CancellationToken ct)
        {
            byte[] shard = ShardFrame.Create(ShardFrameTypeEnum.Head, StorageNodeJson.Serialize(head)).Concat(ShardFrame.Create(ShardFrameTypeEnum.Data, chunk))
                .Concat(ShardFrame.Create(ShardFrameTypeEnum.Trailer, StorageNodeHarness.TrailerOf(chunk))).Concat(ShardFrame.Create(ShardFrameTypeEnum.End, ReadOnlySpan<byte>.Empty)).Concat(after).ToArray();
            string path = HttpStorageNodeClient.PathOf(head.ToId());
            string digest = signed ? Convert.ToHexStringLower(SHA256.HashData(shard)) : StorageRequestSigner.UnsignedPayload;
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, "http://127.0.0.1:" + node.Settings.Rest.Port + path) { Content = new ByteArrayContent(shard) })
            {
                request.Content.Headers.TryAddWithoutValidation("Content-Type", StorageNodeConstants.ShardMediaType);
                foreach (KeyValuePair<string, string> header in StorageRequestSigner.CreateHeaders(StorageNodeHarness.ClusterKey, "PUT", path, String.Empty, node.Service.StorageNodeId, digest)) request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                using (HttpResponseMessage response = await http.SendAsync(request, ct).ConfigureAwait(false))
                {
                    string answer = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    Check.Equal(refusal == null ? HttpStatusCode.Created : HttpStatusCode.BadRequest, response.StatusCode, "status: " + answer);
                    if (refusal != null) Check.True(answer.Contains("InvalidFrame", StringComparison.Ordinal) && answer.Contains(refusal, StringComparison.Ordinal), refusal + ": " + answer);
                }
            }
        }

        private static async Task RawAsync(StorageNodeHarness node, CancellationToken ct)
        {
            ShardHead head = Head("ext_raw", 0);
            byte[] body = RandomNumberGenerator.GetBytes(3 * _Chunk);
            await StorageNodeHarness.WriteAsync(node.Client, head, body, false, ct).ConfigureAwait(false);
            string path = HttpStorageNodeClient.PathOf(head.ToId());
            string url = "http://127.0.0.1:" + node.Settings.Rest.Port + path;
            using (HttpClient http = new HttpClient())
            {
                using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Head, url))
                {
                    foreach (KeyValuePair<string, string> header in StorageRequestSigner.CreateHeaders(StorageNodeHarness.ClusterKey, "HEAD", path, String.Empty, node.Service.StorageNodeId, StorageRequestSigner.EmptySha256)) request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                    using (HttpResponseMessage response = await http.SendAsync(request, ct).ConfigureAwait(false))
                    {
                        Check.Equal(HttpStatusCode.OK, response.StatusCode, "HEAD");
                        Check.Equal((long?)body.Length, response.Content.Headers.ContentLength, "HEAD length");
                        Check.Equal(Convert.ToHexStringLower(SHA256.HashData(body)), response.Headers.GetValues(StorageNodeHttp.Sha256Header).Single(), "HEAD digest");
                    }
                }
                foreach (int length in new int[] { 0, 5, 9 })
                {
                    string cut = HttpStorageNodeClient.PathOf(Head("ext_cut", 0).ToId());
                    using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, "http://127.0.0.1:" + node.Settings.Rest.Port + cut))
                    {
                        foreach (KeyValuePair<string, string> header in StorageRequestSigner.CreateHeaders(StorageNodeHarness.ClusterKey, "PUT", cut, String.Empty, node.Service.StorageNodeId, StorageRequestSigner.UnsignedPayload)) request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                        // Type Head, a content of 16 bytes that never comes, and its CRC.
                        request.Content = new ByteArrayContent(new byte[] { 1, 0, 0, 0, 16, 0, 0, 0, 0 }.AsSpan(0, length).ToArray());
                        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/vnd.pepperx.shard");
                        using (HttpResponseMessage response = await http.SendAsync(request, ct).ConfigureAwait(false))
                        {
                            string answer = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                            Check.Equal(HttpStatusCode.BadRequest, response.StatusCode, "a body of " + length + " bytes: " + answer);
                            Check.True(answer.Contains("InvalidFrame", StringComparison.Ordinal), answer);
                        }
                    }
                }
                foreach (string range in new string[] { "", "bytes=0-4", "bytes=65530-65540", "bytes=-7", "bytes=196607-", "bytes=196608-" })
                {
                    using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, url))
                    {
                        foreach (KeyValuePair<string, string> header in StorageRequestSigner.CreateHeaders(StorageNodeHarness.ClusterKey, "GET", path, String.Empty, node.Service.StorageNodeId, StorageRequestSigner.EmptySha256)) request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                        if (range.Length > 0) request.Headers.TryAddWithoutValidation("Range", range);
                        using (HttpResponseMessage response = await http.SendAsync(request, ct).ConfigureAwait(false))
                        {
                            byte[] got = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                            switch (range)
                            {
                                case "": Same(body, got, "whole"); break;
                                case "bytes=0-4": Same(body.AsSpan(0, 5).ToArray(), got, range); Check.Equal("bytes 0-4/196608", response.Content.Headers.ContentRange?.ToString(), "content range"); break;
                                case "bytes=65530-65540": Same(body.AsSpan(65530, 11).ToArray(), got, range); break;
                                case "bytes=-7": Same(body.AsSpan(body.Length - 7).ToArray(), got, range); break;
                                case "bytes=196607-": Same(body.AsSpan(body.Length - 1).ToArray(), got, range); break;
                                default: Check.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, response.StatusCode, range); break;
                            }
                        }
                    }
                }
            }
        }

        private static async Task BusyAsync(StorageNodeHarness node, CancellationToken ct)
        {
            node.Settings.Rest.MaxConcurrentRequests = 1;
            ShardHead head = Head("ext_slow", 0);
            byte[] chunk = new byte[_Chunk * 4];
            head.ChunkBytes = chunk.Length;
            await using (IShardWriter writer = await node.Client.OpenWriteAsync(head, null, false, ct).ConfigureAwait(false))
            {
                await writer.WriteChunkAsync(chunk, Crc32C.Compute(chunk), ct).ConfigureAwait(false);
                await EventuallyAsync(async () =>
                {
                    try
                    {
                        await node.Client.GetStatusAsync(ct).ConfigureAwait(false);
                        return false;
                    }
                    catch (StorageNodeException e)
                    {
                        return e.Error == StorageNodeErrorEnum.TooManyRequests;
                    }
                }, "a second request is refused", ct).ConfigureAwait(false);
                await writer.CompleteAsync(StorageNodeHarness.TrailerOf(chunk), ct).ConfigureAwait(false);
            }
            await EventuallyAsync(async () => (await node.Client.GetStatusAsync(ct).ConfigureAwait(false)).Volumes[0].ShardCount == 1, "free again", ct).ConfigureAwait(false);
        }

        private static Task SettingsAsync(CancellationToken ct)
        {
            string root = StorageTestHelper.NewRoot();
            try
            {
                string file = Path.Combine(root, "pepperx-storage.json");
                Dictionary<string, string> environment = new Dictionary<string, string> { ["PEPPERX_STORAGE_NODE_CLUSTER_KEY"] = StorageNodeHarness.ClusterKey, ["PEPPERX_STORAGE_NODE_VOLUMES"] = "/data/a, /data/b", ["PEPPERX_STORAGE_NODE_ZONE"] = "east" };
                StorageNodeSettings settings = StorageNodeSettingsManager.Load(file, name => environment.GetValueOrDefault(name));
                Check.True(File.Exists(file), "a missing file is written");
                Check.False(File.ReadAllText(file).Contains(StorageNodeHarness.ClusterKey), "without what the environment says");
                Check.Equal("/data/a,/data/b", String.Join(",", settings.Volumes.Select(v => v.Path)), "volumes");
                Check.Equal("east", settings.FailureDomain.Zone, "zone");
                Check.Equal(1, StorageNodeSettingsManager.Load(file, name => name.EndsWith("_CLUSTER_KEY", StringComparison.Ordinal) && !name.Contains("PREVIOUS") ? StorageNodeHarness.ClusterKey : null).Volumes.Count, "the list in the file replaces the default");
                Check.Throws<InvalidDataException>(() => StorageNodeSettingsManager.Load(file, _ => null), "no cluster key");
                environment["PEPPERX_STORAGE_NODE_INITIALIZE_VOLUMES"] = "/data/b";
                Check.Equal("False,True", String.Join(",", StorageNodeSettingsManager.Load(file, name => environment.GetValueOrDefault(name)).Volumes.Select(v => v.Initialize)), "volumes to initialize");
                environment["PEPPERX_STORAGE_NODE_INITIALIZE_VOLUMES"] = "/data/c";
                Check.Throws<InvalidDataException>(() => StorageNodeSettingsManager.Load(file, name => environment.GetValueOrDefault(name)), "a volume that is not in the list");
                environment.Remove("PEPPERX_STORAGE_NODE_INITIALIZE_VOLUMES");
                environment["PEPPERX_STORAGE_NODE_PORT"] = "eighty";
                Check.Throws<InvalidDataException>(() => StorageNodeSettingsManager.Load(file, name => environment.GetValueOrDefault(name)), "a port that is no number");
                environment.Remove("PEPPERX_STORAGE_NODE_PORT");
                File.WriteAllText(file, "{ \"Rest\": { \"Port\": 99999 }, \"Volumes\": [ { \"Pth\": \"/secret\" } ] }");
                List<string> problems = new List<string>();
                Check.Equal(65535, StorageNodeSettingsManager.Load(file, name => environment.GetValueOrDefault(name), problems).Rest.Port, "a port out of range");
                Check.Equal("Rest.Port is 99999 in the settings file, which is not allowed. 65535 is used.|Volumes[0].Pth in the settings file is not a setting and is ignored. Did you mean Path?", String.Join("|", problems), "problems");
            }
            finally
            {
                StorageTestHelper.Cleanup(root);
            }
            return Task.CompletedTask;
        }

        private static async Task<HttpStatusCode> SendAsync(HttpClient http, HttpMethod method, string url, Dictionary<string, string> headers, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, url))
            {
                foreach (KeyValuePair<string, string> header in headers) request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                using (HttpResponseMessage response = await http.SendAsync(request, ct).ConfigureAwait(false)) return response.StatusCode;
            }
        }

        private static ShardHead Head(string extentId, int index)
        {
            return new ShardHead { ExtentId = extentId, ContainerId = "ctr_test", ShardIndex = index, ShardCount = 3, ChunkBytes = _Chunk, PolicyId = "pol_test" };
        }

        private static void Flip(string path, long offset)
        {
            using (FileStream file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                file.Position = offset;
                int value = file.ReadByte();
                file.Position = offset;
                file.WriteByte((byte)(value ^ 1));
            }
        }

        private static void Same(byte[] expected, byte[] actual, string message)
        {
            Check.True(expected.AsSpan().SequenceEqual(actual), message + " (" + expected.Length + " and " + actual.Length + " bytes)");
        }

        private static async Task FailsAsync(StorageNodeErrorEnum error, Func<Task> action, string message)
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (StorageNodeException e)
            {
                Check.Equal(error, e.Error, message + ": " + e.Message);
                return;
            }
            throw new InvalidOperationException(message + " was not refused");
        }

        private static async Task EventuallyAsync(Func<Task<bool>> condition, string message, CancellationToken ct)
        {
            DateTime end = DateTime.UtcNow.AddSeconds(10);
            while (!await condition().ConfigureAwait(false))
            {
                Check.True(DateTime.UtcNow < end, message);
                await Task.Delay(50, ct).ConfigureAwait(false);
            }
        }

        private static TestCaseDescriptor Case(string kind, string id, string name, Func<StorageNodeHarness, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(_Suite, kind + id, name + " (" + kind + ")", async ct =>
            {
                using (StorageNodeHarness node = await StorageNodeHarness.StartAsync(kind, ct).ConfigureAwait(false)) await body(node, ct).ConfigureAwait(false);
            });
        }
    }
}
