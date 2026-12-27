namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.Runtime;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using Touchstone.Core;

    /// <summary>
    /// Listing order over the entry tree (archive/FILE_PROTOCOLS_PLAN.md FP3.9, layout 4.9 and 7.5): the byte-ordered walk equals a sort
    /// of the full keys, for names built to trip it (bytes that sort before and after '/', folders beside files that share their
    /// prefix, explicit and implicit folders, multi-byte UTF-8), at every page size, prefix, and start key, before and after a
    /// folder rename. Runs in Durable mode (the walk) and Memory mode (the key index), which must agree.
    /// </summary>
    public static class ListingOrderSuite
    {
        #region Public-Members

        /// <summary>
        /// Suite identifier.
        /// </summary>
        public const string SuiteId = "ListingOrder";

        #endregion

        #region Private-Members

        private const string _Bucket = "lorder";

        // Files around the folder "a": '!' (0x21), '-' (0x2D), and '.' (0x2E) sort before '/', '0' (0x30) and '~' after it; "é"
        // is two bytes over 0x7F; 0x01 sorts before every printable byte.
        private static readonly string[] _Keys = new string[]
        {
            "a!b", "a-b", "a.txt", "a/c", "a/b/-", "a/b/.x", "a/b0", "a/b/z", "a0", "a~", "a\u0001", "aé", "a/é/1",
            "b-", "b/", "b/-", "b/a", "img/", "z/y/x.txt", "z/y-", "z/y0/q", "zz", "\u0001top", "~tilde"
        };

        private static readonly int[] _PageSizes = new int[] { 1, 2, 3, 7, 1000 };

        private static readonly string[] _Prefixes = new string[] { "a", "a/", "a/b", "a/b/", "a.", "b/", "img/", "z/y", "z/y/", "q", "\u0001", "é" };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: SuiteId,
                displayName: "Listing order over the entry tree: the walk equals a sort of the full keys",
                cases: new List<TestCaseDescriptor>
                {
                    DbTest.StackCase(SuiteId, "WholeContainer", "Every page size lists the adversarial keys in byte order of the full key", async (stack, ct) =>
                    {
                        string c = await FillAsync(stack, ct).ConfigureAwait(false);
                        List<string> expected = Sorted(_Keys);
                        foreach (int size in _PageSizes)
                        {
                            Check.Equal(Join(expected), Join(await ListAsync(stack, c, null, null, size, ct).ConfigureAwait(false)), "page size " + size);
                        }
                    }),

                    DbTest.StackCase(SuiteId, "Prefixes", "A prefix that ends inside a name, at a '/', or names nothing lists exactly the keys that start with it", async (stack, ct) =>
                    {
                        string c = await FillAsync(stack, ct).ConfigureAwait(false);
                        foreach (string prefix in _Prefixes)
                        {
                            List<string> expected = Sorted(StartingWith(_Keys, prefix));
                            foreach (int size in new int[] { 1, 3, 1000 })
                            {
                                Check.Equal(Join(expected), Join(await ListAsync(stack, c, prefix, null, size, ct).ConfigureAwait(false)), "prefix '" + prefix + "', page size " + size);
                            }
                        }
                    }),

                    DbTest.StackCase(SuiteId, "StartKeys", "A start key (a key, a folder key, or a string between keys) resumes just after it", async (stack, ct) =>
                    {
                        string c = await FillAsync(stack, ct).ConfigureAwait(false);
                        List<string> all = Sorted(_Keys);
                        List<string> starts = new List<string>(all);
                        starts.AddRange(new string[] { "a", "a/", "a/b", "a/b/", "a/c0", "b/-0", "img", "z/", "z/y/", "zzz", "\u0001" });
                        foreach (string start in starts)
                        {
                            List<string> expected = new List<string>();
                            foreach (string k in all) if (RedisKeyComparer.Instance.Compare(k, start) > 0) expected.Add(k);
                            Check.Equal(Join(expected), Join(await ListAsync(stack, c, null, start, 2, ct).ConfigureAwait(false)), "after '" + start + "'");
                        }
                    }),

                    DbTest.StackCase(SuiteId, "AfterRename", "After a folder rename the walk still equals a sort of the full keys", async (stack, ct) =>
                    {
                        string c = await FillAsync(stack, ct).ConfigureAwait(false);
                        await stack.Namespace.RenameAsync(c, "a", "a.0", false, ct).ConfigureAwait(false);
                        await stack.Namespace.RenameAsync(c, "z/y", "b/y", false, ct).ConfigureAwait(false);
                        List<string> renamed = new List<string>();
                        foreach (string k in _Keys)
                        {
                            if (k.StartsWith("a/", StringComparison.Ordinal)) renamed.Add("a.0/" + k.Substring(2));
                            else if (k.StartsWith("z/y/", StringComparison.Ordinal)) renamed.Add("b/y/" + k.Substring(4));
                            else renamed.Add(k);
                        }
                        List<string> expected = Sorted(renamed);
                        foreach (int size in _PageSizes)
                        {
                            Check.Equal(Join(expected), Join(await ListAsync(stack, c, null, null, size, ct).ConfigureAwait(false)), "page size " + size);
                        }
                        Check.Equal(Join(Sorted(StartingWith(renamed, "b/"))), Join(await ListAsync(stack, c, "b/", null, 2, ct).ConfigureAwait(false)), "prefix b/");
                    }),

                    S3Case("S3Delimiter", "S3 ListObjectsV2 with delimiter '/', StartAfter, and continuation tokens agrees with the sorted keys", async (s3, ct) =>
                    {
                        List<string> printable = new List<string>();
                        foreach (string k in _Keys) if (k.IndexOf('\u0001') < 0) printable.Add(k);
                        foreach (string k in printable)
                        {
                            await s3.PutObjectAsync(new PutObjectRequest { BucketName = _Bucket, Key = k, ContentBody = k.EndsWith('/') ? String.Empty : "v" }, ct).ConfigureAwait(false);
                        }
                        List<string> sorted = Sorted(printable);

                        List<string> flat = await S3ListAsync(s3, null, null, null, 2, ct).ConfigureAwait(false);
                        Check.Equal(Join(sorted), Join(flat), "no delimiter, two keys a page");

                        List<string> rolled = await S3ListAsync(s3, null, "/", null, 2, ct).ConfigureAwait(false);
                        Check.Equal(Join(RollUp(sorted, String.Empty)), Join(rolled), "delimiter '/'");

                        List<string> under = await S3ListAsync(s3, "a/", "/", null, 1, ct).ConfigureAwait(false);
                        Check.Equal(Join(RollUp(StartingWith(sorted, "a/"), "a/")), Join(under), "prefix a/ with delimiter");

                        List<string> after = await S3ListAsync(s3, null, null, "a/b/z", 3, ct).ConfigureAwait(false);
                        List<string> tail = new List<string>();
                        foreach (string k in sorted) if (RedisKeyComparer.Instance.Compare(k, "a/b/z") > 0) tail.Add(k);
                        Check.Equal(Join(tail), Join(after), "StartAfter a/b/z");
                    })
                });
        }

        #endregion

        #region Private-Methods

        private static async Task<string> FillAsync(ServiceStack stack, CancellationToken ct)
        {
            string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
            foreach (string k in _Keys)
            {
                if (k.EndsWith('/')) await stack.Namespace.CreateAsync(c, k, new FsCreateRequest { Kind = FsEntryKindEnum.Directory, Exclusive = false }, ct).ConfigureAwait(false);
                else await UnifiedStorageSuite.WriteAsync(stack, c, k, "v", ct).ConfigureAwait(false);
            }
            return c;
        }

        private static async Task<List<string>> ListAsync(ServiceStack stack, string container, string? prefix, string? after, int pageSize, CancellationToken ct)
        {
            List<string> keys = new List<string>();
            string? cursor = after;
            while (true)
            {
                EnumerationQuery query = new EnumerationQuery { MaxResults = pageSize, Prefix = prefix, KeyAfter = cursor, Ordering = EnumerationOrderEnum.KeyAscending, IncludeTotals = false };
                EnumerationResult<ObjectMetadata> page = await stack.Search.EnumerateContainerAsync(container, query, ct).ConfigureAwait(false);
                foreach (ObjectMetadata m in page.Objects)
                {
                    keys.Add(m.Key);
                    cursor = m.Key;
                }
                if (page.EndOfResults || page.Objects.Count == 0) break;
                Check.True(keys.Count <= _Keys.Length, "the listing ends");
            }
            return keys;
        }

        private static async Task<List<string>> S3ListAsync(AmazonS3Client s3, string? prefix, string? delimiter, string? startAfter, int maxKeys, CancellationToken ct)
        {
            List<string> entries = new List<string>();
            string? token = null;
            int guard = 0;
            do
            {
                ListObjectsV2Request request = new ListObjectsV2Request { BucketName = _Bucket, Prefix = prefix, Delimiter = delimiter, StartAfter = startAfter, MaxKeys = maxKeys, ContinuationToken = token };
                ListObjectsV2Response response = await s3.ListObjectsV2Async(request, ct).ConfigureAwait(false);
                List<string> page = new List<string>();
                if (response.S3Objects != null) foreach (S3Object o in response.S3Objects) page.Add(o.Key);
                if (response.CommonPrefixes != null) page.AddRange(response.CommonPrefixes);
                entries.AddRange(Sorted(page));
                token = response.IsTruncated == true ? response.NextContinuationToken : null;
                guard++;
                Check.True(guard <= 100, "the S3 listing ends");
            }
            while (token != null);
            return entries;
        }

        // What a delimiter roll-up of '/' gives: keys with no further '/' after the prefix, and one common prefix per folder.
        private static List<string> RollUp(List<string> sortedKeys, string prefix)
        {
            List<string> result = new List<string>();
            foreach (string k in sortedKeys)
            {
                int slash = k.IndexOf('/', prefix.Length);
                string entry = slash < 0 ? k : k.Substring(0, slash + 1);
                if (result.Count == 0 || !String.Equals(result[result.Count - 1], entry, StringComparison.Ordinal)) result.Add(entry);
            }
            return result;
        }

        private static List<string> StartingWith(IEnumerable<string> keys, string prefix)
        {
            List<string> result = new List<string>();
            foreach (string k in keys) if (k.StartsWith(prefix, StringComparison.Ordinal)) result.Add(k);
            return result;
        }

        // Byte order of the UTF-8 form, compared here without the server's comparer.
        private static List<string> Sorted(IEnumerable<string> keys)
        {
            List<string> result = new List<string>(keys);
            result.Sort((x, y) =>
            {
                byte[] a = RedisKeyCodec.Encode(x);
                byte[] b = RedisKeyCodec.Encode(y);
                int n = Math.Min(a.Length, b.Length);
                for (int i = 0; i < n; i++)
                {
                    if (a[i] != b[i]) return a[i].CompareTo(b[i]);
                }
                return a.Length.CompareTo(b.Length);
            });
            return result;
        }

        private static string Join(List<string> keys)
        {
            return String.Join(" | ", keys);
        }

        private static TestCaseDescriptor S3Case(string caseId, string displayName, Func<AmazonS3Client, CancellationToken, Task> body)
        {
            if (!PostgresTestFixture.IsAvailable() && TestTarget.Current != TestTargetEnum.Memory)
            {
                return new TestCaseDescriptor(SuiteId, caseId, displayName, _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable");
            }
            return new TestCaseDescriptor(SuiteId, caseId, displayName, async ct =>
            {
                await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, true, true, false, false, null, ct).ConfigureAwait(false))
                {
                    AmazonS3Config config = new AmazonS3Config
                    {
                        ServiceURL = server.S3ServiceUrl,
                        ForcePathStyle = true,
                        UseHttp = true,
                        AuthenticationRegion = "us-west-1",
                        RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                        ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
                        MaxErrorRetry = 0
                    };
                    using (AmazonS3Client s3 = new AmazonS3Client(new BasicAWSCredentials("pepperx", "pepperx"), config))
                    {
                        await s3.PutBucketAsync(_Bucket, ct).ConfigureAwait(false);
                        await body(s3, ct).ConfigureAwait(false);
                    }
                }
            });
        }

        #endregion
    }
}
