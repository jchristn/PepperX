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
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.Runtime;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Core.Serialization;

    /// <summary>
    /// The Warden benchmark (archive/WARDEN_PLAN.md W19): the same REST, S3, and RESP workloads against each arm (direct to a
    /// node, a vanilla Switchboard, one Warden replica, the full stack through the edge), so the cost of each hop
    /// can be read off one table. Arms are given with <c>--arm</c> (see <see cref="WardenArm"/>); the first arm is the
    /// baseline. Every workload runs on every arm before the next workload starts, and the arm order rotates with
    /// each run, so slow drift on the host lands on every arm alike.
    /// </summary>
    public static class WardenBench
    {
        #region Public-Members

        /// <summary>Workload names, in the order they run.</summary>
        public static readonly IReadOnlyList<string> Workloads = new List<string>
        {
            "rest-get-1k", "rest-put-1k", "s3-get-1k", "resp-get", "resp-pipeline-16", "resp-connect-auth", "s3-large"
        };

        #endregion

        #region Private-Members

        private const string _Container = "wbench";
        private const int _Keys = 1000;
        private const int _SmallBytes = 1024;
        private const int _RespValueBytes = 100;
        private const int _Pipeline = 16;
        private const int _ConnectWorkers = 8;
        private static readonly byte[] _ProxyV2Header = BuildProxyV2Header();

        #endregion

        #region Public-Methods

        /// <summary>
        /// Run the benchmark.
        /// </summary>
        /// <param name="options">Options: <c>Arms</c>, <c>Workloads</c>, connections, warmup, duration, runs, results.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>0 when every measured operation succeeded within <c>--max-error-rate</c>, otherwise 1.</returns>
        public static async Task<int> RunAsync(PerfOptions options, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(options);
            List<WardenArm> arms = options.Arms.Select(WardenArm.Parse).ToList();
            if (arms.Count == 0)
            {
                Console.WriteLine("--mode warden needs at least one --arm.");
                return 2;
            }

            List<string> workloads = options.Workloads.Count > 0
                ? Workloads.Where(w => options.Workloads.Contains(w, StringComparer.OrdinalIgnoreCase)).ToList()
                : Workloads.ToList();

            Console.WriteLine();
            Console.WriteLine("Warden benchmark (W19): " + options.Concurrency + " workers, " + options.WarmupSeconds + " s warmup, "
                + options.DurationSeconds + " s measured, " + options.Runs + " run(s), large objects " + options.S3LargeMiB + " MiB, server GC "
                + GCSettings.IsServerGC + ", .NET " + Environment.Version + ", " + Environment.ProcessorCount + " logical CPUs");
            foreach (WardenArm arm in arms) Console.WriteLine("  arm " + arm);
            Console.WriteLine();

            foreach (WardenArm arm in arms) await PrepareAsync(arm, workloads, token).ConfigureAwait(false);

            List<WardenBenchRow> rows = new List<WardenBenchRow>();
            for (int run = 1; run <= options.Runs; run++)
            {
                foreach (string workload in workloads)
                {
                    for (int i = 0; i < arms.Count; i++)
                    {
                        WardenArm arm = arms[(i + run - 1) % arms.Count];
                        WardenBenchRow? row = await MeasureAsync(arm, workload, options, token).ConfigureAwait(false);
                        if (row == null) continue;
                        row.Run = run;
                        rows.Add(row);
                        Console.WriteLine("  run " + run + "  " + Pad(workload, 18) + Pad(arm.Name, 13) + Summary(row));
                    }
                }
            }

            List<WardenBenchRow> picked = Pick(rows, arms, workloads);
            Table(picked, arms, workloads);

            if (!String.IsNullOrEmpty(options.ResultsPath))
            {
                PepperXSerializer serializer = new PepperXSerializer();
                Dictionary<string, object> archive = new Dictionary<string, object>
                {
                    { "Harness", "Test.Performance --mode warden (archive/WARDEN_PLAN.md W19)" },
                    { "TimestampUtc", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) },
                    { "Commit", Environment.GetEnvironmentVariable("BENCH_COMMIT") ?? String.Empty },
                    { "Host", Environment.GetEnvironmentVariable("BENCH_HOST") ?? String.Empty },
                    { "Docker", Environment.GetEnvironmentVariable("BENCH_DOCKER") ?? String.Empty },
                    { "Images", Environment.GetEnvironmentVariable("BENCH_IMAGES") ?? String.Empty },
                    { "Workers", options.Concurrency },
                    { "WarmupSeconds", options.WarmupSeconds },
                    { "DurationSeconds", options.DurationSeconds },
                    { "Runs", options.Runs },
                    { "Pick", "median by throughput" },
                    { "LargeObjectMiB", options.S3LargeMiB },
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

        #endregion

        #region Private-Methods

        private static async Task PrepareAsync(WardenArm arm, List<string> workloads, CancellationToken token)
        {
            if (arm.RestUrl != null)
            {
                using (HttpClient http = Http(arm, 4))
                {
                    using (HttpRequestMessage create = Request(arm, HttpMethod.Put, arm.RestUrl + "/v1.0/containers"))
                    {
                        create.Content = new StringContent("{\"Name\":\"" + _Container + "\"}", Encoding.UTF8, "application/json");
                        using (HttpResponseMessage response = await http.SendAsync(create, token).ConfigureAwait(false))
                        {
                            int status = (int)response.StatusCode;
                            if (status != 200 && status != 201 && status != 409)
                                throw new InvalidOperationException(arm.Name + ": creating container " + _Container + " answered " + status + " " + await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
                        }
                    }

                    byte[] body = Payload(_SmallBytes);
                    for (int i = 0; i < _Keys; i++)
                    {
                        using (HttpRequestMessage put = Request(arm, HttpMethod.Put, ObjectUrl(arm, i)))
                        {
                            put.Content = new ByteArrayContent(body);
                            using (HttpResponseMessage response = await http.SendAsync(put, token).ConfigureAwait(false))
                            {
                                if (!response.IsSuccessStatusCode) throw new InvalidOperationException(arm.Name + ": seeding object " + i + " answered " + (int)response.StatusCode);
                            }
                        }
                    }
                }
            }

            if (arm.RespHost != null && workloads.Any(w => w.StartsWith("resp", StringComparison.Ordinal)))
            {
                RespBenchConnection connection = await RespConnectAsync(arm, token).ConfigureAwait(false);
                try
                {
                    string value = new string('v', _RespValueBytes);
                    for (int i = 0; i < _Keys; i++)
                    {
                        connection.Builder.Begin(3).Arg("SET").Arg("wb:k" + i.ToString(CultureInfo.InvariantCulture)).Arg(value);
                    }
                    await connection.FlushAsync(token).ConfigureAwait(false);
                    int errors = await connection.SkipRepliesAsync(_Keys, token).ConfigureAwait(false);
                    if (errors > 0) throw new InvalidOperationException(arm.Name + ": seeding RESP keys failed: " + connection.LastError);
                }
                finally
                {
                    await connection.DisposeAsync().ConfigureAwait(false);
                }
            }

            Console.WriteLine("  prepared " + arm.Name + ": container " + _Container + " with " + _Keys + " objects, " + _Keys + " RESP keys");
        }

        private static async Task<WardenBenchRow?> MeasureAsync(WardenArm arm, string workload, PerfOptions options, CancellationToken token)
        {
            int workers = options.Concurrency;
            switch (workload)
            {
                case "rest-get-1k":
                    if (arm.RestUrl == null) return null;
                    using (HttpClient http = Http(arm, workers))
                    {
                        return await DriveAsync(arm.Name, workload, workers, 1, options, worker =>
                        {
                            Random random = new Random(worker);
                            Func<Task<string?>> op = async () =>
                            {
                                using (HttpRequestMessage get = Request(arm, HttpMethod.Get, ObjectUrl(arm, random.Next(_Keys))))
                                using (HttpResponseMessage response = await http.SendAsync(get, token).ConfigureAwait(false))
                                {
                                    byte[] body = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
                                    if (!response.IsSuccessStatusCode) return "GET " + (int)response.StatusCode;
                                    return body.Length == _SmallBytes ? null : "GET returned " + body.Length + " bytes";
                                }
                            };
                            return Task.FromResult(op);
                        }, token).ConfigureAwait(false);
                    }

                case "rest-put-1k":
                    if (arm.RestUrl == null) return null;
                    using (HttpClient http = Http(arm, workers))
                    {
                        byte[] payload = Payload(_SmallBytes);
                        return await DriveAsync(arm.Name, workload, workers, 1, options, worker =>
                        {
                            Random random = new Random(worker + 1000);
                            Func<Task<string?>> op = async () =>
                            {
                                using (HttpRequestMessage put = Request(arm, HttpMethod.Put, ObjectUrl(arm, random.Next(_Keys))))
                                {
                                    put.Content = new ByteArrayContent(payload);
                                    using (HttpResponseMessage response = await http.SendAsync(put, token).ConfigureAwait(false))
                                    {
                                        await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
                                        return response.IsSuccessStatusCode ? null : "PUT " + (int)response.StatusCode;
                                    }
                                }
                            };
                            return Task.FromResult(op);
                        }, token).ConfigureAwait(false);
                    }

                case "s3-get-1k":
                    if (arm.S3Url == null) return null;
                    using (AmazonS3Client s3 = S3(arm, workers))
                    {
                        return await DriveAsync(arm.Name, workload, workers, 1, options, worker =>
                        {
                            Random random = new Random(worker + 2000);
                            Func<Task<string?>> op = async () =>
                            {
                                GetObjectRequest request = new GetObjectRequest { BucketName = _Container, Key = Key(random.Next(_Keys)) };
                                using (GetObjectResponse response = await s3.GetObjectAsync(request, token).ConfigureAwait(false))
                                using (MemoryStream copy = new MemoryStream())
                                {
                                    await response.ResponseStream.CopyToAsync(copy, token).ConfigureAwait(false);
                                    return copy.Length == _SmallBytes ? null : "GetObject returned " + copy.Length + " bytes";
                                }
                            };
                            return Task.FromResult(op);
                        }, token).ConfigureAwait(false);
                    }

                case "resp-get":
                case "resp-pipeline-16":
                    if (arm.RespHost == null) return null;
                    {
                        int depth = workload == "resp-get" ? 1 : _Pipeline;
                        List<RespBenchConnection> connections = new List<RespBenchConnection>();
                        try
                        {
                            return await DriveAsync(arm.Name, workload, workers, depth, options, async worker =>
                            {
                                RespBenchConnection connection = await RespConnectAsync(arm, token).ConfigureAwait(false);
                                lock (connections) connections.Add(connection);
                                Random random = new Random(worker + 3000);
                                Func<Task<string?>> op = async () =>
                                {
                                    for (int i = 0; i < depth; i++)
                                    {
                                        connection.Builder.Begin(2).Arg("GET").Arg("wb:k" + random.Next(_Keys).ToString(CultureInfo.InvariantCulture));
                                    }
                                    await connection.FlushAsync(token).ConfigureAwait(false);
                                    int errors = await connection.SkipRepliesAsync(depth, token).ConfigureAwait(false);
                                    if (errors > 0) return connection.LastError ?? "error reply";
                                    return connection.LastWasNull ? "GET returned nil" : null;
                                };
                                return op;
                            }, token).ConfigureAwait(false);
                        }
                        finally
                        {
                            foreach (RespBenchConnection c in connections) await c.DisposeAsync().ConfigureAwait(false);
                        }
                    }

                case "resp-connect-auth":
                    if (arm.RespHost == null) return null;
                    return await DriveAsync(arm.Name, workload, Math.Min(workers, _ConnectWorkers), 1, options, worker =>
                    {
                        Func<Task<string?>> op = async () =>
                        {
                            RespBenchConnection connection = await RespConnectAsync(arm, token).ConfigureAwait(false);
                            try
                            {
                                RespBenchReply pong = await connection.CommandAsync("PING").ConfigureAwait(false);
                                return pong.IsError ? pong.Text : null;
                            }
                            finally
                            {
                                await connection.DisposeAsync().ConfigureAwait(false);
                            }
                        };
                        return Task.FromResult(op);
                    }, token).ConfigureAwait(false);

                case "s3-large":
                    if (arm.S3Url == null || options.S3LargeMiB <= 0) return null;
                    return await LargeAsync(arm, options, token).ConfigureAwait(false);

                default:
                    throw new ArgumentException("Unknown workload " + workload + ".");
            }
        }

        private static async Task<WardenBenchRow> DriveAsync(
            string arm,
            string workload,
            int workers,
            int opsPerCall,
            PerfOptions options,
            Func<int, Task<Func<Task<string?>>>> factory,
            CancellationToken token)
        {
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
            WardenBenchRow row = new WardenBenchRow();
            row.Arm = arm;
            row.Workload = workload;
            row.Workers = workers;
            row.Seconds = options.DurationSeconds;
            row.Operations = merged.Count * opsPerCall;
            row.Errors = errors.Sum();
            row.FirstError = firstErrors.FirstOrDefault(e => e != null);
            row.OpsPerSecond = row.Operations / row.Seconds;
            row.P50Ms = merged.Percentile(50);
            row.P99Ms = merged.Percentile(99);
            row.MeanMs = merged.Mean();
            return row;
        }

        private static async Task<WardenBenchRow> LargeAsync(WardenArm arm, PerfOptions options, CancellationToken token)
        {
            int bytes = options.S3LargeMiB * 1024 * 1024;
            byte[] payload = Payload(bytes);
            WardenBenchRow row = new WardenBenchRow { Arm = arm.Name, Workload = "s3-large", Workers = 1 };
            double seconds = 0;
            int rounds = 2;
            using (AmazonS3Client s3 = S3(arm, 2))
            {
                for (int i = 0; i < rounds; i++)
                {
                    string key = "large-" + i.ToString(CultureInfo.InvariantCulture);
                    try
                    {
                        long t0 = Stopwatch.GetTimestamp();
                        using (MemoryStream input = new MemoryStream(payload, false))
                        {
                            PutObjectRequest put = new PutObjectRequest { BucketName = _Container, Key = key, InputStream = input, ContentType = "application/octet-stream", UseChunkEncoding = false };
                            await s3.PutObjectAsync(put, token).ConfigureAwait(false);
                        }

                        long read = 0;
                        using (GetObjectResponse get = await s3.GetObjectAsync(new GetObjectRequest { BucketName = _Container, Key = key }, token).ConfigureAwait(false))
                        {
                            byte[] buffer = new byte[1024 * 1024];
                            int n;
                            while ((n = await get.ResponseStream.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false)) > 0) read += n;
                        }

                        long t1 = Stopwatch.GetTimestamp();
                        if (read != bytes)
                        {
                            row.Errors++;
                            row.FirstError ??= "GetObject returned " + read + " bytes";
                            continue;
                        }

                        double elapsed = (t1 - t0) / (double)Stopwatch.Frequency;
                        seconds += elapsed;
                        row.Operations += 2;
                        await s3.DeleteObjectAsync(_Container, key, token).ConfigureAwait(false);
                    }
                    catch (Exception e)
                    {
                        row.Errors++;
                        row.FirstError ??= e.GetType().Name + ": " + e.Message;
                    }
                }
            }

            row.Seconds = seconds;
            row.OpsPerSecond = seconds > 0 ? row.Operations / seconds : 0;
            // Each round moves the object twice (PUT then GET).
            row.MiBPerSecond = seconds > 0 ? (row.Operations * (double)options.S3LargeMiB) / seconds : 0;
            row.MeanMs = row.Operations > 0 ? seconds * 1000.0 / (row.Operations / 2) : 0;
            row.P50Ms = row.MeanMs;
            row.P99Ms = row.MeanMs;
            return row;
        }

        private static async Task<RespBenchConnection> RespConnectAsync(WardenArm arm, CancellationToken token)
        {
            RespBenchConnection connection = await RespBenchConnection.ConnectAsync(arm.RespHost!, arm.RespPort, token).ConfigureAwait(false);
            try
            {
                if (arm.ProxyV2) await connection.SendRawAsync(_ProxyV2Header, token).ConfigureAwait(false);
                if (arm.Authenticate)
                {
                    RespBenchReply auth = await connection.CommandAsync("AUTH", arm.AccessKey ?? String.Empty, arm.SecretKey ?? String.Empty).ConfigureAwait(false);
                    if (auth.IsError) throw new InvalidOperationException(arm.Name + ": AUTH answered " + auth.Text);
                }

                return connection;
            }
            catch
            {
                await connection.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        private static HttpClient Http(WardenArm arm, int connections)
        {
            SocketsHttpHandler handler = new SocketsHttpHandler
            {
                MaxConnectionsPerServer = Math.Max(1, connections),
                PooledConnectionLifetime = Timeout.InfiniteTimeSpan,
                AutomaticDecompression = DecompressionMethods.None,
                UseCookies = false
            };
            HttpClient client = new HttpClient(handler, true);
            client.Timeout = TimeSpan.FromSeconds(60);
            return client;
        }

        private static HttpRequestMessage Request(WardenArm arm, HttpMethod method, string url)
        {
            HttpRequestMessage request = new HttpRequestMessage(method, url);
            if (arm.Authenticate)
            {
                request.Headers.TryAddWithoutValidation("x-access-key", arm.AccessKey);
                request.Headers.TryAddWithoutValidation("x-secret-key", arm.SecretKey);
            }

            return request;
        }

        private static AmazonS3Client S3(WardenArm arm, int connections)
        {
            AmazonS3Config config = new AmazonS3Config
            {
                ServiceURL = arm.S3Url,
                ForcePathStyle = true,
                UseHttp = true,
                AuthenticationRegion = "us-west-1",
                MaxConnectionsPerServer = Math.Max(1, connections),
                MaxErrorRetry = 0,
                Timeout = TimeSpan.FromSeconds(300),
                RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED
            };
            return new AmazonS3Client(new BasicAWSCredentials(arm.AccessKey ?? "pepperx", arm.SecretKey ?? "pepperx"), config);
        }

        private static string ObjectUrl(WardenArm arm, int index)
        {
            return arm.RestUrl + "/v1.0/containers/" + _Container + "/object?key=" + Key(index);
        }

        private static string Key(int index)
        {
            return "obj-" + index.ToString(CultureInfo.InvariantCulture);
        }

        private static byte[] Payload(int bytes)
        {
            byte[] payload = new byte[bytes];
            new Random(42).NextBytes(payload);
            return payload;
        }

        private static byte[] BuildProxyV2Header()
        {
            // PROXY protocol v2: signature, version 2 / PROXY, TCP over IPv4, 12 address bytes. The source is a
            // documentation address (192.0.2.1); Warden accepts the header only from a trusted peer, which the
            // harness container is on the compose network.
            byte[] header = new byte[28];
            byte[] signature = new byte[] { 0x0D, 0x0A, 0x0D, 0x0A, 0x00, 0x0D, 0x0A, 0x51, 0x55, 0x49, 0x54, 0x0A };
            Array.Copy(signature, header, signature.Length);
            header[12] = 0x21;
            header[13] = 0x11;
            header[14] = 0x00;
            header[15] = 0x0C;
            header[16] = 192; header[17] = 0; header[18] = 2; header[19] = 1;
            header[20] = 192; header[21] = 0; header[22] = 2; header[23] = 2;
            header[24] = 0xC3; header[25] = 0x50;
            header[26] = 0x18; header[27] = 0xEB;
            return header;
        }

        private static List<WardenBenchRow> Pick(List<WardenBenchRow> rows, List<WardenArm> arms, List<string> workloads)
        {
            List<WardenBenchRow> picked = new List<WardenBenchRow>();
            foreach (string workload in workloads)
            {
                foreach (WardenArm arm in arms)
                {
                    List<WardenBenchRow> runs = rows.Where(r => r.Arm == arm.Name && r.Workload == workload).OrderBy(r => r.OpsPerSecond).ToList();
                    if (runs.Count > 0) picked.Add(runs[(runs.Count - 1) / 2]);
                }
            }

            return picked;
        }

        private static void Table(List<WardenBenchRow> picked, List<WardenArm> arms, List<string> workloads)
        {
            string baseline = arms[0].Name;
            Console.WriteLine();
            Console.WriteLine("Median run by throughput; the last two columns compare with " + baseline + ".");
            Console.WriteLine(Pad("Workload", 19) + Pad("Arm", 13) + Lead("ops/s", 11) + Lead("MiB/s", 9) + Lead("p50 ms", 9) + Lead("p99 ms", 9)
                + Lead("errors", 8) + Lead("throughput", 12) + Lead("p50 delta", 11));
            foreach (string workload in workloads)
            {
                WardenBenchRow? reference = picked.FirstOrDefault(r => r.Workload == workload && r.Arm == baseline);
                foreach (WardenBenchRow row in picked.Where(r => r.Workload == workload))
                {
                    string ratio = reference != null && reference.OpsPerSecond > 0 ? (100.0 * row.OpsPerSecond / reference.OpsPerSecond).ToString("0.0", CultureInfo.InvariantCulture) + "%" : "-";
                    string delta = reference != null ? (row.P50Ms - reference.P50Ms).ToString("+0.000;-0.000;0.000", CultureInfo.InvariantCulture) : "-";
                    Console.WriteLine(Pad(workload, 19) + Pad(row.Arm, 13)
                        + Lead(row.OpsPerSecond.ToString("0", CultureInfo.InvariantCulture), 11)
                        + Lead(row.MiBPerSecond > 0 ? row.MiBPerSecond.ToString("0", CultureInfo.InvariantCulture) : "-", 9)
                        + Lead(row.P50Ms.ToString("0.000", CultureInfo.InvariantCulture), 9)
                        + Lead(row.P99Ms.ToString("0.000", CultureInfo.InvariantCulture), 9)
                        + Lead(row.Errors.ToString(CultureInfo.InvariantCulture), 8)
                        + Lead(ratio, 12) + Lead(delta, 11));
                }
            }

            Console.WriteLine();
        }

        private static string Summary(WardenBenchRow row)
        {
            return row.OpsPerSecond.ToString("0", CultureInfo.InvariantCulture) + " ops/s, p50 " + row.P50Ms.ToString("0.000", CultureInfo.InvariantCulture)
                + " ms, p99 " + row.P99Ms.ToString("0.000", CultureInfo.InvariantCulture) + " ms"
                + (row.MiBPerSecond > 0 ? ", " + row.MiBPerSecond.ToString("0", CultureInfo.InvariantCulture) + " MiB/s" : String.Empty)
                + (row.Errors > 0 ? ", " + row.Errors + " errors (" + row.FirstError + ")" : String.Empty);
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
    }
}
