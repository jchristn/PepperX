namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.WebSockets;
    using System.Security.Cryptography;
    using System.Text;
    using System.Text.Json;
    using System.Text.RegularExpressions;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.Runtime;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Models;
    using PepperX.Core.Services;
    using PepperX.Server.Api.Websockets;
    using Test.Shared.FileProtocols;
    using Touchstone.Core;

    /// <summary>
    /// archive/FILE_PROTOCOLS_PLAN.md FP4.8: the object view of file-written content. A container written the way a file client writes
    /// (folders, partial writes, holes, truncation, modes, links; <see cref="FileTree"/>) by every registered
    /// <see cref="IFileTreeWriter"/> is listed and read over S3, REST, WebSockets, and MCP, with its attributes, entity tags and
    /// conditional requests (FP4.3), events (FP4.4), snapshots and clones (FP4.5), and backups (FP4.6). Runs on the Durable
    /// target and, retargeted, on Memory.
    /// </summary>
    public static class FsObjectViewSuite
    {
        #region Public-Members

        /// <summary>
        /// Cases that do not run on the Memory target, with the reason.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, string> MemorySkips = new Dictionary<string, string>
        {
            ["BackupsCarryFileContent"] = "Backups are a Durable-mode feature (BACKUPS.md, Memory mode)."
        };

        #endregion

        #region Private-Members

        private const string SuiteId = "FsObjectView";
        private static readonly Regex _ChangeCounterEtag = new Regex("^[0-9a-f]{32}-0$", RegexOptions.CultureInvariant);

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
                return new TestSuiteDescriptor(SuiteId, "Object view of file content (FP4)", new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(SuiteId, "Unavailable", "Object view of file content (database unavailable)", _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable")
                });
            }

            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Case("ListingsMatchTree", "FP4.2: ListObjectsV2 (paged, delimiter, prefix, StartAfter, encoding-type url), ListObjects with markers, ListObjectVersions, and REST listing of a file-written container match the tree", ListingsAsync),
                Case("ReadsMatchTree", "FP4.1: every key of a file-written container reads byte for byte over S3 and REST, ranges across piece boundaries and holes too, and over WebSockets and MCP", ReadsAsync),
                Case("AttributesEverywhere", "FP4.1, FP4.7: file attributes (mode, object ID, link count) are the same over S3 and REST headers, REST metadata, WebSockets, and MCP", AttributesAsync),
                Case("EntityTags", "FP4.3: a piece list's ETag is its change-counter tag on every surface, moves with each content commit and not with attributes, tags, or compaction, and drives If-Match and If-None-Match", EntityTagsAsync),
                Case("CopyAndMultipart", "FP4.1: CopyObject of a piece list, a multipart object read whole and by part, and a partial write into a multipart object", CopyAndMultipartAsync),
                Case("EventsForEveryChange", "FP4.4: commits, attribute changes, links, and removes publish events with the full key; compaction publishes none", EventsAsync),
                Case("SnapshotsCaptureFileContent", "FP4.5: a snapshot of file-written content reads in place after later writes, a snapshot taken while writes are buffered holds the committed content, and rollback and clones restore it", SnapshotsAsync),
                Case("BackupsCarryFileContent", "FP4.6: a backup (export format 3) of file-written content restores byte for byte with modes, symbolic links, hard links, and (in place) object IDs", BackupsAsync)
            };
            return new TestSuiteDescriptor(SuiteId, "Object view of file content (FP4)", cases);
        }

        #endregion

        #region Private-Methods-Cases

        private static TestCaseDescriptor Case(string id, string name, Func<SeededContainer, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(SuiteId, id, name, async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                foreach (IFileTreeWriter writer in FileTreeWriters.All(server))
                {
                    await using (writer)
                    {
                        SeededContainer seeded = await SeededContainer.CreateAsync(server, writer, ct).ConfigureAwait(false);
                        try
                        {
                            await body(seeded, ct).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            throw new InvalidOperationException("With the " + writer.Name + " writer: " + ex.Message, ex);
                        }
                        finally
                        {
                            await seeded.DeleteAsync(ct).ConfigureAwait(false);
                        }
                    }
                }
            });
        }

        private static async Task ListingsAsync(SeededContainer s, CancellationToken ct)
        {
            FileTreeExpectation e = s.Expected;
            using (AmazonS3Client s3 = NewS3(s.Server))
            {
                // Paged with continuation tokens, three keys a page.
                List<string> listed = new List<string>();
                string? continuation = null;
                do
                {
                    ListObjectsV2Response page = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = s.Name, MaxKeys = 3, ContinuationToken = continuation }, ct).ConfigureAwait(false);
                    foreach (S3Object o in page.S3Objects ?? new List<S3Object>())
                    {
                        listed.Add(o.Key);
                        Check.Equal(e.Objects[o.Key].LongLength, o.Size ?? -1, "listed size of " + o.Key);
                        Check.False(String.IsNullOrEmpty(o.ETag), "listed ETag of " + o.Key);
                    }
                    continuation = page.IsTruncated == true ? page.NextContinuationToken : null;
                }
                while (continuation != null);
                CheckKeys(e.SortedKeys(), listed, "ListObjectsV2 paged");

                // A delimiter at the root and inside folders.
                foreach (string prefix in new string[] { String.Empty, "a/", "docs/", "a b/", "emptydir/" })
                {
                    List<string> expectedPrefixes;
                    List<string> expectedKeys = e.DelimitedKeys(prefix, "/", out expectedPrefixes);
                    ListObjectsV2Response d = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = s.Name, Prefix = prefix, Delimiter = "/" }, ct).ConfigureAwait(false);
                    CheckKeys(expectedKeys, (d.S3Objects ?? new List<S3Object>()).Select(o => o.Key).ToList(), "delimiter listing of '" + prefix + "' keys");
                    CheckKeys(expectedPrefixes, d.CommonPrefixes ?? new List<string>(), "delimiter listing of '" + prefix + "' common prefixes");
                }

                // StartAfter and a prefix.
                List<string> all = e.SortedKeys();
                ListObjectsV2Response after = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = s.Name, StartAfter = "a/" }, ct).ConfigureAwait(false);
                CheckKeys(all.Where(k => String.CompareOrdinal(k, "a/") > 0).ToList(), (after.S3Objects ?? new List<S3Object>()).Select(o => o.Key).ToList(), "StartAfter a/");
                ListObjectsV2Response prefixed = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = s.Name, Prefix = "docs/" }, ct).ConfigureAwait(false);
                CheckKeys(e.SortedKeys("docs/"), (prefixed.S3Objects ?? new List<S3Object>()).Select(o => o.Key).ToList(), "prefix docs/");

                // encoding-type url: keys come back form-encoded (a space as '+', non-ASCII letters as UTF-8 escapes); this SDK
                // leaves them encoded, so decode them here.
                ListObjectsV2Response encoded = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = s.Name, Encoding = EncodingType.Url }, ct).ConfigureAwait(false);
                CheckKeys(all, (encoded.S3Objects ?? new List<S3Object>()).Select(o => WebUtility.UrlDecode(o.Key)).ToList(), "encoding-type url");
                Check.True((encoded.S3Objects ?? new List<S3Object>()).Any(o => o.Key == "a+b/space.txt"), "a space is encoded as '+'");

                // Version 1 with markers.
                List<string> v1 = new List<string>();
                string? marker = null;
                while (true)
                {
                    ListObjectsResponse page = await s3.ListObjectsAsync(new ListObjectsRequest { BucketName = s.Name, MaxKeys = 4, Marker = marker }, ct).ConfigureAwait(false);
                    List<S3Object> objects = page.S3Objects ?? new List<S3Object>();
                    v1.AddRange(objects.Select(o => o.Key));
                    if (page.IsTruncated != true || objects.Count == 0) break;
                    marker = objects[objects.Count - 1].Key;
                }
                CheckKeys(all, v1, "ListObjects with markers");

                // Versions of an unversioned container: one null version per key, under every name of a hard-linked file.
                ListVersionsResponse versions = await s3.ListVersionsAsync(new ListVersionsRequest { BucketName = s.Name }, ct).ConfigureAwait(false);
                List<S3ObjectVersion> listedVersions = versions.Versions ?? new List<S3ObjectVersion>();
                CheckKeys(all, listedVersions.Select(v => v.Key).ToList(), "ListObjectVersions");
                Check.True(listedVersions.All(v => v.VersionId == "null" && v.IsLatest == true), "every version is the null version and latest");
            }

            // REST lists the same keys, in the same order. One page in key order walks the names.
            List<string> rest = new List<string>();
            using (HttpResponseMessage page = await s.Server.Client.PostAsync("/v1.0/containers/" + s.Name + "/objects/enumerate", Json("{\"MaxResults\":1000,\"Ordering\":\"KeyAscending\"}"), ct).ConfigureAwait(false))
            {
                Check.Equal(HttpStatusCode.OK, page.StatusCode, "REST enumerate");
                JsonElement root = JsonDocument.Parse(await page.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).RootElement;
                foreach (JsonElement o in root.GetProperty("Objects").EnumerateArray()) rest.Add(o.GetProperty("Key").GetString()!);
            }
            CheckKeys(e.SortedKeys(), rest, "REST enumerate in key order");

            // The other orders list every name too: key order from a Skip on, and creation order in pages of two, so that a page can
            // end between two names of one object.
            foreach (int skip in new int[] { 1, 3 })
            {
                JsonElement root = await EnumerateAsync(s, "{\"MaxResults\":1000,\"Skip\":" + skip + ",\"Ordering\":\"KeyAscending\"}", ct).ConfigureAwait(false);
                CheckKeys(e.SortedKeys().Skip(skip).ToList(), root.GetProperty("Objects").EnumerateArray().Select(o => o.GetProperty("Key").GetString()!).ToList(), "REST enumerate in key order after " + skip);
                Check.Equal((long)e.SortedKeys().Count, root.GetProperty("TotalRecords").GetInt64(), "the total counts names");
            }
            foreach (string order in new string[] { "CreatedAscending", "CreatedDescending" })
            {
                List<string> paged = new List<string>();
                string? token = null;
                for (int i = 0; i < 100; i++)
                {
                    JsonElement root = await EnumerateAsync(s, "{\"MaxResults\":2,\"Ordering\":\"" + order + "\"" + (token != null ? ",\"ContinuationToken\":" + JsonSerializer.Serialize(token) : String.Empty) + "}", ct).ConfigureAwait(false);
                    paged.AddRange(root.GetProperty("Objects").EnumerateArray().Select(o => o.GetProperty("Key").GetString()!));
                    token = root.TryGetProperty("ContinuationToken", out JsonElement next) ? next.GetString() : null;
                    if (String.IsNullOrEmpty(token)) break;
                }
                List<string> sorted = new List<string>(paged);
                sorted.Sort(StringComparer.Ordinal);
                List<string> expected = e.SortedKeys().ToList();
                expected.Sort(StringComparer.Ordinal);
                CheckKeys(expected, sorted, "REST enumerate in " + order + " order, two at a time");
            }
        }

        private static async Task<JsonElement> EnumerateAsync(SeededContainer s, string body, CancellationToken ct)
        {
            using (HttpResponseMessage page = await s.Server.Client.PostAsync("/v1.0/containers/" + s.Name + "/objects/enumerate", Json(body), ct).ConfigureAwait(false))
            {
                string text = await page.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.Equal(HttpStatusCode.OK, page.StatusCode, "REST enumerate: " + text);
                return JsonDocument.Parse(text).RootElement.Clone();
            }
        }

        private static async Task ReadsAsync(SeededContainer s, CancellationToken ct)
        {
            FileTreeExpectation e = s.Expected;
            using (AmazonS3Client s3 = NewS3(s.Server))
            {
                foreach (KeyValuePair<string, byte[]> pair in e.Objects)
                {
                    byte[] viaS3 = await S3BytesAsync(s3, s.Name, pair.Key, null, ct).ConfigureAwait(false);
                    SameBytes(pair.Value, viaS3, "S3 GetObject of " + pair.Key);
                    using (HttpResponseMessage get = await s.Server.Client.GetAsync(RestObject(s.Name, pair.Key), ct).ConfigureAwait(false))
                    {
                        Check.Equal(HttpStatusCode.OK, get.StatusCode, "REST GET of " + pair.Key);
                        SameBytes(pair.Value, await get.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false), "REST GET of " + pair.Key);
                    }
                    GetObjectMetadataResponse head = await s3.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = s.Name, Key = pair.Key }, ct).ConfigureAwait(false);
                    Check.Equal(pair.Value.LongLength, head.ContentLength, "HeadObject length of " + pair.Key);
                }

                // Ranges across a piece boundary, across the small write's two pieces, into the hole, and the tail.
                byte[] big = e.Objects[e.FragmentedKey];
                foreach (long[] range in new long[][] { new long[] { e.PieceBytes - 150, e.PieceBytes + 300 }, new long[] { 0, 99 }, new long[] { big.LongLength - 1500, big.LongLength - 1 } })
                {
                    byte[] part = await S3BytesAsync(s3, s.Name, e.FragmentedKey, new ByteRange(range[0], range[1]), ct).ConfigureAwait(false);
                    SameBytes(big.Skip((int)range[0]).Take((int)(range[1] - range[0] + 1)).ToArray(), part, "range " + range[0] + "-" + range[1] + " of " + e.FragmentedKey);
                }
                byte[] sparse = e.Objects[e.SparseKey];
                byte[] hole = await S3BytesAsync(s3, s.Name, e.SparseKey, new ByteRange(1000, 1999), ct).ConfigureAwait(false);
                Check.True(hole.Length == 1000 && hole.All(b => b == 0), "a range inside the hole reads zeros");
                byte[] edge = await S3BytesAsync(s3, s.Name, e.SparseKey, new ByteRange(1499990, sparse.LongLength - 1), ct).ConfigureAwait(false);
                SameBytes(sparse.Skip(1499990).ToArray(), edge, "a range across the end of the hole");
            }

            using (HttpRequestMessage ranged = new HttpRequestMessage(HttpMethod.Get, RestObject(s.Name, e.FragmentedKey)))
            {
                ranged.Headers.TryAddWithoutValidation("Range", "bytes=" + (e.PieceBytes - 10) + "-" + (e.PieceBytes + 9));
                using (HttpResponseMessage r = await s.Server.Client.SendAsync(ranged, ct).ConfigureAwait(false))
                {
                    Check.Equal(HttpStatusCode.PartialContent, r.StatusCode, "REST range");
                    SameBytes(e.Objects[e.FragmentedKey].Skip(e.PieceBytes - 10).Take(20).ToArray(), await r.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false), "REST range bytes");
                }
            }

            foreach (string key in new string[] { e.InlineKey, "docs/short.txt", "docs/latest", "a/d/e.txt" })
            {
                JsonElement ws = await WsReadAsync(s.Server, s.Name, key, ct).ConfigureAwait(false);
                SameBytes(e.Objects[key], Convert.FromBase64String(ws.GetProperty("DataBase64").GetString() ?? String.Empty), "WebSocket read of " + key);
                JsonElement mcp = await McpAsync("pepperx_object_read", "{\"container\":\"" + s.Name + "\",\"key\":" + JsonSerializer.Serialize(key) + "}", ct).ConfigureAwait(false);
                SameBytes(e.Objects[key], Convert.FromBase64String(Prop(mcp, "DataBase64").GetString() ?? String.Empty), "MCP read of " + key);
            }
        }

        private static async Task AttributesAsync(SeededContainer s, CancellationToken ct)
        {
            FileTreeExpectation e = s.Expected;
            FsNamespaceService names = s.Server.Server.Namespace!;
            foreach (KeyValuePair<string, string> mode in e.Modes)
            {
                FsEntry entry = (await names.LookupAsync(s.Name, mode.Key, ct).ConfigureAwait(false))!;
                string oid = entry.ObjectId.ToString(System.Globalization.CultureInfo.InvariantCulture);
                using (AmazonS3Client s3 = NewS3(s.Server))
                {
                    // The SDK does not surface unknown response headers, so HEAD through a presigned URL.
                    string url = await s3.GetPreSignedURLAsync(new GetPreSignedUrlRequest { BucketName = s.Name, Key = mode.Key, Verb = HttpVerb.HEAD, Protocol = Protocol.HTTP, Expires = DateTime.UtcNow.AddMinutes(5) }).ConfigureAwait(false);
                    using (HttpClient raw = new HttpClient())
                    using (HttpRequestMessage headRequest = new HttpRequestMessage(HttpMethod.Head, url))
                    using (HttpResponseMessage head = await raw.SendAsync(headRequest, ct).ConfigureAwait(false))
                    {
                        Check.Equal(HttpStatusCode.OK, head.StatusCode, "S3 HeadObject of " + mode.Key);
                        Check.Equal(mode.Value, Header(head, "x-pepperx-file-mode"), "S3 HeadObject mode of " + mode.Key);
                        Check.Equal(oid, Header(head, "x-pepperx-object-id"), "S3 HeadObject object ID of " + mode.Key);
                    }
                }
                using (HttpRequestMessage headRequest = new HttpRequestMessage(HttpMethod.Head, RestObject(s.Name, mode.Key)))
                using (HttpResponseMessage head = await s.Server.Client.SendAsync(headRequest, ct).ConfigureAwait(false))
                {
                    Check.Equal(mode.Value, Header(head, "x-pepperx-file-mode"), "REST HEAD mode of " + mode.Key);
                    Check.Equal(oid, Header(head, "x-pepperx-object-id"), "REST HEAD object ID of " + mode.Key);
                }
                JsonElement meta = JsonDocument.Parse(await s.Server.Client.GetStringAsync(RestObject(s.Name, mode.Key).Replace("/object?", "/object/metadata?"), ct).ConfigureAwait(false)).RootElement;
                Check.Equal(mode.Value, meta.GetProperty("FileAttributes").GetProperty("Mode").GetString(), "REST metadata mode");
                Check.Equal(entry.ObjectId, meta.GetProperty("FileAttributes").GetProperty("ObjectId").GetInt64(), "REST metadata object ID");

                JsonElement ws = await WsReadAsync(s.Server, s.Name, mode.Key, ct).ConfigureAwait(false);
                Check.Equal(mode.Value, ws.GetProperty("FileAttributes").GetProperty("Mode").GetString(), "WebSocket read mode");
                Check.Equal(entry.ObjectId, ws.GetProperty("FileAttributes").GetProperty("ObjectId").GetInt64(), "WebSocket read object ID");
                Check.False(String.IsNullOrEmpty(ws.GetProperty("Etag").GetString()), "WebSocket read has the ETag");

                JsonElement mcp = await McpAsync("pepperx_object_read", "{\"container\":\"" + s.Name + "\",\"key\":" + JsonSerializer.Serialize(mode.Key) + "}", ct).ConfigureAwait(false);
                Check.Equal(mode.Value, Prop(Prop(mcp, "FileAttributes"), "Mode").GetString(), "MCP read mode");
                JsonElement mcpMeta = await McpAsync("pepperx_object_read_metadata", "{\"container\":\"" + s.Name + "\",\"key\":" + JsonSerializer.Serialize(mode.Key) + "}", ct).ConfigureAwait(false);
                Check.Equal(entry.ObjectId, Prop(Prop(mcpMeta, "FileAttributes"), "ObjectId").GetInt64(), "MCP metadata object ID");
            }

            // A file written over a file protocol has the default file mode, like any object written without attributes.
            JsonElement plain = JsonDocument.Parse(await s.Server.Client.GetStringAsync(RestObject(s.Name, "a/c").Replace("/object?", "/object/metadata?"), ct).ConfigureAwait(false)).RootElement;
            Check.Equal("0644", plain.GetProperty("FileAttributes").GetProperty("Mode").GetString(), "default file mode");

            foreach (KeyValuePair<string, string> link in e.HardLinks)
            {
                FsEntry first = (await names.LookupAsync(s.Name, link.Value, ct).ConfigureAwait(false))!;
                FsEntry second = (await names.LookupAsync(s.Name, link.Key, ct).ConfigureAwait(false))!;
                Check.Equal(first.ObjectId, second.ObjectId, "a hard link names the same object");
                JsonElement linkMeta = JsonDocument.Parse(await s.Server.Client.GetStringAsync(RestObject(s.Name, link.Key).Replace("/object?", "/object/metadata?"), ct).ConfigureAwait(false)).RootElement;
                Check.Equal(2, linkMeta.GetProperty("FileAttributes").GetProperty("LinkCount").GetInt32(), "link count over REST");
                using (AmazonS3Client s3 = NewS3(s.Server))
                {
                    GetObjectMetadataResponse a = await s3.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = s.Name, Key = link.Key }, ct).ConfigureAwait(false);
                    GetObjectMetadataResponse b = await s3.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = s.Name, Key = link.Value }, ct).ConfigureAwait(false);
                    Check.Equal(b.ETag, a.ETag, "both names report one ETag");
                }
            }
        }

        private static async Task EntityTagsAsync(SeededContainer s, CancellationToken ct)
        {
            FileTreeExpectation e = s.Expected;
            string key = e.FragmentedKey;
            using (AmazonS3Client s3 = NewS3(s.Server))
            {
                string e1 = Unquote((await s3.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = s.Name, Key = key }, ct).ConfigureAwait(false)).ETag);
                Check.True(_ChangeCounterEtag.IsMatch(e1), "a piece list's ETag is the change-counter tag: " + e1);
                using (GetObjectResponse get = await s3.GetObjectAsync(new GetObjectRequest { BucketName = s.Name, Key = key }, ct).ConfigureAwait(false))
                {
                    Check.Equal(e1, Unquote(get.ETag), "GetObject reports the same ETag");
                }
                ListObjectsV2Response listed = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = s.Name, Prefix = key }, ct).ConfigureAwait(false);
                Check.Equal(e1, Unquote(listed.S3Objects![0].ETag), "the listing reports the same ETag");
                using (HttpRequestMessage headRequest = new HttpRequestMessage(HttpMethod.Head, RestObject(s.Name, key)))
                using (HttpResponseMessage head = await s.Server.Client.SendAsync(headRequest, ct).ConfigureAwait(false))
                {
                    Check.Equal(e1, Unquote(head.Headers.ETag?.Tag ?? String.Empty), "REST reports the same ETag");
                }

                // A small file written through the file data path is stored inline and also reports the change-counter tag;
                // the same bytes written whole over S3 report their MD5.
                string inlineEtag = Unquote((await s3.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = s.Name, Key = e.InlineKey }, ct).ConfigureAwait(false)).ETag);
                Check.True(_ChangeCounterEtag.IsMatch(inlineEtag), "an inline file's ETag is the change-counter tag: " + inlineEtag);
                PutObjectResponse whole = await s3.PutObjectAsync(new PutObjectRequest { BucketName = s.Name, Key = "copies/whole.txt", InputStream = new MemoryStream(e.Objects[e.InlineKey]) }, ct).ConfigureAwait(false);
                Check.Equal(Convert.ToHexString(MD5.HashData(e.Objects[e.InlineKey])).ToLowerInvariant(), Unquote(whole.ETag), "a whole-object write's ETag is its MD5");

                await ExpectStatusAsync(() => s3.GetObjectAsync(new GetObjectRequest { BucketName = s.Name, Key = key, EtagToNotMatch = Quote(e1) }, ct), HttpStatusCode.NotModified, "If-None-Match of the current ETag");
                using (GetObjectResponse matched = await s3.GetObjectAsync(new GetObjectRequest { BucketName = s.Name, Key = key, EtagToMatch = Quote(e1) }, ct).ConfigureAwait(false))
                {
                    Check.Equal(HttpStatusCode.OK, matched.HttpStatusCode, "If-Match of the current ETag");
                }

                // A content commit moves it.
                await s.Writer.WriteAsync(s.Name, key, 10, Encoding.UTF8.GetBytes("changed"), ct).ConfigureAwait(false);
                string e2 = await EtagAsync(s3, s.Name, key, ct).ConfigureAwait(false);
                Check.True(_ChangeCounterEtag.IsMatch(e2) && e2 != e1, "a content commit moves the ETag (" + e1 + " to " + e2 + ")");
                await ExpectStatusAsync(() => s3.GetObjectAsync(new GetObjectRequest { BucketName = s.Name, Key = key, EtagToMatch = Quote(e1) }, ct), HttpStatusCode.PreconditionFailed, "If-Match of the old ETag");
                using (HttpRequestMessage conditional = new HttpRequestMessage(HttpMethod.Get, RestObject(s.Name, key)))
                {
                    conditional.Headers.TryAddWithoutValidation("If-Match", Quote(e1));
                    using (HttpResponseMessage r = await s.Server.Client.SendAsync(conditional, ct).ConfigureAwait(false))
                    {
                        Check.Equal(HttpStatusCode.PreconditionFailed, r.StatusCode, "REST If-Match of the old ETag");
                    }
                }

                // Attributes, tags, and compaction leave it.
                await s.Writer.SetModeAsync(s.Name, key, "0600", ct).ConfigureAwait(false);
                Check.Equal(e2, await EtagAsync(s3, s.Name, key, ct).ConfigureAwait(false), "a mode change leaves the ETag");
                await s3.PutObjectTaggingAsync(new PutObjectTaggingRequest { BucketName = s.Name, Key = key, Tagging = new Tagging { TagSet = new List<Tag> { new Tag { Key = "k", Value = "v" } } } }, ct).ConfigureAwait(false);
                Check.Equal(e2, await EtagAsync(s3, s.Name, key, ct).ConfigureAwait(false), "a tag change leaves the ETag");
                FsEntry entry = (await s.Server.Server.Namespace!.LookupAsync(s.Name, key, ct).ConfigureAwait(false))!;
                await s.Server.Server.Compactor!.CompactAsync(entry.ObjectId, ct).ConfigureAwait(false);
                Check.Equal(e2, await EtagAsync(s3, s.Name, key, ct).ConfigureAwait(false), "compaction leaves the ETag");
                byte[] expected = (byte[])e.Objects[key].Clone();
                Encoding.UTF8.GetBytes("changed").CopyTo(expected, 10);
                SameBytes(expected, await S3BytesAsync(s3, s.Name, key, null, ct).ConfigureAwait(false), "content after compaction");

                // A conditional overwrite against the change-counter tag; the whole-object write has an MD5 ETag again.
                byte[] replacement = FileTree.Pattern(5000, 9);
                await s3.PutObjectAsync(new PutObjectRequest { BucketName = s.Name, Key = key, InputStream = new MemoryStream(replacement), IfMatch = Quote(e1) }, ct).ContinueWith(t => { }, ct).ConfigureAwait(false);
                Check.Equal(e2, await EtagAsync(s3, s.Name, key, ct).ConfigureAwait(false), "PutObject If-Match of the old ETag wrote nothing");
                await s3.PutObjectAsync(new PutObjectRequest { BucketName = s.Name, Key = key, InputStream = new MemoryStream(replacement), IfMatch = Quote(e2) }, ct).ConfigureAwait(false);
                Check.Equal(Convert.ToHexString(MD5.HashData(replacement)).ToLowerInvariant(), await EtagAsync(s3, s.Name, key, ct).ConfigureAwait(false), "PutObject If-Match of the current ETag wrote, with an MD5 ETag");
            }
        }

        private static async Task CopyAndMultipartAsync(SeededContainer s, CancellationToken ct)
        {
            FileTreeExpectation e = s.Expected;
            using (AmazonS3Client s3 = NewS3(s.Server))
            {
                CopyObjectResponse copied = await s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = s.Name, SourceKey = e.FragmentedKey, DestinationBucket = s.Name, DestinationKey = "copies/big.bin" }, ct).ConfigureAwait(false);
                SameBytes(e.Objects[e.FragmentedKey], await S3BytesAsync(s3, s.Name, "copies/big.bin", null, ct).ConfigureAwait(false), "a copy of a piece list");
                Check.Equal(Unquote(copied.ETag), await EtagAsync(s3, s.Name, "copies/big.bin", ct).ConfigureAwait(false), "the copy's ETag is the one CopyObject reported");

                byte[] part1 = FileTree.Pattern(5 * 1024 * 1024, 11);
                byte[] part2 = FileTree.Pattern(1024 * 1024 + 7, 12);
                InitiateMultipartUploadResponse started = await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = s.Name, Key = "multi/m.bin" }, ct).ConfigureAwait(false);
                UploadPartResponse up1 = await s3.UploadPartAsync(new UploadPartRequest { BucketName = s.Name, Key = "multi/m.bin", UploadId = started.UploadId, PartNumber = 1, InputStream = new MemoryStream(part1) }, ct).ConfigureAwait(false);
                UploadPartResponse up2 = await s3.UploadPartAsync(new UploadPartRequest { BucketName = s.Name, Key = "multi/m.bin", UploadId = started.UploadId, PartNumber = 2, InputStream = new MemoryStream(part2) }, ct).ConfigureAwait(false);
                CompleteMultipartUploadRequest complete = new CompleteMultipartUploadRequest { BucketName = s.Name, Key = "multi/m.bin", UploadId = started.UploadId };
                complete.AddPartETags(new List<PartETag> { new PartETag(1, up1.ETag), new PartETag(2, up2.ETag) });
                await s3.CompleteMultipartUploadAsync(complete, ct).ConfigureAwait(false);
                byte[] whole = part1.Concat(part2).ToArray();
                SameBytes(whole, await S3BytesAsync(s3, s.Name, "multi/m.bin", null, ct).ConfigureAwait(false), "a multipart object read whole");
                string multipartEtag = await EtagAsync(s3, s.Name, "multi/m.bin", ct).ConfigureAwait(false);
                Check.True(multipartEtag.EndsWith("-2", StringComparison.Ordinal), "the multipart ETag: " + multipartEtag);
                using (GetObjectResponse second = await s3.GetObjectAsync(new GetObjectRequest { BucketName = s.Name, Key = "multi/m.bin", PartNumber = 2 }, ct).ConfigureAwait(false))
                using (MemoryStream ms = new MemoryStream())
                {
                    await second.ResponseStream.CopyToAsync(ms, ct).ConfigureAwait(false);
                    SameBytes(part2, ms.ToArray(), "part 2 read by part number");
                    Check.Equal(2, second.PartsCount ?? 0, "parts count");
                }

                // A file client writes into the multipart object: only the bytes written change, and the ETag becomes the change-counter tag.
                await s.Writer.WriteAsync(s.Name, "multi/m.bin", 5 * 1024 * 1024 - 3, Encoding.UTF8.GetBytes("XYZXYZ"), ct).ConfigureAwait(false);
                Encoding.UTF8.GetBytes("XYZXYZ").CopyTo(whole, 5 * 1024 * 1024 - 3);
                SameBytes(whole, await S3BytesAsync(s3, s.Name, "multi/m.bin", null, ct).ConfigureAwait(false), "after a partial write into a multipart object");
                string after = await EtagAsync(s3, s.Name, "multi/m.bin", ct).ConfigureAwait(false);
                Check.True(_ChangeCounterEtag.IsMatch(after), "the ETag after a partial write is the change-counter tag: " + after);
            }
        }

        private static async Task EventsAsync(SeededContainer s, CancellationToken ct)
        {
            PepperX.Core.Events.ObjectEventBus bus = s.Server.Server.Events!;
            ConcurrentQueue<ObjectEvent> seen = new ConcurrentQueue<ObjectEvent>();
            Action<ObjectEvent> observer = evt =>
            {
                if (String.Equals(evt.ContainerName, s.Name, StringComparison.Ordinal)) seen.Enqueue(evt);
            };
            bus.AddObserver(observer);
            try
            {
                FileTreeExpectation e = s.Expected;
                await s.Writer.WriteAsync(s.Name, "a/d/e.txt", 3, Encoding.UTF8.GetBytes("--"), ct).ConfigureAwait(false);
                await ExpectEventAsync(seen, ObjectEventTypeEnum.Written, "a/d/e.txt", null, "a committed write", ct).ConfigureAwait(false);

                await s.Writer.TruncateAsync(s.Name, "a/d/e.txt", 4, ct).ConfigureAwait(false);
                await ExpectEventAsync(seen, ObjectEventTypeEnum.Written, "a/d/e.txt", null, "a truncation", ct).ConfigureAwait(false);

                await s.Writer.SetModeAsync(s.Name, "a/d/e.txt", "0640", ct).ConfigureAwait(false);
                await ExpectEventAsync(seen, ObjectEventTypeEnum.MetadataUpdated, "a/d/e.txt", ObjectWriteService.SetAttributesEventCommand, "an attribute change", ct).ConfigureAwait(false);

                await s.Writer.MakeDirectoryAsync(s.Name, "newdir", ct).ConfigureAwait(false);
                await ExpectEventAsync(seen, ObjectEventTypeEnum.Written, "newdir/", null, "a new folder", ct).ConfigureAwait(false);

                if (s.Writer.SupportsHardLinks)
                {
                    await s.Writer.LinkAsync(s.Name, "a/c", "a/c-link", ct).ConfigureAwait(false);
                    ObjectEvent linked = await ExpectEventAsync(seen, ObjectEventTypeEnum.Written, "a/c-link", null, "a hard link", ct).ConfigureAwait(false);
                    Check.True(linked.Created, "the new name is announced as created");
                    await s.Writer.RemoveAsync(s.Name, "a/c-link", ct).ConfigureAwait(false);
                    await ExpectEventAsync(seen, ObjectEventTypeEnum.Deleted, "a/c-link", null, "removing one of two names", ct).ConfigureAwait(false);
                }

                await s.Writer.RemoveAsync(s.Name, "a/c", ct).ConfigureAwait(false);
                await ExpectEventAsync(seen, ObjectEventTypeEnum.Deleted, "a/c", null, "a remove", ct).ConfigureAwait(false);

                // Compaction: same content, same ETag, no event.
                FsEntry big = (await s.Server.Server.Namespace!.LookupAsync(s.Name, e.FragmentedKey, ct).ConfigureAwait(false))!;
                while (seen.TryDequeue(out ObjectEvent? _)) { }
                await s.Server.Server.Compactor!.CompactAsync(big.ObjectId, ct).ConfigureAwait(false);
                await Task.Delay(200, ct).ConfigureAwait(false);
                Check.False(seen.Any(evt => String.Equals(evt.Key, e.FragmentedKey, StringComparison.Ordinal)), "compaction publishes no event");
            }
            finally
            {
                bus.RemoveObserver(observer);
            }
        }

        private static async Task SnapshotsAsync(SeededContainer s, CancellationToken ct)
        {
            FileTreeExpectation e = s.Expected;
            HttpClient http = s.Server.Client;
            List<string> clones = new List<string>();
            try
            {
                Check.True((await http.PostAsync("/v1.0/containers/" + s.Name + "/snapshots", Json("{\"Name\":\"s1\"}"), ct).ConfigureAwait(false)).IsSuccessStatusCode, "snapshot s1");

                // Later changes: a partial write, a truncation back to inline, and a remove.
                await s.Writer.WriteAsync(s.Name, e.FragmentedKey, 5, Encoding.UTF8.GetBytes("after-s1"), ct).ConfigureAwait(false);
                await s.Writer.TruncateAsync(s.Name, "docs/trunc.txt", 10, ct).ConfigureAwait(false);
                await s.Writer.RemoveAsync(s.Name, "a/d/e.txt", ct).ConfigureAwait(false);

                foreach (string key in new string[] { e.FragmentedKey, e.InlineKey, e.SparseKey, "docs/trunc.txt", "a/d/e.txt", "docs/latest" })
                {
                    using (HttpResponseMessage r = await http.GetAsync("/v1.0/containers/" + s.Name + "/snapshots/s1/object?key=" + Uri.EscapeDataString(key), ct).ConfigureAwait(false))
                    {
                        Check.Equal(HttpStatusCode.OK, r.StatusCode, "snapshot read of " + key);
                        SameBytes(e.Objects[key], await r.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false), "snapshot s1 holds " + key + " as it was");
                    }
                }

                // A snapshot taken while writes are buffered holds the committed content only.
                FileDataService data = s.Server.Server.FileData!;
                FsEntry big = (await s.Server.Server.Namespace!.LookupAsync(s.Name, e.FragmentedKey, ct).ConfigureAwait(false))!;
                byte[] committed = await RestBytesAsync(http, s.Name, e.FragmentedKey, ct).ConfigureAwait(false);
                await data.WriteAsync(big.ObjectId, 0, Encoding.UTF8.GetBytes("buffered"), FileWriteStabilityEnum.Unstable, ct).ConfigureAwait(false);
                Check.True((await http.PostAsync("/v1.0/containers/" + s.Name + "/snapshots", Json("{\"Name\":\"s2\"}"), ct).ConfigureAwait(false)).IsSuccessStatusCode, "snapshot s2");
                await data.CommitAsync(big.ObjectId, ct).ConfigureAwait(false);
                using (HttpResponseMessage r = await http.GetAsync("/v1.0/containers/" + s.Name + "/snapshots/s2/object?key=" + Uri.EscapeDataString(e.FragmentedKey), ct).ConfigureAwait(false))
                {
                    SameBytes(committed, await r.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false), "snapshot s2 holds the committed content, not the buffered write");
                }

                // Clones are full copies with the same bytes, from the snapshot and from live data.
                string fromSnapshot = DbTest.NewContainerName();
                clones.Add(fromSnapshot);
                HttpResponseMessage snapClone = await http.PostAsync("/v1.0/containers/" + s.Name + "/snapshots/s1/clone", Json("{\"Name\":\"" + fromSnapshot + "\",\"Wait\":true}"), ct).ConfigureAwait(false);
                Check.Equal(HttpStatusCode.Created, snapClone.StatusCode, "clone of s1: " + await snapClone.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                foreach (KeyValuePair<string, byte[]> pair in e.Objects)
                {
                    SameBytes(pair.Value, await RestBytesAsync(http, fromSnapshot, pair.Key, ct).ConfigureAwait(false), "the clone of s1 holds " + pair.Key);
                }
                string live = DbTest.NewContainerName();
                clones.Add(live);
                HttpResponseMessage liveClone = await http.PostAsync("/v1.0/containers/" + s.Name + "/clone", Json("{\"Name\":\"" + live + "\",\"Wait\":true}"), ct).ConfigureAwait(false);
                Check.Equal(HttpStatusCode.Created, liveClone.StatusCode, "clone of live data: " + await liveClone.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                SameBytes(await RestBytesAsync(http, s.Name, e.FragmentedKey, ct).ConfigureAwait(false), await RestBytesAsync(http, live, e.FragmentedKey, ct).ConfigureAwait(false), "the live clone holds the current content");
                // F23: a clone shares nothing with its source, so a write to the source leaves the clone as it was.
                byte[] cloneBefore = await RestBytesAsync(http, live, e.FragmentedKey, ct).ConfigureAwait(false);
                await s.Writer.WriteAsync(s.Name, e.FragmentedKey, 0, Encoding.UTF8.GetBytes("source-only"), ct).ConfigureAwait(false);
                SameBytes(cloneBefore, await RestBytesAsync(http, live, e.FragmentedKey, ct).ConfigureAwait(false), "the clone is independent of its source");

                // Rollback to s1 brings every key back.
                HttpResponseMessage rolled = await http.PostAsync("/v1.0/containers/" + s.Name + "/snapshots/s1/rollback", Json("{\"PreserveCurrent\":false}"), ct).ConfigureAwait(false);
                Check.Equal(HttpStatusCode.OK, rolled.StatusCode, "rollback: " + await rolled.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                foreach (KeyValuePair<string, byte[]> pair in e.Objects)
                {
                    SameBytes(pair.Value, await RestBytesAsync(http, s.Name, pair.Key, ct).ConfigureAwait(false), "after rollback, " + pair.Key);
                }
            }
            finally
            {
                foreach (string c in clones)
                {
                    try { await http.DeleteAsync("/v1.0/containers/" + c + "?force=true", ct).ConfigureAwait(false); } catch (HttpRequestException) { }
                }
            }
        }

        private static async Task BackupsAsync(SeededContainer s, CancellationToken ct)
        {
            FileTreeExpectation e = s.Expected;
            HttpClient http = s.Server.Client;
            FsNamespaceService names = s.Server.Server.Namespace!;
            Dictionary<string, long> objectIds = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (string key in e.Objects.Keys)
            {
                FsEntry? entry = await names.LookupAsync(s.Name, key.TrimEnd('/'), ct).ConfigureAwait(false);
                if (entry != null && !key.EndsWith("/", StringComparison.Ordinal)) objectIds[key] = entry.ObjectId;
            }

            HttpResponseMessage backup = await http.PostAsync("/v1.0/backups", Json("{\"Container\":\"" + s.Name + "\"}"), ct).ConfigureAwait(false);
            Check.Equal(HttpStatusCode.Created, backup.StatusCode, "backup: " + await backup.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            string backupId = JsonDocument.Parse(await backup.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).RootElement.GetProperty("Id").GetString()!;
            string other = DbTest.NewContainerName();
            try
            {
                BackupExport? export = await s.Server.Server.Backups!.ReadExportAsync(backupId, ct).ConfigureAwait(false);
                Check.Equal(BackupExport.CurrentFormatVersion, export!.FormatVersion, "the export is format 3");
                foreach (KeyValuePair<string, string> link in e.HardLinks)
                {
                    BackupObjectRecord? record = export.Objects.FirstOrDefault(o => String.Equals(o.Key, link.Value, StringComparison.Ordinal) || String.Equals(o.Key, link.Key, StringComparison.Ordinal));
                    Check.True(record != null && record.Links != null && record.Links.Count == 1, "the hard-linked file records its other name");
                }

                // Change things after the backup, then restore in place over everything.
                await s.Writer.WriteAsync(s.Name, e.FragmentedKey, 0, Encoding.UTF8.GetBytes("after-backup"), ct).ConfigureAwait(false);
                await s.Writer.SetModeAsync(s.Name, "mode/run.sh", "0600", ct).ConfigureAwait(false);
                HttpResponseMessage restored = await http.PostAsync("/v1.0/backups/" + backupId + "/restore", Json("{\"ClearTarget\":true}"), ct).ConfigureAwait(false);
                string restoredText = await restored.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.Equal(HttpStatusCode.OK, restored.StatusCode, "restore in place: " + restoredText);
                Check.Equal(0, JsonDocument.Parse(restoredText).RootElement.GetProperty("Failed").GetInt32(), "nothing failed: " + restoredText);
                foreach (KeyValuePair<string, byte[]> pair in e.Objects)
                {
                    SameBytes(pair.Value, await RestBytesAsync(http, s.Name, pair.Key, ct).ConfigureAwait(false), "restored in place: " + pair.Key);
                }
                foreach (KeyValuePair<string, long> id in objectIds)
                {
                    FsEntry? entry = await names.LookupAsync(s.Name, id.Key, ct).ConfigureAwait(false);
                    Check.Equal(id.Value, entry?.ObjectId ?? -1, "restored in place, " + id.Key + " keeps its object ID");
                }
                JsonElement meta = JsonDocument.Parse(await http.GetStringAsync(RestObject(s.Name, "mode/run.sh").Replace("/object?", "/object/metadata?"), ct).ConfigureAwait(false)).RootElement;
                Check.Equal("0755", meta.GetProperty("FileAttributes").GetProperty("Mode").GetString(), "the mode comes back");
                foreach (KeyValuePair<string, string> link in e.Symlinks)
                {
                    FsEntry? entry = await names.LookupAsync(s.Name, link.Key, ct).ConfigureAwait(false);
                    Check.Equal(FsEntryKindEnum.Symlink, entry?.Kind ?? FsEntryKindEnum.File, "a symbolic link comes back as a link");
                    Check.Equal(link.Value, entry?.SymlinkTarget ?? String.Empty, "with its target");
                }
                foreach (KeyValuePair<string, string> link in e.HardLinks)
                {
                    FsEntry? first = await names.LookupAsync(s.Name, link.Value, ct).ConfigureAwait(false);
                    FsEntry? second = await names.LookupAsync(s.Name, link.Key, ct).ConfigureAwait(false);
                    Check.True(first != null && second != null && first.ObjectId == second.ObjectId, "a hard link comes back as a second name of the same object");
                }

                // Into another container while the originals live: same bytes, new object IDs.
                HttpResponseMessage elsewhere = await http.PostAsync("/v1.0/backups/" + backupId + "/restore", Json("{\"TargetContainer\":\"" + other + "\"}"), ct).ConfigureAwait(false);
                Check.Equal(HttpStatusCode.OK, elsewhere.StatusCode, "restore elsewhere: " + await elsewhere.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                foreach (KeyValuePair<string, byte[]> pair in e.Objects)
                {
                    SameBytes(pair.Value, await RestBytesAsync(http, other, pair.Key, ct).ConfigureAwait(false), "restored elsewhere: " + pair.Key);
                }
                FsEntry? copy = await names.LookupAsync(other, e.FragmentedKey, ct).ConfigureAwait(false);
                Check.True(copy != null && copy.ObjectId != objectIds[e.FragmentedKey], "a restore beside the original gets a new object ID");
            }
            finally
            {
                try { await http.DeleteAsync("/v1.0/containers/" + other + "?force=true", ct).ConfigureAwait(false); } catch (HttpRequestException) { }
                try { await http.DeleteAsync("/v1.0/backups/" + backupId, ct).ConfigureAwait(false); } catch (HttpRequestException) { }
            }
        }

        #endregion

        #region Private-Methods-Helpers

        private static AmazonS3Client NewS3(RestTestServer server)
        {
            AmazonS3Config config = new AmazonS3Config
            {
                ServiceURL = server.S3ServiceUrl,
                ForcePathStyle = true,
                UseHttp = true,
                AuthenticationRegion = "us-west-1",
                RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED
            };
            return new AmazonS3Client(new BasicAWSCredentials("pepperx", "pepperx"), config);
        }

        private static string RestObject(string container, string key)
        {
            return "/v1.0/containers/" + container + "/object?key=" + Uri.EscapeDataString(key);
        }

        private static async Task<byte[]> RestBytesAsync(HttpClient http, string container, string key, CancellationToken ct)
        {
            using (HttpResponseMessage r = await http.GetAsync(RestObject(container, key), ct).ConfigureAwait(false))
            {
                if (r.StatusCode != HttpStatusCode.OK) throw new InvalidOperationException("GET " + container + "/" + key + " answered " + (int)r.StatusCode + ": " + await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                return await r.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            }
        }

        private static async Task<byte[]> S3BytesAsync(AmazonS3Client s3, string bucket, string key, ByteRange? range, CancellationToken ct)
        {
            using (GetObjectResponse get = await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = key, ByteRange = range }, ct).ConfigureAwait(false))
            using (MemoryStream ms = new MemoryStream())
            {
                await get.ResponseStream.CopyToAsync(ms, ct).ConfigureAwait(false);
                return ms.ToArray();
            }
        }

        private static async Task<string> EtagAsync(AmazonS3Client s3, string bucket, string key, CancellationToken ct)
        {
            GetObjectMetadataResponse head = await s3.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = bucket, Key = key }, ct).ConfigureAwait(false);
            return Unquote(head.ETag);
        }

        private static async Task ExpectStatusAsync(Func<Task> call, HttpStatusCode status, string what)
        {
            try
            {
                await call().ConfigureAwait(false);
            }
            catch (AmazonS3Exception ex)
            {
                Check.Equal(status, ex.StatusCode, what);
                return;
            }
            throw new InvalidOperationException("Assertion failed: " + what + " answers " + (int)status + ", but the request succeeded.");
        }

        private static async Task<ObjectEvent> ExpectEventAsync(ConcurrentQueue<ObjectEvent> seen, ObjectEventTypeEnum type, string key, string? command, string what, CancellationToken ct)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            List<ObjectEvent> other = new List<ObjectEvent>();
            while (DateTime.UtcNow < deadline)
            {
                while (seen.TryDequeue(out ObjectEvent? evt))
                {
                    if (evt.EventType == type && String.Equals(evt.Key, key, StringComparison.Ordinal) && (command == null || String.Equals(evt.Command, command, StringComparison.Ordinal))) return evt;
                    other.Add(evt);
                }
                await Task.Delay(20, ct).ConfigureAwait(false);
            }
            throw new InvalidOperationException("Assertion failed: " + what + " publishes " + type + " for '" + key + "'; saw " + String.Join(", ", other.Select(o => o.EventType + " " + o.Key + " " + o.Command)));
        }

        private static async Task<JsonElement> WsReadAsync(RestTestServer server, string container, string key, CancellationToken ct)
        {
            using (ClientWebSocket ws = new ClientWebSocket())
            {
                await ws.ConnectAsync(new Uri("ws://127.0.0.1:" + server.WsPort + "/"), ct).ConfigureAwait(false);
                string request = JsonSerializer.Serialize(new { RequestId = "r", Operation = "ObjectRead", Container = container, Key = key });
                await ws.SendAsync(Encoding.UTF8.GetBytes(request), WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
                using (MemoryStream ms = new MemoryStream())
                {
                    byte[] buffer = new byte[65536];
                    WebSocketReceiveResult result;
                    do
                    {
                        result = await ws.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                        ms.Write(buffer, 0, result.Count);
                    }
                    while (!result.EndOfMessage);
                    JsonElement root = JsonDocument.Parse(ms.ToArray()).RootElement.Clone();
                    Check.True(root.GetProperty("Success").GetBoolean(), "WebSocket read of " + key + ": " + root.GetRawText());
                    JsonElement body = root.GetProperty("Result").Clone();
                    // The payload travels beside the result; fold it in so callers read one element.
                    Dictionary<string, JsonElement> merged = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                    foreach (JsonProperty p in body.EnumerateObject()) merged[p.Name] = p.Value.Clone();
                    if (root.TryGetProperty("DataBase64", out JsonElement data)) merged["DataBase64"] = data.Clone();
                    return JsonDocument.Parse(JsonSerializer.Serialize(merged)).RootElement.Clone();
                }
            }
        }

        private static async Task<JsonElement> McpAsync(string tool, string arguments, CancellationToken ct)
        {
            string raw = await McpProtocolSuite.CallToolAsync(tool, arguments, ct).ConfigureAwait(false);
            return CommandInterfaceSuite.Structured(raw);
        }

        private static JsonElement Prop(JsonElement element, string name)
        {
            foreach (JsonProperty p in element.EnumerateObject())
            {
                if (String.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) return p.Value;
            }
            throw new InvalidOperationException("Assertion failed: property " + name + " in " + element.GetRawText());
        }

        private static string? Header(HttpResponseMessage response, string name)
        {
            if (response.Headers.TryGetValues(name, out IEnumerable<string>? values)) return values.FirstOrDefault();
            if (response.Content.Headers.TryGetValues(name, out IEnumerable<string>? content)) return content.FirstOrDefault();
            return null;
        }

        private static StringContent Json(string json)
        {
            return new StringContent(json, Encoding.UTF8, "application/json");
        }

        private static string Quote(string etag)
        {
            return "\"" + etag + "\"";
        }

        private static string Unquote(string? etag)
        {
            return (etag ?? String.Empty).Trim('"');
        }

        private static void CheckKeys(List<string> expected, List<string> actual, string what)
        {
            if (expected.SequenceEqual(actual, StringComparer.Ordinal)) return;
            throw new InvalidOperationException("Assertion failed: " + what + "\nexpected: " + String.Join(" | ", expected) + "\nactual:   " + String.Join(" | ", actual));
        }

        private static void SameBytes(byte[] expected, byte[] actual, string what)
        {
            if (expected.Length != actual.Length) throw new InvalidOperationException("Assertion failed: " + what + " (expected " + expected.Length + " bytes, got " + actual.Length + ")");
            for (int i = 0; i < expected.Length; i++)
            {
                if (expected[i] != actual[i]) throw new InvalidOperationException("Assertion failed: " + what + " (first difference at byte " + i + ")");
            }
        }

        #endregion
    }
}
