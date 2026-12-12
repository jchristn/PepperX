namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Settings;
    using Touchstone.Core;

    /// <summary>
    /// S3_IMPROVEMENTS_PLAN.md S02: <c>GetObject</c> streams the object from storage instead of buffering it, whole, as a
    /// range, and by version ID, in Durable and Memory mode. Each case runs on its own node, so the process's working set
    /// reflects that node's read alone. Bodies are a deterministic pattern (<see cref="GeneratedStream"/>), sent and
    /// checked without being held in memory.
    /// </summary>
    internal static class S3StreamingGetCases
    {
        #region Internal-Members

        /// <summary>
        /// Cases skipped on the Memory target, with the reason.
        /// </summary>
        internal static readonly IReadOnlyDictionary<string, string> MemorySkips = new Dictionary<string, string>
        {
            { "S02GetObject6GiB", "Memory mode holds every object in RAM; Storage.Memory.MaxObjectBytes is checked by BaselineS02LargeGetObject at its Memory size" },
            { "S02LegacyObjectEtag", "Memory mode records an MD5 for every object; only a Durable object written before MD5 was recorded lacks one" }
        };

        #endregion

        #region Private-Members

        private const string Suite = "S3Protocol";
        private const long MiB = 1024L * 1024L;
        private const long GiB = 1024L * MiB;
        private const long WorkingSetBound = 256L * MiB;
        private const string VersioningNs = "xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"";

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Build the cases.
        /// </summary>
        /// <returns>Cases.</returns>
        internal static List<TestCaseDescriptor> Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(new TestCaseDescriptor(Suite, "BaselineS02LargeGetObject", "S02 (flipped from the S01 baseline): a GetObject of a 3 GiB object (768 MiB in Memory mode) without Range streams it, with the node's working set under 256 MiB above its baseline; the same holds for a GetObject by version ID; ranges across the 2 GiB mark and a suffix range return the right bytes", async ct =>
            {
                bool memory = TestTarget.Current == TestTargetEnum.Memory;
                long size = memory ? 768L * MiB : 3L * GiB;
                await WithNodeAsync(memory ? (Action<PepperXSettings>)(s =>
                {
                    s.Storage.Memory.MaxMemoryBytes = 2L * GiB;
                    s.Storage.Memory.MaxObjectBytes = 1L * GiB;
                }) : null, async (server, http) =>
                {
                    string bucket = await NewBucketAsync(http, server, true, ct);
                    string url = server.S3ServiceUrl + "/" + bucket + "/large";
                    string? versionId = await PutPatternAsync(http, url, size, ct);
                    Check.True(!String.IsNullOrEmpty(versionId), "a versioned PutObject returns x-amz-version-id");

                    long peak = await ReadWholeMeasuredAsync(http, url, size, "GetObject", ct);
                    Check.True(peak < WorkingSetBound, "GetObject of " + size + " bytes: peak working set " + (peak / MiB) + " MiB above baseline, under " + (WorkingSetBound / MiB) + " MiB");

                    long versionPeak = await ReadWholeMeasuredAsync(http, url + "?versionId=" + Uri.EscapeDataString(versionId!), size, "GetObject by version ID", ct);
                    Check.True(versionPeak < WorkingSetBound, "GetObject by version ID: peak working set " + (versionPeak / MiB) + " MiB above baseline, under " + (WorkingSetBound / MiB) + " MiB");

                    long mark = memory ? 512L * MiB : 2L * GiB;
                    await ReadRangeAsync(http, url, mark - 1000, mark + 999, size, null, ct);
                    await ReadRangeAsync(http, url + "?versionId=" + Uri.EscapeDataString(versionId!), mark - 1000, mark + 999, size, null, ct);
                    await ReadRangeAsync(http, url, size - MiB, size - 1, size, "bytes=-" + MiB, ct);
                    await ReadRangeAsync(http, url, size - 10, size - 1, size, "bytes=" + (size - 10) + "-" + (size + 100), ct);
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor(Suite, "S02GetObject6GiB", "S02: with Storage.MaxObjectBytes raised to 8 GiB, a 6 GiB object is stored and read back whole with one GetObject, the node's working set staying under 256 MiB above its baseline", async ct =>
            {
                long size = 6L * GiB;
                await WithNodeAsync(s => s.Storage.MaxObjectBytes = 8L * GiB, async (server, http) =>
                {
                    string bucket = await NewBucketAsync(http, server, false, ct);
                    string url = server.S3ServiceUrl + "/" + bucket + "/huge";
                    await PutPatternAsync(http, url, size, ct);
                    long peak = await ReadWholeMeasuredAsync(http, url, size, "GetObject", ct);
                    Check.True(peak < WorkingSetBound, "GetObject of 6 GiB: peak working set " + (peak / MiB) + " MiB above baseline, under " + (WorkingSetBound / MiB) + " MiB");
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor(Suite, "S02GetObjectDisconnect", "S02.4: a client that disconnects halfway through a GetObject body releases the read: in Durable mode its read lease is held while the body is sent and gone after the disconnect; the object can then be read whole and deleted", async ct =>
            {
                bool memory = TestTarget.Current == TestTargetEnum.Memory;
                long size = 256L * MiB;
                await WithNodeAsync(null, async (server, http) =>
                {
                    string bucket = await NewBucketAsync(http, server, false, ct);
                    string url = server.S3ServiceUrl + "/" + bucket + "/partial";
                    await PutPatternAsync(http, url, size, ct);

                    using (HttpClient reader = new HttpClient { Timeout = Timeout.InfiniteTimeSpan })
                    {
                        HttpResponseMessage response = await reader.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
                        Check.Equal(200, (int)response.StatusCode, "GetObject status");
                        Stream body = await response.Content.ReadAsStreamAsync(ct);
                        long read = await VerifyPatternAsync(body, 0, size / 2, ct);
                        Check.Equal(size / 2, read, "half the body read");
                        if (!memory) Check.Equal(1L, await CountLeasesAsync(server, ct), "Durable: the read lease is held while the body is being sent");

                        body.Dispose();
                        response.Dispose();
                    }

                    if (!memory)
                    {
                        long leases = -1;
                        await TestWaitUntilAsync(async () =>
                        {
                            leases = await CountLeasesAsync(server, ct);
                            return leases == 0;
                        }, TimeSpan.FromSeconds(30), ct);
                        Check.Equal(0L, leases, "Durable: the read lease is released after the client disconnects");
                    }

                    await ReadWholeMeasuredAsync(http, url, size, "GetObject after the disconnect", ct);
                    using (HttpResponseMessage deleted = await http.DeleteAsync(url, ct))
                    {
                        Check.Equal(204, (int)deleted.StatusCode, "DeleteObject after the disconnect");
                    }
                    using (HttpResponseMessage gone = await http.GetAsync(url, ct))
                    {
                        Check.Equal(404, (int)gone.StatusCode, "the deleted object is gone");
                    }
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor(Suite, "S02LegacyObjectEtag", "S02.3: an object written before MD5 was recorded answers GetObject with its SHA-256 ETag (as HeadObject does) without hashing on the response path, and has its MD5 recorded in the background, after which GetObject and HeadObject answer with the MD5", async ct =>
            {
                await WithNodeAsync(null, async (server, http) =>
                {
                    string bucket = await NewBucketAsync(http, server, false, ct);
                    string url = server.S3ServiceUrl + "/" + bucket + "/legacy";
                    // Over the container cache's 1 MiB ceiling, so every read comes from the database row and storage, as
                    // for an object written before the node (and its cache) last started.
                    byte[] body = RandomNumberGenerator.GetBytes(2 * 1024 * 1024);
                    using (HttpResponseMessage put = await http.PutAsync(url, new ByteArrayContent(body), ct))
                    {
                        Check.Equal(200, (int)put.StatusCode, "PutObject");
                    }

                    string md5 = Convert.ToHexString(MD5.HashData(body)).ToLowerInvariant();
                    string sha256 = Convert.ToHexString(SHA256.HashData(body)).ToLowerInvariant();
                    await ExecuteAsync(server, "UPDATE extents SET md5 = NULL, etag = NULL WHERE state = 'Active';", ct);
                    Check.True(await ReadMd5Async(server, ct) == null, "the object now looks like one written before MD5 was recorded");

                    using (HttpResponseMessage head = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, url), ct))
                    {
                        Check.Equal("\"" + sha256 + "\"", head.Headers.ETag?.Tag, "HeadObject answers with the SHA-256 fallback");
                    }
                    using (HttpResponseMessage get = await http.GetAsync(url, ct))
                    {
                        Check.Equal(200, (int)get.StatusCode, "GetObject status");
                        Check.Equal("\"" + sha256 + "\"", get.Headers.ETag?.Tag, "GetObject answers with the same ETag as HeadObject, not a hash computed while responding");
                        byte[] received = await get.Content.ReadAsByteArrayAsync(ct);
                        Check.True(body.AsSpan().SequenceEqual(received), "GetObject body");
                    }

                    string? recorded = null;
                    await TestWaitUntilAsync(async () =>
                    {
                        recorded = await ReadMd5Async(server, ct);
                        return recorded != null;
                    }, TimeSpan.FromSeconds(30), ct);
                    Check.Equal(md5, recorded, "the MD5 is recorded in the background");

                    using (HttpResponseMessage get = await http.GetAsync(url, ct))
                    {
                        Check.Equal("\"" + md5 + "\"", get.Headers.ETag?.Tag, "GetObject now answers with the MD5 ETag");
                    }
                    using (HttpResponseMessage head = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, url), ct))
                    {
                        Check.Equal("\"" + md5 + "\"", head.Headers.ETag?.Tag, "HeadObject now answers with the MD5 ETag");
                    }
                }, ct);
            }));

            return cases;
        }

        #endregion

        #region Private-Methods

        private static async Task WithNodeAsync(Action<PepperXSettings>? configure, Func<RestTestServer, HttpClient, Task> body, CancellationToken ct)
        {
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, true, false, false, false, configure, ct))
            using (HttpClient http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan })
            {
                await body(server, http);
            }
        }

        private static async Task<string> NewBucketAsync(HttpClient http, RestTestServer server, bool versioned, CancellationToken ct)
        {
            string bucket = DbTest.NewContainerName();
            using (HttpResponseMessage created = await http.PutAsync(server.S3ServiceUrl + "/" + bucket, null, ct))
            {
                Check.Equal(200, (int)created.StatusCode, "CreateBucket");
            }

            if (versioned)
            {
                StringContent config = new StringContent("<VersioningConfiguration " + VersioningNs + "><Status>Enabled</Status></VersioningConfiguration>", Encoding.UTF8, "application/xml");
                using (HttpResponseMessage enabled = await http.PutAsync(server.S3ServiceUrl + "/" + bucket + "?versioning", config, ct))
                {
                    Check.Equal(200, (int)enabled.StatusCode, "PutBucketVersioning Enabled");
                }
            }

            return bucket;
        }

        /// <summary>
        /// PutObject of <paramref name="size"/> pattern bytes, streamed from a generator with a declared length.
        /// </summary>
        /// <returns>The version ID the node returned, or null.</returns>
        private static async Task<string?> PutPatternAsync(HttpClient http, string url, long size, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, url))
            {
                StreamContent content = new StreamContent(new GeneratedStream(size), 1024 * 1024);
                content.Headers.ContentLength = size;
                content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                request.Content = content;
                using (HttpResponseMessage response = await http.SendAsync(request, ct))
                {
                    Check.Equal(200, (int)response.StatusCode, "PutObject of " + size + " bytes: " + await response.Content.ReadAsStringAsync(ct));
                    return response.Headers.TryGetValues("x-amz-version-id", out IEnumerable<string>? values) ? String.Join(",", values) : null;
                }
            }
        }

        /// <summary>
        /// GetObject of a whole pattern object, checking every byte, while sampling the process's working set.
        /// </summary>
        /// <returns>The peak working set above the baseline taken just before the request, in bytes.</returns>
        private static async Task<long> ReadWholeMeasuredAsync(HttpClient http, string url, long size, string label, CancellationToken ct)
        {
            return await MeasurePeakAsync("[" + TestTarget.Current + "] " + label + " of " + (size / MiB) + " MiB", async () =>
            {
                using (HttpResponseMessage response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
                {
                    Check.Equal(200, (int)response.StatusCode, label + " status");
                    Check.Equal(size, response.Content.Headers.ContentLength ?? -1, label + " Content-Length");
                    using (Stream body = await response.Content.ReadAsStreamAsync(ct))
                    {
                        long read = await VerifyPatternAsync(body, 0, size, ct);
                        Check.Equal(size, read, label + " returns every byte");
                        Check.Equal(-1, body.ReadByte(), label + " ends at Content-Length");
                    }
                }
            }, ct);
        }

        /// <summary>
        /// Run <paramref name="body"/> while sampling the process's working set every 20 ms, and print the result.
        /// </summary>
        /// <param name="label">What is measured, for the printed line.</param>
        /// <param name="body">The work.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>The peak working set above the baseline taken (after a full collection) just before the work, in bytes.</returns>
        internal static async Task<long> MeasurePeakAsync(string label, Func<Task> body, CancellationToken ct)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            using (Process process = Process.GetCurrentProcess())
            using (CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                process.Refresh();
                long baseline = process.WorkingSet64;
                long peak = baseline;
                Task sampler = Task.Run(async () =>
                {
                    while (!stop.IsCancellationRequested)
                    {
                        process.Refresh();
                        long now = process.WorkingSet64;
                        if (now > peak) peak = now;
                        try { await Task.Delay(20, stop.Token); } catch (OperationCanceledException) { }
                    }
                });

                try
                {
                    await body();
                }
                finally
                {
                    stop.Cancel();
                    await sampler;
                }

                long above = Math.Max(0, peak - baseline);
                Console.WriteLine("  " + label + ": peak working set " + (above / MiB) + " MiB above a baseline of " + (baseline / MiB) + " MiB");
                return above;
            }
        }

        private static async Task ReadRangeAsync(HttpClient http, string url, long first, long last, long size, string? rangeHeader, CancellationToken ct)
        {
            string range = rangeHeader ?? "bytes=" + first + "-" + last;
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, url))
            {
                request.Headers.TryAddWithoutValidation("Range", range);
                using (HttpResponseMessage response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct))
                {
                    Check.Equal(206, (int)response.StatusCode, "GetObject with Range: " + range);
                    Check.Equal("bytes " + first + "-" + last + "/" + size, response.Content.Headers.ContentRange?.ToString(), "Content-Range for " + range);
                    using (Stream body = await response.Content.ReadAsStreamAsync(ct))
                    {
                        long read = await VerifyPatternAsync(body, first, last - first + 1, ct);
                        Check.Equal(last - first + 1, read, "bytes returned for " + range);
                        Check.Equal(-1, body.ReadByte(), "the range ends at its last byte (" + range + ")");
                    }
                }
            }
        }

        /// <summary>
        /// Read up to <paramref name="count"/> bytes and check each against the pattern at <paramref name="position"/>.
        /// </summary>
        /// <returns>Bytes read.</returns>
        internal static async Task<long> VerifyPatternAsync(Stream body, long position, long count, CancellationToken ct)
        {
            byte[] buffer = new byte[65536];
            long total = 0;
            while (total < count)
            {
                int want = (int)Math.Min(buffer.Length, count - total);
                int n = await body.ReadAsync(buffer.AsMemory(0, want), ct);
                if (n == 0) break;
                if (!buffer.AsSpan(0, n).SequenceEqual(GeneratedStream.Pattern(position + total, n)))
                {
                    throw new InvalidOperationException("Body bytes differ from the pattern near offset " + (position + total) + ".");
                }
                total += n;
            }
            return total;
        }

        private static string ConnectionString(RestTestServer server)
        {
            return "Host=" + TestEnvironment.Host + ";Port=" + TestEnvironment.Port + ";Database=" + server.Settings!.Database.DatabaseName
                + ";Username=" + TestEnvironment.User + ";Password=" + TestEnvironment.Password + ";Pooling=false;";
        }

        private static async Task<long> CountLeasesAsync(RestTestServer server, CancellationToken ct)
        {
            await using (NpgsqlConnection connection = new NpgsqlConnection(ConnectionString(server)))
            {
                await connection.OpenAsync(ct);
                await using (NpgsqlCommand command = new NpgsqlCommand("SELECT count(*) FROM extent_read_leases;", connection))
                {
                    return Convert.ToInt64(await command.ExecuteScalarAsync(ct));
                }
            }
        }

        private static async Task ExecuteAsync(RestTestServer server, string sql, CancellationToken ct)
        {
            await using (NpgsqlConnection connection = new NpgsqlConnection(ConnectionString(server)))
            {
                await connection.OpenAsync(ct);
                await using (NpgsqlCommand command = new NpgsqlCommand(sql, connection))
                {
                    await command.ExecuteNonQueryAsync(ct);
                }
            }
        }

        private static async Task<string?> ReadMd5Async(RestTestServer server, CancellationToken ct)
        {
            await using (NpgsqlConnection connection = new NpgsqlConnection(ConnectionString(server)))
            {
                await connection.OpenAsync(ct);
                await using (NpgsqlCommand command = new NpgsqlCommand("SELECT md5 FROM extents WHERE state = 'Active';", connection))
                {
                    object? value = await command.ExecuteScalarAsync(ct);
                    return value == null || value == DBNull.Value ? null : (string)value;
                }
            }
        }

        private static async Task TestWaitUntilAsync(Func<Task<bool>> condition, TimeSpan timeout, CancellationToken ct)
        {
            Stopwatch watch = Stopwatch.StartNew();
            while (watch.Elapsed < timeout)
            {
                if (await condition()) return;
                await Task.Delay(100, ct);
            }
        }

        #endregion
    }
}
