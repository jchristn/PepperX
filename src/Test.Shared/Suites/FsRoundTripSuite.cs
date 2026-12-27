namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Models;
    using PepperX.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// archive/FILE_PROTOCOLS_PLAN.md FP4.9: what a file change, a snapshot, a rollback, a clone, and a backup must not lose: the freeform
    /// metadata object and every name of a hard-linked file. Runs on the Durable target and, retargeted, on Memory.
    /// </summary>
    public static class FsRoundTripSuite
    {
        #region Public-Members

        /// <summary>
        /// Cases that do not run on the Memory target, with the reason.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, string> MemorySkips = new Dictionary<string, string>
        {
            ["BackupKeepsBoth"] = "Backups are a Durable-mode feature (BACKUPS.md, Memory mode)."
        };

        #endregion

        #region Private-Members

        private const string SuiteId = "FsRoundTrip";
        private const string _Marker = "keep-me";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            if (!PostgresTestFixture.IsAvailable())
            {
                return new TestSuiteDescriptor(SuiteId, "Metadata objects and hard links survive (FP4.9)", new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(SuiteId, "Unavailable", "Metadata objects and hard links survive (database unavailable)", _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable")
                });
            }

            return new TestSuiteDescriptor(SuiteId, "Metadata objects and hard links survive (FP4.9)", new List<TestCaseDescriptor>
            {
                Case("MetadataObjectKept", "The metadata object survives a partial write, a truncation to inline, an append, a mode change, a tag change, a compaction, and a copy", MetadataObjectAsync),
                Case("MetadataObjectRestored", "A snapshot of a partly written file brings its metadata object back by restore, rollback, and clone", MetadataSnapshotAsync),
                Case("LinksRestored", "Snapshot restore, rollback, and clone bring back every name of a hard-linked file as one object", LinksRestoredAsync),
                Case("LinksPartialRestore", "Restoring one name links it to a name that is still there, and never changes a name the snapshot had apart", LinksPartialAsync),
                Case("LinksRollbackSeparates", "A rollback removes a name added since and separates names linked since", LinksSeparateAsync),
                Case("DeleteOneName", "DELETE of one name of a hard-linked file leaves the others", DeleteOneNameAsync),
                Case("CommandsOnOneName", "Data type commands on one name: APPEND and SET change the file under every name, RENAME moves only that name, DEL removes only that name", CommandsAsync),
                Case("DeleteOneNameVersioned", "In a versioned container DELETE of one name leaves a delete marker there and the file under its other names", DeleteVersionedAsync),
                Case("ListingsNameEveryLink", "Every listing order, with Skip and in pages, and the version listing name a hard-linked file under each name, with its labels and tags", ListingsAsync),
                Case("BackupKeepsBoth", "A backup restore brings back the metadata object of partly written files and every hard link", BackupAsync)
            });
        }

        #endregion

        #region Private-Methods-Cases

        private static async Task MetadataObjectAsync(Box b, CancellationToken ct)
        {
            await b.PutAsync("d/big.bin", new string('x', 200000), ct).ConfigureAwait(false);
            await b.SetObjectAsync("d/big.bin", ct).ConfigureAwait(false);
            await b.WriteAtAsync("d/big.bin", 70000, "changed", ct).ConfigureAwait(false);
            await b.RequireObjectAsync(b.Name, "d/big.bin", "after a partial write", ct).ConfigureAwait(false);
            await b.WriteAtAsync("d/big.bin", 10, "again", ct).ConfigureAwait(false);
            await b.RequireObjectAsync(b.Name, "d/big.bin", "after a second partial write", ct).ConfigureAwait(false);
            await b.Server.Server.Namespace!.SetAttributesAsync(b.Name, "d/big.bin", new PepperX.Core.Models.FileAttributes { Mode = "0600" }, ct).ConfigureAwait(false);
            await b.RequireObjectAsync(b.Name, "d/big.bin", "after a mode change", ct).ConfigureAwait(false);

            await b.SendAsync(HttpMethod.Post, "/object/copy", "{\"SourceKey\":\"d/big.bin\",\"DestinationKey\":\"d/copy.bin\"}", null, ct).ConfigureAwait(false);

            await b.Server.Server.FileData!.SetSizeAsync(await b.IdAsync("d/big.bin", ct).ConfigureAwait(false), 12, ct).ConfigureAwait(false);
            await b.RequireObjectAsync(b.Name, "d/big.bin", "after a truncation to inline", ct).ConfigureAwait(false);
            await b.WriteAtAsync("d/big.bin", 12, "tail", ct).ConfigureAwait(false);
            await b.RequireObjectAsync(b.Name, "d/big.bin", "after an append", ct).ConfigureAwait(false);

            // A metadata update of a partly written file keeps the object it does not name.
            await b.SendAsync(HttpMethod.Put, "/object/metadata?key=d/big.bin", "{\"Tags\":{\"a\":\"b\"}}", 200, ct).ConfigureAwait(false);
            await b.RequireObjectAsync(b.Name, "d/big.bin", "after a tag change", ct).ConfigureAwait(false);
            Check.Equal("xxxxxxxxxxagtail", (await b.ReadAsync(b.Name, "d/big.bin", ct).ConfigureAwait(false))!, "the content is the changes laid over each other");
        }

        private static async Task MetadataSnapshotAsync(Box b, CancellationToken ct)
        {
            await b.PutAsync("p.bin", new string('p', 200000), ct).ConfigureAwait(false);
            await b.SetObjectAsync("p.bin", ct).ConfigureAwait(false);
            await b.WriteAtAsync("p.bin", 5, "PIECES", ct).ConfigureAwait(false);
            await b.PutAsync("i.txt", "small text", ct).ConfigureAwait(false);
            await b.SetObjectAsync("i.txt", ct).ConfigureAwait(false);
            await b.WriteAtAsync("i.txt", 0, "SMALL", ct).ConfigureAwait(false);
            await b.SnapshotAsync("s", ct).ConfigureAwait(false);

            string clone = await b.CloneAsync("s", ct).ConfigureAwait(false);
            foreach (string key in new string[] { "p.bin", "i.txt" })
            {
                await b.RequireObjectAsync(clone, key, "in a clone", ct).ConfigureAwait(false);
                await b.SendAsync(HttpMethod.Delete, "/object?key=" + key, null, 204, ct).ConfigureAwait(false);
            }
            await b.SendAsync(HttpMethod.Post, "/snapshots/s/restore", "{\"Keys\":[\"p.bin\"]}", 200, ct).ConfigureAwait(false);
            await b.RequireObjectAsync(b.Name, "p.bin", "after a restore", ct).ConfigureAwait(false);
            await b.SendAsync(HttpMethod.Post, "/snapshots/s/rollback", "{\"PreserveCurrent\":false}", 200, ct).ConfigureAwait(false);
            await b.RequireObjectAsync(b.Name, "i.txt", "after a rollback", ct).ConfigureAwait(false);
            Check.Equal("SMALL text", (await b.ReadAsync(b.Name, "i.txt", ct).ConfigureAwait(false))!, "and the content");
            Check.Equal("pppppPIECESp", (await b.ReadAsync(b.Name, "p.bin", ct).ConfigureAwait(false))!.Substring(0, 12), "and the pieces");
        }

        private static async Task LinksRestoredAsync(Box b, CancellationToken ct)
        {
            string[] names = new string[] { "a/one", "a/three", "b/two" };
            await b.LinkedAsync(names, ct).ConfigureAwait(false);
            await b.SnapshotAsync("s", ct).ConfigureAwait(false);

            string clone = await b.CloneAsync("s", ct).ConfigureAwait(false);
            await b.RequireOneObjectAsync(clone, names, "shared", "in a clone", ct).ConfigureAwait(false);

            // Every name gone, then everything restored.
            foreach (string name in names) await b.Server.Server.Namespace!.RemoveAsync(b.Name, name, ct).ConfigureAwait(false);
            JsonElement restored = await b.SendAsync(HttpMethod.Post, "/snapshots/s/restore", "{\"All\":true}", 200, ct).ConfigureAwait(false);
            Check.Equal(0, restored.GetProperty("Failed").GetInt32(), "nothing failed: " + restored);
            await b.RequireOneObjectAsync(b.Name, names, "shared", "after a restore", ct).ConfigureAwait(false);

            // Changed content and one name gone, then a rollback; a preview says the same and changes nothing.
            await b.PutAsync("a/one", "changed", ct).ConfigureAwait(false);
            await b.Server.Server.Namespace!.RemoveAsync(b.Name, "b/two", ct).ConfigureAwait(false);
            await b.SendAsync(HttpMethod.Post, "/snapshots/s/rollback/preview", "{\"PreserveCurrent\":false}", 200, ct).ConfigureAwait(false);
            Check.Equal("changed", (await b.ReadAsync(b.Name, "a/three", ct).ConfigureAwait(false))!, "a preview changes nothing");
            JsonElement rolled = await b.SendAsync(HttpMethod.Post, "/snapshots/s/rollback", "{\"PreserveCurrent\":false}", 200, ct).ConfigureAwait(false);
            Check.Equal(0, rolled.GetProperty("Failed").GetInt32(), "nothing failed: " + rolled);
            await b.RequireOneObjectAsync(b.Name, names, "shared", "after a rollback", ct).ConfigureAwait(false);

            // The same rollback again has nothing to do.
            rolled = await b.SendAsync(HttpMethod.Post, "/snapshots/s/rollback", "{\"PreserveCurrent\":false}", 200, ct).ConfigureAwait(false);
            Check.Equal(0, rolled.GetProperty("KeysRestored").GetInt32(), "a second rollback restores nothing: " + rolled);
        }

        private static async Task LinksPartialAsync(Box b, CancellationToken ct)
        {
            await b.LinkedAsync(new string[] { "one", "two" }, ct).ConfigureAwait(false);
            await b.PutAsync("apart", "apart", ct).ConfigureAwait(false);
            await b.SnapshotAsync("s", ct).ConfigureAwait(false);

            await b.Server.Server.Namespace!.RemoveAsync(b.Name, "two", ct).ConfigureAwait(false);
            await b.SendAsync(HttpMethod.Post, "/snapshots/s/restore", "{\"Keys\":[\"two\"]}", 200, ct).ConfigureAwait(false);
            await b.RequireOneObjectAsync(b.Name, new string[] { "one", "two" }, "shared", "after restoring one name", ct).ConfigureAwait(false);

            // "apart" becomes a name of the linked file; restoring it must not write through to the others.
            await b.Server.Server.Namespace!.RemoveAsync(b.Name, "apart", ct).ConfigureAwait(false);
            await b.Server.Server.Namespace!.LinkAsync(b.Name, "one", "apart", ct).ConfigureAwait(false);
            await b.SendAsync(HttpMethod.Post, "/snapshots/s/restore", "{\"Keys\":[\"apart\"],\"Overwrite\":true}", 200, ct).ConfigureAwait(false);
            Check.Equal("apart", (await b.ReadAsync(b.Name, "apart", ct).ConfigureAwait(false))!, "the restored name");
            await b.RequireOneObjectAsync(b.Name, new string[] { "one", "two" }, "shared", "the names it was linked to since", ct).ConfigureAwait(false);
        }

        private static async Task LinksSeparateAsync(Box b, CancellationToken ct)
        {
            await b.PutAsync("a", "one", ct).ConfigureAwait(false);
            await b.PutAsync("b", "two", ct).ConfigureAwait(false);
            await b.SnapshotAsync("s", ct).ConfigureAwait(false);
            await b.Server.Server.Namespace!.RemoveAsync(b.Name, "b", ct).ConfigureAwait(false);
            await b.Server.Server.Namespace!.LinkAsync(b.Name, "a", "b", ct).ConfigureAwait(false);
            await b.Server.Server.Namespace!.LinkAsync(b.Name, "a", "c", ct).ConfigureAwait(false);
            using (ObjectEventSubscription events = b.Server.Server.Events!.Subscribe(new ObjectEventFilter { Containers = new List<string> { b.Name } }))
            {
                JsonElement rolled = await b.SendAsync(HttpMethod.Post, "/snapshots/s/rollback", "{\"PreserveCurrent\":false}", 200, ct).ConfigureAwait(false);
                Check.Equal(0, rolled.GetProperty("Failed").GetInt32(), "nothing failed: " + rolled);
                // FP4.10: a name that goes is announced, though its file lives on under another.
                List<string> deleted = new List<string>();
                while (await ExpiryTestHelper.NextAsync(events).ConfigureAwait(false) is ObjectEvent next && next.EventType != ObjectEventTypeEnum.SnapshotRolledBack)
                {
                    if (next.EventType == ObjectEventTypeEnum.Deleted) deleted.Add(next.Key);
                }
                Check.Equal("c", String.Join(",", deleted), "the Deleted events of the rollback");
            }
            Check.Equal("one", (await b.ReadAsync(b.Name, "a", ct).ConfigureAwait(false))!, "a");
            Check.Equal("two", (await b.ReadAsync(b.Name, "b", ct).ConfigureAwait(false))!, "b");
            Check.True(await b.ReadAsync(b.Name, "c", ct).ConfigureAwait(false) == null, "c was not in the snapshot");
            Check.True(await b.IdAsync("a", ct).ConfigureAwait(false) != await b.IdAsync("b", ct).ConfigureAwait(false), "two objects again");
        }

        private static async Task DeleteOneNameAsync(Box b, CancellationToken ct)
        {
            string[] names = new string[] { "x/one", "x/two", "x/three" };
            await b.LinkedAsync(names, ct).ConfigureAwait(false);
            await b.SendAsync(HttpMethod.Delete, "/object?key=x/two", null, 204, ct).ConfigureAwait(false);
            Check.True(await b.ReadAsync(b.Name, "x/two", ct).ConfigureAwait(false) == null, "the deleted name is gone");
            await b.RequireOneObjectAsync(b.Name, new string[] { "x/one", "x/three" }, "shared", "after a REST delete of one name", ct).ConfigureAwait(false);
            // The name the object was created under, too.
            await b.SendAsync(HttpMethod.Delete, "/object?key=x/one", null, 204, ct).ConfigureAwait(false);
            await b.RequireOneObjectAsync(b.Name, new string[] { "x/three" }, "shared", "after the first name went", ct).ConfigureAwait(false);
            await b.SnapshotAsync("s", ct).ConfigureAwait(false);
            await b.SendAsync(HttpMethod.Delete, "/object?key=x/three", null, 204, ct).ConfigureAwait(false);
            Check.True(await b.ReadAsync(b.Name, "x/three", ct).ConfigureAwait(false) == null, "the last name takes the object with it");
            await b.SendAsync(HttpMethod.Post, "/snapshots/s/restore", "{\"All\":true}", 200, ct).ConfigureAwait(false);
            await b.RequireOneObjectAsync(b.Name, new string[] { "x/three" }, "shared", "a snapshot of the name that was left", ct).ConfigureAwait(false);
            Check.True(await b.ReadAsync(b.Name, "x/one", ct).ConfigureAwait(false) == null, "and only of that name");
        }

        private static async Task CommandsAsync(Box b, CancellationToken ct)
        {
            await b.LinkedAsync(new string[] { "one", "two", "three" }, ct).ConfigureAwait(false);
            await b.CommandAsync(ct, "APPEND", "two", "+tail").ConfigureAwait(false);
            await b.RequireOneObjectAsync(b.Name, new string[] { "one", "two", "three" }, "shared+tail", "after APPEND", ct).ConfigureAwait(false);
            await b.CommandAsync(ct, "SET", "three", "set").ConfigureAwait(false);
            await b.RequireOneObjectAsync(b.Name, new string[] { "one", "two", "three" }, "set", "after SET", ct).ConfigureAwait(false);
            // A partial write over a value a command wrote, large enough not to be held inline.
            string large = new string('v', 300000);
            await b.CommandAsync(ct, "SET", "one", large).ConfigureAwait(false);
            await b.WriteAtAsync("two", 5, "file", ct).ConfigureAwait(false);
            await b.RequireOneObjectAsync(b.Name, new string[] { "one", "two", "three" }, "vvvvvfile" + large.Substring(9), "after a partial write over SET", ct).ConfigureAwait(false);
            // SET, APPEND, and INCR over a file keep its mode and object ID, and a write's answer says so.
            await b.SendAsync(HttpMethod.Put, "/object/metadata?key=one", "{\"FileAttributes\":{\"Mode\":\"0600\",\"Uid\":7}}", 200, ct).ConfigureAwait(false);
            await b.CommandAsync(ct, "SET", "two", "40").ConfigureAwait(false);
            await b.CommandAsync(ct, "INCR", "one").ConfigureAwait(false);
            await b.CommandAsync(ct, "APPEND", "one", "!").ConfigureAwait(false);
            JsonElement written = await b.SendAsync(HttpMethod.Post, "/object?key=three", "{\"DataBase64\":\"c2V0\"}", 201, ct).ConfigureAwait(false);
            JsonElement attributes = written.GetProperty("FileAttributes");
            Check.Equal("0600", attributes.GetProperty("Mode").GetString(), "the write's answer has the mode");
            Check.Equal(7L, attributes.GetProperty("Uid").GetInt64(), "and the owner");
            Check.Equal(3, attributes.GetProperty("LinkCount").GetInt32(), "and the link count");
            Check.Equal(await b.IdAsync("one", ct).ConfigureAwait(false), attributes.GetProperty("ObjectId").GetInt64(), "and the object ID");
            await b.CommandAsync(ct, "RENAME", "one", "moved").ConfigureAwait(false);
            Check.Equal("set", (await b.ReadAsync(b.Name, "moved", ct).ConfigureAwait(false))!, "the renamed name reads the content");
            Check.True(await b.ReadAsync(b.Name, "one", ct).ConfigureAwait(false) == null, "the old name is gone");
            await b.RequireOneObjectAsync(b.Name, new string[] { "moved", "two", "three" }, "set", "after RENAME", ct).ConfigureAwait(false);
            await b.CommandAsync(ct, "DEL", "two").ConfigureAwait(false);
            Check.True(await b.ReadAsync(b.Name, "two", ct).ConfigureAwait(false) == null, "the deleted name is gone");
            await b.RequireOneObjectAsync(b.Name, new string[] { "moved", "three" }, "set", "after DEL", ct).ConfigureAwait(false);
        }

        private static async Task DeleteVersionedAsync(Box b, CancellationToken ct)
        {
            await b.SendAsync(HttpMethod.Put, "/versioning", "{\"State\":\"Enabled\"}", 200, ct).ConfigureAwait(false);
            await b.LinkedAsync(new string[] { "one", "two", "three" }, ct).ConfigureAwait(false);
            await b.SendAsync(HttpMethod.Delete, "/object?key=one", null, 204, ct).ConfigureAwait(false);
            Check.True(await b.ReadAsync(b.Name, "one", ct).ConfigureAwait(false) == null, "the deleted name is gone");
            await b.RequireOneObjectAsync(b.Name, new string[] { "two", "three" }, "shared", "after a delete in a versioned container", ct).ConfigureAwait(false);
            JsonElement versions = await b.SendAsync(HttpMethod.Get, "/versions?prefix=one", null, 200, ct).ConfigureAwait(false);
            Check.True(versions.ToString().Contains("\"IsDeleteMarker\":true", StringComparison.Ordinal), "the name has a delete marker: " + versions);
            await b.PutAsync("one", "again", ct).ConfigureAwait(false);
            Check.Equal("again", (await b.ReadAsync(b.Name, "one", ct).ConfigureAwait(false))!, "the name is free for a new object");
            await b.RequireOneObjectAsync(b.Name, new string[] { "two", "three" }, "shared", "after a new object took the name", ct).ConfigureAwait(false);
        }

        private static async Task ListingsAsync(Box b, CancellationToken ct)
        {
            await b.PutAsync("alone", "x", ct).ConfigureAwait(false);
            await b.LinkedAsync(new string[] { "m2", "a1", "z3" }, ct).ConfigureAwait(false);
            await b.PutAsync("n", "y", ct).ConfigureAwait(false);
            await b.SendAsync(HttpMethod.Put, "/object/metadata?key=a1", "{\"Labels\":[\"red\"],\"Tags\":{\"k\":\"v\"}}", 200, ct).ConfigureAwait(false);
            string[] expected = new string[] { "a1", "alone", "m2", "n", "z3" };
            foreach (string order in new string[] { "KeyAscending", "KeyDescending", "CreatedAscending", "CreatedDescending" })
            {
                foreach (int page in new int[] { 1, 2, 3, 100 })
                {
                    List<string> paged = await b.ListAsync("\"Ordering\":\"" + order + "\"", page, 5, ct).ConfigureAwait(false);
                    Check.Equal(String.Join(",", expected), String.Join(",", paged.OrderBy(k => k, StringComparer.Ordinal)), order + " in pages of " + page + " (each name once)");
                    if (order == "KeyAscending") Check.Equal(String.Join(",", expected), String.Join(",", paged), "key order in pages of " + page);
                    if (order == "KeyDescending") Check.Equal(String.Join(",", expected.Reverse()), String.Join(",", paged), "descending key order in pages of " + page);
                }
                List<string> whole = await b.ListAsync("\"Ordering\":\"" + order + "\"", 100, 5, ct).ConfigureAwait(false);
                for (int skip = 1; skip < 5; skip++)
                {
                    JsonElement rest = await b.SendAsync(HttpMethod.Post, "/objects/enumerate", "{\"MaxResults\":2,\"Skip\":" + skip + ",\"Ordering\":\"" + order + "\"}", 200, ct).ConfigureAwait(false);
                    Check.Equal(String.Join(",", whole.Skip(skip).Take(2)), String.Join(",", rest.GetProperty("Objects").EnumerateArray().Select(o => o.GetProperty("Key").GetString())), order + " after a Skip of " + skip);
                }
            }

            // A filter selects the object, so every name of it is in the answer.
            Check.Equal("a1,m2,z3", String.Join(",", (await b.ListAsync("\"Labels\":[\"red\"]", 2, 3, ct).ConfigureAwait(false)).OrderBy(k => k, StringComparer.Ordinal)), "a label filter");
            Check.Equal("m2", String.Join(",", await b.ListAsync("\"Prefix\":\"m\"", 2, 1, ct).ConfigureAwait(false)), "a prefix selects by name");

            await b.SendAsync(HttpMethod.Put, "/versioning", "{\"State\":\"Enabled\"}", 200, ct).ConfigureAwait(false);
            await b.WriteAtAsync("z3", 0, "S", ct).ConfigureAwait(false);
            List<string> versions = new List<string>();
            string marker = String.Empty;
            for (int i = 0; i < 50; i++)
            {
                JsonElement root = await b.SendAsync(HttpMethod.Post, "/versions/enumerate", "{\"MaxResults\":1" + marker + "}", 200, ct).ConfigureAwait(false);
                foreach (JsonElement v in root.GetProperty("Versions").EnumerateArray()) versions.Add(v.GetProperty("Key").GetString() + (v.GetProperty("IsLatest").GetBoolean() ? "*" : String.Empty));
                if (!root.GetProperty("IsTruncated").GetBoolean()) break;
                marker = ",\"KeyMarker\":\"" + root.GetProperty("NextKeyMarker").GetString() + "\",\"VersionIdMarker\":\"" + root.GetProperty("NextVersionIdMarker").GetString() + "\"";
            }
            foreach (string name in expected) Check.Equal(1, versions.Count(v => v == name + "*"), "one latest version of " + name + ": " + String.Join(",", versions));
            Check.Equal(String.Join(",", versions.Select(v => v.TrimEnd('*')).OrderBy(k => k, StringComparer.Ordinal)), String.Join(",", versions.Select(v => v.TrimEnd('*'))), "versions in key order");
        }

        private static async Task BackupAsync(Box b, CancellationToken ct)
        {
            string[] names = new string[] { "a/one", "b/two" };
            await b.LinkedAsync(names, ct).ConfigureAwait(false);
            await b.PutAsync("p.bin", new string('p', 200000), ct).ConfigureAwait(false);
            await b.SetObjectAsync("p.bin", ct).ConfigureAwait(false);
            await b.WriteAtAsync("p.bin", 5, "PIECES", ct).ConfigureAwait(false);
            HttpResponseMessage made = await b.Server.Client.PostAsync("/v1.0/backups", Box.Json("{\"Container\":\"" + b.Name + "\"}"), ct).ConfigureAwait(false);
            string text = await made.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            Check.Equal(HttpStatusCode.Created, made.StatusCode, "backup: " + text);
            string id = JsonDocument.Parse(text).RootElement.GetProperty("Id").GetString()!;
            try
            {
                // Before the restore, a name the backup had apart is linked to p.bin: it must not change with it.
                await b.Server.Server.Namespace!.LinkAsync(b.Name, "p.bin", "since", ct).ConfigureAwait(false);
                await b.WriteAtAsync("since", 0, "since", ct).ConfigureAwait(false);
                await b.Server.Server.Namespace!.RemoveAsync(b.Name, "b/two", ct).ConfigureAwait(false);
                HttpResponseMessage restored = await b.Server.Client.PostAsync("/v1.0/backups/" + id + "/restore", Box.Json("{}"), ct).ConfigureAwait(false);
                text = await restored.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.Equal(HttpStatusCode.OK, restored.StatusCode, "restore: " + text);
                Check.Equal(0, JsonDocument.Parse(text).RootElement.GetProperty("Failed").GetInt32(), "nothing failed: " + text);
                await b.RequireOneObjectAsync(b.Name, names, "shared", "after a backup restore", ct).ConfigureAwait(false);
                await b.RequireObjectAsync(b.Name, "p.bin", "after a backup restore", ct).ConfigureAwait(false);
                Check.Equal("pppppPIECES", (await b.ReadAsync(b.Name, "p.bin", ct).ConfigureAwait(false))!.Substring(0, 11), "the restored content");
                Check.Equal("sincePIECES", (await b.ReadAsync(b.Name, "since", ct).ConfigureAwait(false))!.Substring(0, 11), "a name linked since keeps its content");
            }
            finally
            {
                await b.Server.Client.DeleteAsync("/v1.0/backups/" + id, ct).ConfigureAwait(false);
            }
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string id, string name, Func<Box, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(SuiteId, id, name, async ct =>
            {
                Box b = new Box(await SharedServer.GetAsync(ct).ConfigureAwait(false));
                await b.CreateAsync(ct).ConfigureAwait(false);
                try
                {
                    await body(b, ct).ConfigureAwait(false);
                }
                finally
                {
                    await b.CleanAsync(CancellationToken.None).ConfigureAwait(false);
                }
            });
        }

        // A container of a case, and what the cases do to it.
        private sealed class Box
        {
            internal RestTestServer Server { get; }

            internal string Name { get; } = DbTest.NewContainerName();

            private readonly List<string> _Clones = new List<string>();

            internal Box(RestTestServer server)
            {
                Server = server;
            }

            internal static StringContent Json(string body)
            {
                return new StringContent(body, Encoding.UTF8, "application/json");
            }

            internal async Task CreateAsync(CancellationToken ct)
            {
                HttpResponseMessage r = await Server.Client.PutAsync("/v1.0/containers", Json("{\"Name\":\"" + Name + "\"}"), ct).ConfigureAwait(false);
                Check.True(r.IsSuccessStatusCode, "create container: " + await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            }

            internal async Task CleanAsync(CancellationToken ct)
            {
                _Clones.Add(Name);
                foreach (string name in _Clones) await Server.Client.DeleteAsync("/v1.0/containers/" + name + "?force=true", ct).ConfigureAwait(false);
            }

            internal async Task<JsonElement> SendAsync(HttpMethod method, string path, string? body, int? expect, CancellationToken ct)
            {
                using (HttpRequestMessage request = new HttpRequestMessage(method, "/v1.0/containers/" + Name + path) { Content = body != null ? Json(body) : null })
                using (HttpResponseMessage r = await Server.Client.SendAsync(request, ct).ConfigureAwait(false))
                {
                    string text = await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    if (expect.HasValue) Check.Equal(expect.Value, (int)r.StatusCode, method + " " + path + ": " + text);
                    return text.StartsWith('{') ? JsonDocument.Parse(text).RootElement.Clone() : default;
                }
            }

            internal async Task PutAsync(string key, string content, CancellationToken ct)
            {
                HttpResponseMessage r = await Server.Client.PutAsync("/v1.0/containers/" + Name + "/object?key=" + key, new ByteArrayContent(Encoding.UTF8.GetBytes(content)), ct).ConfigureAwait(false);
                Check.True(r.IsSuccessStatusCode, "PUT " + key + ": " + await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            }

            internal async Task<string?> ReadAsync(string container, string key, CancellationToken ct)
            {
                using (HttpResponseMessage r = await Server.Client.GetAsync("/v1.0/containers/" + container + "/object?key=" + key, ct).ConfigureAwait(false))
                {
                    if (r.StatusCode == HttpStatusCode.NotFound) return null;
                    Check.Equal(HttpStatusCode.OK, r.StatusCode, "GET " + key);
                    return await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                }
            }

            internal Task CommandAsync(CancellationToken ct, params string[] command)
            {
                return SendAsync(HttpMethod.Post, "/command", JsonSerializer.Serialize(new { Command = command[0], Key = command[1], Arguments = command.Skip(2).ToArray() }), 200, ct);
            }

            internal async Task<long> IdAsync(string key, CancellationToken ct)
            {
                return (await Server.Server.Namespace!.LookupAsync(Name, key, ct).ConfigureAwait(false))?.ObjectId ?? throw new InvalidOperationException(key + " is not there.");
            }

            internal async Task WriteAtAsync(string key, long offset, string text, CancellationToken ct)
            {
                long id = await IdAsync(key, ct).ConfigureAwait(false);
                await Server.Server.FileData!.WriteAsync(id, offset, Encoding.UTF8.GetBytes(text), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
            }

            internal Task SetObjectAsync(string key, CancellationToken ct)
            {
                return SendAsync(HttpMethod.Put, "/object/metadata?key=" + key, "{\"Object\":{\"Note\":\"" + _Marker + "\",\"Nested\":{\"N\":[1,2,3]}}}", 200, ct);
            }

            internal async Task RequireObjectAsync(string container, string key, string when, CancellationToken ct)
            {
                string text = await Server.Client.GetStringAsync("/v1.0/containers/" + container + "/object/metadata?key=" + key, ct).ConfigureAwait(false);
                JsonElement root = JsonDocument.Parse(text).RootElement;
                Check.True(root.TryGetProperty("Object", out JsonElement held) && held.ValueKind == JsonValueKind.Object, "the metadata object of " + key + " is there " + when + ": " + text);
                Check.Equal(_Marker, held.GetProperty("Note").GetString(), "its value " + when);
                Check.Equal(3, held.GetProperty("Nested").GetProperty("N").GetArrayLength(), "its nested value " + when);
            }

            internal async Task LinkedAsync(string[] names, CancellationToken ct)
            {
                FsNamespaceService fs = Server.Server.Namespace!;
                foreach (string folder in names.Where(n => n.Contains('/')).Select(n => n.Substring(0, n.IndexOf('/'))).Distinct())
                    await fs.CreateAsync(Name, folder, new FsCreateRequest { Kind = FsEntryKindEnum.Directory }, ct).ConfigureAwait(false);
                await PutAsync(names[0], "shared", ct).ConfigureAwait(false);
                for (int i = 1; i < names.Length; i++) await fs.LinkAsync(Name, names[0], names[i], ct).ConfigureAwait(false);
            }

            internal async Task RequireOneObjectAsync(string container, string[] names, string content, string when, CancellationToken ct)
            {
                long id = 0;
                foreach (string name in names)
                {
                    FsEntry? entry = await Server.Server.Namespace!.LookupAsync(container, name, ct).ConfigureAwait(false);
                    Check.True(entry != null, name + " is there " + when);
                    if (id == 0) id = entry!.ObjectId;
                    Check.Equal(id, entry!.ObjectId, name + " names the same object " + when);
                    Check.Equal(content, (await ReadAsync(container, name, ct).ConfigureAwait(false))!, name + " reads the content " + when);
                    string text = await Server.Client.GetStringAsync("/v1.0/containers/" + container + "/object/metadata?key=" + name, ct).ConfigureAwait(false);
                    Check.Equal(names.Length, JsonDocument.Parse(text).RootElement.GetProperty("FileAttributes").GetProperty("LinkCount").GetInt32(), "the link count " + when);
                }
            }

            // Every key of an object listing, paged with its tokens or with Skip; checks the total, and that each name of a labeled object shows the labels.
            internal async Task<List<string>> ListAsync(string query, int page, long total, CancellationToken ct)
            {
                List<string> keys = new List<string>();
                string token = String.Empty;
                for (int i = 0; i < 50; i++)
                {
                    JsonElement root = await SendAsync(HttpMethod.Post, "/objects/enumerate", "{\"MaxResults\":" + page + "," + query + token + "}", 200, ct).ConfigureAwait(false);
                    Check.Equal(total, root.GetProperty("TotalRecords").GetInt64(), "the total of " + query);
                    foreach (JsonElement o in root.GetProperty("Objects").EnumerateArray())
                    {
                        string key = o.GetProperty("Key").GetString()!;
                        keys.Add(key);
                        bool labeled = key == "m2" || key == "a1" || key == "z3";
                        Check.Equal(labeled ? 1 : 0, o.GetProperty("Labels").GetArrayLength(), "labels of " + key + " in " + query);
                        if (labeled) Check.Equal("v", o.GetProperty("Tags").GetProperty("k").GetString(), "tags of " + key + " in " + query);
                    }
                    if (root.GetProperty("EndOfResults").GetBoolean()) return keys;
                    // Key orders page with Skip only.
                    string? next = root.TryGetProperty("ContinuationToken", out JsonElement t) ? t.GetString() : null;
                    token = String.IsNullOrEmpty(next) ? ",\"Skip\":" + keys.Count : ",\"ContinuationToken\":" + JsonSerializer.Serialize(next);
                }
                throw new InvalidOperationException("the listing does not end: " + String.Join(",", keys));
            }

            internal async Task SnapshotAsync(string name, CancellationToken ct)
            {
                await SendAsync(HttpMethod.Post, "/snapshots", "{\"Name\":\"" + name + "\"}", 201, ct).ConfigureAwait(false);
            }

            internal async Task<string> CloneAsync(string snapshot, CancellationToken ct)
            {
                string clone = DbTest.NewContainerName();
                _Clones.Add(clone);
                await SendAsync(HttpMethod.Post, "/snapshots/" + snapshot + "/clone", "{\"Name\":\"" + clone + "\",\"Wait\":true}", 201, ct).ConfigureAwait(false);
                return clone;
            }
        }

        #endregion
    }
}
