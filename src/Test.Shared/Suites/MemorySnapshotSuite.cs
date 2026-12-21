namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Memory;
    using Touchstone.Core;

    /// <summary>
    /// T-MSN: container snapshots, rollback, restore, and clones in Memory mode (archive/SNAPSHOTS_AND_CLONES_PLAN.md SN9). The gates: a
    /// capture copies every value type so later writes never reach it, its copies count against <c>MaxMemoryBytes</c> and a capture
    /// that does not fit fails without evicting, deleting a snapshot gives the memory back, and rollback, restore, and clones
    /// reproduce the snapshot through the ordinary write paths.
    /// </summary>
    public static class MemorySnapshotSuite
    {
        private const string SuiteId = "MemorySnapshot";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(SuiteId, "T-MSN-01", "A capture deep-copies every value type: later writes, in place or not, never reach the snapshot", CaptureCopiesAsync),
                new TestCaseDescriptor(SuiteId, "T-MSN-02", "Rollback restores strings and structured values, deletes later keys, and keeps a safety snapshot; restore copies into another container", RollbackAsync),
                new TestCaseDescriptor(SuiteId, "T-MSN-03", "Clones of live data and of a snapshot are independent full copies; the implicit snapshot is deleted", CloneAsync),
                new TestCaseDescriptor(SuiteId, "T-MSN-04", "A versioned container's versions and delete markers are captured, and a clone replays them", VersionedAsync),
                new TestCaseDescriptor(SuiteId, "T-MSN-05", "Copies count against MaxMemoryBytes: a capture that does not fit fails with 507 and evicts nothing; deleting a snapshot frees its bytes", MemoryLimitAsync),
                new TestCaseDescriptor(SuiteId, "T-MSN-06", "RESP PEPPERX.SNAPSHOT.SELECT reads a Memory-mode snapshot", RespAsync),
                new TestCaseDescriptor(SuiteId, "T-MSN-07", "The janitor runs snapshot maintenance in Memory mode: an expired snapshot is deleted and the gauges publish", MaintenanceAsync),
                new TestCaseDescriptor(SuiteId, "T-MSN-08", "A failed snapshot answers HEAD with 409 and no body, says to delete it, and gives its name up to a new capture", FailedNameAsync),
                new TestCaseDescriptor(SuiteId, "T-MSN-09", "A clone with Wait whose copy fails answers 409 CloneFailed with the record, not 201", CloneFailedAsync),
                new TestCaseDescriptor(SuiteId, "T-MSN-10", "A capture that a script holds off answers 503 CaptureTimeout within the limit, indexes included, and never leaves a snapshot without them", ScriptHoldsAsync)
            };
            return new TestSuiteDescriptor(SuiteId, "Memory-mode snapshots and clones", cases);
        }

        #region Cases

        private static async Task CaptureCopiesAsync(CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Memory, ct);
            HttpClient client = server.Client;
            string name = await NewContainerAsync(client, ct);
            await PutAsync(client, name, "doc", "first", ct);
            await CommandAsync(client, name, ct, "HSET", "h", "f", "1");
            await CommandAsync(client, name, ct, "RPUSH", "l", "a", "b");
            await CommandAsync(client, name, ct, "SADD", "s", "x");
            await CommandAsync(client, name, ct, "ZADD", "z", "1", "one");
            await CommandAsync(client, name, ct, "XADD", "st", "1-1", "f", "v");
            await CommandAsync(client, name, ct, "BF.ADD", "bf", "seen");
            await CommandAsync(client, name, ct, "VADD", "vs", "VALUES", "2", "1", "0", "m1");
            await CommandAsync(client, name, ct, "SET", "n", "10");

            string id = await SnapshotAsync(client, name, "v1", ct);

            // In-place changes of every structure, and an overwrite.
            await PutAsync(client, name, "doc", "second", ct);
            await CommandAsync(client, name, ct, "HSET", "h", "f", "2", "g", "3");
            await CommandAsync(client, name, ct, "RPUSH", "l", "c");
            await CommandAsync(client, name, ct, "SADD", "s", "y");
            await CommandAsync(client, name, ct, "ZADD", "z", "2", "two");
            await CommandAsync(client, name, ct, "XADD", "st", "2-1", "f", "w");
            await CommandAsync(client, name, ct, "BF.ADD", "bf", "other");
            await CommandAsync(client, name, ct, "VADD", "vs", "VALUES", "2", "0", "1", "m2");
            await CommandAsync(client, name, ct, "INCR", "n");

            JsonNode objects = JsonNode.Parse(await client.GetStringAsync("/v1.0/containers/" + name + "/snapshots/v1/objects", ct))!;
            Check.Equal("bf,doc,h,l,n,s,st,vs,z", String.Join(",", objects["Objects"]!.AsArray().Select(o => (string)o!["Key"]!)), "every key captured");
            Check.Equal("first", await client.GetStringAsync("/v1.0/containers/" + name + "/snapshots/v1/object?key=doc", ct), "string as captured");
            Check.Equal("10", await client.GetStringAsync("/v1.0/containers/" + name + "/snapshots/v1/object?key=n", ct), "counter as captured");
            string hash = await client.GetStringAsync("/v1.0/containers/" + name + "/snapshots/v1/object?key=h", ct);
            Check.True(!hash.Contains("\"g\"", StringComparison.Ordinal) && !hash.Contains("Zw==", StringComparison.Ordinal), "a later field is absent: " + hash);

            // Count members through a snapshot RESP read of each structure.
            using (RawResp r = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct))
            {
                Check.Equal("+OK\r\n", await r.CommandAsync("PEPPERX.SELECT", name), "select");
                Check.Equal("+OK\r\n", await r.CommandAsync("PEPPERX.SNAPSHOT.SELECT", name, id), "enter by id");
                Check.Equal(":1\r\n", await r.CommandAsync("HLEN", "h"), "hash");
                Check.Equal(":2\r\n", await r.CommandAsync("LLEN", "l"), "list");
                Check.Equal(":1\r\n", await r.CommandAsync("SCARD", "s"), "set");
                Check.Equal(":1\r\n", await r.CommandAsync("ZCARD", "z"), "sorted set");
                Check.Equal(":1\r\n", await r.CommandAsync("XLEN", "st"), "stream");
                Check.Equal(":0\r\n", await r.CommandAsync("BF.EXISTS", "bf", "other"), "bloom filter");
                Check.Equal(":1\r\n", await r.CommandAsync("VCARD", "vs"), "vector set");
                Check.Equal("+OK\r\n", await r.CommandAsync("PEPPERX.SNAPSHOT.SELECT", "NONE"), "leave");
                Check.Equal(":2\r\n", await r.CommandAsync("HLEN", "h"), "live hash moved on");
                Check.Equal(":2\r\n", await r.CommandAsync("VCARD", "vs"), "live vector set moved on");
            }

            JsonNode space = JsonNode.Parse(await client.GetStringAsync("/v1.0/containers/" + name + "/snapshot-space", ct))!;
            Check.True((long)space["SnapshotExclusiveBytes"]! > 0, "charged bytes reported");
            Check.Equal(0L, (long)space["SharedBytes"]!, "nothing counted as shared");
            Check.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/v1.0/containers/" + name + "/snapshots/v1", ct)).StatusCode, "deleted");
        }

        private static async Task ScriptHoldsAsync(CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Memory, ct);
            HttpClient client = server.Client;
            string name = await NewContainerAsync(client, ct);
            using (RawResp r = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct))
            {
                Check.Equal("+OK\r\n", await r.CommandAsync("PEPPERX.SELECT", name), "select");
                Check.Equal("+OK\r\n", await r.CommandAsync("FT.CREATE", "idx", "ON", "HASH", "PREFIX", "1", "doc:", "SCHEMA", "title", "TEXT"), "index");
                Task<string> script = Task.Run(() => r.CommandAsync("EVAL", "redis.call('SET', KEYS[1], '1') local s = os.clock() while os.clock() - s < 3 do end return 1", "1", "busy")); // The helper reads the reply synchronously.
                await Task.Delay(300, ct);
                System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
                HttpResponseMessage held = await client.PostAsync("/v1.0/containers/" + name + "/snapshots", Json("{\"Name\":\"held\"}"), ct);
                string body = await held.Content.ReadAsStringAsync(ct);
                Check.Equal(HttpStatusCode.ServiceUnavailable, held.StatusCode, "refused while the script runs: " + body);
                Check.True(watch.ElapsedMilliseconds < 2000, "within the limit, not the 5 seconds a command waits: " + watch.ElapsedMilliseconds);
                Check.True(body.Contains("CaptureTimeout", StringComparison.Ordinal) && !body.Contains("attempt", StringComparison.Ordinal), "no attempts are claimed: " + body);
                Check.Equal(":1\r\n", await script, "the script ended");
            }
        }

        private static async Task RollbackAsync(CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Memory, ct);
            HttpClient client = server.Client;
            string name = await NewContainerAsync(client, ct);
            await PutAsync(client, name, "doc", "first", ct);
            await PutAsync(client, name, "same", "kept", ct);
            await CommandAsync(client, name, ct, "HSET", "h", "f", "1");
            await CommandAsync(client, name, ct, "SET", "ttl", "x", "EX", "1000");
            await SnapshotAsync(client, name, "base", ct);

            await PutAsync(client, name, "doc", "second", ct);
            await PutAsync(client, name, "extra", "x", ct);
            await CommandAsync(client, name, ct, "HSET", "h", "f", "2");
            await CommandAsync(client, name, ct, "DEL", "ttl");

            HttpResponseMessage rolled = await client.PostAsync("/v1.0/containers/" + name + "/snapshots/base/rollback", Json("{}"), ct);
            string body = await rolled.Content.ReadAsStringAsync(ct);
            Check.Equal(HttpStatusCode.OK, rolled.StatusCode, "rollback: " + body);
            JsonNode result = JsonNode.Parse(body)!;
            Check.Equal(3L, (long)result["KeysRestored"]!, "doc, h, and ttl restored");
            Check.Equal(1L, (long)result["KeysDeleted"]!, "extra deleted");
            Check.Equal(1L, (long)result["KeysUnchanged"]!, "an untouched key is left alone");
            Check.Equal(0L, (long)result["Failed"]!, "nothing failed");
            Check.NotNull(result["SafetySnapshotId"], "safety snapshot");

            Check.Equal("first", await client.GetStringAsync("/v1.0/containers/" + name + "/object?key=doc", ct), "string rolled back");
            Check.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/v1.0/containers/" + name + "/object?key=extra", ct)).StatusCode, "later key gone");
            Check.Equal("1", await CommandValueAsync(client, name, ct, "HGET", "h", "f"), "hash rolled back");
            long ttl = Int64.Parse(await CommandValueAsync(client, name, ct, "TTL", "ttl"), System.Globalization.CultureInfo.InvariantCulture);
            Check.True(ttl > 900 && ttl <= 1000, "the absolute expiry comes back: " + ttl);

            string target = "msn-" + Guid.NewGuid().ToString("N").Substring(0, 12);
            HttpResponseMessage restored = await client.PostAsync("/v1.0/containers/" + name + "/snapshots/base/restore", Json("{\"TargetContainer\":\"" + target + "\",\"All\":true}"), ct);
            JsonNode restore = JsonNode.Parse(await restored.Content.ReadAsStringAsync(ct))!;
            Check.Equal(4L, (long)restore["KeysRestored"]!, "every key into the new container");
            Check.Equal("kept", await client.GetStringAsync("/v1.0/containers/" + target + "/object?key=same", ct), "string restored");
            Check.Equal("1", await CommandValueAsync(client, target, ct, "HGET", "h", "f"), "hash restored");

            // Undo the rollback from its safety snapshot.
            string safety = (string)result["SafetySnapshotId"]!;
            await client.PostAsync("/v1.0/containers/" + name + "/snapshots/" + safety + "/rollback", Json("{\"PreserveCurrent\":false}"), ct);
            Check.Equal("second", await client.GetStringAsync("/v1.0/containers/" + name + "/object?key=doc", ct), "rollback undone");
            Check.Equal("x", await client.GetStringAsync("/v1.0/containers/" + name + "/object?key=extra", ct), "later key back");
        }

        private static async Task CloneAsync(CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Memory, ct);
            HttpClient client = server.Client;
            string name = await NewContainerAsync(client, ct);
            await PutAsync(client, name, "k", "v", ct);
            await CommandAsync(client, name, ct, "ZADD", "z", "1", "a", "2", "b");

            string live = "msn-" + Guid.NewGuid().ToString("N").Substring(0, 12);
            HttpResponseMessage started = await client.PostAsync("/v1.0/containers/" + name + "/clone", Json("{\"Name\":\"" + live + "\",\"Wait\":true}"), ct);
            Check.Equal(HttpStatusCode.Created, started.StatusCode, "clone of live data: " + await started.Content.ReadAsStringAsync(ct));
            JsonNode record = JsonNode.Parse(await client.GetStringAsync("/v1.0/containers/" + live + "/clone", ct))!;
            Check.Equal("Ready", (string)record["State"]!, "ready");
            Check.Equal(2L, (long)record["CopiedObjects"]!, "both keys copied");
            JsonNode snapshots = JsonNode.Parse(await client.GetStringAsync("/v1.0/containers/" + name + "/snapshots", ct))!;
            Check.Equal(0, snapshots["Objects"]!.AsArray().Count, "the implicit snapshot was deleted");

            await PutAsync(client, live, "k", "changed in clone", ct);
            await CommandAsync(client, name, ct, "ZADD", "z", "3", "c");
            Check.Equal("v", await client.GetStringAsync("/v1.0/containers/" + name + "/object?key=k", ct), "source unchanged by the clone");
            Check.Equal("2", await CommandValueAsync(client, live, ct, "ZCARD", "z"), "clone unchanged by the source");

            await SnapshotAsync(client, name, "base", ct);
            string fromSnap = "msn-" + Guid.NewGuid().ToString("N").Substring(0, 12);
            HttpResponseMessage waited = await client.PostAsync("/v1.0/containers/" + name + "/snapshots/base/clone", Json("{\"Name\":\"" + fromSnap + "\",\"Wait\":true}"), ct);
            Check.Equal(HttpStatusCode.Created, waited.StatusCode, "clone of a snapshot");
            Check.Equal("3", await CommandValueAsync(client, fromSnap, ct, "ZCARD", "z"), "copied as of the snapshot");

            Check.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/v1.0/containers/" + name + "?force=true", ct)).StatusCode, "source deleted");
            Check.Equal("v", await client.GetStringAsync("/v1.0/containers/" + fromSnap + "/object?key=k", ct), "the clone survives its source");
            Check.Equal(HttpStatusCode.OK, (await client.GetAsync("/v1.0/containers/" + name + "/snapshots/base/object?key=k", ct)).StatusCode, "the snapshot outlives its container");
        }

        private static async Task VersionedAsync(CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Memory, ct);
            HttpClient client = server.Client;
            string name = await NewContainerAsync(client, ct);
            Check.Equal(HttpStatusCode.OK, (await client.PutAsync("/v1.0/containers/" + name + "/versioning", Json("{\"State\":\"Enabled\"}"), ct)).StatusCode, "versioning");
            await PutAsync(client, name, "k", "v1", ct);
            await PutAsync(client, name, "k", "v2", ct);
            await PutAsync(client, name, "gone", "x", ct);
            await client.DeleteAsync("/v1.0/containers/" + name + "/object?key=gone", ct);

            HttpResponseMessage created = await client.PostAsync("/v1.0/containers/" + name + "/snapshots", Json("{\"Name\":\"hist\"}"), ct);
            JsonNode snap = JsonNode.Parse(await created.Content.ReadAsStringAsync(ct))!;
            Check.Equal(1L, (long)snap["ObjectCount"]!, "one current object");
            Check.Equal(3L, (long)snap["VersionCount"]!, "v1, the deleted x, and its marker");
            JsonNode all = JsonNode.Parse(await client.GetStringAsync("/v1.0/containers/" + name + "/snapshots/hist/objects?includeVersions=true", ct))!;
            JsonArray rows = all["Objects"]!.AsArray();
            Check.Equal(4, rows.Count, "every version listed: " + all.ToJsonString());
            Check.True(rows.Any(o => (string)o!["Key"]! == "gone" && (bool)o!["IsDeleteMarker"]!), "marker listed");
            string v1 = (string)rows.First(o => (string)o!["Key"]! == "k" && (string)o!["State"]! == "Noncurrent")!["VersionId"]!;
            Check.Equal("v1", await client.GetStringAsync("/v1.0/containers/" + name + "/snapshots/hist/object?key=k&versionId=" + v1, ct), "noncurrent version readable");

            string target = "msn-" + Guid.NewGuid().ToString("N").Substring(0, 12);
            HttpResponseMessage cloned = await client.PostAsync("/v1.0/containers/" + name + "/snapshots/hist/clone", Json("{\"Name\":\"" + target + "\",\"Wait\":true}"), ct);
            Check.Equal(HttpStatusCode.Created, cloned.StatusCode, "clone: " + await cloned.Content.ReadAsStringAsync(ct));
            Check.Equal("v2", await client.GetStringAsync("/v1.0/containers/" + target + "/object?key=k", ct), "current version");
            JsonNode container = JsonNode.Parse(await client.GetStringAsync("/v1.0/containers/" + target, ct))!;
            Check.Equal(2L, (long)container["NoncurrentVersionCount"]!, "history replayed: v1 and x");
            Check.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/v1.0/containers/" + target + "/object?key=gone", ct)).StatusCode, "the delete is replayed too");
        }

        private static async Task MemoryLimitAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Memory, false, true, false, false, s =>
            {
                s.Storage.Memory.MaxMemoryBytes = 24L * 1024 * 1024;
                s.Storage.Memory.EvictionPolicy = "allkeys-lru";
            }, ct))
            {
                HttpClient client = server.Client;
                MemoryStore store = MemoryRespServer.Store(server);
                string name = await NewContainerAsync(client, ct);
                byte[] mib = new byte[1024 * 1024];
                new Random(7).NextBytes(mib);
                for (int i = 0; i < 8; i++)
                {
                    HttpResponseMessage put = await client.PutAsync("/v1.0/containers/" + name + "/object?key=blob" + i, new ByteArrayContent(mib), ct);
                    Check.Equal(HttpStatusCode.Created, put.StatusCode, "write " + i + ": " + await put.Content.ReadAsStringAsync(ct));
                }
                long before = store.Accountant.UsedBytes;

                await SnapshotAsync(client, name, "one", ct);
                long withOne = store.Accountant.UsedBytes;
                Check.True(withOne - before >= 8L * 1024 * 1024, "the copies are charged: " + (withOne - before));

                HttpResponseMessage refused = await client.PostAsync("/v1.0/containers/" + name + "/snapshots", Json("{\"Name\":\"two\"}"), ct);
                Check.Equal((HttpStatusCode)507, refused.StatusCode, "507: " + await refused.Content.ReadAsStringAsync(ct));
                Check.True((await refused.Content.ReadAsStringAsync(ct)).Contains("MaxMemoryBytes", StringComparison.Ordinal), "the reason names the limit");
                for (int i = 0; i < 8; i++)
                {
                    Check.Equal(HttpStatusCode.OK, (await client.GetAsync("/v1.0/containers/" + name + "/object/metadata?key=blob" + i, ct)).StatusCode, "nothing evicted: blob" + i);
                }
                Check.Equal(withOne, store.Accountant.UsedBytes, "the failed capture holds nothing");
                JsonNode failed = JsonNode.Parse(await client.GetStringAsync("/v1.0/containers/" + name + "/snapshots/two", ct))!;
                Check.Equal("Failed", (string)failed["State"]!, "recorded as failed");

                Check.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/v1.0/containers/" + name + "/snapshots/one", ct)).StatusCode, "deleted");
                Check.Equal(before, store.Accountant.UsedBytes, "deleting the snapshot gives its bytes back");
            }
        }

        private static async Task FailedNameAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Memory, false, true, false, false, s =>
            {
                s.Storage.Memory.MaxMemoryBytes = 24L * 1024 * 1024;
                s.Storage.Memory.EvictionPolicy = "allkeys-lru";
            }, ct))
            {
                HttpClient client = server.Client;
                string name = await NewContainerAsync(client, ct);
                byte[] mib = new byte[1024 * 1024];
                new Random(8).NextBytes(mib);
                for (int i = 0; i < 8; i++)
                {
                    HttpResponseMessage put = await client.PutAsync("/v1.0/containers/" + name + "/object?key=blob" + i, new ByteArrayContent(mib), ct);
                    Check.Equal(HttpStatusCode.Created, put.StatusCode, "write " + i);
                }
                await SnapshotAsync(client, name, "one", ct);
                HttpResponseMessage refused = await client.PostAsync("/v1.0/containers/" + name + "/snapshots", Json("{\"Name\":\"two\"}"), ct);
                Check.Equal((HttpStatusCode)507, refused.StatusCode, "the second capture does not fit");

                using (HttpRequestMessage head = new HttpRequestMessage(HttpMethod.Head, "/v1.0/containers/" + name + "/snapshots/two/object?key=blob0"))
                {
                    HttpResponseMessage headed = await client.SendAsync(head, ct);
                    Check.Equal(HttpStatusCode.Conflict, headed.StatusCode, "HEAD of a failed snapshot: 409");
                    Check.Equal(0, (await headed.Content.ReadAsByteArrayAsync(ct)).Length, "with no body");
                }
                HttpResponseMessage read = await client.GetAsync("/v1.0/containers/" + name + "/snapshots/two/objects", ct);
                string reason = await read.Content.ReadAsStringAsync(ct);
                Check.Equal(HttpStatusCode.Conflict, read.StatusCode, "a failed snapshot cannot be read");
                Check.True(reason.Contains("delete it and take another", StringComparison.Ordinal), "the reason says what to do: " + reason);

                string failedId = (string)JsonNode.Parse(await client.GetStringAsync("/v1.0/containers/" + name + "/snapshots/two", ct))!["Id"]!;
                Check.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/v1.0/containers/" + name + "/snapshots/one", ct)).StatusCode, "room made");
                HttpResponseMessage retried = await client.PostAsync("/v1.0/containers/" + name + "/snapshots", Json("{\"Name\":\"two\"}"), ct);
                string retriedBody = await retried.Content.ReadAsStringAsync(ct);
                Check.Equal(HttpStatusCode.Created, retried.StatusCode, "a retry with the failed snapshot's name is taken: " + retriedBody);
                JsonNode taken = JsonNode.Parse(retriedBody)!;
                Check.Equal("Ready", (string)taken["State"]!, "ready");
                Check.True((string)taken["Id"]! != failedId, "a new snapshot");
                Check.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/v1.0/snapshots/" + failedId, ct)).StatusCode, "the failed one is gone");

                HttpResponseMessage dup = await client.PostAsync("/v1.0/containers/" + name + "/snapshots", Json("{\"Name\":\"two\"}"), ct);
                string dupBody = await dup.Content.ReadAsStringAsync(ct);
                Check.Equal(HttpStatusCode.Conflict, dup.StatusCode, "a ready snapshot keeps its name");
                Check.True(dupBody.Contains("delete it or choose another name", StringComparison.Ordinal), "the reason says what to do: " + dupBody);
            }
        }

        private static async Task CloneFailedAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Memory, false, true, false, false, s =>
            {
                s.Storage.Memory.MaxMemoryBytes = 24L * 1024 * 1024;
                s.Storage.Memory.EvictionPolicy = "noeviction";
            }, ct))
            {
                HttpClient client = server.Client;
                string name = await NewContainerAsync(client, ct);
                byte[] mib = new byte[1024 * 1024];
                new Random(9).NextBytes(mib);
                for (int i = 0; i < 8; i++)
                {
                    HttpResponseMessage put = await client.PutAsync("/v1.0/containers/" + name + "/object?key=blob" + i, new ByteArrayContent(mib), ct);
                    Check.Equal(HttpStatusCode.Created, put.StatusCode, "write " + i);
                }
                await SnapshotAsync(client, name, "base", ct);

                // The live data and the snapshot's copies take about 16 MiB of 24: the clone's 8 MiB do not all fit.
                string target = "clone-" + Guid.NewGuid().ToString("N").Substring(0, 12);
                HttpResponseMessage waited = await client.PostAsync("/v1.0/containers/" + name + "/snapshots/base/clone", Json("{\"Name\":\"" + target + "\",\"Wait\":true}"), ct);
                string body = await waited.Content.ReadAsStringAsync(ct);
                Check.Equal(HttpStatusCode.Conflict, waited.StatusCode, "a failed copy is not 201: " + body);
                JsonNode error = JsonNode.Parse(body)!;
                Check.Equal("CloneFailed", (string)error["Error"]!, "CloneFailed");
                string message = (string)error["Message"]!;
                Check.True(message.Contains(target, StringComparison.Ordinal) && message.Contains("delete it and clone again", StringComparison.Ordinal), "the message names the partial container and what to do: " + message);
                JsonNode? clone = error["Context"]?["Clone"];
                Check.NotNull(clone, "the clone record is in the context: " + body);
                Check.Equal("Failed", (string)clone!["State"]!, "the record is Failed");
                Check.True(((string)clone["Error"]!).Contains("blob", StringComparison.Ordinal), "the record's error names keys that failed: " + clone["Error"]);

                JsonNode read = JsonNode.Parse(await client.GetStringAsync("/v1.0/containers/" + target + "/clone", ct))!;
                Check.Equal("Failed", (string)read["State"]!, "GET .../clone says Failed too");
            }
        }

        private static async Task RespAsync(CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Memory, ct);
            string name = await NewContainerAsync(server.Client, ct);
            using (RawResp r = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct))
            {
                Check.Equal("+OK\r\n", await r.CommandAsync("PEPPERX.SELECT", name), "select container");
                await r.CommandAsync("SET", "s", "before");
                await r.CommandAsync("HSET", "h", "f1", "v1");
                await SnapshotAsync(server.Client, name, "resp", ct);
                await r.CommandAsync("SET", "s", "after");
                await r.CommandAsync("SET", "later", "x");

                Check.Equal("+OK\r\n", await r.CommandAsync("PEPPERX.SNAPSHOT.SELECT", name, "resp"), "enter");
                Check.Equal("$6\r\nbefore\r\n", await r.CommandAsync("GET", "s"), "GET");
                Check.Equal(":2\r\n", await r.CommandAsync("DBSIZE"), "DBSIZE");
                Check.Equal(":0\r\n", await r.CommandAsync("EXISTS", "later"), "later key absent");
                Check.True((await r.CommandAsync("SET", "s", "x")).StartsWith("-READONLY", StringComparison.Ordinal), "READONLY");
                Check.Equal("+OK\r\n", await r.CommandAsync("PEPPERX.SNAPSHOT.SELECT", "NONE"), "leave");
                Check.Equal("$5\r\nafter\r\n", await r.CommandAsync("GET", "s"), "live again");
            }
        }

        #endregion

        #region Helpers

        private static async Task MaintenanceAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Memory, false, false, false, false, s =>
            {
                s.Cluster.JanitorIntervalSeconds = 5;
            }, ct))
            {
                HttpClient client = server.Client;
                string name = await NewContainerAsync(client, ct);
                await PutAsync(client, name, "k", "v", ct);
                string expires = DateTime.UtcNow.AddSeconds(2).ToString("o", System.Globalization.CultureInfo.InvariantCulture);
                HttpResponseMessage created = await client.PostAsync("/v1.0/containers/" + name + "/snapshots", Json("{\"Name\":\"brief\",\"ExpiresUtc\":\"" + expires + "\"}"), ct);
                Check.Equal(HttpStatusCode.Created, created.StatusCode, "snapshot with an expiry: " + await created.Content.ReadAsStringAsync(ct));
                bool gone = await TestWait.UntilAsync(async () => (await client.GetAsync("/v1.0/containers/" + name + "/snapshots/brief", ct)).StatusCode == HttpStatusCode.NotFound, ct, TimeSpan.FromSeconds(30));
                Check.True(gone, "the expired snapshot was deleted by the janitor");
            }
        }

        private static StringContent Json(string body)
        {
            return new StringContent(body, Encoding.UTF8, "application/json");
        }

        private static async Task<string> NewContainerAsync(HttpClient client, CancellationToken ct)
        {
            string name = "msn-" + Guid.NewGuid().ToString("N").Substring(0, 12);
            HttpResponseMessage created = await client.PutAsync("/v1.0/containers", Json("{\"Name\":\"" + name + "\"}"), ct);
            Check.True(created.IsSuccessStatusCode, "container: " + await created.Content.ReadAsStringAsync(ct));
            return name;
        }

        private static async Task PutAsync(HttpClient client, string container, string key, string text, CancellationToken ct)
        {
            HttpResponseMessage put = await client.PutAsync("/v1.0/containers/" + container + "/object?key=" + key, new ByteArrayContent(Encoding.UTF8.GetBytes(text)), ct);
            Check.True(put.IsSuccessStatusCode, "write " + key + ": " + await put.Content.ReadAsStringAsync(ct));
        }

        private static async Task<string> SnapshotAsync(HttpClient client, string container, string snapshot, CancellationToken ct)
        {
            HttpResponseMessage created = await client.PostAsync("/v1.0/containers/" + container + "/snapshots", Json("{\"Name\":\"" + snapshot + "\"}"), ct);
            string body = await created.Content.ReadAsStringAsync(ct);
            Check.Equal(HttpStatusCode.Created, created.StatusCode, "snapshot " + snapshot + ": " + body);
            return (string)JsonNode.Parse(body)!["Id"]!;
        }

        private static async Task<JsonNode> CommandAsync(HttpClient client, string container, CancellationToken ct, string command, params string[] args)
        {
            string json = "{\"Command\":\"" + command + "\",\"Arguments\":[" + String.Join(",", args.Select(a => "\"" + a + "\"")) + "]}";
            HttpResponseMessage reply = await client.PostAsync("/v1.0/containers/" + container + "/command", Json(json), ct);
            string body = await reply.Content.ReadAsStringAsync(ct);
            Check.Equal(HttpStatusCode.OK, reply.StatusCode, command + ": " + body);
            return JsonNode.Parse(body)!;
        }

        private static async Task<string> CommandValueAsync(HttpClient client, string container, CancellationToken ct, string command, params string[] args)
        {
            JsonNode reply = await CommandAsync(client, container, ct, command, args);
            JsonNode value = reply["Reply"] ?? reply;
            return value is JsonValue v ? v.ToString() : value.ToJsonString();
        }

        #endregion
    }
}
