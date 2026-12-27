namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Protocol;
    using OpenCIFS.Server;
    using PepperX.Core;
    using PepperX.Core.FileState;
    using PepperX.Core.Settings;
    using Touchstone.Core;

    /// <summary>
    /// T-FSRULE-01 to T-FSRULE-16 (archive/FILE_PROTOCOLS_PLAN.md FP6.7): listings in name byte order with counts, folder times,
    /// lookups in any case, sparse files past 2 GiB, limits on links, share modes, the write-back limit, listed grants, and
    /// FIFO, device, and socket kinds. Runs in Durable and Memory mode.
    /// </summary>
    public static class FsApiRulesSuite
    {
        #region Public-Members

        /// <summary>
        /// Suite identifier.
        /// </summary>
        public const string SuiteId = "FsApiRules";

        /// <summary>
        /// Cases skipped in Memory mode, with the reason.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, string> MemorySkips = new Dictionary<string, string>(StringComparer.Ordinal);

        #endregion

        #region Private-Members

        private const long _ThreeGiB = 3L * 1024 * 1024 * 1024;
        private const int _MiB = 1024 * 1024;
        private const string _SmbInstance = "fsrule-smb";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite (Durable; retarget for Memory).
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Case("T-FSRULE-01", "A folder lists in name byte order, whatever the page size, with real counts", ByteOrderAsync),
                Case("T-FSRULE-02", "Every ordering but KeyAscending is refused, by GET and by POST", OrderingAsync),
                Case("T-FSRULE-03", "EntryCount on folders, and in the Context of NotEmpty", EntryCountAsync),
                Case("T-FSRULE-04", "A create, a link, a rename, and a remove move the times of the folder: explicit, implicit, and root", FolderTimesAsync),
                Case("T-FSRULE-05", "A case-insensitive container finds names in any case and keeps their spelling", IgnoreCaseAsync),
                Case("T-FSRULE-06", "A file with a hole past 2 GiB: write, read, link, and truncate", SparseAsync),
                Case("T-FSRULE-07", "A link target is at most 4096 bytes; a loop ends", SymlinkLimitsAsync),
                Case("T-FSRULE-08", "Files.MaxLinkCount refuses one name more with TooManyLinks", TooManyLinksAsync),
                Case("T-FSRULE-09", "Share modes of the state routes refuse reads, writes, removes, and renames by others", ShareModesAsync),
                Case("T-FSRULE-10", "Share modes of an SMB open refuse REST callers", SmbShareModesAsync),
                Case("T-FSRULE-11", "Grants are listed by container and client until returned", GrantsAsync),
                Case("T-FSRULE-12", "FIFOs, devices, and sockets: create, list, change, link, rename, remove", SpecialKindsAsync),
                Case("T-FSRULE-13", "A snapshot restore brings back a device with its numbers", SpecialSnapshotAsync),
                new TestCaseDescriptor(SuiteId, "T-FSRULE-14", "T-FSRULE-14 A write-back buffer that cannot drain answers 503 WriteBufferFull with Retry-After, and drains later", WriteBufferFullAsync),
                Case("T-FSRULE-16", "A file whose last name is removed while a client has it open answers by its object ID until the open is closed", UnlinkedAsync),
                Case("T-FSRULE-15", "A change of names moves a folder's times once, whether the filesystem API or an object write made it", MovesOnceAsync),
                Case("T-FSRULE-17", "A file's size includes the writes this controller buffers, in every answer, also while they are being committed", SizeDuringCommitAsync)
            };
            return new TestSuiteDescriptor(SuiteId, "Node filesystem API rules (FP6.7)", cases);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string id, string name, Func<FsApiClient, RestTestServer, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(SuiteId, id, id + " " + name, async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                FsApiClient fs = await FsApiClient.CreateAsync(server.Client, null, ct).ConfigureAwait(false);
                await body(fs, server, ct).ConfigureAwait(false);
            });
        }

        private static async Task ByteOrderAsync(FsApiClient fs, RestTestServer server, CancellationToken ct)
        {
            long folder = await fs.NewFolderAsync("mix", ct).ConfigureAwait(false);
            // 'docs' is a folder: its keys sort after 'docs-1' and 'docs.txt', its name before them.
            string[] files = { "zeta", "docs.txt", "docs/inner.txt", "docs/sub/x", "docs-1", "docs!", "Docs", "docs0", "a", "a b", "\u00e9t\u00e9", "\U0001F600", "\uFFFD" };
            foreach (string f in files) (await fs.CreateAsync("root", JsonSerializer.Serialize(new { Path = "mix/" + f, Kind = "File", CreateParents = true }), ct).ConfigureAwait(false)).Expect(201, "create " + f);
            List<string> expected = files.Select(f => f.Split('/')[0]).Distinct(StringComparer.Ordinal).ToList();
            expected.Sort((a, b) => Encoding.UTF8.GetBytes(a).AsSpan().SequenceCompareTo(Encoding.UTF8.GetBytes(b)));

            for (int size = 1; size <= expected.Count + 1; size++)
            {
                List<string> seen = new List<string>();
                string? token = null;
                do
                {
                    FsApiReply page = (await fs.GetAsync("/objects/" + folder + "/entries?maxResults=" + size + (token != null ? "&continuationToken=" + Uri.EscapeDataString(token) : String.Empty), ct).ConfigureAwait(false)).Expect(200, "page of " + size);
                    foreach (string name in Names(page)) seen.Add(name);
                    Check.Equal((long)expected.Count, page.Long("TotalRecords"), "total with pages of " + size);
                    Check.Equal((long)(expected.Count - seen.Count), page.Long("RecordsRemaining"), "remaining after " + seen.Count);
                    token = page.Str("ContinuationToken");
                }
                while (token != null);
                Check.Equal(String.Join("|", expected), String.Join("|", seen), "byte order with pages of " + size);
            }

            FsApiReply prefixed = (await fs.GetAsync("/objects/" + folder + "/entries?prefix=docs&maxResults=2&skip=1", ct).ConfigureAwait(false)).Expect(200, "prefix with skip");
            Check.Equal("docs!|docs-1", String.Join("|", Names(prefixed)), "second and third name with the prefix");
            Check.Equal(5L, prefixed.Long("TotalRecords"), "names with the prefix");
            Check.Equal(2L, prefixed.Long("RecordsRemaining"), "after the page");
            Check.Equal("Directory", (await fs.GetAsync("/objects/" + folder + "/entries?prefix=docs&maxResults=1", ct).ConfigureAwait(false)).Json.GetProperty("Objects")[0].GetProperty("Kind").GetString(), "the folder is first");

            // Names made and removed between pages move nothing.
            FsApiReply first = (await fs.GetAsync("/objects/" + folder + "/entries?maxResults=3", ct).ConfigureAwait(false)).Expect(200, "first three");
            string after = first.Str("ContinuationToken")!;
            (await fs.SendAsync(HttpMethod.Delete, "/objects/" + folder + "/entries?name=" + Uri.EscapeDataString(Names(first)[2]), null, ct).ConfigureAwait(false)).Expect(204, "remove the token's name");
            await fs.NewFileAsync("mix/0early", ct).ConfigureAwait(false);
            FsApiReply next = (await fs.GetAsync("/objects/" + folder + "/entries?continuationToken=" + Uri.EscapeDataString(after), ct).ConfigureAwait(false)).Expect(200, "the rest");
            Check.Equal(String.Join("|", expected.Skip(3)), String.Join("|", Names(next)), "the rest is unchanged");
        }

        private static async Task OrderingAsync(FsApiClient fs, RestTestServer server, CancellationToken ct)
        {
            await fs.NewFileAsync("one", ct).ConfigureAwait(false);
            (await fs.GetAsync("/objects/root/entries?ordering=KeyAscending", ct).ConfigureAwait(false)).Expect(200, "GET KeyAscending");
            (await fs.PostAsync("/objects/root/entries/enumerate", "{\"Ordering\":\"KeyAscending\"}", ct).ConfigureAwait(false)).Expect(200, "POST KeyAscending");
            foreach (string other in new string[] { "KeyDescending", "CreatedAscending", "CreatedDescending" })
            {
                (await fs.GetAsync("/objects/root/entries?ordering=" + other, ct).ConfigureAwait(false)).ExpectError(400, "BadRequest", "GET " + other);
                (await fs.PostAsync("/objects/root/entries/enumerate", "{\"Ordering\":\"" + other + "\"}", ct).ConfigureAwait(false)).ExpectError(400, "BadRequest", "POST " + other);
            }
        }

        private static async Task EntryCountAsync(FsApiClient fs, RestTestServer server, CancellationToken ct)
        {
            await PutAsync(fs, "deep/a/one", "1", ct).ConfigureAwait(false);
            await PutAsync(fs, "deep/a/two/x", "2", ct).ConfigureAwait(false);
            await PutAsync(fs, "deep/b", "3", ct).ConfigureAwait(false);
            long empty = await fs.NewFolderAsync("empty", ct).ConfigureAwait(false);
            Check.Equal(2L, (await fs.GetAsync("/resolve?path=deep", ct).ConfigureAwait(false)).Json.GetProperty("Object").GetProperty("EntryCount").GetInt64(), "direct names only");
            Check.Equal(2L, (await fs.GetAsync("/objects/root", ct).ConfigureAwait(false)).Long("EntryCount"), "the root counts its names");
            Check.Equal(0L, (await fs.GetAsync("/objects/" + empty, ct).ConfigureAwait(false)).Long("EntryCount"), "an empty folder");
            long deep = await IdAsync(fs, "deep", ct).ConfigureAwait(false);
            JsonElement listed = (await fs.GetAsync("/objects/" + deep + "/entries?includeAttributes=true", ct).ConfigureAwait(false)).Json.GetProperty("Objects");
            Check.Equal(2L, listed[0].GetProperty("Attributes").GetProperty("EntryCount").GetInt64(), "a listed folder");
            Check.False(listed[1].GetProperty("Attributes").TryGetProperty("EntryCount", out JsonElement _), "a listed file has none");

            FsApiReply refused = (await fs.SendAsync(HttpMethod.Delete, "/objects/root/entries?name=deep", null, ct).ConfigureAwait(false)).ExpectError(409, "NotEmpty", "remove a full folder");
            Check.Equal(2L, refused.Json.GetProperty("Context").GetProperty("EntryCount").GetInt64(), "the count in Context");
            FsApiReply replaced = (await fs.PostAsync("/rename", "{\"SourcePath\":\"empty\",\"TargetPath\":\"deep\",\"Replace\":true}", ct).ConfigureAwait(false)).ExpectError(409, "NotEmpty", "replace a full folder");
            Check.Equal(2L, replaced.Json.GetProperty("Context").GetProperty("EntryCount").GetInt64(), "the count when replacing");
        }

        private static async Task FolderTimesAsync(FsApiClient fs, RestTestServer server, CancellationToken ct)
        {
            await fs.NewFolderAsync("explicit", ct).ConfigureAwait(false);
            await PutAsync(fs, "implicit/first", "1", ct).ConfigureAwait(false);
            foreach (string folder in new string[] { "explicit", "implicit", String.Empty })
            {
                string shown = folder.Length == 0 ? "root" : folder;
                string under = folder.Length == 0 ? String.Empty : folder + "/";
                JsonElement before = await AttributesAsync(fs, folder, ct).ConfigureAwait(false);
                long id = await fs.NewFileAsync(under + "made", ct).ConfigureAwait(false);
                before = await MovedAsync(fs, folder, before, shown + ": create", ct).ConfigureAwait(false);
                (await fs.PostAsync("/link", "{\"ObjectId\":" + id + ",\"TargetPath\":\"" + under + "linked\"}", ct).ConfigureAwait(false)).Expect(201, "link");
                before = await MovedAsync(fs, folder, before, shown + ": link", ct).ConfigureAwait(false);
                (await fs.PostAsync("/rename", "{\"SourcePath\":\"" + under + "linked\",\"TargetPath\":\"" + under + "renamed\"}", ct).ConfigureAwait(false)).Expect(200, "rename");
                before = await MovedAsync(fs, folder, before, shown + ": rename", ct).ConfigureAwait(false);
                (await fs.SendAsync(HttpMethod.Delete, "/objects/" + (folder.Length == 0 ? "root" : (await IdAsync(fs, folder, ct).ConfigureAwait(false)).ToString()) + "/entries?name=renamed", null, ct).ConfigureAwait(false)).Expect(204, "remove");
                await MovedAsync(fs, folder, before, shown + ": remove", ct).ConfigureAwait(false);
            }
        }

        private static async Task<JsonElement> MovedAsync(FsApiClient fs, string folder, JsonElement before, string what, CancellationToken ct)
        {
            JsonElement after = await AttributesAsync(fs, folder, ct).ConfigureAwait(false);
            Check.True(after.GetProperty("ModifiedUtc").GetDateTime() > before.GetProperty("ModifiedUtc").GetDateTime(), what + " moves ModifiedUtc");
            Check.True(after.GetProperty("ChangedUtc").GetDateTime() > before.GetProperty("ChangedUtc").GetDateTime(), what + " moves ChangedUtc");
            Check.True(after.GetProperty("ChangeCounter").GetInt64() != before.GetProperty("ChangeCounter").GetInt64(), what + " moves ChangeCounter");
            return after;
        }

        private static async Task MovesOnceAsync(FsApiClient fs, RestTestServer server, CancellationToken ct)
        {
            await fs.NewFolderAsync("once", ct).ConfigureAwait(false);
            await PutAsync(fs, "bare/first", "1", ct).ConfigureAwait(false);
            // Well past the interval in which object writes move the times of their folders.
            TimeSpan settle = TimeSpan.FromMilliseconds(600);
            await Task.Delay(settle, ct).ConfigureAwait(false);
            foreach (string folder in new string[] { "once", "bare" })
            {
                JsonElement before = await AttributesAsync(fs, folder, ct).ConfigureAwait(false);
                await fs.NewFileAsync(folder + "/api", ct).ConfigureAwait(false);
                JsonElement moved = await MovedAsync(fs, folder, before, folder + ": create", ct).ConfigureAwait(false);
                await Task.Delay(settle, ct).ConfigureAwait(false);
                Check.Equal(moved.GetProperty("ChangeCounter").GetInt64(), (await AttributesAsync(fs, folder, ct).ConfigureAwait(false)).GetProperty("ChangeCounter").GetInt64(), folder + ": a create over the filesystem API moves them before it answers, and not again");

                await PutAsync(fs, folder + "/object", "2", ct).ConfigureAwait(false);
                await Task.Delay(settle, ct).ConfigureAwait(false);
                JsonElement written = await MovedAsync(fs, folder, moved, folder + ": object write", ct).ConfigureAwait(false);
                if (folder == "once" && TestTarget.Current == TestTargetEnum.Durable)
                {
                    Check.Equal(before.GetProperty("ChangeCounter").GetInt64() + 1, moved.GetProperty("ChangeCounter").GetInt64(), "one step for the create");
                    Check.Equal(moved.GetProperty("ChangeCounter").GetInt64() + 1, written.GetProperty("ChangeCounter").GetInt64(), "one step for the object write");
                }
            }
        }

        private static async Task IgnoreCaseAsync(FsApiClient fs, RestTestServer server, CancellationToken ct)
        {
            FsApiClient ci = await FsApiClient.CreateAsync(fs.Http, "\"NameCase\":\"Insensitive\"", ct).ConfigureAwait(false);
            await PutAsync(ci, "Docs/Reports/Q1.txt", "q1", ct).ConfigureAwait(false);
            FsApiReply found = (await ci.GetAsync("/resolve?path=docs/REPORTS/q1.TXT", ct).ConfigureAwait(false)).Expect(200, "resolve in another case");
            Check.Equal("Docs/Reports/Q1.txt", found.Str("Path"), "the stored spelling");
            (await ci.GetAsync("/resolve?path=docs/reports/none", ct).ConfigureAwait(false)).ExpectError(404, "NotFound", "a missing name");

            FsApiReply made = (await ci.CreateAsync("root", "{\"Path\":\"DOCS/reports/New/Deep.txt\",\"Kind\":\"File\",\"CreateParents\":true}", ct).ConfigureAwait(false)).Expect(201, "create below a folder in another case");
            Check.Equal("Docs/Reports/New/Deep.txt", made.Str("Path"), "existing folders keep their spelling; new names are as given");
            (await ci.CreateAsync("root", "{\"Path\":\"docs/reports/Q1.TXT\",\"Kind\":\"File\"}", ct).ConfigureAwait(false)).ExpectError(409, "NameCaseConflict", "a name that differs only in case");

            (await ci.PostAsync("/link", "{\"ObjectId\":" + made.Long("ObjectId") + ",\"TargetPath\":\"docs/Linked.txt\"}", ct).ConfigureAwait(false)).Expect(201, "link into a folder in another case");
            FsApiReply renamed = (await ci.PostAsync("/rename", "{\"SourcePath\":\"DOCS/linked.TXT\",\"TargetPath\":\"docs/REPORTS/Moved.txt\"}", ct).ConfigureAwait(false)).Expect(200, "rename in another case");
            Check.Equal("Docs/Reports/Moved.txt", renamed.Str("Path"), "renamed into the stored folder");
            FsApiReply recased = (await ci.PostAsync("/rename", "{\"SourcePath\":\"docs/reports/moved.txt\",\"TargetPath\":\"docs/reports/MOVED.txt\"}", ct).ConfigureAwait(false)).Expect(200, "change only the case");
            Check.Equal("Docs/Reports/MOVED.txt", recased.Str("Path"), "the new spelling");

            (await ci.CreateAsync("root", "{\"Name\":\"way\",\"Kind\":\"Symlink\",\"SymlinkTarget\":\"/DOCS/reports\"}", ct).ConfigureAwait(false)).Expect(201, "a link whose target is in another case");
            Check.Equal("Docs/Reports/Q1.txt", (await ci.GetAsync("/resolve?path=WAY/q1.txt&followSymlinks=true", ct).ConfigureAwait(false)).Expect(200, "through the link").Str("Path"), "through the link");

            long folder = await IdAsync(ci, "docs/reports", ct).ConfigureAwait(false);
            (await ci.SendAsync(HttpMethod.Delete, "/objects/" + folder + "/entries?name=q1.TXT", null, ct).ConfigureAwait(false)).Expect(204, "remove in another case");
            (await ci.GetAsync("/resolve?path=Docs/Reports/Q1.txt", ct).ConfigureAwait(false)).ExpectError(404, "NotFound", "it is gone");
            await fs.NewFileAsync("Exact", ct).ConfigureAwait(false);
            (await fs.GetAsync("/resolve?path=exact", ct).ConfigureAwait(false)).ExpectError(404, "NotFound", "a case-sensitive container still compares exactly");
        }

        private static async Task SparseAsync(FsApiClient fs, RestTestServer server, CancellationToken ct)
        {
            long id = await fs.NewFileAsync("sparse.bin", ct).ConfigureAwait(false);
            (await fs.WriteAsync(id, 0, Encoding.ASCII.GetBytes("head"), true, ct).ConfigureAwait(false)).Expect(200, "write the head");
            (await fs.WriteAsync(id, _ThreeGiB, Encoding.ASCII.GetBytes("tail"), true, ct).ConfigureAwait(false)).Expect(200, "write at 3 GiB");
            Check.Equal(_ThreeGiB + 4, (await fs.GetAsync("/objects/" + id, ct).ConfigureAwait(false)).Long("SizeBytes"), "size");
            Check.Equal("head\0\0", await TextAsync(fs, id, 0, 6, ct).ConfigureAwait(false), "head and hole");
            Check.Equal("\0\0tail", await TextAsync(fs, id, _ThreeGiB - 2, 10, ct).ConfigureAwait(false), "hole and tail");

            FsApiReply linked = (await fs.PostAsync("/link", "{\"ObjectId\":" + id + ",\"TargetPath\":\"again.bin\"}", ct).ConfigureAwait(false)).Expect(201, "link");
            Check.Equal("\0\0tail", await TextAsync(fs, linked.Long("ObjectId"), _ThreeGiB - 2, 10, ct).ConfigureAwait(false), "the other name reads the same");
            (await fs.WriteAsync(linked.Long("ObjectId"), _ThreeGiB / 2, Encoding.ASCII.GetBytes("middle"), true, ct).ConfigureAwait(false)).Expect(200, "write in the hole");
            Check.Equal("\0middle\0", await TextAsync(fs, id, (_ThreeGiB / 2) - 1, 8, ct).ConfigureAwait(false), "seen through the first name");
            Check.Equal("head", await TextAsync(fs, id, 0, 4, ct).ConfigureAwait(false), "the head is still there");
            (await fs.PostAsync("/rename", "{\"SourcePath\":\"sparse.bin\",\"TargetPath\":\"moved.bin\"}", ct).ConfigureAwait(false)).Expect(200, "rename");
            Check.Equal("tail", await TextAsync(fs, await IdAsync(fs, "moved.bin", ct).ConfigureAwait(false), _ThreeGiB, 4, ct).ConfigureAwait(false), "after a rename");
            (await fs.SendAsync(HttpMethod.Patch, "/objects/" + id, "{\"SizeBytes\":2}", ct).ConfigureAwait(false)).Expect(200, "truncate");
            Check.Equal("he", await TextAsync(fs, id, 0, 10, ct).ConfigureAwait(false), "truncated");
        }

        private static async Task SymlinkLimitsAsync(FsApiClient fs, RestTestServer server, CancellationToken ct)
        {
            string longest = String.Join("/", Enumerable.Repeat(new string('t', 127), 32));
            Check.Equal(Constants.MaxSymlinkTargetBytes - 1, longest.Length, "test input");
            (await fs.CreateAsync("root", "{\"Name\":\"fits\",\"Kind\":\"Symlink\",\"SymlinkTarget\":\"" + longest + "t\"}", ct).ConfigureAwait(false)).Expect(201, "4096 bytes");
            FsApiReply large = (await fs.CreateAsync("root", "{\"Name\":\"large\",\"Kind\":\"Symlink\",\"SymlinkTarget\":\"" + longest + "tt\"}", ct).ConfigureAwait(false)).ExpectError(413, "TooLarge", "4097 bytes");
            Check.Equal((long)Constants.MaxSymlinkTargetBytes, large.Json.GetProperty("Context").GetProperty("MaxBytes").GetInt64(), "the limit in Context");
            (await fs.CreateAsync("root", "{\"Name\":\"none\",\"Kind\":\"Symlink\"}", ct).ConfigureAwait(false)).ExpectError(400, "BadRequest", "no target");
            (await fs.CreateAsync("root", "{\"Name\":\"f\",\"Kind\":\"File\",\"SymlinkTarget\":\"x\"}", ct).ConfigureAwait(false)).ExpectError(400, "BadRequest", "a target on a file");
            (await fs.CreateAsync("root", "{\"Name\":\"loop\",\"Kind\":\"Symlink\",\"SymlinkTarget\":\"loop\"}", ct).ConfigureAwait(false)).Expect(201, "a loop");
            FsApiReply loop = (await fs.GetAsync("/resolve?path=loop&followSymlinks=true", ct).ConfigureAwait(false)).ExpectError(400, "BadRequest", "follow the loop");
            Check.True(loop.Str("Message")!.Contains("Files.MaxSymlinkDepth", StringComparison.Ordinal), "names the setting");
        }

        private static async Task TooManyLinksAsync(FsApiClient fs, RestTestServer server, CancellationToken ct)
        {
            FilesSettings files = server.Settings!.Files;
            long limit = files.MaxLinkCount;
            try
            {
                long id = await fs.NewFileAsync("n0", ct).ConfigureAwait(false);
                files.MaxLinkCount = 3;
                (await fs.PostAsync("/link", "{\"ObjectId\":" + id + ",\"TargetPath\":\"n1\"}", ct).ConfigureAwait(false)).Expect(201, "second name");
                (await fs.PostAsync("/link", "{\"ObjectId\":" + id + ",\"TargetPath\":\"n2\"}", ct).ConfigureAwait(false)).Expect(201, "third name");
                FsApiReply refused = (await fs.PostAsync("/link", "{\"ObjectId\":" + id + ",\"TargetPath\":\"n3\"}", ct).ConfigureAwait(false)).ExpectError(409, "TooManyLinks", "fourth name");
                Check.Equal(3L, refused.Json.GetProperty("Context").GetProperty("MaxLinkCount").GetInt64(), "the limit in Context");
                (await fs.SendAsync(HttpMethod.Delete, "/objects/root/entries?name=n1", null, ct).ConfigureAwait(false)).Expect(204, "remove one");
                (await fs.PostAsync("/link", "{\"ObjectId\":" + id + ",\"TargetPath\":\"n3\"}", ct).ConfigureAwait(false)).Expect(201, "room again");
            }
            finally
            {
                files.MaxLinkCount = limit;
            }
        }

        private static async Task ShareModesAsync(FsApiClient fs, RestTestServer server, CancellationToken ct)
        {
            string holder = "h-" + Guid.NewGuid().ToString("N");
            string other = "o-" + Guid.NewGuid().ToString("N");
            foreach (string client in new string[] { holder, other }) (await fs.PostAsync("/state/clients", "{\"ClientId\":\"" + client + "\",\"Protocol\":\"Smb\"}", ct).ConfigureAwait(false)).Expect(201, "client");
            long id = await fs.NewFileAsync("held", ct).ConfigureAwait(false);
            (await fs.WriteAsync(id, 0, Encoding.ASCII.GetBytes("data"), true, ct).ConfigureAwait(false)).Expect(200, "before the open");
            FsApiReply open = (await fs.PostAsync("/state/opens", "{\"ObjectId\":" + id + ",\"ClientId\":\"" + holder + "\",\"Access\":\"Both\",\"Deny\":\"Both\"}", ct).ConfigureAwait(false)).Expect(201, "open that shares nothing");

            FsApiReply refused = (await fs.WriteAsync(id, 0, Encoding.ASCII.GetBytes("X"), true, ct).ConfigureAwait(false)).ExpectError(409, "ShareModeConflict", "write");
            Check.Equal(holder, refused.Json.GetProperty("Context").GetProperty("Holder").GetString(), "the holder");
            (await fs.GetAsync("/objects/" + id + "/data", ct).ConfigureAwait(false)).ExpectError(409, "ShareModeConflict", "read");
            (await fs.SendAsync(HttpMethod.Patch, "/objects/" + id, "{\"SizeBytes\":0}", ct).ConfigureAwait(false)).ExpectError(409, "ShareModeConflict", "truncate");
            (await fs.SendAsync(HttpMethod.Patch, "/objects/" + id, "{\"Mode\":\"0600\"}", ct).ConfigureAwait(false)).Expect(200, "attributes are not data");
            (await fs.SendAsync(HttpMethod.Patch, "/objects/" + id, "{\"SizeBytes\":0}", ct, Client(other)).ConfigureAwait(false)).ExpectError(409, "ShareModeConflict", "another client");
            (await fs.SendAsync(HttpMethod.Patch, "/objects/" + id, "{\"SizeBytes\":3}", ct, Client(holder)).ConfigureAwait(false)).Expect(200, "the holder itself");
            (await fs.SendAsync(HttpMethod.Patch, "/objects/" + id, "{\"SizeBytes\":2}", ct, Client("*")).ConfigureAwait(false)).Expect(200, "a caller that checks share modes itself");

            (await fs.SendAsync(HttpMethod.Delete, "/state/opens/" + Uri.EscapeDataString(open.Str("OpenId")!), null, ct).ConfigureAwait(false)).Expect(204, "close");
            (await fs.WriteAsync(id, 0, Encoding.ASCII.GetBytes("Y"), true, ct).ConfigureAwait(false)).Expect(200, "write after the close");
            Check.Equal("Ya", await TextAsync(fs, id, 0, 10, ct).ConfigureAwait(false), "only allowed changes were made");
        }

        private static async Task SmbShareModesAsync(FsApiClient fs, RestTestServer server, CancellationToken ct)
        {
            long id = await fs.NewFileAsync("office.docx", ct).ConfigureAwait(false);
            long target = await fs.NewFileAsync("plain.docx", ct).ConfigureAwait(false);
            string containerId = JsonDocument.Parse(await fs.Http.GetStringAsync("/v1.0/containers/" + fs.Container, ct).ConfigureAwait(false)).RootElement.GetProperty("Id").GetString()!;
            IClusterCifsStateStore smb = server.Server.FileState!.Smb;
            await smb.RegisterInstanceAsync(_SmbInstance, TimeSpan.FromMinutes(5), new FsTestBreakHandler(_SmbInstance), ct).ConfigureAwait(false);
            try
            {
                OpenCifsSharedFileKey key = new OpenCifsSharedFileKey(containerId, (ulong)id);
                // FILE_READ_ATTRIBUTES only, sharing nothing: takes no part in share modes.
                OpenCifsSharedFileState state = await smb.GetFileStateAsync(key, ct).ConfigureAwait(false);
                Check.True(await smb.TryReplaceFileStateAsync(state, state.WithOpen(Open(0x80, 0)), ct).ConfigureAwait(false), "attributes-only open");
                (await fs.WriteAsync(id, 0, Encoding.ASCII.GetBytes("a"), true, ct).ConfigureAwait(false)).Expect(200, "an open for attributes refuses nothing");

                // FILE_READ_DATA, sharing reads only.
                state = await smb.GetFileStateAsync(key, ct).ConfigureAwait(false);
                OpenCifsSharedOpen reader = Open(0x1, 1);
                Check.True(await smb.TryReplaceFileStateAsync(state, state.WithOpen(reader), ct).ConfigureAwait(false), "open that shares reads");
                Check.Equal("a", await TextAsync(fs, id, 0, 10, ct).ConfigureAwait(false), "reads are shared");
                FsApiReply refused = (await fs.WriteAsync(id, 0, Encoding.ASCII.GetBytes("b"), true, ct).ConfigureAwait(false)).ExpectError(409, "ShareModeConflict", "write");
                Check.Equal(reader.ClientGuid.ToString("N"), refused.Json.GetProperty("Context").GetProperty("Holder").GetString(), "the SMB client");
                (await fs.SendAsync(HttpMethod.Delete, "/objects/root/entries?name=office.docx", null, ct).ConfigureAwait(false)).ExpectError(409, "ShareModeConflict", "remove");
                (await fs.PostAsync("/rename", "{\"SourcePath\":\"office.docx\",\"TargetPath\":\"x.docx\"}", ct).ConfigureAwait(false)).ExpectError(409, "ShareModeConflict", "rename");
                (await fs.PostAsync("/rename", "{\"SourcePath\":\"plain.docx\",\"TargetPath\":\"office.docx\",\"Replace\":true}", ct).ConfigureAwait(false)).ExpectError(409, "ShareModeConflict", "replace");
                Check.Equal(target, await IdAsync(fs, "plain.docx", ct).ConfigureAwait(false), "nothing moved");
            }
            finally
            {
                await smb.UnregisterInstanceAsync(_SmbInstance, ct).ConfigureAwait(false);
            }
            (await fs.SendAsync(HttpMethod.Delete, "/objects/root/entries?name=office.docx", null, ct).ConfigureAwait(false)).Expect(204, "remove after the SMB server left");
        }

        private static async Task GrantsAsync(FsApiClient fs, RestTestServer server, CancellationToken ct)
        {
            string one = "g1-" + Guid.NewGuid().ToString("N");
            string two = "g2-" + Guid.NewGuid().ToString("N");
            foreach (string client in new string[] { one, two }) (await fs.PostAsync("/state/clients", "{\"ClientId\":\"" + client + "\",\"Protocol\":\"Nfs\"}", ct).ConfigureAwait(false)).Expect(201, "client");
            long a = await fs.NewFileAsync("a", ct).ConfigureAwait(false);
            long b = await fs.NewFileAsync("b", ct).ConfigureAwait(false);
            Check.Equal(0, (await fs.GetAsync("/state/grants", ct).ConfigureAwait(false)).Expect(200, "no grants").Json.GetArrayLength(), "none yet");
            FsApiReply write = (await fs.PostAsync("/state/grants", "{\"ObjectId\":" + a + ",\"ClientId\":\"" + one + "\",\"Kind\":\"WriteDelegation\"}", ct).ConfigureAwait(false)).Expect(201, "write delegation");
            (await fs.PostAsync("/state/grants", "{\"ObjectId\":" + b + ",\"ClientId\":\"" + two + "\",\"Kind\":\"ReadDelegation\"}", ct).ConfigureAwait(false)).Expect(201, "read delegation");
            Check.Equal(2, (await fs.GetAsync("/state/grants", ct).ConfigureAwait(false)).Json.GetArrayLength(), "both");
            JsonElement mine = (await fs.GetAsync("/state/grants?clientId=" + one, ct).ConfigureAwait(false)).Expect(200, "by client").Json;
            Check.Equal(1, mine.GetArrayLength(), "one client's");
            Check.Equal(a, mine[0].GetProperty("ObjectId").GetInt64(), "object");
            Check.Equal("WriteDelegation", mine[0].GetProperty("Kind").GetString(), "kind");
            Check.Equal(write.Str("GrantId"), mine[0].GetProperty("GrantId").GetString(), "the ID the grant answered");
            FsApiClient elsewhere = await FsApiClient.CreateAsync(fs.Http, null, ct).ConfigureAwait(false);
            Check.Equal(0, (await elsewhere.GetAsync("/state/grants?clientId=" + one, ct).ConfigureAwait(false)).Json.GetArrayLength(), "another container has none");
            (await fs.SendAsync(HttpMethod.Delete, "/state/grants/" + Uri.EscapeDataString(mine[0].GetProperty("GrantId").GetString()!), null, ct).ConfigureAwait(false)).Expect(204, "return by the listed ID");
            Check.Equal(0, (await fs.GetAsync("/state/grants?clientId=" + one, ct).ConfigureAwait(false)).Json.GetArrayLength(), "returned");
        }

        private static async Task SpecialKindsAsync(FsApiClient fs, RestTestServer server, CancellationToken ct)
        {
            string[] kinds = { "BlockDevice", "CharacterDevice", "Fifo", "Socket" };
            foreach (string kind in kinds)
            {
                bool device = kind.EndsWith("Device", StringComparison.Ordinal);
                FsApiReply made = (await fs.CreateAsync("root", "{\"Path\":\"dev/" + kind + "\",\"Kind\":\"" + kind + "\",\"CreateParents\":true,\"Mode\":\"0640\",\"Uid\":7" + (device ? ",\"DeviceMajor\":259,\"DeviceMinor\":4294967295" : String.Empty) + "}", ct).ConfigureAwait(false)).Expect(201, "create " + kind);
                Check.Equal(kind, made.Str("Kind"), "kind");
                long id = made.Long("ObjectId");
                FsApiReply read = (await fs.GetAsync("/objects/" + id, ct).ConfigureAwait(false)).Expect(200, "read " + kind);
                Check.Equal(kind, read.Json.GetProperty("FileAttributes").GetProperty("Kind").GetString(), "attribute kind");
                Check.Equal("0640", read.Json.GetProperty("FileAttributes").GetProperty("Mode").GetString(), "mode");
                if (device)
                {
                    Check.Equal(259L, read.Long("DeviceMajor"), "major");
                    Check.Equal(4294967295L, read.Long("DeviceMinor"), "minor");
                }
                else
                {
                    Check.False(read.Json.TryGetProperty("DeviceMajor", out JsonElement _), kind + " has no numbers");
                    (await fs.CreateAsync("root", "{\"Name\":\"bad\",\"Kind\":\"" + kind + "\",\"DeviceMajor\":1}", ct).ConfigureAwait(false)).ExpectError(400, "BadRequest", "numbers on " + kind);
                }

                (await fs.WriteAsync(id, 0, Encoding.ASCII.GetBytes("x"), true, ct).ConfigureAwait(false)).ExpectError(409, "NotAFile", "write " + kind);
                (await fs.GetAsync("/objects/" + id + "/data", ct).ConfigureAwait(false)).ExpectError(409, "NotAFile", "read " + kind);
                (await fs.SendAsync(HttpMethod.Patch, "/objects/" + id, "{\"SizeBytes\":1}", ct).ConfigureAwait(false)).ExpectError(409, "NotAFile", "extend " + kind);
                FsApiReply changed = (await fs.SendAsync(HttpMethod.Patch, "/objects/" + id, "{\"Mode\":\"0600\",\"Gid\":9}", ct).ConfigureAwait(false)).Expect(200, "chmod " + kind);
                Check.Equal(kind, changed.Str("Kind"), "kind after a chmod");
                FsApiReply linked = (await fs.PostAsync("/link", "{\"ObjectId\":" + id + ",\"TargetPath\":\"dev/" + kind + "-2\"}", ct).ConfigureAwait(false)).Expect(201, "link " + kind);
                Check.Equal(kind, linked.Str("Kind"), "kind of the link");
                Check.Equal(2L, linked.Json.GetProperty("Attributes").GetProperty("LinkCount").GetInt64(), "two names");
                (await fs.PostAsync("/rename", "{\"SourcePath\":\"dev/" + kind + "-2\",\"TargetPath\":\"moved-" + kind + "\"}", ct).ConfigureAwait(false)).Expect(200, "rename " + kind);
                FsApiReply moved = (await fs.GetAsync("/resolve?path=moved-" + kind, ct).ConfigureAwait(false)).Expect(200, "resolve the moved " + kind);
                Check.Equal(kind, moved.Json.GetProperty("Object").GetProperty("Kind").GetString(), "kind after a rename");
                if (device) Check.Equal(259L, moved.Json.GetProperty("Object").GetProperty("DeviceMajor").GetInt64(), "major after a rename");
                (await fs.CreateAsync("root", "{\"Path\":\"dev/" + kind + "\",\"Kind\":\"File\",\"Exclusive\":false}", ct).ConfigureAwait(false)).ExpectError(409, "AlreadyExists", "a file is another kind");
                (await fs.SendAsync(HttpMethod.Delete, "/objects/root/entries?name=moved-" + kind + "&expectKind=File", null, ct).ConfigureAwait(false)).Expect(204, "remove " + kind);
            }
            long dev = await IdAsync(fs, "dev", ct).ConfigureAwait(false);
            FsApiReply list = (await fs.GetAsync("/objects/" + dev + "/entries?includeAttributes=true", ct).ConfigureAwait(false)).Expect(200, "list");
            Check.Equal(String.Join(",", kinds), String.Join(",", list.Json.GetProperty("Objects").EnumerateArray().Select(e => e.GetProperty("Kind").GetString())), "kinds in the listing");
            Check.Equal(259L, list.Json.GetProperty("Objects")[0].GetProperty("Attributes").GetProperty("DeviceMajor").GetInt64(), "numbers in the listing");
            (await fs.CreateAsync("root", "{\"Name\":\"bad\",\"Kind\":\"File\",\"DeviceMinor\":1}", ct).ConfigureAwait(false)).ExpectError(400, "BadRequest", "numbers on a file");
            (await fs.CreateAsync("root", "{\"Name\":\"bad\",\"Kind\":\"BlockDevice\",\"DeviceMinor\":4294967296}", ct).ConfigureAwait(false)).ExpectError(400, "BadRequest", "a number too large");
        }

        private static async Task SpecialSnapshotAsync(FsApiClient fs, RestTestServer server, CancellationToken ct)
        {
            (await fs.CreateAsync("root", "{\"Name\":\"null\",\"Kind\":\"CharacterDevice\",\"DeviceMajor\":1,\"DeviceMinor\":3,\"Mode\":\"0666\"}", ct).ConfigureAwait(false)).Expect(201, "device");
            string container = "/v1.0/containers/" + fs.Container;
            using (HttpContent body = new StringContent("{\"Name\":\"s\"}", Encoding.UTF8, "application/json"))
            {
                HttpResponseMessage taken = await fs.Http.PostAsync(container + "/snapshots", body, ct).ConfigureAwait(false);
                Check.True((int)taken.StatusCode < 300, "snapshot answered " + (int)taken.StatusCode);
            }
            (await fs.SendAsync(HttpMethod.Delete, "/objects/root/entries?name=null", null, ct).ConfigureAwait(false)).Expect(204, "remove");
            using (HttpContent body = new StringContent("{\"All\":true}", Encoding.UTF8, "application/json"))
            {
                HttpResponseMessage restored = await fs.Http.PostAsync(container + "/snapshots/s/restore", body, ct).ConfigureAwait(false);
                Check.True((int)restored.StatusCode < 300, "restore answered " + (int)restored.StatusCode);
            }
            JsonElement back = (await fs.GetAsync("/resolve?path=null", ct).ConfigureAwait(false)).Expect(200, "restored").Json.GetProperty("Object");
            Check.Equal("CharacterDevice", back.GetProperty("Kind").GetString(), "kind");
            Check.Equal(1L, back.GetProperty("DeviceMajor").GetInt64(), "major");
            Check.Equal(3L, back.GetProperty("DeviceMinor").GetInt64(), "minor");
            Check.Equal("0666", back.GetProperty("FileAttributes").GetProperty("Mode").GetString(), "mode");
        }

        private static async Task UnlinkedAsync(FsApiClient fs, RestTestServer server, CancellationToken ct)
        {
            await PutAsync(fs, "gone.txt", "0123456789", ct).ConfigureAwait(false);
            long id = await IdAsync(fs, "gone.txt", ct).ConfigureAwait(false);
            string open = (await fs.PostAsync("/state/opens", "{\"ObjectId\":" + id + ",\"ClientId\":\"holder\",\"Access\":\"Both\",\"Deny\":\"None\"}", ct).ConfigureAwait(false)).Expect(201, "open").Str("OpenId")!;
            (await fs.SendAsync(HttpMethod.Delete, "/objects/root/entries?name=gone.txt", null, ct).ConfigureAwait(false)).Expect(204, "remove the name");
            (await fs.GetAsync("/resolve?path=gone.txt", ct).ConfigureAwait(false)).ExpectError(404, "NotFound", "the name is gone");

            FsApiReply described = (await fs.GetAsync("/objects/" + id, ct).ConfigureAwait(false)).Expect(200, "the open file answers by ID");
            Check.Equal(String.Empty, described.Str("Path"), "no path");
            Check.Equal(10L, described.Long("SizeBytes"), "size");
            Check.Equal(0, described.Json.GetProperty("FileAttributes").GetProperty("LinkCount").GetInt32(), "no names");

            // Another file under the old name is another object: nothing done to the open one touches it.
            await PutAsync(fs, "gone.txt", "new", ct).ConfigureAwait(false);
            (await fs.WriteAsync(id, 10, Encoding.ASCII.GetBytes("abc"), false, ct).ConfigureAwait(false)).Expect(200, "write");
            (await fs.PostAsync("/objects/" + id + "/commit", String.Empty, ct).ConfigureAwait(false)).Expect(200, "commit");
            Check.Equal("0123456789abc", await fs.Http.GetStringAsync(fs.Base() + "/objects/" + id + "/data?offset=0&count=100", ct).ConfigureAwait(false), "read back");
            (await fs.SendAsync(HttpMethod.Patch, "/objects/" + id, "{\"SizeBytes\":4}", ct).ConfigureAwait(false)).Expect(200, "truncate");
            Check.Equal(4L, (await fs.GetAsync("/objects/" + id, ct).ConfigureAwait(false)).Long("SizeBytes"), "size after the truncate");
            (await fs.SendAsync(HttpMethod.Patch, "/objects/" + id, "{\"Mode\":\"0600\"}", ct).ConfigureAwait(false)).ExpectError(404, "StaleObject", "attributes need a name");
            (await fs.PostAsync("/state/locks", "{\"ObjectId\":" + id + ",\"ClientId\":\"holder\",\"Owner\":\"o\",\"Offset\":0,\"Length\":1,\"Type\":\"Write\"}", ct).ConfigureAwait(false)).Expect(201, "lock");
            Check.Equal("new", await fs.Http.GetStringAsync("/v1.0/containers/" + fs.Container + "/object?key=gone.txt", ct).ConfigureAwait(false), "the new file is untouched");

            (await fs.SendAsync(HttpMethod.Delete, "/state/opens/" + Uri.EscapeDataString(open), null, ct).ConfigureAwait(false)).Expect(204, "close");
            await server.Server.FileHandles!.ReapAsync(ct).ConfigureAwait(false);
            (await fs.GetAsync("/objects/" + id, ct).ConfigureAwait(false)).ExpectError(404, "StaleObject", "freed after the last close");
        }

        // Storage refuses the flush: in Memory mode by a memory limit lowered under what is stored. (A write that finds the limit
        // reached itself is 507 there: buffered bytes count.)
        private static async Task WriteBufferFullAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Memory, false, false, false, false, settings =>
            {
                settings.Storage.Memory.MaxMemoryBytes = 64L * _MiB;
                settings.Files.WriteBackMaxBytes = 32L * _MiB;
                settings.Files.WriteBackMaxAgeMs = FilesSettings.MaxWriteBackAgeMs;
            }, ct).ConfigureAwait(false))
            {
                FsApiClient fs = await FsApiClient.CreateAsync(server.Client, null, ct).ConfigureAwait(false);
                long id = await fs.NewFileAsync("buffered", ct).ConfigureAwait(false);
                const int accepted = 5;
                for (int i = 0; i < accepted; i++) (await fs.WriteAsync(id, (long)i * 4 * _MiB, new byte[4 * _MiB], false, ct).ConfigureAwait(false)).Expect(200, "buffered write " + i);

                PepperXSettings settings = server.Settings!;
                settings.Files.WriteBackMaxBytes = FilesSettings.MinWriteBackBytes;
                settings.Storage.Memory.MaxMemoryBytes = 16L * _MiB;
                server.Server.MemoryStore!.ApplySettings(settings.Storage.Memory);
                (await fs.WriteAsync(id, (long)accepted * 4 * _MiB, new byte[4 * _MiB], false, ct).ConfigureAwait(false)).ExpectError(503, "WriteBufferFull", "the buffer is full");
                using (HttpContent content = new ByteArrayContent(new byte[1]))
                using (HttpResponseMessage response = await fs.Http.PutAsync(fs.Base() + "/objects/" + id + "/data?offset=0&stable=false", content, ct).ConfigureAwait(false))
                {
                    Check.Equal(503, (int)response.StatusCode, "still full");
                    Check.Equal("1", response.Headers.GetValues("Retry-After").First(), "Retry-After");
                }

                settings.Storage.Memory.MaxMemoryBytes = 64L * _MiB;
                server.Server.MemoryStore!.ApplySettings(settings.Storage.Memory);
                (await fs.WriteAsync(id, 0, Encoding.ASCII.GetBytes("ok"), false, ct).ConfigureAwait(false)).Expect(200, "a write drains the buffer and is taken");
                (await fs.PostAsync("/objects/" + id + "/commit", String.Empty, ct).ConfigureAwait(false)).Expect(200, "commit");
                Check.Equal((long)accepted * 4 * _MiB, (await fs.GetAsync("/objects/" + id, ct).ConfigureAwait(false)).Long("SizeBytes"), "every accepted write is there");

                // At the limit itself a write is refused at once, and nothing is lost.
                FsApiReply? refused = null;
                for (int i = 0; i < 16 && refused == null; i++)
                {
                    FsApiReply reply = await fs.WriteAsync(id, (long)(accepted + i) * 4 * _MiB, new byte[4 * _MiB], false, ct).ConfigureAwait(false);
                    if (reply.Status != 200) refused = reply;
                }
                Check.True(refused != null, "a write past the memory limit is refused");
                refused!.ExpectError(507, "InsufficientStorage", "the memory limit");
            }
        }

        // An answer made from a row read before the commit and a buffer looked at after it would have the size from before the writes.
        private static async Task SizeDuringCommitAsync(FsApiClient fs, RestTestServer server, CancellationToken ct)
        {
            const int files = 24;
            byte[] data = Encoding.ASCII.GetBytes("content");
            for (int round = 0; round < 6; round++)
            {
                string folder = "sizes" + round;
                long folderId = await fs.NewFolderAsync(folder, ct).ConfigureAwait(false);
                long[] ids = new long[files];
                for (int i = 0; i < files; i++)
                {
                    ids[i] = await fs.NewFileAsync(folder + "/f" + i.ToString("00"), ct).ConfigureAwait(false);
                    Check.Equal((long)data.Length, (await fs.WriteAsync(ids[i], 0, data, false, ct).ConfigureAwait(false)).Expect(200, "write").Long("SizeBytes"), "the size a buffered write answers");
                }

                int file = 0;
                Task committing = Task.Run(async () =>
                {
                    for (int i = 0; i < files; i++)
                    {
                        Volatile.Write(ref file, i);
                        (await fs.PostAsync("/objects/" + ids[i] + "/commit", String.Empty, ct).ConfigureAwait(false)).Expect(200, "commit");
                    }
                }, ct);
                await Task.WhenAll(Enumerable.Range(0, 6).Select(reader => Task.Run(async () =>
                {
                    do
                    {
                        int at = Volatile.Read(ref file);
                        string name = "f" + at.ToString("00");
                        long size;
                        if (reader % 3 == 0) size = (await fs.GetAsync("/objects/" + ids[at], ct).ConfigureAwait(false)).Expect(200, "stat").Long("SizeBytes");
                        else if (reader % 3 == 1) size = (await fs.GetAsync("/resolve?path=" + folder + "/" + name, ct).ConfigureAwait(false)).Expect(200, "resolve").Json.GetProperty("Object").GetProperty("SizeBytes").GetInt64();
                        else size = (await fs.GetAsync("/objects/" + folderId + "/entries?includeAttributes=true&prefix=" + name, ct).ConfigureAwait(false)).Expect(200, "list").Json.GetProperty("Objects")[0].GetProperty("Attributes").GetProperty("SizeBytes").GetInt64();
                        Check.Equal((long)data.Length, size, "the size of " + name + " by " + new[] { "object ID", "path", "listing" }[reader % 3]);
                    }
                    while (!committing.IsCompleted);
                }, ct))).ConfigureAwait(false);
                await committing.ConfigureAwait(false);
            }
        }

        private static OpenCifsSharedOpen Open(uint access, uint share)
        {
            return new OpenCifsSharedOpen("smb-" + Guid.NewGuid().ToString("N"), _SmbInstance, access, share, false, Smb2OplockLevel.None, Guid.NewGuid(), null, Smb2LeaseState.None, false, false);
        }

        private static Dictionary<string, string> Client(string id)
        {
            return new Dictionary<string, string> { { Constants.FileClientHeader, id } };
        }

        private static async Task<JsonElement> AttributesAsync(FsApiClient fs, string path, CancellationToken ct)
        {
            return (await fs.GetAsync("/resolve?path=" + path, ct).ConfigureAwait(false)).Expect(200, "resolve " + path).Json.GetProperty("Object").GetProperty("FileAttributes");
        }

        private static async Task<long> IdAsync(FsApiClient fs, string path, CancellationToken ct)
        {
            return (await fs.GetAsync("/resolve?path=" + path, ct).ConfigureAwait(false)).Expect(200, "resolve " + path).Json.GetProperty("Object").GetProperty("ObjectId").GetInt64();
        }

        private static async Task<string> TextAsync(FsApiClient fs, long id, long offset, int count, CancellationToken ct)
        {
            using (HttpResponseMessage response = await fs.ReadAsync(id, "offset=" + offset + "&count=" + count, null, ct).ConfigureAwait(false))
            {
                Check.Equal(200, (int)response.StatusCode, "read at " + offset);
                return Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
            }
        }

        private static async Task PutAsync(FsApiClient fs, string key, string text, CancellationToken ct)
        {
            using (HttpContent content = new StringContent(text, Encoding.UTF8, "text/plain"))
            {
                HttpResponseMessage response = await fs.Http.PutAsync("/v1.0/containers/" + fs.Container + "/object?key=" + Uri.EscapeDataString(key), content, ct).ConfigureAwait(false);
                if ((int)response.StatusCode >= 300) throw new InvalidOperationException("PUT object " + key + " answered " + (int)response.StatusCode);
            }
        }

        private static List<string> Names(FsApiReply page)
        {
            return page.Json.GetProperty("Objects").EnumerateArray().Select(e => e.GetProperty("Name").GetString()!).ToList();
        }

        #endregion
    }
}
