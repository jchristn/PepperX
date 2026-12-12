namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.Runtime;
    using Amazon.S3;
    using Amazon.S3.Model;
    using Touchstone.Core;

    /// <summary>
    /// Verifies S3 multipart uploads end-to-end through the AWS SDK against an in-process server, including
    /// the lifecycle, list operations, abort, and ETag parity across GET/HEAD/LIST for both single-part and
    /// multipart-assembled objects.
    /// </summary>
    public static class S3MultipartSuite
    {
        private static readonly int _MinPartBytes = 5 * 1024 * 1024;

        /// <summary>
        /// Build the S3 multipart suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            if (!PostgresTestFixture.IsAvailable())
            {
                return new TestSuiteDescriptor("S3Multipart", "S3 multipart", new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor("S3Multipart", "Unavailable", "S3 multipart (database unavailable)", _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable")
                });
            }

            return new TestSuiteDescriptor(
                suiteId: "S3Multipart",
                displayName: "S3 multipart",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor("S3Multipart", "Lifecycle", "Initiate, upload two parts, list, complete, and read via AWS SDK", async ct =>
                    {
                        using (AmazonS3Client s3 = await NewClientAsync(ct))
                        {
                            string bucket = DbTest.NewContainerName();
                            await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, ct);

                            InitiateMultipartUploadResponse init = await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = "big" }, ct);
                            Check.True(!String.IsNullOrEmpty(init.UploadId), "upload id returned");

                            byte[] part1 = FillBytes(_MinPartBytes, 0x41); // 5 MiB of 'A'
                            byte[] part2 = Encoding.UTF8.GetBytes("-tail");

                            UploadPartResponse up1 = await s3.UploadPartAsync(new UploadPartRequest
                            {
                                BucketName = bucket, Key = "big", UploadId = init.UploadId, PartNumber = 1, InputStream = new MemoryStream(part1), PartSize = part1.Length
                            }, ct);
                            UploadPartResponse up2 = await s3.UploadPartAsync(new UploadPartRequest
                            {
                                BucketName = bucket, Key = "big", UploadId = init.UploadId, PartNumber = 2, InputStream = new MemoryStream(part2), PartSize = part2.Length
                            }, ct);

                            int listed = 0;
                            int partMarker = 0;
                            while (true)
                            {
                                ListPartsResponse parts = await s3.ListPartsAsync(new ListPartsRequest { BucketName = bucket, Key = "big", UploadId = init.UploadId, MaxParts = 1000, PartNumberMarker = partMarker.ToString() }, ct);
                                listed += parts.Parts.Count;
                                if (parts.IsTruncated != true) break;
                                partMarker = parts.NextPartNumberMarker ?? 0;
                            }
                            Check.Equal(2, listed, "two parts listed");

                            ListMultipartUploadsResponse uploads = await s3.ListMultipartUploadsAsync(new ListMultipartUploadsRequest { BucketName = bucket }, ct);
                            bool found = false;
                            foreach (MultipartUpload u in uploads.MultipartUploads) if (u.UploadId == init.UploadId) found = true;
                            Check.True(found, "in-progress upload listed");

                            CompleteMultipartUploadResponse done = await s3.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest
                            {
                                BucketName = bucket, Key = "big", UploadId = init.UploadId,
                                PartETags = new List<PartETag> { new PartETag(1, up1.ETag), new PartETag(2, up2.ETag) }
                            }, ct);

                            Check.True(done.ETag.Contains("-2"), "multipart etag has part count suffix");

                            using (GetObjectResponse get = await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "big" }, ct))
                            using (MemoryStream ms = new MemoryStream())
                            {
                                await get.ResponseStream.CopyToAsync(ms, ct);
                                byte[] all = ms.ToArray();
                                Check.Equal(part1.Length + part2.Length, all.Length, "assembled length");
                                Check.Equal("-tail", Encoding.UTF8.GetString(all, part1.Length, part2.Length), "tail bytes");
                            }

                            await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = "big" }, ct);
                            await s3.DeleteBucketAsync(new DeleteBucketRequest { BucketName = bucket }, ct);
                        }
                    }),

                    new TestCaseDescriptor("S3Multipart", "Abort", "An aborted upload no longer lists and cannot complete", async ct =>
                    {
                        using (AmazonS3Client s3 = await NewClientAsync(ct))
                        {
                            string bucket = DbTest.NewContainerName();
                            await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, ct);
                            InitiateMultipartUploadResponse init = await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = "k" }, ct);
                            await s3.UploadPartAsync(new UploadPartRequest { BucketName = bucket, Key = "k", UploadId = init.UploadId, PartNumber = 1, InputStream = new MemoryStream(Encoding.UTF8.GetBytes("data")), PartSize = 4 }, ct);

                            await s3.AbortMultipartUploadAsync(new AbortMultipartUploadRequest { BucketName = bucket, Key = "k", UploadId = init.UploadId }, ct);

                            // AWS SDK v4 leaves response collections null when the server returns an empty
                            // list, and after an abort there are no in-progress uploads to enumerate.
                            ListMultipartUploadsResponse uploads = await s3.ListMultipartUploadsAsync(new ListMultipartUploadsRequest { BucketName = bucket }, ct);
                            foreach (MultipartUpload u in uploads.MultipartUploads ?? new List<MultipartUpload>()) Check.True(u.UploadId != init.UploadId, "aborted upload not listed");

                            await s3.DeleteBucketAsync(new DeleteBucketRequest { BucketName = bucket }, ct);
                        }
                    }),

                    new TestCaseDescriptor("S3Multipart", "RangedDownload", "Ranged GET returns the correct bytes and a numeric Content-Range total", async ct =>
                    {
                        RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                        string bucket = DbTest.NewContainerName();
                        byte[] body = Encoding.UTF8.GetBytes("0123456789ABCDEF");

                        using (AmazonS3Client s3 = await NewClientAsync(ct))
                        {
                            await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, ct);
                            await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "r.bin", InputStream = new MemoryStream(body) }, ct);

                            // AWS SDK byte-range GET returns exactly the requested bytes.
                            using (GetObjectResponse ranged = await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "r.bin", ByteRange = new ByteRange(4, 8) }, ct))
                            using (MemoryStream ms = new MemoryStream())
                            {
                                await ranged.ResponseStream.CopyToAsync(ms, ct);
                                Check.Equal("45678", Encoding.UTF8.GetString(ms.ToArray()), "ranged bytes 4-8 inclusive");
                            }
                        }

                        // Raw HTTP range request: 206 with a numeric Content-Range total (the S3Server 7.3.1 fix),
                        // not the old "bytes start-end/*". This is what lets aws s3 cp download large objects.
                        using (HttpClient http = new HttpClient())
                        {
                            HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, server.S3ServiceUrl + "/" + bucket + "/r.bin");
                            req.Headers.Range = new RangeHeaderValue(4, 8);
                            using (HttpResponseMessage resp = await http.SendAsync(req, ct))
                            {
                                Check.Equal(206, (int)resp.StatusCode, "partial content status");
                                string? contentRange = null;
                                if (resp.Content.Headers.TryGetValues("Content-Range", out IEnumerable<string>? vals))
                                {
                                    foreach (string v in vals) { contentRange = v; break; }
                                }
                                Check.NotNull(contentRange, "Content-Range present");
                                Check.Equal("bytes 4-8/" + body.Length, contentRange, "numeric Content-Range total");
                            }
                        }

                        using (AmazonS3Client s3 = await NewClientAsync(ct))
                        {
                            await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = "r.bin" }, ct);
                            await s3.DeleteBucketAsync(new DeleteBucketRequest { BucketName = bucket }, ct);
                        }
                    }),

                    new TestCaseDescriptor("S3Multipart", "EtagParity", "GET, HEAD, and LIST agree on ETag for single-part and multipart objects", async ct =>
                    {
                        using (AmazonS3Client s3 = await NewClientAsync(ct))
                        {
                            string bucket = DbTest.NewContainerName();
                            await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, ct);

                            // Single-part PutObject: ETag is a plain MD5 (no suffix).
                            byte[] body = Encoding.UTF8.GetBytes("single-part-body");
                            await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "single", InputStream = new MemoryStream(body) }, ct);
                            string getEtag = (await s3.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = bucket, Key = "single" }, ct)).ETag;
                            string listEtag = await ListEtagAsync(s3, bucket, "single", ct);
                            string expectedMd5 = "\"" + Convert.ToHexString(MD5.HashData(body)).ToLowerInvariant() + "\"";
                            Check.Equal(expectedMd5, getEtag, "single-part HEAD etag is md5");
                            Check.Equal(expectedMd5, listEtag, "single-part LIST etag is md5");
                            Check.False(getEtag.Contains("-"), "single-part etag has no part suffix");

                            // Multipart object: ETag carries the -N suffix and is consistent across HEAD/LIST.
                            InitiateMultipartUploadResponse init = await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = "multi" }, ct);
                            byte[] p1 = FillBytes(_MinPartBytes, 0x42);
                            byte[] p2 = Encoding.UTF8.GetBytes("end");
                            UploadPartResponse u1 = await s3.UploadPartAsync(new UploadPartRequest { BucketName = bucket, Key = "multi", UploadId = init.UploadId, PartNumber = 1, InputStream = new MemoryStream(p1), PartSize = p1.Length }, ct);
                            UploadPartResponse u2 = await s3.UploadPartAsync(new UploadPartRequest { BucketName = bucket, Key = "multi", UploadId = init.UploadId, PartNumber = 2, InputStream = new MemoryStream(p2), PartSize = p2.Length }, ct);
                            CompleteMultipartUploadResponse done = await s3.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest
                            {
                                BucketName = bucket, Key = "multi", UploadId = init.UploadId,
                                PartETags = new List<PartETag> { new PartETag(1, u1.ETag), new PartETag(2, u2.ETag) }
                            }, ct);

                            string mHead = (await s3.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = bucket, Key = "multi" }, ct)).ETag;
                            string mList = await ListEtagAsync(s3, bucket, "multi", ct);
                            string mGet;
                            using (GetObjectResponse g = await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "multi" }, ct))
                            {
                                mGet = g.ETag;
                            }
                            Check.Equal(Normalize(done.ETag), Normalize(mHead), "multipart complete/HEAD etag agree");
                            Check.Equal(Normalize(done.ETag), Normalize(mList), "multipart complete/LIST etag agree");
                            Check.Equal(Normalize(done.ETag), Normalize(mGet), "multipart complete/GET etag agree");
                            Check.True(Normalize(mHead).EndsWith("-2\""), "multipart etag has -2 suffix");

                            await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = "single" }, ct);
                            await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = "multi" }, ct);
                            await s3.DeleteBucketAsync(new DeleteBucketRequest { BucketName = bucket }, ct);
                        }
                    }),

                    new TestCaseDescriptor("S3Multipart", "ListPartsUnknownUpload", "ListParts on an unknown upload id fails rather than returning an empty page", async ct =>
                    {
                        using (AmazonS3Client s3 = await NewClientAsync(ct))
                        {
                            string bucket = DbTest.NewContainerName();
                            await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, ct);

                            // A bogus upload id must be rejected, not silently answered with an empty part
                            // list -- otherwise a client resuming a lost upload would never learn it is gone.
                            await Check.ThrowsAsync<AmazonS3Exception>(
                                () => s3.ListPartsAsync(new ListPartsRequest { BucketName = bucket, Key = "ghost", UploadId = "pepperx-nonexistent-upload" }, ct),
                                "unknown upload id is rejected");

                            await s3.DeleteBucketAsync(new DeleteBucketRequest { BucketName = bucket }, ct);
                        }
                    }),

                    new TestCaseDescriptor("S3Multipart", "CopyPartMixed", "UploadPartCopy (whole and ranged) mixes with uploaded parts and completes", async ct =>
                    {
                        using (AmazonS3Client s3 = await NewClientAsync(ct))
                        {
                            string bucket = DbTest.NewContainerName();
                            await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, ct);
                            try
                            {
                                byte[] big = FillBytes(_MinPartBytes, 0x43); // 5 MiB of 'C'
                                byte[] small = Encoding.UTF8.GetBytes("0123456789");
                                await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "src-big", InputStream = new MemoryStream(big) }, ct);
                                await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "src-small", InputStream = new MemoryStream(small) }, ct);

                                InitiateMultipartUploadResponse init = await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = "mixed" }, ct);
                                byte[] part1 = FillBytes(_MinPartBytes, 0x41); // 5 MiB of 'A'
                                UploadPartResponse up1 = await s3.UploadPartAsync(new UploadPartRequest
                                {
                                    BucketName = bucket, Key = "mixed", UploadId = init.UploadId, PartNumber = 1, InputStream = new MemoryStream(part1), PartSize = part1.Length
                                }, ct);

                                DateTime before = DateTime.UtcNow.AddMinutes(-1);
                                CopyPartResponse cp2 = await s3.CopyPartAsync(new CopyPartRequest
                                {
                                    SourceBucket = bucket, SourceKey = "src-big", DestinationBucket = bucket, DestinationKey = "mixed", UploadId = init.UploadId, PartNumber = 2
                                }, ct);
                                CopyPartResponse cp3 = await s3.CopyPartAsync(new CopyPartRequest
                                {
                                    SourceBucket = bucket, SourceKey = "src-small", DestinationBucket = bucket, DestinationKey = "mixed", UploadId = init.UploadId, PartNumber = 3,
                                    FirstByte = 2, LastByte = 5
                                }, ct);

                                Check.Equal("\"" + Md5Hex(big) + "\"", cp2.ETag, "whole copy ETag is the MD5 of the copied bytes");
                                Check.Equal("\"" + Md5Hex(Encoding.UTF8.GetBytes("2345")) + "\"", cp3.ETag, "ranged copy ETag is the MD5 of the range");
                                Check.True(cp2.LastModified.HasValue && cp2.LastModified.Value.ToUniversalTime() > before, "CopyPartResult carries LastModified");

                                ListPartsResponse parts = await s3.ListPartsAsync(new ListPartsRequest { BucketName = bucket, Key = "mixed", UploadId = init.UploadId }, ct);
                                Check.Equal(3, parts.Parts.Count, "copied parts are listed with the uploaded one");

                                CompleteMultipartUploadResponse done = await s3.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest
                                {
                                    BucketName = bucket, Key = "mixed", UploadId = init.UploadId,
                                    PartETags = new List<PartETag> { new PartETag(1, up1.ETag), new PartETag(2, cp2.ETag), new PartETag(3, cp3.ETag) }
                                }, ct);
                                Check.True(done.ETag.Contains("-3"), "multipart etag has -3 suffix");

                                using (GetObjectResponse get = await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "mixed" }, ct))
                                using (MemoryStream ms = new MemoryStream())
                                {
                                    await get.ResponseStream.CopyToAsync(ms, ct);
                                    byte[] all = ms.ToArray();
                                    Check.Equal(_MinPartBytes * 2 + 4, all.Length, "assembled length");
                                    Check.Equal((byte)0x41, all[0], "uploaded part first");
                                    Check.Equal((byte)0x43, all[_MinPartBytes], "whole copied part second");
                                    Check.Equal((byte)0x43, all[_MinPartBytes * 2 - 1], "whole copied part ends at 10 MiB");
                                    Check.Equal("2345", Encoding.UTF8.GetString(all, _MinPartBytes * 2, 4), "ranged copied part last");
                                }
                            }
                            finally
                            {
                                await DeleteBucketWithObjectsAsync(s3, bucket, ct);
                            }
                        }
                    }),

                    new TestCaseDescriptor("S3Multipart", "CopyPartRangedAndEncoded", "UploadPartCopy of a range from a key that needs URL encoding, honoring copy-source conditions", async ct =>
                    {
                        using (AmazonS3Client s3 = await NewClientAsync(ct))
                        {
                            string bucket = DbTest.NewContainerName();
                            await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, ct);
                            try
                            {
                                string sourceKey = "dir/a b+c%d.txt";
                                byte[] body = Encoding.UTF8.GetBytes("0123456789ABCDEF");
                                await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = sourceKey, InputStream = new MemoryStream(body) }, ct);
                                string sourceEtag = (await s3.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = bucket, Key = sourceKey }, ct)).ETag;
                                Check.Equal("\"" + Md5Hex(body) + "\"", sourceEtag, "source ETag");

                                InitiateMultipartUploadResponse init = await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = "ranged" }, ct);
                                CopyPartResponse cp = await s3.CopyPartAsync(new CopyPartRequest
                                {
                                    SourceBucket = bucket, SourceKey = sourceKey, DestinationBucket = bucket, DestinationKey = "ranged", UploadId = init.UploadId, PartNumber = 1,
                                    FirstByte = 4, LastByte = 8,
                                    ETagToMatch = new List<string> { sourceEtag },
                                    ETagsToNotMatch = new List<string> { "\"0000\"" },
                                    UnmodifiedSinceDate = DateTime.UtcNow.AddHours(1),
                                    ModifiedSinceDate = DateTime.UtcNow.AddHours(-1)
                                }, ct);

                                await s3.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest
                                {
                                    BucketName = bucket, Key = "ranged", UploadId = init.UploadId,
                                    PartETags = new List<PartETag> { new PartETag(1, cp.ETag) }
                                }, ct);

                                using (GetObjectResponse get = await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "ranged" }, ct))
                                using (MemoryStream ms = new MemoryStream())
                                {
                                    await get.ResponseStream.CopyToAsync(ms, ct);
                                    Check.Equal("45678", Encoding.UTF8.GetString(ms.ToArray()), "ranged copy bytes 4-8 inclusive");
                                }
                            }
                            finally
                            {
                                await DeleteBucketWithObjectsAsync(s3, bucket, ct);
                            }
                        }
                    }),

                    new TestCaseDescriptor("S3Multipart", "CopyPartErrors", "UploadPartCopy errors: NoSuchKey, NoSuchUpload, InvalidRange, PreconditionFailed, InvalidArgument", async ct =>
                    {
                        using (AmazonS3Client s3 = await NewClientAsync(ct))
                        {
                            string bucket = DbTest.NewContainerName();
                            await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, ct);
                            try
                            {
                                byte[] body = Encoding.UTF8.GetBytes("0123456789");
                                await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "src", InputStream = new MemoryStream(body) }, ct);
                                string sourceEtag = (await s3.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = bucket, Key = "src" }, ct)).ETag;
                                Check.Equal("\"" + Md5Hex(body) + "\"", sourceEtag, "source ETag");
                                InitiateMultipartUploadResponse init = await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = "dest" }, ct);

                                await ExpectCopyErrorAsync(s3, NewCopy(bucket, "missing", init.UploadId), 404, "NoSuchKey", "missing source", ct);
                                await ExpectCopyErrorAsync(s3, NewCopy(bucket, "src", "pepperx-nonexistent-upload"), 404, "NoSuchUpload", "unknown upload", ct);

                                CopyPartRequest beyond = NewCopy(bucket, "src", init.UploadId);
                                beyond.FirstByte = 5;
                                beyond.LastByte = 10;
                                await ExpectCopyErrorAsync(s3, beyond, 416, "InvalidRange", "range past the end", ct);

                                CopyPartRequest startBeyond = NewCopy(bucket, "src", init.UploadId);
                                startBeyond.FirstByte = 10;
                                startBeyond.LastByte = 12;
                                await ExpectCopyErrorAsync(s3, startBeyond, 416, "InvalidRange", "range starting at the size", ct);

                                CopyPartRequest ifMatch = NewCopy(bucket, "src", init.UploadId);
                                ifMatch.ETagToMatch = new List<string> { "\"0123456789abcdef0123456789abcdef\"" };
                                await ExpectCopyErrorAsync(s3, ifMatch, 412, "PreconditionFailed", "if-match mismatch", ct);

                                CopyPartRequest ifNoneMatch = NewCopy(bucket, "src", init.UploadId);
                                ifNoneMatch.ETagsToNotMatch = new List<string> { sourceEtag };
                                await ExpectCopyErrorAsync(s3, ifNoneMatch, 412, "PreconditionFailed", "if-none-match on the current etag", ct);

                                CopyPartRequest unmodified = NewCopy(bucket, "src", init.UploadId);
                                unmodified.UnmodifiedSinceDate = DateTime.UtcNow.AddHours(-1);
                                await ExpectCopyErrorAsync(s3, unmodified, 412, "PreconditionFailed", "if-unmodified-since in the past", ct);

                                CopyPartRequest modified = NewCopy(bucket, "src", init.UploadId);
                                modified.ModifiedSinceDate = DateTime.UtcNow.AddHours(1);
                                // Amazon S3 ignores an if-modified-since later than its clock (S01.4 probe CND-10), so the copy succeeds.
                                await s3.CopyPartAsync(modified, ct).ConfigureAwait(false);

                                CopyPartRequest version = NewCopy(bucket, "src", init.UploadId);
                                version.SourceVersionId = "3HL4kqtJlcpXroDTDmJ";
                                await ExpectCopyErrorAsync(s3, version, 404, "NoSuchVersion", "unknown source version", ct);

                                // A passing If-Match wins over a failing If-Unmodified-Since (Amazon S3 rule).
                                CopyPartRequest matchWins = NewCopy(bucket, "src", init.UploadId);
                                matchWins.ETagToMatch = new List<string> { sourceEtag };
                                matchWins.UnmodifiedSinceDate = DateTime.UtcNow.AddHours(-1);
                                CopyPartResponse ok = await s3.CopyPartAsync(matchWins, ct);
                                Check.Equal(sourceEtag, ok.ETag, "whole copy of a single-part object keeps its MD5 ETag");

                                await s3.AbortMultipartUploadAsync(new AbortMultipartUploadRequest { BucketName = bucket, Key = "dest", UploadId = init.UploadId }, ct);
                            }
                            finally
                            {
                                await DeleteBucketWithObjectsAsync(s3, bucket, ct);
                            }
                        }
                    }),

                    new TestCaseDescriptor("S3Multipart", "CopyPartRaw", "Raw UploadPartCopy replies 200 with CopyPartResult XML; a missing source replies with an S3 error document", async ct =>
                    {
                        RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                        using (AmazonS3Client s3 = await NewClientAsync(ct))
                        {
                            string bucket = DbTest.NewContainerName();
                            await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, ct);
                            try
                            {
                                await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "src", InputStream = new MemoryStream(Encoding.UTF8.GetBytes("raw-body")) }, ct);
                                InitiateMultipartUploadResponse init = await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = "dest" }, ct);

                                using (HttpClient http = new HttpClient())
                                {
                                    string url = server.S3ServiceUrl + "/" + bucket + "/dest?partNumber=1&uploadId=" + Uri.EscapeDataString(init.UploadId);
                                    HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Put, url);
                                    req.Headers.TryAddWithoutValidation("x-amz-copy-source", "/" + bucket + "/src");
                                    req.Headers.TryAddWithoutValidation("x-amz-copy-source-range", "bytes=0-2");
                                    req.Content = new ByteArrayContent(Array.Empty<byte>());
                                    using (HttpResponseMessage resp = await http.SendAsync(req, ct))
                                    {
                                        string xml = await resp.Content.ReadAsStringAsync(ct);
                                        Check.Equal(200, (int)resp.StatusCode, "copy part status");
                                        Check.True(xml.Contains("CopyPartResult"), "CopyPartResult root");
                                        Check.True(xml.Contains(Md5Hex(Encoding.UTF8.GetBytes("raw"))), "ETag of the range");
                                        Check.True(xml.Contains("LastModified"), "LastModified present");
                                    }

                                    HttpRequestMessage missing = new HttpRequestMessage(HttpMethod.Put, url);
                                    missing.Headers.TryAddWithoutValidation("x-amz-copy-source", "/" + bucket + "/nope");
                                    missing.Content = new ByteArrayContent(Array.Empty<byte>());
                                    using (HttpResponseMessage resp = await http.SendAsync(missing, ct))
                                    {
                                        string xml = await resp.Content.ReadAsStringAsync(ct);
                                        Check.Equal(404, (int)resp.StatusCode, "missing source status");
                                        Check.True(xml.Contains("<Code>NoSuchKey</Code>"), "S3 error document with NoSuchKey");
                                    }
                                }

                                await s3.AbortMultipartUploadAsync(new AbortMultipartUploadRequest { BucketName = bucket, Key = "dest", UploadId = init.UploadId }, ct);
                            }
                            finally
                            {
                                await DeleteBucketWithObjectsAsync(s3, bucket, ct);
                            }
                        }
                    }),

                    new TestCaseDescriptor("S3Multipart", "SuffixRange", "GetObject with a suffix range returns the last bytes with Content-Range", async ct =>
                    {
                        using (AmazonS3Client s3 = await NewClientAsync(ct))
                        {
                            string bucket = DbTest.NewContainerName();
                            await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, ct);
                            try
                            {
                                await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "s", ContentBody = "hello world" }, ct);
                                foreach ((string range, string expected, string contentRange) in new[]
                                {
                                    ("bytes=-3", "rld", "bytes 8-10/11"),
                                    ("bytes=-100", "hello world", "bytes 0-10/11")
                                })
                                {
                                    using (GetObjectResponse get = await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "s", ByteRange = new ByteRange(range) }, ct))
                                    using (StreamReader reader = new StreamReader(get.ResponseStream))
                                    {
                                        Check.Equal(206, (int)get.HttpStatusCode, range + ": status");
                                        Check.Equal(expected, await reader.ReadToEndAsync(ct), range + ": body");
                                        Check.Equal(contentRange, get.ContentRange, range + ": Content-Range");
                                    }
                                }
                            }
                            finally
                            {
                                await DeleteBucketWithObjectsAsync(s3, bucket, ct);
                            }
                        }
                    })
                });
        }

        #region Private-Methods

        private static CopyPartRequest NewCopy(string bucket, string sourceKey, string uploadId)
        {
            return new CopyPartRequest
            {
                SourceBucket = bucket, SourceKey = sourceKey, DestinationBucket = bucket, DestinationKey = "dest", UploadId = uploadId, PartNumber = 1
            };
        }

        private static async Task ExpectCopyErrorAsync(AmazonS3Client s3, CopyPartRequest request, int status, string code, string label, CancellationToken ct)
        {
            try
            {
                await s3.CopyPartAsync(request, ct);
            }
            catch (AmazonS3Exception ex)
            {
                Check.Equal(status, (int)ex.StatusCode, label + ": status");
                Check.Equal(code, ex.ErrorCode, label + ": error code");
                return;
            }
            throw new InvalidOperationException(label + ": expected " + code + " but the copy succeeded");
        }

        private static async Task DeleteBucketWithObjectsAsync(AmazonS3Client s3, string bucket, CancellationToken ct)
        {
            ListObjectsV2Response list = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket }, ct);
            foreach (S3Object o in list.S3Objects ?? new List<S3Object>()) await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = o.Key }, ct);
            ListMultipartUploadsResponse uploads = await s3.ListMultipartUploadsAsync(new ListMultipartUploadsRequest { BucketName = bucket }, ct);
            foreach (MultipartUpload u in uploads.MultipartUploads ?? new List<MultipartUpload>())
                await s3.AbortMultipartUploadAsync(new AbortMultipartUploadRequest { BucketName = bucket, Key = u.Key, UploadId = u.UploadId }, ct);
            await s3.DeleteBucketAsync(new DeleteBucketRequest { BucketName = bucket }, ct);
        }

        private static string Md5Hex(byte[] bytes)
        {
            return Convert.ToHexString(MD5.HashData(bytes)).ToLowerInvariant();
        }

        private static async Task<string> ListEtagAsync(AmazonS3Client s3, string bucket, string key, CancellationToken ct)
        {
            ListObjectsV2Response list = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, Prefix = key }, ct);
            foreach (S3Object o in list.S3Objects) if (o.Key == key) return o.ETag;
            throw new InvalidOperationException("object not listed: " + key);
        }

        private static string Normalize(string etag)
        {
            return etag == null ? String.Empty : etag.Trim();
        }

        private static byte[] FillBytes(int count, byte value)
        {
            byte[] bytes = new byte[count];
            for (int i = 0; i < count; i++) bytes[i] = value;
            return bytes;
        }

        private static async Task<AmazonS3Client> NewClientAsync(CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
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

        #endregion
    }
}
