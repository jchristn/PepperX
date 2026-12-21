namespace PepperX.Bench.StorageCheck
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Linq;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;
    using ParityKit;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;
    using PepperX.Core.Storage.Distributed;
    using PepperX.Core.Storage.Format;
    using Test.Shared;
    using Test.Shared.Legacy;

    /// <summary>
    /// Short checks of the storage drivers, a few seconds each (archive/STORAGE_BACKEND_PLAN.md, ST12.5, ST20, ST22.6). Everything runs on one
    /// machine and one disk, so the numbers compare drivers with each other and say nothing about a cluster's throughput.
    /// Needs the PostgreSQL of docker/compose.test.yaml. Usage: dotnet run -c Release --project bench/storage-check
    /// </summary>
    internal static class Program
    {
        private static readonly CancellationToken _None = CancellationToken.None;

        private static async Task Main()
        {
            await EncodeAsync().ConfigureAwait(false);
            string root = StorageTestHelper.NewRoot();
            DiskExtentStorageDriver legacy = new DiskExtentStorageDriver(new DiskStorageSettings { RootDirectory = root });
            await legacy.InitializeAsync(_None).ConfigureAwait(false);
            await DriverAsync("legacy Disk, 1 copy", legacy).ConfigureAwait(false);
            StorageTestHelper.Cleanup(root);
            await using (StorageClusterHarness one = await StorageClusterHarness.StartAsync("InProcess", 1, _None).ConfigureAwait(false))
            {
                await DriverAsync("in-process storage node, 1 copy", one.Driver).ConfigureAwait(false);
                await MultipartAsync(one.Driver).ConfigureAwait(false);
                await MemoryAsync(one.Driver).ConfigureAwait(false);
            }
            await using (StorageClusterHarness three = await StorageClusterHarness.StartAsync("Http", 4, _None, new ProtectionPolicy { Copies = 3, MinWriteShards = 2 }, settings => settings.RepairBytesPerSecond = 20L << 20).ConfigureAwait(false))
            {
                await DriverAsync("4 storage nodes over HTTP, 3 copies", three.Driver).ConfigureAwait(false);
                await MultipartAsync(three.Driver).ConfigureAwait(false);
                await DownAsync(three).ConfigureAwait(false);
            }
            await using (StorageClusterHarness coded = await StorageClusterHarness.StartAsync("Http", 6, _None, StorageClusterHarness.ErasureCoding(4, 2, 1048576)).ConfigureAwait(false))
                await DriverAsync("6 storage nodes over HTTP, 4+2", coded.Driver).ConfigureAwait(false);
        }

        private static Task EncodeAsync()
        {
            ErasureCoder coder = new ErasureCoder(4, 2);
            List<ReadOnlyMemory<byte>> data = Enumerable.Range(0, 4).Select(_ => (ReadOnlyMemory<byte>)RandomNumberGenerator.GetBytes(1048576)).ToList();
            List<Memory<byte>> parity = Enumerable.Range(0, 2).Select(_ => new Memory<byte>(new byte[1048576])).ToList();
            long started = Stopwatch.GetTimestamp();
            int count = 0;
            while (Stopwatch.GetElapsedTime(started).TotalSeconds < 2)
            {
                coder.Encode(data, parity);
                count++;
            }
            Console.WriteLine("4+2 encode, one thread: " + (count * 4.0 / 1024 / Stopwatch.GetElapsedTime(started).TotalSeconds).ToString("F1") + " GiB/s of data");
            return Task.CompletedTask;
        }

        private static async Task DriverAsync(string name, IExtentStorageDriver driver)
        {
            Console.WriteLine(name);
            ConcurrentBag<string> large = new ConcurrentBag<string>();
            byte[] small = RandomNumberGenerator.GetBytes(1024);
            byte[] body = RandomNumberGenerator.GetBytes(1048576);
            await MeasureAsync("  warm up", 1, 4, 0, () => WriteAsync(driver, small), false).ConfigureAwait(false);
            await MeasureAsync("  PUT 1 KiB, 8 at a time", 3, 8, 1024, () => WriteAsync(driver, small)).ConfigureAwait(false);
            await MeasureAsync("  PUT 1 MiB, 4 at a time", 3, 4, body.Length, async () => large.Add(await WriteAsync(driver, body).ConfigureAwait(false))).ConfigureAwait(false);
            string[] locations = large.ToArray();
            await MeasureAsync("  GET 1 MiB, 4 at a time", 3, 4, body.Length, () => ReadAsync(driver, locations[Random.Shared.Next(locations.Length)])).ConfigureAwait(false);
        }

        private static async Task DownAsync(StorageClusterHarness cluster)
        {
            byte[] body = RandomNumberGenerator.GetBytes(1048576);
            List<string> locations = new List<string>();
            for (int i = 0; i < 100; i++) locations.Add(await WriteAsync(cluster.Driver, body).ConfigureAwait(false));
            Func<Task> read = () => ReadAsync(cluster.Driver, locations[Random.Shared.Next(locations.Count)]);
            await MeasureAsync("  GET 1 MiB, all storage nodes up", 2, 4, body.Length, read).ConfigureAwait(false);
            cluster.Nodes[0].Stop();
            await MeasureAsync("  GET 1 MiB, one stopped", 2, 4, body.Length, read).ConfigureAwait(false);
            await cluster.LoseAsync(cluster.Nodes[0], _None).ConfigureAwait(false);
            await cluster.ExpireRepairDelayAsync(_None).ConfigureAwait(false);
            long before = cluster.Maintenance.BytesWritten;
            long started = Stopwatch.GetTimestamp();
            await cluster.SettleAsync(_None).ConfigureAwait(false);
            double seconds = Stopwatch.GetElapsedTime(started).TotalSeconds;
            double mib = (cluster.Maintenance.BytesWritten - before) / 1048576.0;
            Console.WriteLine("  repair, limited to 20 MiB/s: " + mib.ToString("F0") + " MiB in " + seconds.ToString("F1") + " s, " + (mib / seconds).ToString("F1") + " MiB/s");
        }

        private static async Task MultipartAsync(IExtentStorageDriver driver)
        {
            byte[] part = RandomNumberGenerator.GetBytes(16 << 20);
            string upload = "upl" + Guid.NewGuid().ToString("N").Substring(0, 12);
            List<string> parts = new List<string>();
            long started = Stopwatch.GetTimestamp();
            for (int i = 1; i <= 16; i++)
            {
                using (MemoryStream stream = new MemoryStream(part, false)) parts.Add((await driver.WritePartAsync(upload, i, stream, _None).ConfigureAwait(false)).Location);
            }
            double staging = Stopwatch.GetElapsedTime(started).TotalSeconds;
            started = Stopwatch.GetTimestamp();
            using (PartsStream joined = new PartsStream(driver, parts)) await driver.WriteAsync(Header(), joined, _None).ConfigureAwait(false);
            Console.WriteLine("  multipart, 16 parts of 16 MiB: upload " + staging.ToString("F2") + " s, complete " + Stopwatch.GetElapsedTime(started).TotalSeconds.ToString("F2") + " s");
            await driver.DeletePartsAsync(upload, _None).ConfigureAwait(false);
        }

        private static async Task MemoryAsync(IExtentStorageDriver driver)
        {
            GC.Collect();
            long before = GC.GetTotalMemory(true);
            long peak = 0;
            using (CancellationTokenSource stop = new CancellationTokenSource())
            {
                Task watch = Task.Run(async () =>
                {
                    while (!stop.IsCancellationRequested)
                    {
                        peak = Math.Max(peak, GC.GetTotalMemory(false));
                        await Task.Delay(5).ConfigureAwait(false);
                    }
                });
                using (ZeroStream body = new ZeroStream(1L << 30)) await driver.WriteAsync(Header(), body, _None).ConfigureAwait(false);
                await stop.CancelAsync().ConfigureAwait(false);
                await watch.ConfigureAwait(false);
            }
            Console.WriteLine("  managed memory above baseline during a PUT of 1 GiB: at most " + ((peak - before) / 1048576.0).ToString("F0") + " MiB, storage node included");
        }

        private static ExtentHeader Header()
        {
            return new ExtentHeader { ExtentId = IdGenerator.GenerateExtentId(), ContainerId = StorageClusterHarness.ContainerId, ContainerName = "test", Key = "key" };
        }

        private static async Task<string> WriteAsync(IExtentStorageDriver driver, byte[] body)
        {
            using (MemoryStream stream = new MemoryStream(body, false)) return (await driver.WriteAsync(Header(), stream, _None).ConfigureAwait(false)).Location;
        }

        private static async Task ReadAsync(IExtentStorageDriver driver, string location)
        {
            await using (ExtentPayloadStream stream = await driver.OpenReadAsync(location, false, _None).ConfigureAwait(false)) await stream.CopyToAsync(Stream.Null).ConfigureAwait(false);
        }

        private static async Task MeasureAsync(string name, int seconds, int parallel, long bytes, Func<Task> run, bool isShown = true)
        {
            ConcurrentBag<double> times = new ConcurrentBag<double>();
            long started = Stopwatch.GetTimestamp();
            await Task.WhenAll(Enumerable.Range(0, parallel).Select(_ => Task.Run(async () =>
            {
                while (Stopwatch.GetElapsedTime(started).TotalSeconds < seconds)
                {
                    long one = Stopwatch.GetTimestamp();
                    await run().ConfigureAwait(false);
                    times.Add(Stopwatch.GetElapsedTime(one).TotalMilliseconds);
                }
            }))).ConfigureAwait(false);
            double elapsed = Stopwatch.GetElapsedTime(started).TotalSeconds;
            double[] sorted = times.Order().ToArray();
            if (isShown) Console.WriteLine(name + ": " + (sorted.Length / elapsed).ToString("F0") + "/s, " + (sorted.Length * bytes / elapsed / 1048576).ToString("F0") + " MiB/s, p50 " + sorted[sorted.Length / 2].ToString("F2") + " ms, p99 " + sorted[sorted.Length * 99 / 100].ToString("F2") + " ms");
        }
    }
}
