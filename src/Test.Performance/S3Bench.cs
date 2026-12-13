namespace Test.Performance
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Runtime;
    using System.Text;
    using System.Text.RegularExpressions;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.S3;
    using PepperX.Core.Serialization;
    using Test.Shared;

    /// <summary>
    /// The S3 benchmark (S3_IMPROVEMENTS_PLAN.md S27): large-object <c>GetObject</c> throughput and server memory,
    /// <c>PutObject</c> throughput with each checksum algorithm and with signed chunks, conditional small writes, and
    /// multipart uploads, on each arm given with <c>--arm</c> (see <see cref="WardenArm"/>; <c>s3</c>, <c>key</c>,
    /// <c>secret</c>, and <c>pid</c> are read). Every request is a raw Signature Version 4 request built with
    /// <see cref="S3RawSigner"/> and <c>UNSIGNED-PAYLOAD</c> (or a pre-signed <c>aws-chunked</c> body), and every
    /// checksum is computed before the clock starts, so the client does the same, small amount of work on every arm and
    /// the differences are the server's. Every workload runs on every arm before the next starts, and the arm order
    /// rotates with each run.
    /// </summary>
    public static class S3Bench
    {
        #region Public-Members

        /// <summary>Workload names, in the order they run.</summary>
        public static readonly IReadOnlyList<string> Workloads = new List<string>
        {
            "get-large",
            "put-large", "put-large-crc32", "put-large-crc32c", "put-large-crc64nvme", "put-large-sha1", "put-large-sha256",
            "put-large-chunksig",
            "put-small-new", "put-small-new-ifnonematch", "put-small-overwrite", "put-small-overwrite-ifmatch",
            "multipart", "multipart-crc32"
        };

        #endregion

        #region Private-Members

        private const string _Bucket = "s3bench";
        private const string _Region = "us-west-1";
        private const string _Unsigned = "UNSIGNED-PAYLOAD";
        private const int _SmallBytes = 1024;
        private const int _ChunkBytes = 64 * 1024;
        private const int _PartMiB = 16;
        private const int _MultipartMaxMiB = 256;
        private const int _SampleMs = 10;
        private static readonly Regex _UploadId = new Regex("<UploadId>([^<]+)</UploadId>", RegexOptions.Compiled);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Run the benchmark.
        /// </summary>
        /// <param name="options">Options: <c>Arms</c>, <c>Workloads</c>, connections, warmup, duration, runs, <c>S3LargeMiB</c>, results.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>0 when every measured operation succeeded within <c>--max-error-rate</c>, otherwise 1.</returns>
        public static async Task<int> RunAsync(PerfOptions options, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(options);
            List<WardenArm> arms = options.Arms.Select(WardenArm.Parse).ToList();
            if (arms.Count == 0 || arms.Any(a => a.S3Url == null))
            {
                Console.WriteLine("--mode s3 needs at least one --arm, each with s3=<url>.");
                return 2;
            }

            List<string> workloads = options.Workloads.Count > 0
                ? Workloads.Where(w => options.Workloads.Contains(w, StringComparer.OrdinalIgnoreCase)).ToList()
                : Workloads.ToList();
            int largeMiB = Math.Clamp(options.S3LargeMiB, 1, 1536);
            int multipartMiB = Math.Max(_PartMiB, Math.Min(largeMiB, _MultipartMaxMiB) / _PartMiB * _PartMiB);

            Console.WriteLine();
            Console.WriteLine("S3 benchmark (S27): large objects " + largeMiB + " MiB, multipart " + multipartMiB + " MiB in " + _PartMiB + " MiB parts, small objects "
                + options.Concurrency + " workers, " + options.WarmupSeconds + " s warmup, " + options.DurationSeconds + " s measured, " + options.Runs + " run(s), server GC "
                + GCSettings.IsServerGC + ", .NET " + Environment.Version + ", " + Environment.ProcessorCount + " logical CPUs");
            foreach (WardenArm arm in arms) Console.WriteLine("  arm " + arm + (arm.Pids.Count > 0 ? ", watching " + String.Join(", ", arm.Pids.Select(p => p.Key + " " + p.Value)) : String.Empty));
            Console.WriteLine();

            byte[] payload = new byte[largeMiB * 1024 * 1024];
            new Random(42).NextBytes(payload);
            Dictionary<string, object> clientHashing = new Dictionary<string, object>();
            Dictionary<S3ChecksumAlgorithmEnum, string> checksums = new Dictionary<S3ChecksumAlgorithmEnum, string>();
            foreach (S3ChecksumAlgorithmEnum algorithm in new[] { S3ChecksumAlgorithmEnum.Crc32, S3ChecksumAlgorithmEnum.Crc32c, S3ChecksumAlgorithmEnum.Crc64Nvme, S3ChecksumAlgorithmEnum.Sha1, S3ChecksumAlgorithmEnum.Sha256 })
            {
                long t0 = Stopwatch.GetTimestamp();
                checksums[algorithm] = S3ChecksumAlgorithm.ComputeBase64(algorithm, payload);
                double seconds = Stopwatch.GetElapsedTime(t0).TotalSeconds;
                clientHashing[S3ChecksumAlgorithm.Name(algorithm)] = Math.Round(largeMiB / seconds, 0);
                Console.WriteLine("  PepperX.Core " + Pad(S3ChecksumAlgorithm.Name(algorithm), 10) + " over the payload in this process: " + (largeMiB / seconds).ToString("0", CultureInfo.InvariantCulture) + " MiB/s");
            }

            foreach (string name in new[] { "MD5", "SHA256 (System.Security.Cryptography)" })
            {
                long t0 = Stopwatch.GetTimestamp();
                if (name == "MD5") System.Security.Cryptography.MD5.HashData(payload);
                else System.Security.Cryptography.SHA256.HashData(payload);
                double seconds = Stopwatch.GetElapsedTime(t0).TotalSeconds;
                clientHashing[name] = Math.Round(largeMiB / seconds, 0);
                Console.WriteLine("  " + Pad(name, 23) + " over the payload in this process: " + (largeMiB / seconds).ToString("0", CultureInfo.InvariantCulture) + " MiB/s");
            }

            Console.WriteLine();
            using (HttpClient http = Http(Math.Max(4, options.Concurrency)))
            {
                foreach (WardenArm arm in arms) await PrepareAsync(http, arm, workloads, payload, token).ConfigureAwait(false);

                List<S3BenchRow> rows = new List<S3BenchRow>();
                for (int run = 1; run <= options.Runs; run++)
                {
                    foreach (string workload in workloads)
                    {
                        for (int i = 0; i < arms.Count; i++)
                        {
                            WardenArm arm = arms[(i + run - 1) % arms.Count];
                            S3BenchRow row;
                            try
                            {
                                row = await MeasureAsync(http, arm, workload, run, options, payload, checksums, multipartMiB, token).ConfigureAwait(false);
                            }
                            catch (Exception e)
                            {
                                row = new S3BenchRow { Arm = arm.Name, Workload = workload, Errors = 1, FirstError = e.GetType().Name + ": " + e.Message };
                            }

                            row.Run = run;
                            rows.Add(row);
                            Console.WriteLine("  run " + run + "  " + Pad(workload, 28) + Pad(arm.Name, 16) + Summary(row));
                        }
                    }
                }

                List<S3BenchRow> picked = Pick(rows, arms, workloads);
                Table(picked, arms, workloads);

                if (!String.IsNullOrEmpty(options.ResultsPath))
                {
                    PepperXSerializer serializer = new PepperXSerializer();
                    Dictionary<string, object> archive = new Dictionary<string, object>
                    {
                        { "Harness", "Test.Performance --mode s3 (S3_IMPROVEMENTS_PLAN.md S27)" },
                        { "TimestampUtc", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) },
                        { "Commit", Environment.GetEnvironmentVariable("BENCH_COMMIT") ?? String.Empty },
                        { "BaselineCommit", Environment.GetEnvironmentVariable("BENCH_BASELINE") ?? String.Empty },
                        { "Host", Environment.GetEnvironmentVariable("BENCH_HOST") ?? String.Empty },
                        { "Configuration", Environment.GetEnvironmentVariable("BENCH_CONFIG") ?? String.Empty },
                        { "LargeObjectMiB", largeMiB },
                        { "MultipartMiB", multipartMiB },
                        { "PartMiB", _PartMiB },
                        { "ChunkBytes", _ChunkBytes },
                        { "SmallObjectBytes", _SmallBytes },
                        { "Workers", options.Concurrency },
                        { "WarmupSeconds", options.WarmupSeconds },
                        { "DurationSeconds", options.DurationSeconds },
                        { "Runs", options.Runs },
                        { "Pick", "median by throughput" },
                        { "ClientHashingMiBPerSecond", clientHashing },
                        { "Arms", arms.Select(a => a.ToString()).ToList() },
                        { "Runtime", ".NET " + Environment.Version + ", server GC " + GCSettings.IsServerGC + ", " + Environment.ProcessorCount + " logical CPUs, " + System.Runtime.InteropServices.RuntimeInformation.OSDescription },
                        { "Picked", picked },
                        { "AllRuns", rows }
                    };
                    string? dir = Path.GetDirectoryName(Path.GetFullPath(options.ResultsPath!));
                    if (dir != null) Directory.CreateDirectory(dir);
                    await File.WriteAllTextAsync(options.ResultsPath!, serializer.SerializeJson(archive, true) ?? "{}", token).ConfigureAwait(false);
                    Console.WriteLine("Results written to " + options.ResultsPath);
                }

                long ops = rows.Sum(r => r.Operations);
                long errors = rows.Sum(r => r.Errors);
                double rate = ops + errors == 0 ? 0 : (double)errors / (ops + errors);
                return rate <= options.MaxErrorRate ? 0 : 1;
            }
        }

        #endregion

        #region Private-Methods

        private static async Task PrepareAsync(HttpClient http, WardenArm arm, List<string> workloads, byte[] payload, CancellationToken token)
        {
            using (HttpResponseMessage create = await SendAsync(http, arm, HttpMethod.Put, "/" + _Bucket, null, null, token).ConfigureAwait(false))
            {
                int status = (int)create.StatusCode;
                string body = await create.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                // A rerun on the same nodes finds the bucket: Amazon S3 says BucketAlreadyOwnedByYou, an older node BucketAlreadyExists.
                if (status != 200 && !body.Contains("BucketAlreadyOwnedByYou", StringComparison.Ordinal) && !body.Contains("BucketAlreadyExists", StringComparison.Ordinal))
                    throw new InvalidOperationException(arm.Name + ": CreateBucket answered " + status + " " + body);
            }

            if (workloads.Contains("get-large"))
            {
                using (HttpResponseMessage put = await SendAsync(http, arm, HttpMethod.Put, ObjectPath("get-large"), null, new ByteArrayContent(payload), token).ConfigureAwait(false))
                {
                    if (!put.IsSuccessStatusCode) throw new InvalidOperationException(arm.Name + ": seeding the large object answered " + (int)put.StatusCode + " " + await put.Content.ReadAsStringAsync(token).ConfigureAwait(false));
                }
            }

            Console.WriteLine("  prepared " + arm.Name + ": bucket " + _Bucket + (workloads.Contains("get-large") ? ", object get-large of " + (payload.Length / 1048576) + " MiB" : String.Empty));
        }

        private static async Task<S3BenchRow> MeasureAsync(
            HttpClient http,
            WardenArm arm,
            string workload,
            int run,
            PerfOptions options,
            byte[] payload,
            Dictionary<S3ChecksumAlgorithmEnum, string> checksums,
            int multipartMiB,
            CancellationToken token)
        {
            switch (workload)
            {
                case "get-large":
                    return await LargeAsync(arm, workload, payload.Length, async () =>
                    {
                        using (HttpRequestMessage request = Signed(arm, HttpMethod.Get, ObjectPath("get-large"), null, null))
                        using (HttpResponseMessage response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false))
                        {
                            if (!response.IsSuccessStatusCode) return "GetObject " + (int)response.StatusCode;
                            long read = 0;
                            byte[] buffer = new byte[1024 * 1024];
                            using (Stream body = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
                            {
                                int n;
                                while ((n = await body.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false)) > 0) read += n;
                            }

                            return read == payload.Length ? null : "GetObject returned " + read + " bytes";
                        }
                    }, null, token).ConfigureAwait(false);

                case "put-large":
                case "put-large-crc32":
                case "put-large-crc32c":
                case "put-large-crc64nvme":
                case "put-large-sha1":
                case "put-large-sha256":
                    {
                        Dictionary<string, string>? headers = null;
                        if (workload != "put-large")
                        {
                            S3ChecksumAlgorithmEnum algorithm;
                            S3ChecksumAlgorithm.TryParse(workload.Substring("put-large-".Length), out algorithm);
                            headers = new Dictionary<string, string> { { S3ChecksumAlgorithm.HeaderName(algorithm), checksums[algorithm] } };
                        }

                        return await LargeAsync(arm, workload, payload.Length, () => PutAsync(http, arm, ObjectPath("put-large"), headers, new ByteArrayContent(payload), token), null, token).ConfigureAwait(false);
                    }

                case "put-large-chunksig":
                    {
                        // Built and signed before the clock starts: the server verifies, the client only sends.
                        Uri target = new Uri(arm.S3Url + ObjectPath("put-large-chunksig"));
                        DateTime now = DateTime.UtcNow;
                        Dictionary<string, string> extra = new Dictionary<string, string> { { "x-amz-decoded-content-length", payload.Length.ToString(CultureInfo.InvariantCulture) } };
                        Dictionary<string, string> headers = S3RawSigner.SignHeaders("PUT", target, "STREAMING-AWS4-HMAC-SHA256-PAYLOAD", extra, Key(arm), Secret(arm), _Region, now);
                        headers["Content-Encoding"] = "aws-chunked";
                        List<byte[]> chunks = new List<byte[]>();
                        for (int offset = 0; offset < payload.Length; offset += _ChunkBytes)
                        {
                            chunks.Add(payload.AsSpan(offset, Math.Min(_ChunkBytes, payload.Length - offset)).ToArray());
                        }

                        byte[] body = S3RawSigner.SignedChunkedBody(chunks, S3RawSigner.SignatureOf(headers["Authorization"]), Secret(arm), _Region, now, -1);
                        chunks.Clear();
                        return await LargeAsync(arm, workload, payload.Length, async () =>
                        {
                            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, target))
                            {
                                request.Content = new ByteArrayContent(body);
                                Apply(request, headers);
                                using (HttpResponseMessage response = await http.SendAsync(request, token).ConfigureAwait(false))
                                {
                                    string text = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                                    return response.IsSuccessStatusCode ? null : "PutObject " + (int)response.StatusCode + " " + Trim(text);
                                }
                            }
                        }, null, token).ConfigureAwait(false);
                    }

                case "put-small-new":
                case "put-small-new-ifnonematch":
                    {
                        bool conditional = workload.EndsWith("ifnonematch", StringComparison.Ordinal);
                        byte[] small = payload.AsSpan(0, _SmallBytes).ToArray();
                        return await DriveAsync(arm.Name, workload, options, worker =>
                        {
                            long counter = 0;
                            Func<Task<string?>> op = () =>
                            {
                                string key = "small-" + workload + "-" + run + "-" + worker + "-" + (counter++).ToString(CultureInfo.InvariantCulture);
                                Dictionary<string, string>? headers = conditional ? new Dictionary<string, string> { { "If-None-Match", "*" } } : null;
                                return PutAsync(http, arm, ObjectPath(key), headers, new ByteArrayContent(small), token);
                            };
                            return Task.FromResult(op);
                        }, token).ConfigureAwait(false);
                    }

                case "put-small-overwrite":
                case "put-small-overwrite-ifmatch":
                    {
                        bool conditional = workload.EndsWith("ifmatch", StringComparison.Ordinal);
                        byte[] small = payload.AsSpan(0, _SmallBytes).ToArray();
                        return await DriveAsync(arm.Name, workload, options, async worker =>
                        {
                            string path = ObjectPath("small-cas-" + worker.ToString(CultureInfo.InvariantCulture));
                            string? etag = null;
                            using (HttpResponseMessage seed = await SendAsync(http, arm, HttpMethod.Put, path, null, new ByteArrayContent(small), token).ConfigureAwait(false))
                            {
                                if (!seed.IsSuccessStatusCode) throw new InvalidOperationException(arm.Name + ": seeding " + path + " answered " + (int)seed.StatusCode);
                                etag = seed.Headers.ETag?.Tag;
                            }

                            Func<Task<string?>> op = async () =>
                            {
                                Dictionary<string, string>? headers = conditional && etag != null ? new Dictionary<string, string> { { "If-Match", etag } } : null;
                                using (HttpResponseMessage response = await SendAsync(http, arm, HttpMethod.Put, path, headers, new ByteArrayContent(small), token).ConfigureAwait(false))
                                {
                                    await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
                                    if (!response.IsSuccessStatusCode) return "PutObject " + (int)response.StatusCode;
                                    etag = response.Headers.ETag?.Tag;
                                    return etag == null && conditional ? "PutObject returned no ETag" : null;
                                }
                            };
                            return op;
                        }, token).ConfigureAwait(false);
                    }

                case "multipart":
                case "multipart-crc32":
                    return await MultipartAsync(http, arm, workload, payload, multipartMiB, workload == "multipart-crc32", token).ConfigureAwait(false);

                default:
                    throw new ArgumentException("Unknown workload " + workload + ".");
            }
        }

        private static async Task<S3BenchRow> LargeAsync(WardenArm arm, string workload, long bytes, Func<Task<string?>> op, S3BenchRow? row, CancellationToken token)
        {
            row ??= new S3BenchRow { Arm = arm.Name, Workload = workload, Workers = 1 };
            using (RssSampler sampler = new RssSampler(arm.Pids))
            {
                sampler.Start();
                long t0 = Stopwatch.GetTimestamp();
                string? error;
                try
                {
                    error = await op().ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    error = e.GetType().Name + ": " + e.Message;
                }

                double seconds = Stopwatch.GetElapsedTime(t0).TotalSeconds;
                await sampler.StopAsync().ConfigureAwait(false);
                foreach (KeyValuePair<string, double> pair in sampler.BeforeMiB) row.RssBeforeMiB[pair.Key] = Math.Round(pair.Value, 1);
                foreach (KeyValuePair<string, double> pair in sampler.PeakDeltaMiB) row.PeakRssDeltaMiB[pair.Key] = Math.Round(pair.Value, 1);
                if (error != null)
                {
                    row.Errors++;
                    row.FirstError ??= error;
                    return row;
                }

                row.Operations = 1;
                row.Seconds = seconds;
                row.OpsPerSecond = 1 / seconds;
                row.MiBPerSecond = bytes / 1048576.0 / seconds;
                row.MeanMs = seconds * 1000;
                row.P50Ms = row.MeanMs;
                row.P99Ms = row.MeanMs;
                return row;
            }
        }

        private static async Task<S3BenchRow> MultipartAsync(HttpClient http, WardenArm arm, string workload, byte[] payload, int multipartMiB, bool crc32, CancellationToken token)
        {
            int partBytes = _PartMiB * 1024 * 1024;
            int parts = multipartMiB / _PartMiB;
            string path = ObjectPath("multipart");
            List<string?> partChecksums = new List<string?>();
            for (int i = 0; i < parts; i++)
            {
                partChecksums.Add(crc32 ? S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc32, payload.AsSpan(i * partBytes, partBytes)) : null);
            }

            S3BenchRow row = new S3BenchRow { Arm = arm.Name, Workload = workload, Workers = 1 };
            double completeMs = 0;
            row = await LargeAsync(arm, workload, (long)parts * partBytes, async () =>
            {
                Dictionary<string, string>? createHeaders = crc32 ? new Dictionary<string, string> { { "x-amz-checksum-algorithm", "CRC32" } } : null;
                string uploadId;
                using (HttpResponseMessage create = await SendAsync(http, arm, HttpMethod.Post, path + "?uploads", createHeaders, null, token).ConfigureAwait(false))
                {
                    string xml = await create.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                    if (!create.IsSuccessStatusCode) return "CreateMultipartUpload " + (int)create.StatusCode + " " + Trim(xml);
                    Match m = _UploadId.Match(xml);
                    if (!m.Success) return "CreateMultipartUpload returned no UploadId";
                    uploadId = m.Groups[1].Value;
                }

                StringBuilder complete = new StringBuilder("<CompleteMultipartUpload xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\">");
                for (int i = 0; i < parts; i++)
                {
                    Dictionary<string, string>? partHeaders = crc32 ? new Dictionary<string, string> { { "x-amz-checksum-crc32", partChecksums[i]! } } : null;
                    string partPath = path + "?partNumber=" + (i + 1).ToString(CultureInfo.InvariantCulture) + "&uploadId=" + Uri.EscapeDataString(uploadId);
                    using (HttpResponseMessage part = await SendAsync(http, arm, HttpMethod.Put, partPath, partHeaders, new ReadOnlyMemoryContent(payload.AsMemory(i * partBytes, partBytes)), token).ConfigureAwait(false))
                    {
                        string text = await part.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                        if (!part.IsSuccessStatusCode) return "UploadPart " + (i + 1) + " " + (int)part.StatusCode + " " + Trim(text);
                        complete.Append("<Part><PartNumber>").Append(i + 1).Append("</PartNumber><ETag>").Append(WebUtility.HtmlEncode(part.Headers.ETag?.Tag ?? String.Empty)).Append("</ETag>");
                        if (crc32) complete.Append("<ChecksumCRC32>").Append(partChecksums[i]).Append("</ChecksumCRC32>");
                        complete.Append("</Part>");
                    }
                }

                complete.Append("</CompleteMultipartUpload>");
                long c0 = Stopwatch.GetTimestamp();
                using (HttpResponseMessage done = await SendAsync(http, arm, HttpMethod.Post, path + "?uploadId=" + Uri.EscapeDataString(uploadId), null, new StringContent(complete.ToString(), Encoding.UTF8, "application/xml"), token).ConfigureAwait(false))
                {
                    string xml = await done.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                    completeMs = Stopwatch.GetElapsedTime(c0).TotalMilliseconds;
                    if (!done.IsSuccessStatusCode || xml.Contains("<Error>", StringComparison.Ordinal)) return "CompleteMultipartUpload " + (int)done.StatusCode + " " + Trim(xml);
                }

                return null;
            }, row, token).ConfigureAwait(false);
            row.Extra["CompleteMs"] = Math.Round(completeMs, 2);
            row.Extra["Parts"] = parts;
            return row;
        }

        private static async Task<S3BenchRow> DriveAsync(string arm, string workload, PerfOptions options, Func<int, Task<Func<Task<string?>>>> factory, CancellationToken token)
        {
            int workers = options.Concurrency;
            List<Func<Task<string?>>> ops = new List<Func<Task<string?>>>();
            for (int i = 0; i < workers; i++) ops.Add(await factory(i).ConfigureAwait(false));

            long start = Stopwatch.GetTimestamp() + (long)(options.WarmupSeconds * (double)Stopwatch.Frequency);
            long end = start + (long)(options.DurationSeconds * (double)Stopwatch.Frequency);
            LatencyHistogram[] histograms = new LatencyHistogram[workers];
            long[] errors = new long[workers];
            string?[] firstErrors = new string?[workers];
            List<Task> tasks = new List<Task>();
            for (int i = 0; i < workers; i++)
            {
                int index = i;
                histograms[index] = new LatencyHistogram();
                Func<Task<string?>> op = ops[index];
                tasks.Add(Task.Run(async () =>
                {
                    while (!token.IsCancellationRequested)
                    {
                        long t0 = Stopwatch.GetTimestamp();
                        if (t0 >= end) break;
                        string? error;
                        try
                        {
                            error = await op().ConfigureAwait(false);
                        }
                        catch (Exception e)
                        {
                            error = e.GetType().Name + ": " + e.Message;
                        }

                        long t1 = Stopwatch.GetTimestamp();
                        if (t0 < start || t1 > end) continue;
                        if (error == null)
                        {
                            histograms[index].RecordTicks(t0, t1);
                        }
                        else
                        {
                            errors[index]++;
                            if (firstErrors[index] == null) firstErrors[index] = error;
                            await Task.Delay(10, token).ConfigureAwait(false);
                        }
                    }
                }, token));
            }

            await Task.WhenAll(tasks).ConfigureAwait(false);
            LatencyHistogram merged = new LatencyHistogram();
            foreach (LatencyHistogram h in histograms) merged.Merge(h);
            S3BenchRow row = new S3BenchRow();
            row.Arm = arm;
            row.Workload = workload;
            row.Workers = workers;
            row.Seconds = options.DurationSeconds;
            row.Operations = merged.Count;
            row.Errors = errors.Sum();
            row.FirstError = firstErrors.FirstOrDefault(e => e != null);
            row.OpsPerSecond = row.Operations / row.Seconds;
            row.P50Ms = merged.Percentile(50);
            row.P99Ms = merged.Percentile(99);
            row.MeanMs = merged.Mean();
            return row;
        }

        private static async Task<string?> PutAsync(HttpClient http, WardenArm arm, string path, Dictionary<string, string>? headers, HttpContent content, CancellationToken token)
        {
            using (HttpResponseMessage response = await SendAsync(http, arm, HttpMethod.Put, path, headers, content, token).ConfigureAwait(false))
            {
                string text = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                return response.IsSuccessStatusCode ? null : "PutObject " + (int)response.StatusCode + " " + Trim(text);
            }
        }

        private static async Task<HttpResponseMessage> SendAsync(HttpClient http, WardenArm arm, HttpMethod method, string pathAndQuery, Dictionary<string, string>? headers, HttpContent? content, CancellationToken token)
        {
            HttpRequestMessage request = Signed(arm, method, pathAndQuery, headers, content);
            try
            {
                return await http.SendAsync(request, token).ConfigureAwait(false);
            }
            finally
            {
                request.Dispose();
            }
        }

        private static HttpRequestMessage Signed(WardenArm arm, HttpMethod method, string pathAndQuery, Dictionary<string, string>? headers, HttpContent? content)
        {
            Uri url = new Uri(arm.S3Url + pathAndQuery);
            HttpRequestMessage request = new HttpRequestMessage(method, url);
            request.Content = content;
            Apply(request, S3RawSigner.SignHeaders(method.Method, url, _Unsigned, headers, Key(arm), Secret(arm), _Region, DateTime.UtcNow));
            return request;
        }

        private static void Apply(HttpRequestMessage request, Dictionary<string, string> headers)
        {
            foreach (KeyValuePair<string, string> header in headers)
            {
                if (header.Key.StartsWith("Content-", StringComparison.OrdinalIgnoreCase))
                {
                    request.Content ??= new ByteArrayContent(Array.Empty<byte>());
                    request.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }
                else
                {
                    request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }
            }
        }

        private static HttpClient Http(int connections)
        {
            SocketsHttpHandler handler = new SocketsHttpHandler
            {
                MaxConnectionsPerServer = Math.Max(1, connections),
                PooledConnectionLifetime = Timeout.InfiniteTimeSpan,
                AutomaticDecompression = DecompressionMethods.None,
                UseCookies = false
            };
            HttpClient client = new HttpClient(handler, true);
            client.Timeout = TimeSpan.FromSeconds(600);
            return client;
        }

        private static string Key(WardenArm arm)
        {
            return arm.AccessKey ?? "pepperx";
        }

        private static string Secret(WardenArm arm)
        {
            return arm.SecretKey ?? "pepperx";
        }

        private static string ObjectPath(string key)
        {
            return "/" + _Bucket + "/" + key;
        }

        private static string Trim(string text)
        {
            text = text.Replace('\n', ' ').Replace('\r', ' ');
            return text.Length > 300 ? text.Substring(0, 300) : text;
        }

        private static List<S3BenchRow> Pick(List<S3BenchRow> rows, List<WardenArm> arms, List<string> workloads)
        {
            List<S3BenchRow> picked = new List<S3BenchRow>();
            foreach (string workload in workloads)
            {
                foreach (WardenArm arm in arms)
                {
                    List<S3BenchRow> runs = rows.Where(r => r.Arm == arm.Name && r.Workload == workload).OrderBy(r => r.OpsPerSecond).ToList();
                    if (runs.Count > 0) picked.Add(runs[(runs.Count - 1) / 2]);
                }
            }

            return picked;
        }

        private static void Table(List<S3BenchRow> picked, List<WardenArm> arms, List<string> workloads)
        {
            Console.WriteLine();
            Console.WriteLine("Median run by throughput. Peak RSS is the largest working set during the operation minus the working set before it, per watched process.");
            Console.WriteLine(Pad("Workload", 29) + Pad("Arm", 17) + Lead("ops/s", 10) + Lead("MiB/s", 9) + Lead("p50 ms", 10) + Lead("p99 ms", 10) + Lead("errors", 8) + "  peak RSS / extra");
            foreach (string workload in workloads)
            {
                foreach (S3BenchRow row in picked.Where(r => r.Workload == workload))
                {
                    string rss = String.Join(", ", row.PeakRssDeltaMiB.Select(p => p.Key + " +" + p.Value.ToString("0", CultureInfo.InvariantCulture) + " MiB"));
                    string extra = String.Join(", ", row.Extra.Select(p => p.Key + " " + p.Value.ToString("0.##", CultureInfo.InvariantCulture)));
                    Console.WriteLine(Pad(workload, 29) + Pad(row.Arm, 17)
                        + Lead(row.OpsPerSecond.ToString(row.OpsPerSecond < 10 ? "0.00" : "0", CultureInfo.InvariantCulture), 10)
                        + Lead(row.MiBPerSecond > 0 ? row.MiBPerSecond.ToString("0", CultureInfo.InvariantCulture) : "-", 9)
                        + Lead(row.P50Ms.ToString("0.000", CultureInfo.InvariantCulture), 10)
                        + Lead(row.P99Ms.ToString("0.000", CultureInfo.InvariantCulture), 10)
                        + Lead(row.Errors.ToString(CultureInfo.InvariantCulture), 8)
                        + "  " + String.Join("; ", new[] { rss, extra }.Where(s => s.Length > 0))
                        + (row.FirstError != null ? "  (" + row.FirstError + ")" : String.Empty));
                }
            }

            Console.WriteLine();
        }

        private static string Summary(S3BenchRow row)
        {
            StringBuilder text = new StringBuilder();
            if (row.MiBPerSecond > 0) text.Append(row.MiBPerSecond.ToString("0", CultureInfo.InvariantCulture)).Append(" MiB/s, ").Append(row.MeanMs.ToString("0", CultureInfo.InvariantCulture)).Append(" ms");
            else text.Append(row.OpsPerSecond.ToString("0", CultureInfo.InvariantCulture)).Append(" ops/s, p50 ").Append(row.P50Ms.ToString("0.000", CultureInfo.InvariantCulture)).Append(" ms, p99 ").Append(row.P99Ms.ToString("0.000", CultureInfo.InvariantCulture)).Append(" ms");
            foreach (KeyValuePair<string, double> pair in row.PeakRssDeltaMiB) text.Append(", ").Append(pair.Key).Append(" peak +").Append(pair.Value.ToString("0", CultureInfo.InvariantCulture)).Append(" MiB");
            foreach (KeyValuePair<string, double> pair in row.Extra) text.Append(", ").Append(pair.Key).Append(' ').Append(pair.Value.ToString("0.##", CultureInfo.InvariantCulture));
            if (row.Errors > 0) text.Append(", ").Append(row.Errors).Append(" errors (").Append(row.FirstError).Append(')');
            return text.ToString();
        }

        private static string Pad(string text, int width)
        {
            return text.Length >= width ? text + " " : text.PadRight(width);
        }

        private static string Lead(string text, int width)
        {
            return text.Length >= width ? " " + text : text.PadLeft(width);
        }

        #endregion

        #region Private-Classes

        /// <summary>
        /// Samples the working set of other processes on this host every few milliseconds while an operation runs.
        /// </summary>
        private sealed class RssSampler : IDisposable
        {
            internal Dictionary<string, double> BeforeMiB { get; } = new Dictionary<string, double>(StringComparer.Ordinal);

            internal Dictionary<string, double> PeakDeltaMiB { get; } = new Dictionary<string, double>(StringComparer.Ordinal);

            private readonly Dictionary<string, Process> _Processes = new Dictionary<string, Process>(StringComparer.Ordinal);
            private readonly Dictionary<string, long> _Before = new Dictionary<string, long>(StringComparer.Ordinal);
            private readonly Dictionary<string, long> _Peak = new Dictionary<string, long>(StringComparer.Ordinal);
            private readonly CancellationTokenSource _Stop = new CancellationTokenSource();
            private Task? _Loop = null;

            internal RssSampler(Dictionary<string, int> pids)
            {
                foreach (KeyValuePair<string, int> pair in pids) _Processes[pair.Key] = Process.GetProcessById(pair.Value);
            }

            internal void Start()
            {
                foreach (KeyValuePair<string, Process> pair in _Processes)
                {
                    pair.Value.Refresh();
                    _Before[pair.Key] = pair.Value.WorkingSet64;
                    _Peak[pair.Key] = pair.Value.WorkingSet64;
                }

                if (_Processes.Count == 0) return;
                _Loop = Task.Run(async () =>
                {
                    while (!_Stop.IsCancellationRequested)
                    {
                        Sample();
                        try
                        {
                            await Task.Delay(_SampleMs, _Stop.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            break;
                        }
                    }
                });
            }

            internal async Task StopAsync()
            {
                _Stop.Cancel();
                if (_Loop != null) await _Loop.ConfigureAwait(false);
                Sample();
                foreach (string label in _Processes.Keys)
                {
                    BeforeMiB[label] = _Before[label] / 1048576.0;
                    PeakDeltaMiB[label] = (_Peak[label] - _Before[label]) / 1048576.0;
                }
            }

            public void Dispose()
            {
                _Stop.Cancel();
                _Stop.Dispose();
                foreach (Process process in _Processes.Values) process.Dispose();
            }

            private void Sample()
            {
                foreach (KeyValuePair<string, Process> pair in _Processes)
                {
                    pair.Value.Refresh();
                    long ws = pair.Value.WorkingSet64;
                    if (ws > _Peak[pair.Key]) _Peak[pair.Key] = ws;
                }
            }
        }

        #endregion
    }
}
