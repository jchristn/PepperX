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
    using Touchstone.Core;

    /// <summary>
    /// T-FSAPI-01 to T-FSAPI-25: the node filesystem REST API (archive/FILE_PROTOCOLS_PLAN.md FP6, design/files/DX.md "Node
    /// filesystem API"), through HTTP against the shared server: resolve, attributes, listing pages (FP6.2), create,
    /// remove, rename, links, byte ranges, commit, validation, errors, and the internal state routes. Runs in Durable and
    /// Memory mode; Memory skips what it does not keep.
    /// </summary>
    public static partial class FsApiSuite
    {
        #region Public-Members

        /// <summary>
        /// Suite identifier.
        /// </summary>
        public const string SuiteId = "FsApi";

        /// <summary>
        /// Cases skipped in Memory mode, with the reason.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, string> MemorySkips = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["T-FSAPI-28"] = "Memory mode deletes 6,000 names within the 2 seconds the call waits; FsDelete stops one there",
            ["T-FSAPI-31"] = "Memory mode has no files to break"
        };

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
                Case("T-FSAPI-01", "Resolve: the root, a nested file, a missing part, and a file in the middle", async (fs, ct) =>
                {
                    await PutObjectAsync(fs, "a/b/c.txt", "hello", ct);
                    FsApiReply root = (await fs.GetAsync("/resolve?path=", ct)).Expect(200, "resolve root");
                    Check.Equal("Directory", root.Json.GetProperty("Object").GetProperty("Kind").GetString(), "root kind");
                    FsApiReply file = (await fs.GetAsync("/resolve?path=a/b/c.txt", ct)).Expect(200, "resolve file");
                    Check.Equal("File", file.Json.GetProperty("Object").GetProperty("Kind").GetString(), "file kind");
                    Check.Equal(5L, file.Json.GetProperty("Object").GetProperty("SizeBytes").GetInt64(), "file size");
                    Check.Equal("c.txt", file.Str("Name"), "name");
                    FsApiReply folder = (await fs.GetAsync("/resolve?path=a/b", ct)).Expect(200, "resolve implicit folder");
                    Check.Equal(file.Long("ParentId"), folder.Json.GetProperty("Object").GetProperty("ObjectId").GetInt64(), "the file's parent is the folder");
                    FsApiReply missing = (await fs.GetAsync("/resolve?path=a/x/y", ct)).ExpectError(404, "NotFound", "missing part");
                    Check.Equal("a", missing.Json.GetProperty("Context").GetProperty("ResolvedPath").GetString(), "resolved path");
                    Check.Equal("x", missing.Json.GetProperty("Context").GetProperty("MissingName").GetString(), "missing name");
                    (await fs.GetAsync("/resolve?path=a/b/c.txt/d", ct)).ExpectError(409, "NotADirectory", "file in the middle");
                    FsApiReply b64 = (await fs.GetAsync("/resolve?pathBase64=" + Uri.EscapeDataString(Convert.ToBase64String(Encoding.UTF8.GetBytes("a/b/c.txt"))), ct)).Expect(200, "resolve by base64");
                    Check.Equal(file.Json.GetProperty("Object").GetProperty("ObjectId").GetInt64(), b64.Json.GetProperty("Object").GetProperty("ObjectId").GetInt64(), "same object by base64");
                }),

                Case("T-FSAPI-02", "Object attributes, and a stale ID answers 404 StaleObject", async (fs, ct) =>
                {
                    long id = await fs.NewFileAsync("doc.txt", ct);
                    FsApiReply obj = (await fs.GetAsync("/objects/" + id, ct)).Expect(200, "read object");
                    Check.Equal(id, obj.Long("ObjectId"), "object id");
                    Check.Equal(fs.Container, obj.Str("ContainerName"), "container");
                    Check.Equal("File", obj.Str("Kind"), "kind");
                    Check.Equal(0L, obj.Long("SizeBytes"), "empty file");
                    Check.True(obj.Json.GetProperty("FileAttributes").GetProperty("Mode").GetString()!.Length >= 3, "mode present");
                    FsApiReply root = (await fs.GetAsync("/objects/root", ct)).Expect(200, "read root");
                    Check.Equal("Directory", root.Str("Kind"), "root kind");
                    (await fs.GetAsync("/objects/" + (id + 1000000), ct)).ExpectError(404, "StaleObject", "stale id");
                    (await fs.GetAsync("/objects/abc", ct)).Expect(400, "malformed id");
                }),

                Case("T-FSAPI-03", "Create folders with parents; Exclusive refuses, non-exclusive answers the existing entry", async (fs, ct) =>
                {
                    FsApiReply made = (await fs.CreateAsync("root", "{\"Path\":\"x/y/z\",\"Kind\":\"Directory\",\"CreateParents\":true,\"Mode\":\"0750\"}", ct)).Expect(201, "mkdir -p");
                    Check.Equal("Directory", made.Str("Kind"), "kind");
                    Check.Equal("x/y/z", made.Str("Path"), "path");
                    Check.Equal("0750", made.Json.GetProperty("Attributes").GetProperty("Mode").GetString(), "mode");
                    FsApiReply again = (await fs.CreateAsync("root", "{\"Path\":\"x/y/z\",\"Kind\":\"Directory\"}", ct)).ExpectError(409, "AlreadyExists", "exclusive");
                    Check.Equal(made.Long("ObjectId"), again.Json.GetProperty("Context").GetProperty("ObjectId").GetInt64(), "context object id");
                    FsApiReply existing = (await fs.CreateAsync("root", "{\"Path\":\"x/y/z\",\"Kind\":\"Directory\",\"Exclusive\":false}", ct)).Expect(200, "not exclusive");
                    Check.Equal(made.Long("ObjectId"), existing.Long("ObjectId"), "same folder");
                    Check.True(again.Str("Message")!.Contains("Exclusive: false", StringComparison.Ordinal), "what a create can do about it" + ": " + again.Str("Message"));
                    FsApiReply kind = (await fs.CreateAsync("root", "{\"Path\":\"x/y/z\",\"Kind\":\"File\",\"Exclusive\":false}", ct)).ExpectError(409, "AlreadyExists", "another kind");
                    Check.True(kind.Str("Message")!.EndsWith("Choose another name.", StringComparison.Ordinal), "another kind: " + kind.Str("Message"));
                    (await fs.CreateAsync("root", "{\"Path\":\"q/r\",\"Kind\":\"Directory\"}", ct)).ExpectError(404, "NotFound", "missing parent without CreateParents");
                    long y = (await fs.GetAsync("/resolve?path=x/y", ct)).Expect(200, "resolve x/y").Json.GetProperty("Object").GetProperty("ObjectId").GetInt64();
                    FsApiReply child = (await fs.CreateAsync(y.ToString(), "{\"Name\":\"f.txt\",\"Kind\":\"File\"}", ct)).Expect(201, "create by folder id");
                    Check.Equal("x/y/f.txt", child.Str("Path"), "child path");
                    (await fs.CreateAsync(child.Long("ObjectId").ToString(), "{\"Name\":\"g\",\"Kind\":\"File\"}", ct)).ExpectError(409, "NotADirectory", "create below a file");
                }),

                Case("T-FSAPI-04", "Write unstable, commit, read by offset and count, and the object route reads the same bytes", async (fs, ct) =>
                {
                    long id = await fs.NewFileAsync("data/one.bin", ct);
                    byte[] payload = Encoding.ASCII.GetBytes("0123456789abcdef");
                    FsApiReply w = (await fs.WriteAsync(id, 0, payload, false, ct)).Expect(200, "unstable write");
                    Check.False(w.Json.GetProperty("Committed").GetBoolean(), "not committed yet");
                    Check.Equal((long)payload.Length, w.Long("BytesWritten"), "bytes written");
                    string verifier = w.Str("WriteVerifier")!;
                    Check.True(verifier.Length > 0, "verifier");
                    FsApiReply c = (await fs.PostAsync("/objects/" + id + "/commit", "", ct)).Expect(200, "commit");
                    Check.True(c.Json.GetProperty("Committed").GetBoolean(), "committed");
                    Check.Equal(verifier, c.Str("WriteVerifier"), "same verifier");
                    Check.Equal((long)payload.Length, c.Long("SizeBytes"), "size after commit");

                    using (HttpResponseMessage r = await fs.ReadAsync(id, "offset=4&count=6", null, ct))
                    {
                        Check.Equal(200, (int)r.StatusCode, "read status");
                        Check.Equal("456789", Encoding.ASCII.GetString(await r.Content.ReadAsByteArrayAsync(ct)), "read bytes");
                        Check.Equal("false", Header(r, "x-pepperx-eof"), "not at the end");
                        Check.True(r.Headers.ETag != null || Header(r, "ETag") != null, "etag");
                    }
                    using (HttpResponseMessage r = await fs.ReadAsync(id, "offset=10&count=100", null, ct))
                    {
                        Check.Equal("abcdef", Encoding.ASCII.GetString(await r.Content.ReadAsByteArrayAsync(ct)), "short read at the end");
                        Check.Equal("true", Header(r, "x-pepperx-eof"), "eof");
                    }
                    using (HttpResponseMessage r = await fs.ReadAsync(id, "offset=100", null, ct))
                    {
                        Check.Equal(200, (int)r.StatusCode, "read past the end is not an error");
                        Check.Equal(0, (await r.Content.ReadAsByteArrayAsync(ct)).Length, "nothing past the end");
                        Check.Equal("true", Header(r, "x-pepperx-eof"), "eof past the end");
                    }
                    string viaObject = await fs.Http.GetStringAsync("/v1.0/containers/" + fs.Container + "/object?key=data/one.bin", ct);
                    Check.Equal("0123456789abcdef", viaObject, "object route sees the commit");
                }),

                Case("T-FSAPI-05", "Range header: 206 with Content-Range, a suffix range, and 416 past the end", async (fs, ct) =>
                {
                    long id = await fs.NewFileAsync("r.bin", ct);
                    (await fs.WriteAsync(id, 0, Encoding.ASCII.GetBytes("abcdefghij"), true, ct)).Expect(200, "write");
                    using (HttpResponseMessage r = await fs.ReadAsync(id, null, "bytes=2-4", ct))
                    {
                        Check.Equal(206, (int)r.StatusCode, "partial");
                        Check.Equal("cde", Encoding.ASCII.GetString(await r.Content.ReadAsByteArrayAsync(ct)), "range bytes");
                        Check.Equal("bytes 2-4/10", r.Content.Headers.ContentRange?.ToString() ?? Header(r, "Content-Range"), "content range");
                    }
                    using (HttpResponseMessage r = await fs.ReadAsync(id, null, "bytes=-3", ct))
                    {
                        Check.Equal(206, (int)r.StatusCode, "suffix");
                        Check.Equal("hij", Encoding.ASCII.GetString(await r.Content.ReadAsByteArrayAsync(ct)), "suffix bytes");
                    }
                    using (HttpResponseMessage r = await fs.ReadAsync(id, null, "bytes=20-30", ct))
                    {
                        Check.Equal(416, (int)r.StatusCode, "past the end");
                    }
                    using (HttpResponseMessage r = await fs.ReadAsync(id, null, "lines=1-2", ct))
                    {
                        Check.Equal(400, (int)r.StatusCode, "malformed range");
                    }
                }),

                Case("T-FSAPI-06", "A write past the end leaves a hole that reads as zeros", async (fs, ct) =>
                {
                    long id = await fs.NewFileAsync("hole.bin", ct);
                    (await fs.WriteAsync(id, 8, new byte[] { 7, 7 }, true, ct)).Expect(200, "write past the end");
                    using (HttpResponseMessage r = await fs.ReadAsync(id, "offset=0&count=10", null, ct))
                    {
                        byte[] bytes = await r.Content.ReadAsByteArrayAsync(ct);
                        Check.Equal(10, bytes.Length, "size with the hole");
                        Check.True(bytes.Take(8).All(b => b == 0), "zeros in the hole");
                        Check.Equal((byte)7, bytes[9], "written byte");
                    }
                }),

                Case("T-FSAPI-07", "PATCH: truncate, extend, mode, owner, times; read-only and malformed values refused", async (fs, ct) =>
                {
                    long id = await fs.NewFileAsync("t.txt", ct);
                    (await fs.WriteAsync(id, 0, Encoding.ASCII.GetBytes("truncate me"), true, ct)).Expect(200, "write");
                    FsApiReply cut = (await fs.SendAsync(HttpMethod.Patch, "/objects/" + id, "{\"SizeBytes\":4}", ct)).Expect(200, "truncate");
                    Check.Equal(4L, cut.Long("SizeBytes"), "truncated");
                    FsApiReply grow = (await fs.SendAsync(HttpMethod.Patch, "/objects/" + id, "{\"SizeBytes\":6}", ct)).Expect(200, "extend");
                    Check.Equal(6L, grow.Long("SizeBytes"), "extended");
                    FsApiReply mode = (await fs.SendAsync(HttpMethod.Patch, "/objects/" + id, "{\"Mode\":\"0600\",\"Uid\":1001,\"Gid\":1002,\"ModifiedUtc\":\"2026-01-02T03:04:05Z\"}", ct)).Expect(200, "chmod and chown");
                    JsonElement attrs = mode.Json.GetProperty("FileAttributes");
                    Check.Equal("0600", attrs.GetProperty("Mode").GetString(), "mode");
                    Check.Equal(1001L, attrs.GetProperty("Uid").GetInt64(), "uid");
                    Check.Equal(1002L, attrs.GetProperty("Gid").GetInt64(), "gid");
                    Check.True(attrs.GetProperty("ModifiedUtc").GetString()!.StartsWith("2026-01-02T03:04:05", StringComparison.Ordinal), "mtime");
                    (await fs.SendAsync(HttpMethod.Patch, "/objects/" + id, "{\"Mode\":644}", ct)).Expect(400, "mode as a number");
                    (await fs.SendAsync(HttpMethod.Patch, "/objects/" + id, "{\"Mode\":\"0999\"}", ct)).Expect(400, "mode not octal");
                    (await fs.SendAsync(HttpMethod.Patch, "/objects/" + id, "{\"Uid\":-1}", ct)).Expect(400, "negative uid");
                    (await fs.SendAsync(HttpMethod.Patch, "/objects/" + id, "{\"ObjectId\":5}", ct)).Expect(400, "read-only field");
                    (await fs.SendAsync(HttpMethod.Patch, "/objects/root", "{\"SizeBytes\":1}", ct)).ExpectError(409, "IsADirectory", "truncate a folder");
                    FsApiReply rootMode = (await fs.SendAsync(HttpMethod.Patch, "/objects/root", "{\"Mode\":\"0750\",\"Uid\":1001}", ct)).Expect(200, "chmod and chown the root (FP3.12)");
                    Check.Equal("0750", rootMode.Json.GetProperty("FileAttributes").GetProperty("Mode").GetString(), "root mode");
                    Check.Equal(1001L, rootMode.Json.GetProperty("FileAttributes").GetProperty("Uid").GetInt64(), "root owner");
                    long folder = await fs.NewFolderAsync("sub", ct);
                    FsApiReply chmod = (await fs.SendAsync(HttpMethod.Patch, "/objects/" + folder, "{\"Mode\":\"0700\"}", ct)).Expect(200, "chmod a folder");
                    Check.Equal("0700", chmod.Json.GetProperty("FileAttributes").GetProperty("Mode").GetString(), "folder mode");
                }),

                Case("T-FSAPI-10", "Rename by path and by ID, Replace, and a cycle refused with RenameCycle", async (fs, ct) =>
                {
                    long id = await fs.NewFileAsync("src/a.txt", ct);
                    await fs.NewFolderAsync("dst", ct);
                    FsApiReply moved = (await fs.PostAsync("/rename", "{\"SourcePath\":\"src/a.txt\",\"TargetPath\":\"dst/b.txt\"}", ct)).Expect(200, "rename by path");
                    Check.Equal(id, moved.Long("ObjectId"), "same object after rename");
                    Check.Equal("dst/b.txt", moved.Str("Path"), "new path");
                    (await fs.GetAsync("/resolve?path=src/a.txt", ct)).ExpectError(404, "NotFound", "old name gone");
                    long src = (await fs.GetAsync("/resolve?path=src", ct)).Json.GetProperty("Object").GetProperty("ObjectId").GetInt64();
                    long dst = moved.Long("ParentId");
                    FsApiReply back = (await fs.PostAsync("/rename", "{\"SourceParentId\":" + dst + ",\"SourceName\":\"b.txt\",\"TargetParentId\":" + src + ",\"TargetName\":\"c.txt\"}", ct)).Expect(200, "rename by id");
                    Check.Equal("src/c.txt", back.Str("Path"), "path by id");
                    long other = await fs.NewFileAsync("src/d.txt", ct);
                    (await fs.PostAsync("/rename", "{\"SourcePath\":\"src/c.txt\",\"TargetPath\":\"src/d.txt\"}", ct)).ExpectError(409, "AlreadyExists", "target exists");
                    FsApiReply onFile = (await fs.PostAsync("/rename", "{\"SourcePath\":\"dst\",\"TargetPath\":\"src/d.txt\",\"Replace\":true}", ct)).ExpectError(409, "NotADirectory", "a folder onto a file");
                    Check.True(onFile.Str("Message")!.Contains("a folder cannot replace it", StringComparison.Ordinal), "a folder onto a file" + ": " + onFile.Str("Message"));
                    FsApiReply onFolder = (await fs.PostAsync("/rename", "{\"SourcePath\":\"src/d.txt\",\"TargetPath\":\"dst\",\"Replace\":true}", ct)).ExpectError(409, "IsADirectory", "a file onto a folder");
                    Check.True(onFolder.Str("Message")!.Contains("a file cannot replace it", StringComparison.Ordinal), "a file onto a folder" + ": " + onFolder.Str("Message"));
                    FsApiReply replaced = (await fs.PostAsync("/rename", "{\"SourcePath\":\"src/c.txt\",\"TargetPath\":\"src/d.txt\",\"Replace\":true}", ct)).Expect(200, "replace");
                    Check.Equal(other, replaced.Long("ReplacedObjectId"), "replaced object");
                    await fs.NewFolderAsync("top/inner", ct);
                    (await fs.PostAsync("/rename", "{\"SourcePath\":\"top\",\"TargetPath\":\"top/inner/top\"}", ct)).ExpectError(409, "RenameCycle", "cycle");
                    FsApiReply folder = (await fs.PostAsync("/rename", "{\"SourcePath\":\"top\",\"TargetPath\":\"top2\"}", ct)).Expect(200, "rename a folder");
                    Check.Equal("top2", folder.Str("Path"), "folder path");
                    (await fs.GetAsync("/resolve?path=top2/inner", ct)).Expect(200, "children follow the folder");
                }),

                Case("T-FSAPI-11", "Hard link: a second name, LinkCount 2, and removing one keeps the other", async (fs, ct) =>
                {
                    long id = await fs.NewFileAsync("l/orig.txt", ct);
                    (await fs.WriteAsync(id, 0, Encoding.ASCII.GetBytes("shared"), true, ct)).Expect(200, "write");
                    FsApiReply link = (await fs.PostAsync("/link", "{\"ObjectId\":" + id + ",\"TargetPath\":\"l/second.txt\"}", ct)).Expect(201, "link");
                    Check.Equal(id, link.Long("ObjectId"), "same object");
                    Check.Equal(2, link.Json.GetProperty("Attributes").GetProperty("LinkCount").GetInt32(), "link count");
                    (await fs.SendAsync(HttpMethod.Delete, "/objects/root/entries?name=l%2Forig.txt", null, ct)).Expect(400, "a name with a slash is not one name");
                    long l = (await fs.GetAsync("/resolve?path=l", ct)).Json.GetProperty("Object").GetProperty("ObjectId").GetInt64();
                    (await fs.SendAsync(HttpMethod.Delete, "/objects/" + l + "/entries?name=orig.txt", null, ct)).Expect(204, "remove one name");
                    FsApiReply kept = (await fs.GetAsync("/resolve?path=l/second.txt", ct)).Expect(200, "the other name resolves");
                    Check.Equal(id, kept.Json.GetProperty("Object").GetProperty("ObjectId").GetInt64(), "same object under the other name");
                    (await fs.GetAsync("/objects/" + id, ct)).Expect(200, "stat by id after removing one name");
                    using (HttpResponseMessage r = await fs.ReadAsync(id, null, null, ct))
                    {
                        Check.Equal("shared", Encoding.ASCII.GetString(await r.Content.ReadAsByteArrayAsync(ct)), "the other name keeps the bytes");
                    }
                    long folder = await fs.NewFolderAsync("l/sub", ct);
                    (await fs.PostAsync("/link", "{\"ObjectId\":" + folder + ",\"TargetPath\":\"l/sub2\"}", ct)).ExpectError(409, "IsADirectory", "link a folder");
                }),

                Case("T-FSAPI-12", "A hard link answers 201 in both modes (Memory hard links, FP3.12)", async (fs, ct) =>
                {
                    long id = await fs.NewFileAsync("m.txt", ct);
                    FsApiReply link = await fs.PostAsync("/link", "{\"ObjectId\":" + id + ",\"TargetPath\":\"m2.txt\"}", ct);
                    link.Expect(201, "links");
                    Check.Equal(id, link.Long("ObjectId"), "the same object");
                }),

                Case("T-FSAPI-13", "Symlink: create, read the target, resolve with and without following", async (fs, ct) =>
                {
                    long target = await fs.NewFileAsync("real/file.txt", ct);
                    FsApiReply link = (await fs.CreateAsync("root", "{\"Name\":\"ln\",\"Kind\":\"Symlink\",\"SymlinkTarget\":\"real/file.txt\"}", ct)).Expect(201, "symlink");
                    Check.Equal("Symlink", link.Str("Kind"), "kind");
                    FsApiReply obj = (await fs.GetAsync("/objects/" + link.Long("ObjectId"), ct)).Expect(200, "read link");
                    Check.Equal("real/file.txt", obj.Str("SymlinkTarget"), "target");
                    FsApiReply plain = (await fs.GetAsync("/resolve?path=ln", ct)).Expect(200, "resolve without following");
                    Check.Equal("Symlink", plain.Json.GetProperty("Object").GetProperty("Kind").GetString(), "the link itself");
                    FsApiReply followed = (await fs.GetAsync("/resolve?path=ln&followSymlinks=true", ct)).Expect(200, "resolve following");
                    Check.Equal(target, followed.Json.GetProperty("Object").GetProperty("ObjectId").GetInt64(), "followed to the file");
                    (await fs.CreateAsync("root", "{\"Name\":\"bad\",\"Kind\":\"Symlink\"}", ct)).Expect(400, "symlink without a target");
                    using (HttpResponseMessage r = await fs.ReadAsync(link.Long("ObjectId"), null, null, ct))
                    {
                        Check.Equal(409, (int)r.StatusCode, "a link has no data");
                    }
                }),

                Case("T-FSAPI-14", "Remove: a file, a folder that is not empty, expectKind, then the ID is stale", async (fs, ct) =>
                {
                    long id = await fs.NewFileAsync("rm/a.txt", ct);
                    (await fs.SendAsync(HttpMethod.Delete, "/objects/root/entries?name=rm", null, ct)).ExpectError(409, "NotEmpty", "folder not empty");
                    (await fs.SendAsync(HttpMethod.Delete, "/objects/root/entries?name=rm&expectKind=File", null, ct)).ExpectError(409, "IsADirectory", "expect a file");
                    long rm = (await fs.GetAsync("/resolve?path=rm", ct)).Json.GetProperty("Object").GetProperty("ObjectId").GetInt64();
                    (await fs.SendAsync(HttpMethod.Delete, "/objects/" + rm + "/entries?name=a.txt&expectKind=Directory", null, ct)).ExpectError(409, "NotADirectory", "expect a folder");
                    (await fs.SendAsync(HttpMethod.Delete, "/objects/" + rm + "/entries?name=a.txt", null, ct)).Expect(204, "remove file");
                    (await fs.GetAsync("/objects/" + id, ct)).ExpectError(404, "StaleObject", "stale after remove");
                    (await fs.SendAsync(HttpMethod.Delete, "/objects/" + rm + "/entries?name=a.txt", null, ct)).ExpectError(404, "NotFound", "remove again");
                    (await fs.SendAsync(HttpMethod.Delete, "/objects/root/entries?name=rm&expectKind=Directory", null, ct)).Expect(204, "rmdir");
                    (await fs.SendAsync(HttpMethod.Delete, "/objects/root/entries", null, ct)).Expect(400, "no name");
                }),

                Case("T-FSAPI-15", "Names that cannot be keys are refused with InvalidKey (F15)", async (fs, ct) =>
                {
                    (await fs.CreateAsync("root", "{\"Name\":\"..\",\"Kind\":\"File\"}", ct)).ExpectError(400, "InvalidKey", "dot-dot");
                    (await fs.CreateAsync("root", "{\"Path\":\"a//b\",\"Kind\":\"File\",\"CreateParents\":true}", ct)).ExpectError(400, "InvalidKey", "empty part");
                    (await fs.CreateAsync("root", "{\"Name\":\"" + new string('x', 256) + "\",\"Kind\":\"File\"}", ct)).ExpectError(400, "InvalidKey", "long name");
                    await fs.NewFileAsync("ok.txt", ct);
                    (await fs.PostAsync("/rename", "{\"SourcePath\":\"ok.txt\",\"TargetPath\":\"x/./y\"}", ct)).ExpectError(400, "InvalidKey", "rename to a dot part");
                }),

                Case("T-FSAPI-16", "Malformed requests: unknown fields, bad JSON, missing offset, Name and Path together", async (fs, ct) =>
                {
                    (await fs.CreateAsync("root", "{\"Name\":\"a\",\"Kind\":\"File\",\"Bogus\":1}", ct)).Expect(400, "unknown field");
                    FsApiReply number = (await fs.CreateAsync("root", "{\"Name\":\"a\",\"Kind\":\"File\",\"Mode\":644}", ct)).Expect(400, "a mode that is a number");
                    Check.True(number.Str("Message")!.Contains("Mode must be a string, in quotes: \"644\"", StringComparison.Ordinal), "a mode that is a number" + ": " + number.Str("Message"));
                    FsApiReply paths = (await fs.PostAsync("/delete", "{\"Entries\":[\"a\"]}", ct)).Expect(400, "entries that are not objects");
                    Check.True(paths.Str("Message")!.Contains("Entries must be a list of objects with ", StringComparison.Ordinal), "entries that are not objects" + ": " + paths.Str("Message"));
                    FsApiReply member = (await fs.PostAsync("/delete", "{\"Entries\":[{\"Pathh\":\"a\"}]}", ct)).Expect(400, "a misspelled member of an entry");
                    Check.True(member.Str("Message")!.Contains("Pathh: unknown member", StringComparison.Ordinal), "a misspelled member of an entry" + ": " + member.Str("Message"));
                    (await fs.CreateAsync("root", "{\"Name\":", ct)).Expect(400, "bad JSON");
                    (await fs.CreateAsync("root", "{\"Name\":\"a\",\"Path\":\"b\",\"Kind\":\"File\"}", ct)).Expect(400, "name and path");
                    (await fs.CreateAsync("root", "{\"Name\":\"a\",\"Kind\":\"Door\"}", ct)).Expect(400, "unknown kind");
                    long id = await fs.NewFileAsync("w.bin", ct);
                    using (HttpRequestMessage put = new HttpRequestMessage(HttpMethod.Put, fs.Base() + "/objects/" + id + "/data"))
                    {
                        put.Content = new ByteArrayContent(new byte[] { 1 });
                        Check.Equal(400, (int)(await fs.Http.SendAsync(put, ct)).StatusCode, "write without offset");
                    }
                    (await fs.PostAsync("/rename", "{\"SourcePath\":\"w.bin\"}", ct)).Expect(400, "rename without a target");
                    (await fs.GetAsync("/objects/" + id + "/data?count=-1", ct)).Expect(400, "negative count");
                }),

                Case("T-FSAPI-17", "Data routes on a folder answer IsADirectory", async (fs, ct) =>
                {
                    long folder = await fs.NewFolderAsync("d", ct);
                    (await fs.GetAsync("/objects/" + folder + "/data", ct)).ExpectError(409, "IsADirectory", "read a folder");
                    (await fs.WriteAsync(folder, 0, new byte[] { 1 }, true, ct)).ExpectError(409, "IsADirectory", "write a folder");
                }),

                Case("T-FSAPI-18", "If-Match on writes and PATCH: a stale ETag answers 412 PreconditionFailed", async (fs, ct) =>
                {
                    long id = await fs.NewFileAsync("cond.txt", ct);
                    (await fs.WriteAsync(id, 0, Encoding.ASCII.GetBytes("v1"), true, ct)).Expect(200, "write v1");
                    string etag = (await fs.GetAsync("/objects/" + id, ct)).Expect(200, "stat").Str("ETag")!;
                    (await fs.WriteAsync(id, 0, Encoding.ASCII.GetBytes("v2"), true, ct, etag)).Expect(200, "matching etag");
                    (await fs.WriteAsync(id, 0, Encoding.ASCII.GetBytes("v3"), true, ct, etag)).ExpectError(412, "PreconditionFailed", "stale etag");
                    Dictionary<string, string> headers = new Dictionary<string, string> { { "If-Match", etag } };
                    (await fs.SendAsync(HttpMethod.Patch, "/objects/" + id, "{\"Mode\":\"0640\"}", ct, headers)).ExpectError(412, "PreconditionFailed", "stale etag on PATCH");
                }),

                Case("T-FSAPI-19", "Objects written over the object route appear as files; structured values as StructuredValue", async (fs, ct) =>
                {
                    await PutObjectAsync(fs, "docs/readme.md", "# hi", ct);
                    FsApiReply page = (await fs.GetAsync("/objects/root/entries?includeAttributes=true", ct)).Expect(200, "list root");
                    Check.True(Names(page).Split(',').Contains("docs"), "implicit folder listed");
                    FsApiReply r = (await fs.GetAsync("/resolve?path=docs/readme.md", ct)).Expect(200, "resolve");
                    Check.Equal(4L, r.Json.GetProperty("Object").GetProperty("SizeBytes").GetInt64(), "size");
                    using (HttpContent body = new StringContent("{\"ValueType\":\"Hash\",\"Value\":{\"a\":\"1\"}}", Encoding.UTF8, "application/json"))
                    {
                        HttpResponseMessage w = await fs.Http.PostAsync("/v1.0/containers/" + fs.Container + "/object?key=docs/h", body, ct);
                        Check.True((int)w.StatusCode < 300, "hash write " + (int)w.StatusCode);
                    }
                    FsApiReply h = (await fs.GetAsync("/resolve?path=docs/h", ct)).Expect(200, "resolve hash");
                    Check.Equal("StructuredValue", h.Json.GetProperty("Object").GetProperty("Kind").GetString(), "structured kind");
                    Check.Equal("Hash", h.Json.GetProperty("Object").GetProperty("ValueType").GetString(), "value type");
                }),

                Case("T-FSAPI-20", "A missing container answers 404 NotFound on every route", async (fs, ct) =>
                {
                    FsApiClient none = new FsApiClient(fs.Http, "fsapi-missing-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                    (await none.GetAsync("/resolve?path=", ct)).Expect(404, "resolve");
                    (await none.GetAsync("/objects/root/entries", ct)).Expect(404, "list");
                    (await none.CreateAsync("root", "{\"Name\":\"a\",\"Kind\":\"File\"}", ct)).Expect(404, "create");
                }),

                Case("T-FSAPI-21", "State: a lock conflicts across clients with LockConflict and its holder; release frees it", async (fs, ct) =>
                {
                    long id = await fs.NewFileAsync("locked.bin", ct);
                    (await fs.PostAsync("/state/clients", "{\"ClientId\":\"c1\",\"Owner\":\"o1\"}", ct)).Expect(201, "client 1");
                    (await fs.PostAsync("/state/clients", "{\"ClientId\":\"c2\",\"Owner\":\"o2\"}", ct)).Expect(201, "client 2");
                    FsApiReply first = (await fs.PostAsync("/state/locks", "{\"ObjectId\":" + id + ",\"ClientId\":\"c1\",\"Owner\":\"o1\",\"Offset\":0,\"Length\":100,\"Type\":\"Write\"}", ct)).Expect(201, "lock");
                    FsApiReply conflict = (await fs.PostAsync("/state/locks", "{\"ObjectId\":" + id + ",\"ClientId\":\"c2\",\"Owner\":\"o2\",\"Offset\":50,\"Length\":10,\"Type\":\"Read\"}", ct)).ExpectError(409, "LockConflict", "conflict");
                    Check.True(conflict.Json.GetProperty("Context").TryGetProperty("Holder", out JsonElement _), "holder in context");
                    (await fs.PostAsync("/state/locks", "{\"ObjectId\":" + id + ",\"ClientId\":\"c2\",\"Owner\":\"o2\",\"Offset\":100,\"Length\":10,\"Type\":\"Write\"}", ct)).Expect(201, "no overlap");
                    (await fs.SendAsync(HttpMethod.Delete, "/state/locks/" + Uri.EscapeDataString(first.Str("LockId")!), null, ct)).Expect(204, "release");
                    (await fs.PostAsync("/state/locks", "{\"ObjectId\":" + id + ",\"ClientId\":\"c2\",\"Owner\":\"o2\",\"Offset\":50,\"Length\":10,\"Type\":\"Read\"}", ct)).Expect(201, "after release");
                    (await fs.PostAsync("/state/clients/c1/renew?owner=o1", "", ct)).Expect(200, "renew");
                }),

                Case("T-FSAPI-22", "State: share modes refuse a conflicting open; a delegation is granted and returned", async (fs, ct) =>
                {
                    long id = await fs.NewFileAsync("shared.bin", ct);
                    (await fs.PostAsync("/state/clients", "{\"ClientId\":\"s1\",\"Owner\":\"o1\",\"Protocol\":\"Smb\"}", ct)).Expect(201, "client 1");
                    (await fs.PostAsync("/state/clients", "{\"ClientId\":\"s2\",\"Owner\":\"o2\",\"Protocol\":\"Smb\"}", ct)).Expect(201, "client 2");
                    FsApiReply open = (await fs.PostAsync("/state/opens", "{\"ObjectId\":" + id + ",\"ClientId\":\"s1\",\"Owner\":\"o1\",\"Access\":\"Read\",\"Deny\":\"Write\"}", ct)).Expect(201, "open denying writers");
                    (await fs.PostAsync("/state/opens", "{\"ObjectId\":" + id + ",\"ClientId\":\"s2\",\"Owner\":\"o2\",\"Access\":\"Write\",\"Deny\":\"None\"}", ct)).ExpectError(409, "ShareModeConflict", "writer refused");
                    (await fs.PostAsync("/state/opens", "{\"ObjectId\":" + id + ",\"ClientId\":\"s2\",\"Owner\":\"o2\",\"Access\":\"Read\",\"Deny\":\"None\"}", ct)).Expect(201, "reader allowed");
                    (await fs.SendAsync(HttpMethod.Delete, "/state/opens/" + Uri.EscapeDataString(open.Str("OpenId")!), null, ct)).Expect(204, "close");
                    long other = await fs.NewFileAsync("deleg.bin", ct);
                    long folderOf = await fs.NewFolderAsync("deleg-dir", ct);
                    FsApiReply grant = (await fs.PostAsync("/state/grants", "{\"ObjectId\":" + other + ",\"ClientId\":\"s1\",\"Kind\":\"WriteDelegation\"}", ct)).Expect(201, "write delegation");
                    Check.Equal("WriteDelegation", grant.Str("Kind"), "kind");
                    (await fs.PostAsync("/state/grants", "{\"ObjectId\":" + folderOf + ",\"ClientId\":\"s1\",\"Kind\":\"ReadDelegation\"}", ct)).ExpectError(409, "IsADirectory", "no delegation on a folder");
                    (await fs.SendAsync(HttpMethod.Delete, "/state/grants/" + Uri.EscapeDataString(grant.Str("GrantId")!), null, ct)).Expect(204, "return");
                }),

                Case("T-FSAPI-23", "OpenAPI lists every filesystem route under the Files tag", async (fs, ct) =>
                {
                    string doc = await fs.Http.GetStringAsync("/openapi.json", ct);
                    using (JsonDocument json = JsonDocument.Parse(doc))
                    {
                        JsonElement paths = json.RootElement.GetProperty("paths");
                        string[] expected = new string[]
                        {
                            "/v1.0/containers/{container}/fs/resolve",
                            "/v1.0/containers/{container}/fs/objects/{id}",
                            "/v1.0/containers/{container}/fs/objects/{id}/entries",
                            "/v1.0/containers/{container}/fs/objects/{id}/entries/enumerate",
                            "/v1.0/containers/{container}/fs/objects/{id}/data",
                            "/v1.0/containers/{container}/fs/objects/{id}/commit",
                            "/v1.0/containers/{container}/fs/rename",
                            "/v1.0/containers/{container}/fs/delete",
                            "/v1.0/containers/{container}/fs/delete/{jobId}",
                            "/v1.0/containers/{container}/fs/zip",
                            "/v1.0/containers/{container}/fs/link",
                            "/v1.0/containers/{container}/fs/state/locks",
                            "/v1.0/containers/{container}/fs/state/locks/{lockId}"
                        };
                        foreach (string p in expected) Check.True(paths.TryGetProperty(p, out JsonElement _), "OpenAPI has " + p);
                        Check.True(paths.GetProperty("/v1.0/containers/{container}/fs/objects/{id}").TryGetProperty("patch", out JsonElement _), "PATCH documented");
                        Check.True(json.RootElement.GetProperty("components").GetProperty("schemas").TryGetProperty("FileObject", out JsonElement _), "FileObject schema");
                    }
                }),

                Case("T-FSAPI-24", "A case-insensitive container refuses a name that differs only in case (F14)", async (fs, ct) =>
                {
                    FsApiClient ci = await FsApiClient.CreateAsync(fs.Http, "\"NameCase\":\"Insensitive\"", ct);
                    await ci.NewFileAsync("Report.txt", ct);
                    (await ci.CreateAsync("root", "{\"Name\":\"report.TXT\",\"Kind\":\"File\"}", ct)).ExpectError(409, "NameCaseConflict", "case conflict");
                    Check.True((await ci.CreateAsync("root", "{\"Name\":\"report.TXT\",\"Kind\":\"File\"}", ct)).Str("Message")!.EndsWith("Use the spelling that is there, or another name.", StringComparison.Ordinal), "what to do about it");
                    await ci.NewFileAsync("other.txt", ct);
                    (await ci.PostAsync("/rename", "{\"SourcePath\":\"other.txt\",\"TargetPath\":\"REPORT.TXT\"}", ct)).Expect(409, "rename onto another spelling");
                    FsApiReply r = (await ci.GetAsync("/resolve?path=Report.txt", ct)).Expect(200, "lookup by the stored spelling");
                    Check.Equal("Report.txt", r.Str("Name"), "stored case kept");
                }),

                Case("T-FSAPI-25", "A name that could never exist is refused before the lookup: a long part is 400, a long key 413", async (fs, ct) =>
                {
                    string longPart = new string('n', 256);
                    string longKey = String.Join("/", new string('d', 200), new string('d', 200), new string('d', 200), new string('d', 200), new string('d', 200), new string('f', 200));
                    long folder = await fs.NewFolderAsync("v", ct);
                    long file = await fs.NewFileAsync("v/ok.txt", ct);
                    (await fs.GetAsync("/resolve?path=v/" + longPart, ct)).ExpectError(400, "InvalidKey", "resolve a long part");
                    (await fs.GetAsync("/resolve?path=" + longKey, ct)).ExpectError(413, "TooLarge", "resolve a long key");
                    (await fs.SendAsync(HttpMethod.Delete, "/objects/" + folder + "/entries?name=" + longPart, null, ct)).ExpectError(400, "InvalidKey", "remove a long part");
                    (await fs.PostAsync("/rename", "{\"SourcePath\":\"v/" + longPart + "\",\"TargetPath\":\"v/x.txt\"}", ct)).ExpectError(400, "InvalidKey", "rename from a long part");
                    (await fs.PostAsync("/rename", "{\"SourcePath\":\"v/ok.txt\",\"TargetPath\":\"" + longKey + "\"}", ct)).ExpectError(413, "TooLarge", "rename to a long key");
                    (await fs.PostAsync("/link", "{\"ObjectId\":" + file + ",\"TargetPath\":\"" + longKey + "\"}", ct)).ExpectError(413, "TooLarge", "link to a long key");
                    (await fs.GetAsync("/resolve?path=v/ok.txt", ct)).Expect(200, "the file is where it was");
                })
            };

            cases.InsertRange(7, ListingCases());
            cases.AddRange(BatchCases());
            return new TestSuiteDescriptor(SuiteId, "Node filesystem REST API (FP6)", cases);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string id, string name, Func<FsApiClient, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(SuiteId, id, id + " " + name, async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                FsApiClient fs = await FsApiClient.CreateAsync(server.Client, null, ct).ConfigureAwait(false);
                await body(fs, ct).ConfigureAwait(false);
            });
        }

        private static async Task PutObjectAsync(FsApiClient fs, string key, string text, CancellationToken token)
        {
            using (HttpContent content = new StringContent(text, Encoding.UTF8, "text/plain"))
            {
                HttpResponseMessage response = await fs.Http.PutAsync("/v1.0/containers/" + fs.Container + "/object?key=" + Uri.EscapeDataString(key), content, token).ConfigureAwait(false);
                if ((int)response.StatusCode >= 300) throw new InvalidOperationException("PUT object " + key + " answered " + (int)response.StatusCode);
            }
        }

        private static string Names(FsApiReply page)
        {
            return String.Join(",", page.Json.GetProperty("Objects").EnumerateArray().Select(e => e.GetProperty("Name").GetString()));
        }

        private static string? Header(HttpResponseMessage response, string name)
        {
            if (response.Headers.TryGetValues(name, out IEnumerable<string>? values)) return values.FirstOrDefault();
            if (response.Content.Headers.TryGetValues(name, out IEnumerable<string>? content)) return content.FirstOrDefault();
            return null;
        }

        #endregion
    }
}
