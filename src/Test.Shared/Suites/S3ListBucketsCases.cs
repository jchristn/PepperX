namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;
    using System.Xml.Linq;
    using Amazon.S3;
    using Amazon.S3.Model;
    using Touchstone.Core;

    /// <summary>
    /// <c>ListBuckets</c> paging and prefix on a node (S04 in <c>S3_IMPROVEMENTS_PLAN.md</c>): every bucket is listed in
    /// name order, <c>max-buckets</c> pages with an opaque <c>ContinuationToken</c>, <c>prefix</c> filters and is echoed,
    /// each bucket carries <c>BucketRegion</c> (<c>S3.Region</c>), <c>bucket-region</c> filters, and a bad
    /// <c>max-buckets</c> or a token the node did not issue is <c>400 InvalidArgument</c> with Amazon S3's message. Part
    /// of <see cref="S3ProtocolSuite"/>, so it runs in Durable and Memory mode.
    /// </summary>
    public static class S3ListBucketsCases
    {
        #region Private-Members

        private const string SuiteId = "S3Protocol";
        private const string Region = "us-west-1";
        private const string Ns = "{http://s3.amazonaws.com/doc/2006-03-01/}";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the cases.
        /// </summary>
        /// <returns>Test cases.</returns>
        public static List<TestCaseDescriptor> Build()
        {
            return new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(SuiteId, "ListBucketsPaging", "S04.4: 2,500 buckets: ListBuckets without max-buckets returns all of them in name order; AWSSDK.S3 pages of 1,000 and of 7 reach every bucket once, in order, with a ContinuationToken on every page but the last; a prefix pages its 1,000 buckets and is echoed; every bucket has BucketRegion", ct => PagingAsync(ct)),
                new TestCaseDescriptor(SuiteId, "ListBucketsArguments", "S04: max-buckets 0, 10001, and abc are 400 InvalidArgument with Amazon S3's messages; a forged token, a ListObjectsV2 token, and garbage are 400 InvalidArgument \"The continuation token provided is incorrect\"; bucket-region filters by S3.Region; an exact page has no token; Prefix and ContinuationToken follow Buckets", ct => ArgumentsAsync(ct))
            };
        }

        #endregion

        #region Private-Methods

        private static async Task PagingAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, true, false, false, false, null, ct).ConfigureAwait(false))
            using (HttpClient http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) })
            using (AmazonS3Client s3 = S3UploadModeCases.DefaultClient(server.S3ServiceUrl!, "anything", "anything"))
            {
                List<string> expected = new List<string>();
                for (int i = 0; i < 2500; i++) expected.Add("lb-" + i.ToString("D4", CultureInfo.InvariantCulture));
                await CreateAsync(http, server.S3ServiceUrl!, expected, ct).ConfigureAwait(false);

                ListBucketsResponse all = await s3.ListBucketsAsync(new ListBucketsRequest(), ct).ConfigureAwait(false);
                Check.Equal(2500, all.Buckets?.Count ?? 0, "ListBuckets without max-buckets returns every bucket");
                Check.True(expected.SequenceEqual(all.Buckets!.Select(b => b.BucketName)), "in name order");
                Check.True(all.ContinuationToken == null, "no ContinuationToken without max-buckets");
                Check.True(all.Buckets!.All(b => b.BucketRegion == Region), "every bucket has BucketRegion " + Region);

                foreach (int size in new int[] { 1000, 7 })
                {
                    List<string> names = await PageAllAsync(s3, size, null, ct).ConfigureAwait(false);
                    Check.True(expected.SequenceEqual(names), "pages of " + size + " reach every bucket once, in order (" + names.Count + ")");
                }

                List<string> prefixed = await PageAllAsync(s3, 7, "lb-1", ct).ConfigureAwait(false);
                Check.True(expected.Where(n => n.StartsWith("lb-1", StringComparison.Ordinal)).SequenceEqual(prefixed), "prefix lb-1 pages its 1,000 buckets (" + prefixed.Count + ")");

                ListBucketsResponse one = await s3.ListBucketsAsync(new ListBucketsRequest { MaxBuckets = 3, Prefix = "lb-24" }, ct).ConfigureAwait(false);
                Check.Equal("lb-2400,lb-2401,lb-2402", String.Join(",", one.Buckets!.Select(b => b.BucketName)), "max-buckets 3 with a prefix");
                Check.Equal("lb-24", one.Prefix, "Prefix echoed");
                Check.True(!String.IsNullOrEmpty(one.ContinuationToken), "ContinuationToken when more remain");
            }
        }

        private static async Task ArgumentsAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, true, false, false, false, null, ct).ConfigureAwait(false))
            using (HttpClient http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) })
            {
                string url = server.S3ServiceUrl!;
                await CreateAsync(http, url, new List<string> { "arg-a", "arg-b", "arg-c", "other" }, ct).ConfigureAwait(false);

                foreach (string[] c in new[]
                {
                    new[] { "0", "Argument max-buckets must be an integer between 1 and 10000" },
                    new[] { "10001", "Argument max-buckets must be an integer between 1 and 10000" },
                    new[] { "abc", "Provided max-buckets not an integer or within integer range" }
                })
                {
                    XElement error = await ExpectAsync(http, url + "/?max-buckets=" + c[0], 400, ct).ConfigureAwait(false);
                    Check.Equal("InvalidArgument", Value(error, "Code"), "max-buckets=" + c[0] + " code");
                    Check.Equal(c[1], Value(error, "Message"), "max-buckets=" + c[0] + " message");
                    Check.Equal("max-buckets", Value(error, "ArgumentName"), "max-buckets=" + c[0] + " ArgumentName");
                }

                XElement page = await ExpectAsync(http, url + "/?max-buckets=2&prefix=arg-", 200, ct).ConfigureAwait(false);
                Check.Equal("arg-a,arg-b", String.Join(",", Names(page)), "first page");
                List<string> order = page.Elements().Select(e => e.Name.LocalName).ToList();
                Check.Equal("Owner,Buckets,Prefix,ContinuationToken", String.Join(",", order), "element order");
                Check.Equal(Region, page.Element(Ns + "Buckets")!.Element(Ns + "Bucket")!.Element(Ns + "BucketRegion")?.Value, "BucketRegion");
                string token = Value(page, "ContinuationToken")!;

                XElement second = await ExpectAsync(http, url + "/?max-buckets=2&prefix=arg-&continuation-token=" + Uri.EscapeDataString(token), 200, ct).ConfigureAwait(false);
                Check.Equal("arg-c", String.Join(",", Names(second)), "second page");
                Check.True(Value(second, "ContinuationToken") == null, "no token on the last page");

                XElement exact = await ExpectAsync(http, url + "/?max-buckets=3&prefix=arg-", 200, ct).ConfigureAwait(false);
                Check.Equal(3, Names(exact).Count, "an exact page");
                Check.True(Value(exact, "ContinuationToken") == null, "an exact page has no token");

                // A token another scope issued (a Warden tenant's), one ListObjectsV2 issued, and garbage.
                string forged = PepperX.Core.S3.S3BucketListing.EncodeToken("another-tenant", "arg-a");
                await CreateAsync(http, url, new List<string> { "keys" }, ct).ConfigureAwait(false);
                await SendAsync(http, HttpMethod.Put, url + "/keys/k1", ct).ConfigureAwait(false);
                await SendAsync(http, HttpMethod.Put, url + "/keys/k2", ct).ConfigureAwait(false);
                XElement objects = await ExpectAsync(http, url + "/keys?list-type=2&max-keys=1", 200, ct).ConfigureAwait(false);
                string objectToken = Value(objects, "NextContinuationToken")!;
                foreach (string bad in new string[] { forged, objectToken, "not-a-token!", "AAAA" })
                {
                    XElement error = await ExpectAsync(http, url + "/?continuation-token=" + Uri.EscapeDataString(bad), 400, ct).ConfigureAwait(false);
                    Check.Equal("InvalidArgument", Value(error, "Code"), "token " + bad + " code");
                    Check.Equal("The continuation token provided is incorrect", Value(error, "Message"), "token " + bad + " message");
                }

                XElement inRegion = await ExpectAsync(http, url + "/?bucket-region=" + Region, 200, ct).ConfigureAwait(false);
                Check.Equal(5, Names(inRegion).Count, "bucket-region " + Region + " lists every bucket");
                XElement elsewhere = await ExpectAsync(http, url + "/?bucket-region=eu-west-1", 200, ct).ConfigureAwait(false);
                Check.Equal(0, Names(elsewhere).Count, "bucket-region eu-west-1 lists nothing");

                XElement plain = await ExpectAsync(http, url + "/", 200, ct).ConfigureAwait(false);
                Check.Equal("arg-a,arg-b,arg-c,keys,other", String.Join(",", Names(plain)), "ListBuckets without arguments");
                Check.Equal("Owner,Buckets", String.Join(",", plain.Elements().Select(e => e.Name.LocalName)), "no Prefix or ContinuationToken without arguments");
            }
        }

        private static async Task<List<string>> PageAllAsync(AmazonS3Client s3, int size, string? prefix, CancellationToken ct)
        {
            List<string> names = new List<string>();
            string? token = null;
            int pages = 0;
            do
            {
                ListBucketsResponse page = await s3.ListBucketsAsync(new ListBucketsRequest { MaxBuckets = size, Prefix = prefix, ContinuationToken = token }, ct).ConfigureAwait(false);
                int count = page.Buckets?.Count ?? 0;
                token = page.ContinuationToken;
                if (token != null) Check.Equal(size, count, "a page with a token is full (page " + pages + ")");
                else Check.True(count <= size, "the last page is at most " + size);
                if (page.Buckets != null) names.AddRange(page.Buckets.Select(b => b.BucketName));
                pages++;
                if (pages > 10000) throw new InvalidOperationException("ListBuckets paging did not end.");
            }
            while (token != null);
            return names;
        }

        private static async Task CreateAsync(HttpClient http, string url, List<string> names, CancellationToken ct)
        {
            for (int start = 0; start < names.Count; start += 50)
            {
                List<Task> batch = new List<Task>();
                for (int i = start; i < Math.Min(start + 50, names.Count); i++) batch.Add(SendAsync(http, HttpMethod.Put, url + "/" + names[i], ct));
                await Task.WhenAll(batch).ConfigureAwait(false);
            }
        }

        private static async Task SendAsync(HttpClient http, HttpMethod method, string url, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, url) { Content = new ByteArrayContent(Array.Empty<byte>()) })
            using (HttpResponseMessage response = await http.SendAsync(request, ct).ConfigureAwait(false))
            {
                Check.Equal(200, (int)response.StatusCode, method + " " + url);
            }
        }

        private static async Task<XElement> ExpectAsync(HttpClient http, string url, int status, CancellationToken ct)
        {
            using (HttpResponseMessage response = await http.GetAsync(url, ct).ConfigureAwait(false))
            {
                string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.Equal(status, (int)response.StatusCode, "GET " + url + ": " + body);
                return XDocument.Parse(body).Root!;
            }
        }

        private static List<string> Names(XElement root)
        {
            return root.Descendants().Where(e => e.Name.LocalName == "Name" && e.Parent?.Name.LocalName == "Bucket").Select(e => e.Value).ToList();
        }

        private static string? Value(XElement root, string name)
        {
            return root.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value;
        }

        #endregion
    }
}
