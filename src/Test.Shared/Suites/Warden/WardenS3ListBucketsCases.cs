namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Core.S3;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.S3;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// <c>ListBuckets</c> paging and prefix through Warden (S04 in <c>S3_IMPROVEMENTS_PLAN.md</c>). Warden answers
    /// <c>ListBuckets</c> from its own <c>containers</c> table: <c>max-buckets</c> pages the buckets the caller may read,
    /// in name order, with a continuation token bound to the tenant; <c>prefix</c> filters and is echoed; when the request
    /// carries any <c>ListBuckets</c> argument each bucket has <c>BucketRegion</c> (the first
    /// <c>DataPlane.S3Protocol.Regions</c> entry), and without one none does; a <c>bucket-region</c> that is not one of
    /// the configured regions is <c>400 InvalidArgument</c> with Amazon S3's messages (S01.4, LB probes). The case of
    /// <see cref="WardenS3EndToEndSuite"/> named <c>ListBucketsPaging</c>, and the unit case of <see cref="WardenS3Suite"/>
    /// named <c>ListBucketsCodec</c>.
    /// </summary>
    public static class WardenS3ListBucketsCases
    {
        #region Public-Methods

        /// <summary>
        /// The end-to-end case: 2,500 buckets in one tenant, pages of 1,000 and of 7, a prefix, a container-scoped
        /// caller, the bucket-region filter, a bad <c>max-buckets</c>, and tokens from another tenant.
        /// </summary>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task RunAsync(CancellationToken ct)
        {
            WardenHarnessOptions options = new WardenHarnessOptions();
            options.NodeCount = 1;
            options.Websockets = false;
            options.McpHttp = false;
            options.McpTcp = false;
            options.Resp = false;
            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            {
                Tenant a = await h.Tenants.CreateAsync(new Tenant { Name = "tenant-a" }, ct).ConfigureAwait(false);
                Tenant b = await h.Tenants.CreateAsync(new Tenant { Name = "tenant-b" }, ct).ConfigureAwait(false);

                // ListBuckets reads only Warden's containers table, so the rows are written there directly.
                List<string> expected = new List<string>();
                for (int i = 0; i < 2500; i++) expected.Add("lb-" + i.ToString("D4", CultureInfo.InvariantCulture));
                Dictionary<string, string> ids = await InsertAsync(h, a.Id, expected, ct).ConfigureAwait(false);
                await InsertAsync(h, b.Id, new List<string> { "lb-0000", "lb-0001", "zz-b" }, ct).ConfigureAwait(false);

                CredentialSecret adminA = await h.CredentialAsync(a.Id, "admin@a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                CredentialSecret adminB = await h.CredentialAsync(b.Id, "admin@b.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                User oneUser = await h.UserAsync(a.Id, "one@a.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false);
                CredentialSecret scoped = await h.GrantAsync(a.Id, oneUser.Id, BuiltInRoles.Viewer, ids["lb-1234"], ct).ConfigureAwait(false);

                using (AmazonS3Client s3a = h.S3Client(adminA))
                using (AmazonS3Client s3b = h.S3Client(adminB))
                using (AmazonS3Client one = h.S3Client(scoped))
                {
                    ListBucketsResponse all = await s3a.ListBucketsAsync(new ListBucketsRequest(), ct).ConfigureAwait(false);
                    Check.True(expected.SequenceEqual(all.Buckets?.Select(x => x.BucketName) ?? Enumerable.Empty<string>()), "ListBuckets without max-buckets returns all 2,500 buckets in name order (" + (all.Buckets?.Count ?? 0) + ")");
                    Check.True(all.ContinuationToken == null, "no token without max-buckets");
                    Check.True(all.Buckets!.All(x => x.BucketRegion == null), "no BucketRegion without arguments (Amazon S3, S01.4 LB-1)");

                    foreach (int size in new int[] { 1000, 7 })
                    {
                        List<string> names = await PageAllAsync(s3a, size, null, ct).ConfigureAwait(false);
                        Check.True(expected.SequenceEqual(names), "pages of " + size + " reach every bucket once, in order (" + names.Count + ")");
                    }

                    List<string> prefixed = await PageAllAsync(s3a, 7, "lb-1", ct).ConfigureAwait(false);
                    Check.True(expected.Where(n => n.StartsWith("lb-1", StringComparison.Ordinal)).SequenceEqual(prefixed), "prefix lb-1 pages its 1,000 buckets (" + prefixed.Count + ")");
                    ListBucketsResponse first = await s3a.ListBucketsAsync(new ListBucketsRequest { MaxBuckets = 2, Prefix = "lb-24" }, ct).ConfigureAwait(false);
                    Check.Equal("lb-2400,lb-2401", String.Join(",", first.Buckets!.Select(x => x.BucketName)), "max-buckets 2 with a prefix");
                    Check.Equal("lb-24", first.Prefix, "Prefix echoed");
                    Check.True(first.Buckets!.All(x => x.BucketRegion == WardenHarness.S3Region), "a paged response has BucketRegion");
                    ListBucketsResponse prefixOnly = await s3a.ListBucketsAsync(new ListBucketsRequest { Prefix = "lb-249" }, ct).ConfigureAwait(false);
                    Check.Equal(10, prefixOnly.Buckets?.Count ?? 0, "prefix only lists its 10 buckets");
                    Check.Equal("lb-249", prefixOnly.Prefix, "prefix only: Prefix echoed (S01.4 LB-2)");
                    Check.True(prefixOnly.Buckets!.All(x => x.BucketRegion == WardenHarness.S3Region), "prefix only: every bucket has BucketRegion (S01.4 LB-2)");
                    string tokenA = first.ContinuationToken;
                    Check.True(!String.IsNullOrEmpty(tokenA), "a token when more remain");

                    // A container-scoped caller pages only what it may read.
                    ListBucketsResponse mine = await one.ListBucketsAsync(new ListBucketsRequest { MaxBuckets = 1 }, ct).ConfigureAwait(false);
                    Check.Equal("lb-1234", String.Join(",", mine.Buckets?.Select(x => x.BucketName) ?? Enumerable.Empty<string>()), "a container-scoped caller lists its one bucket");
                    Check.True(mine.ContinuationToken == null, "and gets no token");

                    // Tokens are bound to the tenant: A's token at B, and one forged for A and sent by B, are refused.
                    await ExpectInvalidAsync(() => s3b.ListBucketsAsync(new ListBucketsRequest { MaxBuckets = 2, ContinuationToken = tokenA }, ct), "tenant A's token sent by tenant B").ConfigureAwait(false);
                    ListBucketsResponse pageB = await s3b.ListBucketsAsync(new ListBucketsRequest { MaxBuckets = 1 }, ct).ConfigureAwait(false);
                    Check.Equal("lb-0000", pageB.Buckets!.Single().BucketName, "tenant B sees only its buckets");
                    await ExpectInvalidAsync(() => s3a.ListBucketsAsync(new ListBucketsRequest { MaxBuckets = 1, ContinuationToken = pageB.ContinuationToken }, ct), "tenant B's token sent by tenant A").ConfigureAwait(false);
                    await ExpectInvalidAsync(() => s3a.ListBucketsAsync(new ListBucketsRequest { ContinuationToken = S3BucketListing.EncodeToken(b.Id, "lb-0000") }, ct), "a token forged for tenant B").ConfigureAwait(false);
                    await ExpectInvalidAsync(() => s3a.ListBucketsAsync(new ListBucketsRequest { ContinuationToken = "garbage!" }, ct), "garbage").ConfigureAwait(false);
                    ListBucketsResponse restB = await s3b.ListBucketsAsync(new ListBucketsRequest { MaxBuckets = 5, ContinuationToken = pageB.ContinuationToken }, ct).ConfigureAwait(false);
                    Check.Equal("lb-0001,zz-b", String.Join(",", restB.Buckets!.Select(x => x.BucketName)), "tenant B's own token resumes its listing");
                    ListBucketsResponse tokenOnly = await s3b.ListBucketsAsync(new ListBucketsRequest { ContinuationToken = pageB.ContinuationToken }, ct).ConfigureAwait(false);
                    Check.Equal("lb-0001,zz-b", String.Join(",", tokenOnly.Buckets!.Select(x => x.BucketName)), "a continuation-token without max-buckets returns the rest (S01.4 LB-5)");
                    Check.True(tokenOnly.ContinuationToken == null, "and no further token");
                    Check.True(tokenOnly.Buckets!.All(x => x.BucketRegion == WardenHarness.S3Region), "continuation-token alone: every bucket has BucketRegion");

                    foreach (int bad in new int[] { 0, 10001 })
                    {
                        AmazonS3Exception ex = await CatchAsync(() => s3a.ListBucketsAsync(new ListBucketsRequest { MaxBuckets = bad }, ct)).ConfigureAwait(false);
                        Check.Equal(400, (int)ex.StatusCode, "max-buckets " + bad + " status");
                        Check.Equal("InvalidArgument", ex.ErrorCode, "max-buckets " + bad + " code");
                        Check.Equal(S3BucketListing.MaxBucketsRangeMessage, ex.Message, "max-buckets " + bad + " message");
                    }

                    ListBucketsResponse inRegion = await s3b.ListBucketsAsync(new ListBucketsRequest { BucketRegion = WardenHarness.S3Region }, ct).ConfigureAwait(false);
                    Check.Equal(3, inRegion.Buckets?.Count ?? 0, "bucket-region " + WardenHarness.S3Region + " lists every bucket");
                    Check.True(inRegion.Buckets!.All(x => x.BucketRegion == WardenHarness.S3Region), "bucket-region alone: every bucket has BucketRegion");
                    foreach (string[] c in new[]
                    {
                        new[] { "eu-west-3", S3BucketListing.OtherRegionMessage },
                        new[] { "not-a-region", "Argument value not-a-region is not a valid AWS Region" }
                    })
                    {
                        AmazonS3Exception ex = await CatchAsync(() => s3b.ListBucketsAsync(new ListBucketsRequest { BucketRegion = c[0] }, ct)).ConfigureAwait(false);
                        Check.Equal(400, (int)ex.StatusCode, "bucket-region " + c[0] + " status (S01.4 LB-6, LB-7)");
                        Check.Equal("InvalidArgument", ex.ErrorCode, "bucket-region " + c[0] + " code");
                        Check.Equal(c[1], ex.Message, "bucket-region " + c[0] + " message");
                    }
                }
            }
        }

        /// <summary>
        /// The unit case: the token codec, <c>max-buckets</c> parsing, and the XML Warden writes.
        /// </summary>
        /// <returns>Task.</returns>
        public static Task CodecAsync()
        {
            string token = S3BucketListing.EncodeToken("tenant-1", "photos");
            Check.True(S3BucketListing.TryDecodeToken(token, "tenant-1", out string name) && name == "photos", "a token round-trips in its scope");
            Check.False(S3BucketListing.TryDecodeToken(token, "tenant-2", out _), "a token is refused in another scope");
            Check.False(S3BucketListing.TryDecodeToken(token, String.Empty, out _), "a tenant's token is refused on a node");
            Check.False(token.Contains("photos", StringComparison.Ordinal) || token.Contains("tenant", StringComparison.Ordinal), "the token is opaque: " + token);
            foreach (string bad in new string[] { "", "!", "A", "AAAA", "YjEKdGVuYW50LTEK", "eDEKdGVuYW50LTEKcGhvdG9z" })
            {
                Check.False(S3BucketListing.TryDecodeToken(bad, "tenant-1", out _), "refused: '" + bad + "'");
            }

            Check.True(S3BucketListing.ParseMaxBuckets(null, out int? none) == null && none == null, "no max-buckets");
            Check.True(S3BucketListing.ParseMaxBuckets("10000", out int? most) == null && most == 10000, "max-buckets 10000");
            Check.Equal(S3BucketListing.MaxBucketsRangeMessage, S3BucketListing.ParseMaxBuckets("0", out _), "max-buckets 0");
            Check.Equal(S3BucketListing.MaxBucketsRangeMessage, S3BucketListing.ParseMaxBuckets("10001", out _), "max-buckets 10001");
            Check.Equal(S3BucketListing.MaxBucketsFormatMessage, S3BucketListing.ParseMaxBuckets("abc", out _), "max-buckets abc");
            Check.Equal(S3BucketListing.MaxBucketsFormatMessage, S3BucketListing.ParseMaxBuckets("99999999999", out _), "max-buckets past Int32");

            // bucket-region (S01.4 LB-6, LB-7): one of the endpoint's regions passes; another region name is refused with
            // the regional-endpoint message; anything that is not a region name with the "not a valid AWS Region" one.
            List<string> regions = new List<string> { "us-west-1", "us-east-1" };
            Check.True(S3BucketListing.CheckBucketRegion(null, regions) == null && S3BucketListing.CheckBucketRegion("", regions) == null, "no bucket-region");
            Check.True(S3BucketListing.CheckBucketRegion("us-west-1", regions) == null && S3BucketListing.CheckBucketRegion("us-east-1", regions) == null, "an endpoint region");
            Check.True(S3BucketListing.CheckBucketRegion("local", new List<string> { "local" }) == null, "a configured region that is not an AWS name");
            foreach (string other in new string[] { "eu-west-3", "us-gov-west-1", "ap-southeast-2", "cn-north-1", "il-central-1" })
            {
                Check.Equal(S3BucketListing.OtherRegionMessage, S3BucketListing.CheckBucketRegion(other, regions), "another region: " + other);
            }

            foreach (string bad in new string[] { "not-a-region", "US-WEST-1", "us-west", "uswest1", "us-west-1a", "u-west-1", " us-west-1" })
            {
                Check.Equal("Argument value " + bad + " is not a valid AWS Region", S3BucketListing.CheckBucketRegion(bad, regions), "not a region: '" + bad + "'");
            }

            Check.False(S3BucketListing.IsParameterized(null, null, null, null), "no arguments: no BucketRegion");
            Check.False(S3BucketListing.IsParameterized("", "", "", ""), "empty arguments: no BucketRegion");
            Check.True(S3BucketListing.IsParameterized("p", null, null, null) && S3BucketListing.IsParameterized(null, "5", null, null) && S3BucketListing.IsParameterized(null, null, "t", null) && S3BucketListing.IsParameterized(null, null, null, "us-west-1"), "any one argument: BucketRegion");

            S3BucketMapping bucket = new S3BucketMapping { Name = "photos", CreatedUtc = new DateTime(2026, 12, 12, 1, 2, 3, DateTimeKind.Utc) };
            string xml = S3Xml.ListBuckets("t", "tenant", new List<S3BucketMapping> { bucket }, "us-west-1", "ph", "TOKEN");
            Check.True(xml.Contains("<Bucket><Name>photos</Name><CreationDate>2026-12-12T01:02:03.000Z</CreationDate><BucketRegion>us-west-1</BucketRegion></Bucket></Buckets><Prefix>ph</Prefix><ContinuationToken>TOKEN</ContinuationToken></ListAllMyBucketsResult>", StringComparison.Ordinal), "element order: " + xml);
            string plain = S3Xml.ListBuckets("t", "tenant", new List<S3BucketMapping> { bucket });
            Check.False(plain.Contains("BucketRegion", StringComparison.Ordinal) || plain.Contains("Prefix", StringComparison.Ordinal) || plain.Contains("ContinuationToken", StringComparison.Ordinal), "the short form omits the paging elements");
            string error = S3Xml.Error("InvalidArgument", "m", null, "rid", "max-buckets", "0");
            Check.True(error.Contains("<Message>m</Message><ArgumentName>max-buckets</ArgumentName><ArgumentValue>0</ArgumentValue><RequestId>rid</RequestId>", StringComparison.Ordinal), "InvalidArgument names the argument: " + error);
            return Task.CompletedTask;
        }

        #endregion

        #region Private-Methods

        private static async Task<Dictionary<string, string>> InsertAsync(WardenHarness h, string tenantId, List<string> names, CancellationToken ct)
        {
            Dictionary<string, string> ids = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int start = 0; start < names.Count; start += 50)
            {
                List<Task<FrontendContainer?>> batch = new List<Task<FrontendContainer?>>();
                for (int i = start; i < Math.Min(start + 50, names.Count); i++)
                {
                    FrontendContainer row = new FrontendContainer
                    {
                        TenantId = tenantId,
                        Name = names[i],
                        BackendName = "wx-" + Guid.NewGuid().ToString("N"),
                        State = ContainerStateEnum.Active
                    };
                    batch.Add(h.Server.Database!.Containers.CreateAsync(row, ct));
                }

                foreach (FrontendContainer? created in await Task.WhenAll(batch).ConfigureAwait(false))
                {
                    Check.NotNull(created, "container row written");
                    ids[created!.Name] = created.Id;
                }
            }

            return ids;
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
                if (page.Buckets != null) names.AddRange(page.Buckets.Select(x => x.BucketName));
                Check.True(page.Buckets == null || page.Buckets.All(x => x.BucketRegion == WardenHarness.S3Region), "every paged bucket has BucketRegion (page " + pages + ")");
                pages++;
                if (pages > 10000) throw new InvalidOperationException("ListBuckets paging did not end.");
            }
            while (token != null);
            return names;
        }

        private static async Task ExpectInvalidAsync(Func<Task> call, string what)
        {
            AmazonS3Exception ex = await CatchAsync(call).ConfigureAwait(false);
            Check.Equal(400, (int)ex.StatusCode, what + ": status");
            Check.Equal("InvalidArgument", ex.ErrorCode, what + ": code");
            Check.Equal(S3BucketListing.InvalidTokenMessage, ex.Message, what + ": message");
        }

        private static async Task<AmazonS3Exception> CatchAsync(Func<Task> call)
        {
            try
            {
                await call().ConfigureAwait(false);
            }
            catch (AmazonS3Exception ex)
            {
                return ex;
            }

            throw new InvalidOperationException("The request was expected to fail with an S3 error.");
        }

        #endregion
    }
}
