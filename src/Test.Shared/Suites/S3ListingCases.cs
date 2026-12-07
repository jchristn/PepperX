namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Net;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using System.Xml.Linq;
    using Amazon.S3;
    using Amazon.S3.Model;
    using Touchstone.Core;

    /// <summary>
    /// S3 ListObjects and ListObjectsV2 (delimiter, CommonPrefixes, continuation tokens, start-after, marker,
    /// KeyCount, byte order, URL encoding), GetBucketTagging without tags, the self-copy message, and REST HEAD of
    /// a structured value, with the AWS SDK, raw HTTP, and the AWS CLI when it is on the PATH.
    /// </summary>
    internal static class S3ListingCases
    {
        #region Private-Members

        private static readonly XNamespace _Ns = "http://s3.amazonaws.com/doc/2006-03-01/";

        private static readonly string[] _TreeKeys = new string[]
        {
            "a.txt", "dir/x", "dir/y", "dir/sub/z", "dir/sub/deeper/q", "dir2/w", "e/f", "zz"
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the cases.
        /// </summary>
        /// <returns>Cases.</returns>
        internal static List<TestCaseDescriptor> Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(new TestCaseDescriptor("S3Protocol", "ListV2Delimiter", "ListObjectsV2 with a delimiter rolls keys up into CommonPrefixes and counts both in KeyCount", async ct =>
            {
                await WithBucketAsync(async (bucket, s3) =>
                {
                    await PutKeysAsync(s3, bucket, _TreeKeys, ct);

                    ListObjectsV2Response root = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, Delimiter = "/" }, ct);
                    Check.Equal("a.txt,zz", Keys(root.S3Objects), "root contents");
                    Check.Equal("dir/,dir2/,e/", String.Join(",", root.CommonPrefixes), "root common prefixes");
                    Check.Equal(5, root.KeyCount ?? -1, "KeyCount counts keys and prefixes");
                    Check.False(root.IsTruncated ?? false, "not truncated");

                    ListObjectsV2Response dir = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, Prefix = "dir/", Delimiter = "/" }, ct);
                    Check.Equal("dir/x,dir/y", Keys(dir.S3Objects), "dir/ contents");
                    Check.Equal("dir/sub/", String.Join(",", dir.CommonPrefixes), "dir/ common prefixes");
                    Check.Equal(3, dir.KeyCount ?? -1, "dir/ KeyCount");

                    ListObjectsV2Response flat = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, Prefix = "dir/" }, ct);
                    Check.Equal("dir/sub/deeper/q,dir/sub/z,dir/x,dir/y", Keys(flat.S3Objects), "no delimiter lists every key under the prefix");
                    Check.Equal(4, flat.KeyCount ?? -1, "flat KeyCount");

                    ListObjectsV2Response other = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, Prefix = "dir", Delimiter = "/" }, ct);
                    Check.Equal("dir/,dir2/", String.Join(",", other.CommonPrefixes), "a prefix without the delimiter");
                    Check.Equal(0, other.S3Objects == null ? 0 : other.S3Objects.Count, "no direct keys");
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor("S3Protocol", "ListV2Paging", "ListObjectsV2 pages with NextContinuationToken, with and without a delimiter, and honors start-after", async ct =>
            {
                await WithBucketAsync(async (bucket, s3) =>
                {
                    List<string> keys = new List<string>();
                    for (int i = 0; i < 25; i++) keys.Add("k" + i.ToString("D2"));
                    await PutKeysAsync(s3, bucket, keys, ct);

                    List<string> seen = new List<string>();
                    List<int> counts = new List<int>();
                    string? token = null;
                    int pages = 0;
                    do
                    {
                        ListObjectsV2Response page = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, MaxKeys = 10, ContinuationToken = token }, ct);
                        pages++;
                        counts.Add(page.KeyCount ?? -1);
                        foreach (S3Object o in page.S3Objects ?? new List<S3Object>()) seen.Add(o.Key);
                        Check.Equal(10, page.MaxKeys ?? -1, "MaxKeys echoed");
                        if (page.IsTruncated ?? false) Check.True(!String.IsNullOrEmpty(page.NextContinuationToken), "a truncated page carries NextContinuationToken");
                        else Check.True(String.IsNullOrEmpty(page.NextContinuationToken), "the last page has no token");
                        token = (page.IsTruncated ?? false) ? page.NextContinuationToken : null;
                    }
                    while (token != null && pages < 10);

                    Check.Equal(3, pages, "three pages of 10, 10, 5");
                    Check.Equal("10,10,5", String.Join(",", counts), "KeyCount per page");
                    Check.Equal(String.Join(",", keys), String.Join(",", seen), "every key once, in order");

                    ListObjectsV2Response after = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, StartAfter = "k21" }, ct);
                    Check.Equal("k22,k23,k24", Keys(after.S3Objects), "start-after is exclusive");

                    ListObjectsV2Response exact = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, MaxKeys = 25 }, ct);
                    Check.False(exact.IsTruncated ?? true, "max-keys equal to the key count is not truncated");
                    Check.Equal(25, exact.KeyCount ?? -1, "all 25");
                }, ct);

                await WithBucketAsync(async (bucket, s3) =>
                {
                    List<string> keys = new List<string>(_TreeKeys);
                    for (int i = 0; i < 6; i++) keys.Add("dir/sub/many" + i);
                    await PutKeysAsync(s3, bucket, keys, ct);

                    ListObjectsV2Response whole = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, Delimiter = "/" }, ct);
                    string expected = Keys(whole.S3Objects) + "|" + String.Join(",", whole.CommonPrefixes);

                    for (int size = 1; size <= 3; size++)
                    {
                        List<string> contents = new List<string>();
                        List<string> prefixes = new List<string>();
                        string? token = null;
                        int pages = 0;
                        do
                        {
                            ListObjectsV2Response page = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, Delimiter = "/", MaxKeys = size, ContinuationToken = token }, ct);
                            pages++;
                            int here = (page.S3Objects?.Count ?? 0) + (page.CommonPrefixes?.Count ?? 0);
                            Check.Equal(here, page.KeyCount ?? -1, "KeyCount is keys plus prefixes (page size " + size + ")");
                            Check.True(here <= size, "no more than max-keys entries");
                            foreach (S3Object o in page.S3Objects ?? new List<S3Object>()) contents.Add(o.Key);
                            prefixes.AddRange(page.CommonPrefixes ?? new List<string>());
                            token = (page.IsTruncated ?? false) ? page.NextContinuationToken : null;
                        }
                        while (token != null && pages < 20);

                        contents.Sort(StringComparer.Ordinal);
                        Check.Equal(expected, String.Join(",", contents) + "|" + String.Join(",", prefixes), "paged with max-keys " + size + " equals one page");
                    }
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor("S3Protocol", "ListV1Marker", "ListObjects (v1) honors marker, returns NextMarker with a delimiter, and omits KeyCount", async ct =>
            {
                await WithBucketAsync(async (bucket, s3) =>
                {
                    await PutKeysAsync(s3, bucket, _TreeKeys, ct);

                    List<string> entries = new List<string>();
                    string? marker = null;
                    int pages = 0;
                    do
                    {
                        ListObjectsResponse page = await s3.ListObjectsAsync(new ListObjectsRequest { BucketName = bucket, Delimiter = "/", MaxKeys = 2, Marker = marker }, ct);
                        pages++;
                        foreach (S3Object o in page.S3Objects ?? new List<S3Object>()) entries.Add(o.Key);
                        entries.AddRange(page.CommonPrefixes ?? new List<string>());
                        if (page.IsTruncated ?? false) Check.True(!String.IsNullOrEmpty(page.NextMarker), "NextMarker on a truncated page with a delimiter");
                        marker = (page.IsTruncated ?? false) ? page.NextMarker : null;
                    }
                    while (marker != null && pages < 10);

                    entries.Sort(StringComparer.Ordinal);
                    Check.Equal("a.txt,dir/,dir2/,e/,zz", String.Join(",", entries), "v1 pages cover every entry once");
                    Check.Equal(3, pages, "five entries in pages of two");

                    ListObjectsResponse after = await s3.ListObjectsAsync(new ListObjectsRequest { BucketName = bucket, Marker = "dir/y" }, ct);
                    Check.Equal("dir2/w,e/f,zz", Keys(after.S3Objects), "marker is exclusive");

                    RestTestServer server = await SharedServer.GetAsync(ct);
                    XElement raw = await ListRawAsync(server, bucket, "max-keys=3", 200, ct);
                    Check.True(raw.Element(_Ns + "KeyCount") == null, "v1 has no KeyCount");
                    Check.True(raw.Element(_Ns + "Marker") != null, "v1 always has Marker");
                    Check.Equal("true", raw.Element(_Ns + "IsTruncated")?.Value ?? "", "truncated");
                    Check.True(raw.Element(_Ns + "NextMarker") == null, "no NextMarker without a delimiter, as in S3");
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor("S3Protocol", "ListRawXml", "ListObjectsV2 XML: echoes Prefix, Delimiter, MaxKeys, StartAfter, ContinuationToken; byte order; url encoding; bad token and max-keys 0", async ct =>
            {
                await WithBucketAsync(async (bucket, s3) =>
                {
                    string[] keys = new string[] { "a", "B", "~", "é", "sp ace/x+y", "dir/one" };
                    await PutKeysAsync(s3, bucket, keys, ct);
                    RestTestServer server = await SharedServer.GetAsync(ct);

                    XElement all = await ListRawAsync(server, bucket, "list-type=2", 200, ct);
                    Check.Equal("B,a,dir/one,sp ace/x+y,~,é", String.Join(",", RawKeys(all)), "UTF-8 byte order");
                    Check.Equal("6", all.Element(_Ns + "KeyCount")?.Value ?? "", "KeyCount");
                    Check.Equal("1000", all.Element(_Ns + "MaxKeys")?.Value ?? "", "MaxKeys default");
                    Check.True(all.Element(_Ns + "Prefix") != null, "Prefix always present");

                    XElement delim = await ListRawAsync(server, bucket, "list-type=2&delimiter=%2F&prefix=&max-keys=2&start-after=B", 200, ct);
                    Check.Equal("/", delim.Element(_Ns + "Delimiter")?.Value ?? "", "Delimiter echoed");
                    Check.Equal("B", delim.Element(_Ns + "StartAfter")?.Value ?? "", "StartAfter echoed");
                    Check.Equal("2", delim.Element(_Ns + "MaxKeys")?.Value ?? "", "MaxKeys echoed");
                    Check.Equal("a", String.Join(",", RawKeys(delim)), "first page key");
                    Check.Equal("dir/", String.Join(",", RawPrefixes(delim)), "first page prefix");
                    string next = delim.Element(_Ns + "NextContinuationToken")?.Value ?? "";
                    Check.True(next.Length > 0, "NextContinuationToken");

                    XElement second = await ListRawAsync(server, bucket, "list-type=2&delimiter=%2F&max-keys=2&continuation-token=" + Uri.EscapeDataString(next), 200, ct);
                    Check.Equal(next, second.Element(_Ns + "ContinuationToken")?.Value ?? "", "ContinuationToken echoed");
                    Check.Equal("sp ace/", String.Join(",", RawPrefixes(second)), "second page prefix");
                    Check.Equal("~", String.Join(",", RawKeys(second)), "second page key");

                    XElement encoded = await ListRawAsync(server, bucket, "list-type=2&encoding-type=url&prefix=sp%20", 200, ct);
                    Check.Equal("url", encoded.Element(_Ns + "EncodingType")?.Value ?? "", "EncodingType echoed");
                    string encodedKey = String.Join(",", RawKeys(encoded));
                    Check.True(encodedKey != "sp ace/x+y" && Uri.UnescapeDataString(encodedKey.Replace("+", "%20")) == "sp ace/x+y", "the key is URL-encoded: " + encodedKey);

                    XElement zero = await ListRawAsync(server, bucket, "list-type=2&max-keys=0", 200, ct);
                    Check.Equal("0", zero.Element(_Ns + "KeyCount")?.Value ?? "", "max-keys 0 returns nothing");

                    XElement bad = await ListRawAsync(server, bucket, "list-type=2&continuation-token=%25%25%25", 400, ct);
                    Check.Equal("InvalidArgument", bad.Element("Code")?.Value ?? bad.Element(_Ns + "Code")?.Value ?? "", "a malformed token is InvalidArgument");

                    XElement missing = await ListRawAsync(server, bucket + "-missing", "list-type=2&max-keys=0", 404, ct);
                    Check.Equal("NoSuchBucket", missing.Element("Code")?.Value ?? "", "missing bucket");
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor("S3Protocol", "BucketTaggingNoTagSet", "GetBucketTagging on a bucket without tags is 404 NoSuchTagSet, as in Amazon S3", async ct =>
            {
                await WithBucketAsync(async (bucket, s3) =>
                {
                    await ExpectNoTagSetAsync(s3, bucket, "a new bucket", ct);
                    await s3.PutBucketTaggingAsync(new PutBucketTaggingRequest { BucketName = bucket, TagSet = new List<Tag> { new Tag { Key = "cost", Value = "42" } } }, ct);
                    GetBucketTaggingResponse tags = await s3.GetBucketTaggingAsync(new GetBucketTaggingRequest { BucketName = bucket }, ct);
                    Check.Equal("cost=42", tags.TagSet[0].Key + "=" + tags.TagSet[0].Value, "tags after put");
                    await s3.DeleteBucketTaggingAsync(new DeleteBucketTaggingRequest { BucketName = bucket }, ct);
                    await ExpectNoTagSetAsync(s3, bucket, "after delete", ct);

                    try
                    {
                        await s3.GetBucketTaggingAsync(new GetBucketTaggingRequest { BucketName = bucket + "-missing" }, ct);
                        throw new InvalidOperationException("expected NoSuchBucket");
                    }
                    catch (AmazonS3Exception ex)
                    {
                        Check.Equal("NoSuchBucket", ex.ErrorCode, "a missing bucket is still NoSuchBucket");
                    }
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor("S3Protocol", "SelfCopyMessage", "A self-copy without REPLACE is 400 InvalidRequest with Amazon S3's message", async ct =>
            {
                await WithBucketAsync(async (bucket, s3) =>
                {
                    await PutKeysAsync(s3, bucket, new string[] { "self" }, ct);
                    try
                    {
                        await s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = bucket, SourceKey = "self", DestinationBucket = bucket, DestinationKey = "self" }, ct);
                        throw new InvalidOperationException("expected InvalidRequest");
                    }
                    catch (AmazonS3Exception ex)
                    {
                        Check.Equal(400, (int)ex.StatusCode, "status");
                        Check.Equal("InvalidRequest", ex.ErrorCode, "code");
                        Check.Equal("This copy request is illegal because it is trying to copy an object to itself without changing the object's metadata, storage class, website redirect location or encryption attributes.", ex.Message, "message");
                    }
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor("S3Protocol", "RestHeadStructured", "REST HEAD of a structured value sends the Content-Length and ETag of the envelope a GET returns", async ct =>
            {
                string container = await DataTypeApi.NewContainerAsync(ct);
                try
                {
                    await DataTypeApi.PutEnvelopeAsync(container, "h", "{\"Type\":\"Hash\",\"Value\":{\"a\":\"1\",\"b\":\"22\"}}", 201, ct);
                    HttpClient client = await DataTypeApi.ClientAsync(ct);
                    byte[] body;
                    string? etag;
                    using (HttpResponseMessage get = await client.GetAsync("/v1.0/containers/" + container + "/object?key=h", ct))
                    {
                        Check.Equal(HttpStatusCode.OK, get.StatusCode, "GET 200");
                        body = await get.Content.ReadAsByteArrayAsync(ct);
                        etag = get.Headers.ETag?.Tag;
                    }

                    using (HttpRequestMessage head = new HttpRequestMessage(HttpMethod.Head, "/v1.0/containers/" + container + "/object?key=h"))
                    using (HttpResponseMessage response = await client.SendAsync(head, ct))
                    {
                        Check.Equal(HttpStatusCode.OK, response.StatusCode, "HEAD 200");
                        Check.Equal((long)body.Length, response.Content.Headers.ContentLength ?? -1, "Content-Length is the envelope length");
                        Check.Equal(etag ?? "", response.Headers.ETag?.Tag ?? "", "ETag matches GET");
                    }
                }
                finally
                {
                    await DataTypeApi.DeleteContainerAsync(container, CancellationToken.None);
                }
            }));

            string? aws = FindOnPath("aws");
            string? skip = aws == null ? "AWS CLI (aws) not found on the PATH" : null;

            cases.Add(new TestCaseDescriptor("S3Protocol", "AwsCliListing", "aws s3 ls of a prefix shows PRE entries and only direct keys; list-objects-v2 pages past max-keys", async ct =>
            {
                await WithBucketAsync(async (bucket, s3) =>
                {
                    List<string> keys = new List<string>(_TreeKeys);
                    for (int i = 0; i < 12; i++) keys.Add("dir/p" + i.ToString("D2"));
                    await PutKeysAsync(s3, bucket, keys, ct);
                    RestTestServer server = await SharedServer.GetAsync(ct);
                    string work = Directory.CreateTempSubdirectory("pepperx-aws-").FullName;
                    try
                    {
                        string ls = await AwsAsync(aws!, server, work, ct, "s3", "ls", "s3://" + bucket + "/dir/");
                        List<string> names = new List<string>();
                        foreach (string line in ls.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                        {
                            string[] parts = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                            names.Add(parts[0] == "PRE" ? "PRE " + parts[1] : parts[parts.Length - 1]);
                        }
                        Check.Equal("PRE sub/,p00,p01,p02,p03,p04,p05,p06,p07,p08,p09,p10,p11,x,y", String.Join(",", names), "s3 ls of dir/: " + ls);

                        string paged = await AwsAsync(aws!, server, work, ct, "s3api", "list-objects-v2", "--bucket", bucket, "--page-size", "4", "--query", "Contents[].Key", "--output", "text");
                        string[] pagedKeys = paged.Split(new char[] { '\t', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
                        List<string> sorted = new List<string>(keys);
                        sorted.Sort(StringComparer.Ordinal);
                        Check.Equal(String.Join(",", sorted), String.Join(",", pagedKeys), "list-objects-v2 --page-size 4 follows the tokens to every key");

                        string recursive = await AwsAsync(aws!, server, work, ct, "s3", "ls", "s3://" + bucket + "/", "--recursive", "--page-size", "3");
                        Check.Equal(keys.Count, recursive.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length, "s3 ls --recursive --page-size 3 lists every key");
                    }
                    finally
                    {
                        Directory.Delete(work, true);
                    }
                }, ct);
            }, skipReason: skip));

            cases.Add(new TestCaseDescriptor("S3Protocol", "AwsCliSync", "aws s3 sync up, a second sync uploads nothing, sync down from a prefix round-trips", async ct =>
            {
                await WithBucketAsync(async (bucket, s3) =>
                {
                    RestTestServer server = await SharedServer.GetAsync(ct);
                    string work = Directory.CreateTempSubdirectory("pepperx-aws-").FullName;
                    try
                    {
                        string src = Path.Combine(work, "src");
                        Directory.CreateDirectory(Path.Combine(src, "nested", "deep"));
                        List<string> files = new List<string>();
                        for (int i = 0; i < 9; i++)
                        {
                            string rel = i % 3 == 0 ? "f" + i + ".txt" : (i % 3 == 1 ? Path.Combine("nested", "n" + i + ".txt") : Path.Combine("nested", "deep", "d" + i + ".txt"));
                            File.WriteAllText(Path.Combine(src, rel), "file " + i);
                            files.Add(rel);
                        }

                        string up = await AwsAsync(aws!, server, work, ct, "s3", "sync", src, "s3://" + bucket + "/tree/", "--no-progress", "--page-size", "4");
                        Check.Equal(9, CountLines(up, "upload:"), "first sync uploads nine files: " + up);
                        string again = await AwsAsync(aws!, server, work, ct, "s3", "sync", src, "s3://" + bucket + "/tree/", "--no-progress", "--page-size", "4");
                        Check.Equal(0, CountLines(again, "upload:"), "second sync uploads nothing: " + again);

                        string dst = Path.Combine(work, "dst");
                        string down = await AwsAsync(aws!, server, work, ct, "s3", "sync", "s3://" + bucket + "/tree/nested/", dst, "--no-progress", "--page-size", "2");
                        Check.Equal(6, CountLines(down, "download:"), "sync down from a prefix: " + down);
                        foreach (string rel in files)
                        {
                            if (!rel.StartsWith("nested", StringComparison.Ordinal)) continue;
                            string local = Path.Combine(dst, rel.Substring("nested".Length + 1));
                            Check.Equal(File.ReadAllText(Path.Combine(src, rel)), File.ReadAllText(local), "content of " + rel);
                        }
                    }
                    finally
                    {
                        Directory.Delete(work, true);
                    }
                }, ct);
            }, skipReason: skip));

            cases.Add(new TestCaseDescriptor("S3Protocol", "AwsCliBucketTagging", "aws s3api get-bucket-tagging without tags fails with NoSuchTagSet", async ct =>
            {
                await WithBucketAsync(async (bucket, s3) =>
                {
                    RestTestServer server = await SharedServer.GetAsync(ct);
                    string work = Directory.CreateTempSubdirectory("pepperx-aws-").FullName;
                    try
                    {
                        AwsResult result = await AwsRunAsync(aws!, server, work, ct, "s3api", "get-bucket-tagging", "--bucket", bucket);
                        Check.True(result.ExitCode != 0, "get-bucket-tagging fails");
                        Check.True(result.Error.Contains("An error occurred (NoSuchTagSet) when calling the GetBucketTagging operation: The TagSet does not exist", StringComparison.Ordinal), "NoSuchTagSet: " + result.Error);
                    }
                    finally
                    {
                        Directory.Delete(work, true);
                    }
                }, ct);
            }, skipReason: skip));

            return cases;
        }

        #endregion

        #region Private-Methods

        private static async Task WithBucketAsync(Func<string, AmazonS3Client, Task> body, CancellationToken ct)
        {
            string bucket = await DataTypeApi.NewContainerAsync(ct);
            try
            {
                using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct))
                {
                    await body(bucket, s3);
                }
            }
            finally
            {
                await DataTypeApi.DeleteContainerAsync(bucket, CancellationToken.None);
            }
        }

        private static async Task PutKeysAsync(AmazonS3Client s3, string bucket, IEnumerable<string> keys, CancellationToken ct)
        {
            foreach (string key in keys)
            {
                await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = key, InputStream = new MemoryStream(Encoding.UTF8.GetBytes("v:" + key)) }, ct);
            }
        }

        private static string Keys(List<S3Object>? objects)
        {
            List<string> keys = new List<string>();
            if (objects != null) foreach (S3Object o in objects) keys.Add(o.Key);
            return String.Join(",", keys);
        }

        private static async Task<XElement> ListRawAsync(RestTestServer server, string bucket, string query, int expectStatus, CancellationToken ct)
        {
            using (HttpClient http = new HttpClient())
            using (HttpResponseMessage response = await http.GetAsync(server.S3ServiceUrl!.TrimEnd('/') + "/" + bucket + "?" + query, ct))
            {
                string text = await response.Content.ReadAsStringAsync(ct);
                Check.Equal(expectStatus, (int)response.StatusCode, "GET ?" + query + ": " + text);
                return XDocument.Parse(text).Root!;
            }
        }

        private static List<string> RawKeys(XElement root)
        {
            List<string> keys = new List<string>();
            foreach (XElement c in root.Elements(_Ns + "Contents")) keys.Add(c.Element(_Ns + "Key")?.Value ?? "");
            return keys;
        }

        private static List<string> RawPrefixes(XElement root)
        {
            List<string> prefixes = new List<string>();
            foreach (XElement c in root.Elements(_Ns + "CommonPrefixes")) prefixes.Add(c.Element(_Ns + "Prefix")?.Value ?? "");
            return prefixes;
        }

        private static async Task ExpectNoTagSetAsync(AmazonS3Client s3, string bucket, string label, CancellationToken ct)
        {
            try
            {
                await s3.GetBucketTaggingAsync(new GetBucketTaggingRequest { BucketName = bucket }, ct);
            }
            catch (AmazonS3Exception ex)
            {
                Check.Equal(404, (int)ex.StatusCode, label + ": status");
                Check.Equal("NoSuchTagSet", ex.ErrorCode, label + ": code");
                Check.Equal("The TagSet does not exist", ex.Message, label + ": message");
                return;
            }
            throw new InvalidOperationException(label + ": expected NoSuchTagSet");
        }

        private static int CountLines(string output, string start)
        {
            int count = 0;
            foreach (string line in output.Split('\n'))
            {
                if (line.TrimStart().StartsWith(start, StringComparison.Ordinal)) count++;
            }
            return count;
        }

        private static string? FindOnPath(string tool)
        {
            string? path = Environment.GetEnvironmentVariable("PATH");
            if (String.IsNullOrEmpty(path)) return null;
            foreach (string dir in path.Split(Path.PathSeparator))
            {
                if (String.IsNullOrEmpty(dir)) continue;
                foreach (string name in new string[] { tool, tool + ".exe", tool + ".cmd" })
                {
                    string candidate = Path.Combine(dir, name);
                    if (File.Exists(candidate)) return candidate;
                }
            }
            return null;
        }

        private static async Task<string> AwsAsync(string aws, RestTestServer server, string work, CancellationToken ct, params string[] args)
        {
            AwsResult result = await AwsRunAsync(aws, server, work, ct, args).ConfigureAwait(false);
            if (result.ExitCode != 0) throw new InvalidOperationException("aws " + String.Join(" ", args) + " exited " + result.ExitCode + ": " + result.Error);
            return result.Output;
        }

        private static async Task<AwsResult> AwsRunAsync(string aws, RestTestServer server, string work, CancellationToken ct, params string[] args)
        {
            ProcessStartInfo info = new ProcessStartInfo(aws)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                WorkingDirectory = work
            };
            info.ArgumentList.Add("--endpoint-url");
            info.ArgumentList.Add(server.S3ServiceUrl!.TrimEnd('/'));
            info.ArgumentList.Add("--no-cli-pager");
            foreach (string arg in args) info.ArgumentList.Add(arg);
            info.Environment["AWS_ACCESS_KEY_ID"] = "pepperx";
            info.Environment["AWS_SECRET_ACCESS_KEY"] = "pepperx";
            info.Environment["AWS_DEFAULT_REGION"] = "us-west-1";
            info.Environment["AWS_EC2_METADATA_DISABLED"] = "true";
            info.Environment["AWS_REQUEST_CHECKSUM_CALCULATION"] = "when_required";
            info.Environment["AWS_RESPONSE_CHECKSUM_VALIDATION"] = "when_required";
            info.Environment["AWS_PAGER"] = String.Empty;
            info.Environment["AWS_CONFIG_FILE"] = Path.Combine(work, "aws-config-none");
            info.Environment["AWS_SHARED_CREDENTIALS_FILE"] = Path.Combine(work, "aws-credentials-none");

            using (Process process = Process.Start(info)!)
            using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeout.CancelAfter(TimeSpan.FromMinutes(3));
                Task<string> stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
                Task<string> stderr = process.StandardError.ReadToEndAsync(timeout.Token);
                try
                {
                    await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    try { process.Kill(true); } catch (InvalidOperationException) { }
                    throw;
                }
                return new AwsResult(process.ExitCode, await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false));
            }
        }

        #endregion

        #region Private-Classes

        private sealed class AwsResult
        {
            public int ExitCode { get; }

            public string Output { get; }

            public string Error { get; }

            public AwsResult(int exitCode, string output, string error)
            {
                ExitCode = exitCode;
                Output = output;
                Error = error;
            }
        }

        #endregion
    }
}
