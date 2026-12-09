namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Memory;
    using PepperX.Core.Storage;
    using PepperX.Core.Storage.Format;
    using PepperX.Core.Storage.Memory;
    using Touchstone.Core;

    /// <summary>
    /// T-MSD: the Memory storage driver, its segmented payloads, and its payload stream.
    /// </summary>
    public static class MemoryStorageDriverSuite
    {
        private const string Suite = "MemoryStorageDriver";
        private const int Seg = 65536;

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            // T-MSD-01 to 07: round trips at the segment edges and beyond.
            long[] sizes = new long[] { 0, 1, Seg - 1, Seg, Seg + 1, 1024 * 1024, 100L * 1024 * 1024 };
            for (int i = 0; i < sizes.Length; i++)
            {
                long size = sizes[i];
                cases.Add(Case("T-MSD-0" + (i + 1), "Round trip of " + size + " bytes", async ct => await RoundTripAsync(size, ct).ConfigureAwait(false)));
            }

            cases.Add(Case("T-MSD-08", "Size and hashes match HashHelper", async ct =>
            {
                MemoryExtentStorageDriver driver = await NewDriverAsync(ct).ConfigureAwait(false);
                byte[] data = Pattern(200000);
                ExtentWriteResult result = await Write(driver, "k", data, ct).ConfigureAwait(false);
                HashResult expected;
                using (MemoryStream source = new MemoryStream(data))
                using (MemoryStream sink = new MemoryStream())
                {
                    expected = await HashHelper.CopyAndHashAsync(source, sink, ct).ConfigureAwait(false);
                }
                Check.Equal(expected.SizeBytes, result.SizeBytes, "size");
                Check.Equal(expected.Sha256, result.Sha256, "sha256");
                Check.Equal(expected.Md5, result.Md5, "md5");
                ExtentHeader header = await driver.ReadHeaderAsync(result.Location, ct).ConfigureAwait(false);
                Check.Equal(expected.Sha256, header.Sha256, "header sha256");
                Check.Equal(expected.Md5, header.Md5, "header md5");
                using (ExtentPayloadStream verified = await driver.OpenReadAsync(result.Location, true, ct).ConfigureAwait(false))
                {
                    Check.Equal(200000L, verified.Length, "verified read length");
                }
            }));

            // T-MSD-09 to 14: range reads.
            cases.Add(RangeCase("T-MSD-09", "Range at the start", 0, 1000));
            cases.Add(RangeCase("T-MSD-10", "Range in the middle", 70000, 5000));
            cases.Add(RangeCase("T-MSD-11", "Range at the end", 3 * Seg + 100 - 300, 300));
            cases.Add(RangeCase("T-MSD-12", "Range across a segment boundary", Seg - 10, 20));
            cases.Add(RangeCase("T-MSD-13", "Range of length zero", 500, 0));
            cases.Add(Case("T-MSD-14", "Range past the end clamps, and an offset past the end is refused", async ct =>
            {
                MemoryExtentStorageDriver driver = await NewDriverAsync(ct).ConfigureAwait(false);
                byte[] data = Pattern(1000);
                ExtentWriteResult result = await Write(driver, "k", data, ct).ConfigureAwait(false);
                byte[] tail = await ReadRange(driver, result.Location, 900, 500, ct).ConfigureAwait(false);
                Check.Equal(100, tail.Length, "clamped to the end");
                byte[] none = await ReadRange(driver, result.Location, 1000, 10, ct).ConfigureAwait(false);
                Check.Equal(0, none.Length, "offset at the end is empty");
                await Check.ThrowsAsync<ArgumentOutOfRangeException>(() => driver.OpenReadRangeAsync(result.Location, 1001, 1, ct), "offset past the end").ConfigureAwait(false);
            }));

            cases.Add(Case("T-MSD-15", "An oversize write fails early and leaves nothing behind", async ct =>
            {
                MemoryStore store = TestTarget.NewStore(maxObjectBytes: 4096);
                MemoryExtentStorageDriver driver = await TestTarget.NewMemoryStorageAsync(store, ct).ConfigureAwait(false);

                ScriptedReadStream body = new ScriptedReadStream(10L * 1024 * 1024);
                await Check.ThrowsAsync<ObjectTooLargeException>(() => driver.WriteAsync(StorageTestHelper.NewHeader("ctr_a", "a", "big"), body, ct), "streamed oversize refused").ConfigureAwait(false);
                Check.True(body.TotalRead <= 4096 + Seg, "stopped reading within one segment of the limit (read " + body.TotalRead + ")");

                using (MemoryStream seekable = new MemoryStream(new byte[8192]))
                {
                    await Check.ThrowsAsync<ObjectTooLargeException>(() => driver.WriteAsync(StorageTestHelper.NewHeader("ctr_a", "a", "big2"), seekable, ct), "seekable oversize refused").ConfigureAwait(false);
                    Check.Equal(0L, seekable.Position, "seekable body refused before reading");
                }

                Check.Equal(0L, store.Accountant.UsedBytes, "no bytes retained");
                Check.Equal(0, Count(driver.EnumerateExtentLocations()), "nothing stored");
            }));

            cases.Add(Case("T-MSD-16", "A 10 MiB write never uses a buffer over 85,000 bytes", async ct =>
            {
                MemoryStore store = TestTarget.NewStore();
                MemoryExtentStorageDriver driver = await TestTarget.NewMemoryStorageAsync(store, ct).ConfigureAwait(false);
                ScriptedReadStream body = new ScriptedReadStream(10L * 1024 * 1024);
                ExtentWriteResult result = await driver.WriteAsync(StorageTestHelper.NewHeader("ctr_a", "a", "ten"), body, ct).ConfigureAwait(false);
                Check.True(body.MaxRequested <= Seg, "largest read buffer " + body.MaxRequested + " is one segment at most");

                MemoryPayloadRecord record;
                Check.True(store.TryGetPayloadRecord(result.Location, out record), "record stored");
                Check.Equal(160, record.Payload.SegmentCount, "160 segments");
                for (int i = 0; i < record.Payload.SegmentCount; i++)
                    Check.True(record.Payload.GetSegment(i).Length <= Seg && Seg < 85000, "segment " + i + " under the large object threshold");
            }));

            cases.Add(Case("T-MSD-17", "A cancelled write leaves nothing behind", async ct =>
            {
                MemoryStore store = TestTarget.NewStore();
                MemoryExtentStorageDriver driver = await TestTarget.NewMemoryStorageAsync(store, ct).ConfigureAwait(false);
                using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    ScriptedReadStream body = new ScriptedReadStream(5L * 1024 * 1024);
                    body.BeforeRead = n => { if (n == 10) cts.Cancel(); };
                    await Check.ThrowsAsync<OperationCanceledException>(() => driver.WriteAsync(StorageTestHelper.NewHeader("ctr_a", "a", "c"), body, cts.Token), "cancelled").ConfigureAwait(false);
                }
                Check.Equal(0L, store.Accountant.UsedBytes, "no bytes retained");
                Check.Equal(0, Count(driver.EnumerateExtentLocations()), "nothing stored");
            }));

            cases.Add(Case("T-MSD-18", "A faulting write leaves nothing behind", async ct =>
            {
                MemoryStore store = TestTarget.NewStore();
                MemoryExtentStorageDriver driver = await TestTarget.NewMemoryStorageAsync(store, ct).ConfigureAwait(false);
                ScriptedReadStream body = new ScriptedReadStream(5L * 1024 * 1024);
                body.FailAfterBytes = 300000;
                await Check.ThrowsAsync<IOException>(() => driver.WriteAsync(StorageTestHelper.NewHeader("ctr_a", "a", "f"), body, ct), "fault surfaces").ConfigureAwait(false);
                ScriptedReadStream part = new ScriptedReadStream(5L * 1024 * 1024);
                part.FailAfterBytes = 100000;
                await Check.ThrowsAsync<IOException>(() => driver.WritePartAsync("mpu_x", 1, part, ct), "part fault surfaces").ConfigureAwait(false);
                Check.Equal(0L, store.Accountant.UsedBytes, "no bytes retained");
                Check.Equal(0, store.SnapshotPayloadRecords().Count, "nothing stored");
            }));

            cases.Add(Case("T-MSD-19", "The header round-trips labels, tags, the metadata object, and the expiry", async ct =>
            {
                MemoryExtentStorageDriver driver = await NewDriverAsync(ct).ConfigureAwait(false);
                ExtentHeader header = StorageTestHelper.NewHeader("ctr_h", "conh", "doc");
                header.ContentType = "application/json";
                header.Labels = new List<string> { "red", "blue" };
                header.Tags = new Dictionary<string, string> { { "team", "a" } };
                header.Object = new Dictionary<string, object> { { "n", 1 }, { "s", "x" } };
                header.ExpiresUtc = new DateTime(2030, 1, 2, 3, 4, 5, DateTimeKind.Utc);
                ExtentWriteResult result = await Write(driver, header, Pattern(10), ct).ConfigureAwait(false);

                header.Labels.Add("mutated-after-write");
                ExtentHeader back = await driver.ReadHeaderAsync(result.Location, ct).ConfigureAwait(false);
                Check.Equal("application/json", back.ContentType, "content type");
                Check.Equal(2, back.Labels.Count, "labels copied at write");
                Check.Equal("a", back.Tags["team"], "tag");
                Check.Equal(10L, back.SizeBytes, "size");
                Check.Equal(header.ExpiresUtc, back.ExpiresUtc, "expiry");
                Check.True(back.Object is System.Text.Json.JsonElement, "metadata object is JSON");
                Check.Equal("{\"n\":1,\"s\":\"x\"}", ((System.Text.Json.JsonElement)back.Object!).GetRawText(), "metadata object content");
                back.Labels.Clear();
                ExtentHeader again = await driver.ReadHeaderAsync(result.Location, ct).ConfigureAwait(false);
                Check.Equal(2, again.Labels.Count, "readers get copies");
            }));

            cases.Add(Case("T-MSD-20", "Exists, then delete true, then false", async ct =>
            {
                MemoryStore store = TestTarget.NewStore();
                MemoryExtentStorageDriver driver = await TestTarget.NewMemoryStorageAsync(store, ct).ConfigureAwait(false);
                ExtentWriteResult result = await Write(driver, "k", Pattern(100), ct).ConfigureAwait(false);
                Check.True(await driver.ExistsAsync(result.Location, ct).ConfigureAwait(false), "exists");
                Check.False(await driver.ExistsAsync("ctr_none/ext_none", ct).ConfigureAwait(false), "missing does not exist");
                Check.True(await driver.DeleteAsync(result.Location, ct).ConfigureAwait(false), "first delete");
                Check.False(await driver.DeleteAsync(result.Location, ct).ConfigureAwait(false), "second delete");
                Check.False(await driver.ExistsAsync(result.Location, ct).ConfigureAwait(false), "gone");
                await Check.ThrowsAsync<FileNotFoundException>(() => driver.ReadHeaderAsync(result.Location, ct), "header of a deleted extent").ConfigureAwait(false);
                await Check.ThrowsAsync<FileNotFoundException>(() => driver.OpenReadAsync(result.Location, false, ct), "read of a deleted extent").ConfigureAwait(false);
                Check.Equal(0L, store.Accountant.UsedBytes, "bytes released");
            }));

            cases.Add(Case("T-MSD-21", "A reader finishes after the extent is deleted", async ct =>
            {
                MemoryExtentStorageDriver driver = await NewDriverAsync(ct).ConfigureAwait(false);
                byte[] data = Pattern(300000);
                ExtentWriteResult result = await Write(driver, "k", data, ct).ConfigureAwait(false);
                using (ExtentPayloadStream stream = await driver.OpenReadAsync(result.Location, false, ct).ConfigureAwait(false))
                using (MemoryStream sink = new MemoryStream())
                {
                    byte[] buffer = new byte[100000];
                    int first = await stream.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false);
                    sink.Write(buffer, 0, first);
                    Check.True(await driver.DeleteAsync(result.Location, ct).ConfigureAwait(false), "deleted mid-read");
                    await stream.CopyToAsync(sink, ct).ConfigureAwait(false);
                    Check.True(Same(data, sink.ToArray()), "full payload read after delete");
                }
            }));

            cases.Add(Case("T-MSD-22", "Expiry records round-trip and go with the extent", async ct =>
            {
                MemoryExtentStorageDriver driver = await NewDriverAsync(ct).ConfigureAwait(false);
                ExtentWriteResult result = await Write(driver, "k", Pattern(10), ct).ConfigureAwait(false);
                Check.True(await driver.ReadExpiryRecordAsync(result.Location, ct).ConfigureAwait(false) == null, "none before a write");
                DateTime when = new DateTime(2031, 5, 6, 7, 8, 9, DateTimeKind.Utc);
                await driver.WriteExpiryRecordAsync(result.Location, new ExtentExpiryRecord { ExtentId = "ext_x", ExpiresUtc = when }, ct).ConfigureAwait(false);
                ExtentExpiryRecord? back = await driver.ReadExpiryRecordAsync(result.Location, ct).ConfigureAwait(false);
                Check.NotNull(back, "record read");
                Check.Equal(when, back!.ExpiresUtc, "expiry");
                Check.Equal("ext_x", back.ExtentId, "extent id");
                await driver.WriteExpiryRecordAsync(result.Location, new ExtentExpiryRecord { ExtentId = "ext_x", ExpiresUtc = null }, ct).ConfigureAwait(false);
                Check.True((await driver.ReadExpiryRecordAsync(result.Location, ct).ConfigureAwait(false))!.ExpiresUtc == null, "cleared expiry replaces the record");
                await driver.DeleteAsync(result.Location, ct).ConfigureAwait(false);
                Check.True(await driver.ReadExpiryRecordAsync(result.Location, ct).ConfigureAwait(false) == null, "deleted with the extent");
            }));

            cases.Add(Case("T-MSD-23", "Manifests write, overwrite, read, and list", async ct =>
            {
                MemoryExtentStorageDriver driver = await NewDriverAsync(ct).ConfigureAwait(false);
                await driver.WriteContainerManifestAsync(new ContainerManifest { Id = "ctr_1", Name = "one", RespDatabaseIndex = 3 }, ct).ConfigureAwait(false);
                await driver.WriteContainerManifestAsync(new ContainerManifest { Id = "ctr_2", Name = "two" }, ct).ConfigureAwait(false);
                await driver.WriteContainerManifestAsync(new ContainerManifest { Id = "ctr_1", Name = "one", RespDatabaseIndex = 4, DefaultTtlSeconds = 60 }, ct).ConfigureAwait(false);
                ContainerManifest? one = await driver.ReadContainerManifestAsync("ctr_1", ct).ConfigureAwait(false);
                Check.Equal(4, one!.RespDatabaseIndex ?? -1, "overwritten");
                Check.Equal(60L, one.DefaultTtlSeconds ?? -1, "ttl");
                Check.True(await driver.ReadContainerManifestAsync("ctr_none", ct).ConfigureAwait(false) == null, "missing is null");
                Check.Equal(2, (await driver.ReadAllContainerManifestsAsync(ct).ConfigureAwait(false)).Count, "two manifests");
            }));

            cases.Add(Case("T-MSD-24", "Deleting a container frees all of its bytes", async ct =>
            {
                MemoryStore store = TestTarget.NewStore();
                MemoryExtentStorageDriver driver = await TestTarget.NewMemoryStorageAsync(store, ct).ConfigureAwait(false);
                await driver.WriteContainerManifestAsync(new ContainerManifest { Id = "ctr_z", Name = "z" }, ct).ConfigureAwait(false);
                for (int i = 0; i < 3; i++) await Write(driver, StorageTestHelper.NewHeader("ctr_z", "z", "k" + i), Pattern(100000), ct).ConfigureAwait(false);
                await Write(driver, StorageTestHelper.NewHeader("ctr_w", "w", "k"), Pattern(5000), ct).ConfigureAwait(false);
                Check.Equal(3 * MemoryAccountant.StringValueBytes(100000) + MemoryAccountant.StringValueBytes(5000), store.Accountant.UsedBytes, "accounted before");
                await driver.DeleteContainerAsync("ctr_z", ct).ConfigureAwait(false);
                Check.Equal(MemoryAccountant.StringValueBytes(5000), store.Accountant.UsedBytes, "only the other container remains");
                Check.Equal(1, Count(driver.EnumerateExtentLocations()), "one extent left");
                Check.True(await driver.ReadContainerManifestAsync("ctr_z", ct).ConfigureAwait(false) == null, "manifest gone");
            }));

            cases.Add(Case("T-MSD-25", "Capacity is the limit and the limit less accounted bytes", async ct =>
            {
                MemoryStore store = TestTarget.NewStore(64L * 1024 * 1024);
                MemoryExtentStorageDriver driver = await TestTarget.NewMemoryStorageAsync(store, ct).ConfigureAwait(false);
                await Write(driver, "k", Pattern(1024 * 1024), ct).ConfigureAwait(false);
                StorageCapacity capacity = await driver.GetCapacityAsync(ct).ConfigureAwait(false);
                Check.Equal(64L * 1024 * 1024, capacity.TotalBytes, "total is the limit");
                Check.Equal(64L * 1024 * 1024 - (1024 * 1024 + 16 * 24), capacity.FreeBytes, "free is the limit less 1 MiB and 16 segments");
            }));

            // T-MSD-26 to 31: multipart parts.
            cases.Add(Case("T-MSD-26", "Parts are written and opened with matching hashes", async ct =>
            {
                MemoryExtentStorageDriver driver = await NewDriverAsync(ct).ConfigureAwait(false);
                byte[] data = Pattern(150000);
                MultipartStageResult staged;
                using (MemoryStream ms = new MemoryStream(data)) staged = await driver.WritePartAsync("mpu_a", 2, ms, ct).ConfigureAwait(false);
                Check.Equal(".multipart/mpu_a/2.part", staged.Location, "location");
                Check.Equal(150000L, staged.SizeBytes, "size");
                Check.Equal(Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant(), staged.Sha256, "sha256");
                Check.Equal(Convert.ToHexString(MD5.HashData(data)).ToLowerInvariant(), staged.Md5, "md5");
                using (Stream part = await driver.OpenPartAsync(staged.Location, ct).ConfigureAwait(false))
                using (MemoryStream sink = new MemoryStream())
                {
                    await part.CopyToAsync(sink, ct).ConfigureAwait(false);
                    Check.True(Same(data, sink.ToArray()), "content");
                }
                Check.Equal(0, Count(driver.EnumerateExtentLocations()), "parts are not extents");
            }));

            cases.Add(Case("T-MSD-27", "Parts are deleted one at a time", async ct =>
            {
                MemoryStore store = TestTarget.NewStore();
                MemoryExtentStorageDriver driver = await TestTarget.NewMemoryStorageAsync(store, ct).ConfigureAwait(false);
                MultipartStageResult staged = await WritePart(driver, "mpu_d", 1, 1000, ct).ConfigureAwait(false);
                Check.True(await driver.DeletePartAsync(staged.Location, ct).ConfigureAwait(false), "deleted");
                Check.False(await driver.DeletePartAsync(staged.Location, ct).ConfigureAwait(false), "second delete");
                await Check.ThrowsAsync<FileNotFoundException>(() => driver.OpenPartAsync(staged.Location, ct), "open after delete").ConfigureAwait(false);
                Check.Equal(0L, store.Accountant.UsedBytes, "bytes released");
            }));

            cases.Add(Case("T-MSD-28", "Parts count against the limit, and re-staging replaces", async ct =>
            {
                MemoryStore store = TestTarget.NewStore();
                MemoryExtentStorageDriver driver = await TestTarget.NewMemoryStorageAsync(store, ct).ConfigureAwait(false);
                await WritePart(driver, "mpu_c", 1, 200000, ct).ConfigureAwait(false);
                Check.Equal(MemoryAccountant.StringValueBytes(200000), store.Accountant.UsedBytes, "part accounted");
                Check.Equal(MemoryAccountant.StringValueBytes(200000), store.Accountant.StagedBytes, "as staged bytes");
                await WritePart(driver, "mpu_c", 1, 1000, ct).ConfigureAwait(false);
                Check.Equal(MemoryAccountant.StringValueBytes(1000), store.Accountant.UsedBytes, "re-staged part replaces the first");
            }));

            cases.Add(Case("T-MSD-29", "A part that does not fit under the limit is refused", async ct =>
            {
                MemoryStore store = TestTarget.NewStore(16L * 1024 * 1024);
                MemoryExtentStorageDriver driver = await TestTarget.NewMemoryStorageAsync(store, ct).ConfigureAwait(false);
                await WritePart(driver, "mpu_l", 1, 10 * 1024 * 1024, ct).ConfigureAwait(false);
                long before = store.Accountant.UsedBytes;
                await Check.ThrowsAsync<InsufficientStorageException>(() => WritePart(driver, "mpu_l", 2, 10 * 1024 * 1024, ct), "over the limit").ConfigureAwait(false);
                Check.Equal(before, store.Accountant.UsedBytes, "the refused part left nothing");
                Check.True(store.Accountant.UsedBytes <= store.MaxMemoryBytes, "never over the limit");
            }));

            cases.Add(Case("T-MSD-30", "All parts of an upload are deleted together", async ct =>
            {
                MemoryStore store = TestTarget.NewStore();
                MemoryExtentStorageDriver driver = await TestTarget.NewMemoryStorageAsync(store, ct).ConfigureAwait(false);
                for (int i = 1; i <= 4; i++) await WritePart(driver, "mpu_b", i, 70000, ct).ConfigureAwait(false);
                MultipartStageResult other = await WritePart(driver, "mpu_keep", 1, 10, ct).ConfigureAwait(false);
                await driver.DeletePartsAsync("mpu_b", ct).ConfigureAwait(false);
                Check.Equal(MemoryAccountant.StringValueBytes(10), store.Accountant.UsedBytes, "only the other upload remains");
                Check.True(await driver.ExistsAsync(other.Location, ct).ConfigureAwait(false), "other upload kept");
            }));

            cases.Add(Case("T-MSD-31", "Orphaned parts older than the threshold are cleaned", async ct =>
            {
                ManualMemoryClock clock = new ManualMemoryClock();
                MemoryStore store = TestTarget.NewStore(clock: clock);
                MemoryExtentStorageDriver driver = await TestTarget.NewMemoryStorageAsync(store, ct).ConfigureAwait(false);
                await WritePart(driver, "mpu_known", 1, 100, ct).ConfigureAwait(false);
                await WritePart(driver, "mpu_orphan", 1, 100, ct).ConfigureAwait(false);
                await WritePart(driver, "mpu_orphan", 2, 100, ct).ConfigureAwait(false);
                clock.Advance(TimeSpan.FromHours(2));
                await WritePart(driver, "mpu_young", 1, 100, ct).ConfigureAwait(false);
                int removed = await driver.CleanupOrphanedPartsAsync(TimeSpan.FromHours(1), new List<string> { "mpu_known" }, ct).ConfigureAwait(false);
                Check.Equal(1, removed, "one orphaned upload");
                Check.Equal(2 * MemoryAccountant.StringValueBytes(100), store.Accountant.UsedBytes, "known and young parts kept");
            }));

            cases.Add(Case("T-MSD-32", "Temp cleanup returns zero", async ct =>
            {
                MemoryExtentStorageDriver driver = await NewDriverAsync(ct).ConfigureAwait(false);
                Check.Equal(0, await driver.CleanupTempFilesAsync(TimeSpan.Zero, ct).ConfigureAwait(false), "nothing to clean");
            }));

            cases.Add(Case("T-MSD-33", "64 parallel writers", async ct =>
            {
                MemoryStore store = TestTarget.NewStore();
                MemoryExtentStorageDriver driver = await TestTarget.NewMemoryStorageAsync(store, ct).ConfigureAwait(false);
                string[] locations = new string[64];
                List<Task> writers = new List<Task>();
                for (int w = 0; w < 64; w++)
                {
                    int index = w;
                    writers.Add(Task.Run(async () =>
                    {
                        ExtentWriteResult r = await Write(driver, StorageTestHelper.NewHeader("ctr_p", "p", "k" + index), Pattern(100000 + index), ct).ConfigureAwait(false);
                        locations[index] = r.Location;
                    }, ct));
                }
                await Task.WhenAll(writers).ConfigureAwait(false);

                long expected = 0;
                for (int w = 0; w < 64; w++)
                {
                    expected += MemoryAccountant.StringValueBytes(100000 + w);
                    byte[] back = await StorageTestHelper.ReadAllAsync(driver, locations[w], false, ct).ConfigureAwait(false);
                    Check.True(Same(Pattern(100000 + w), back), "writer " + w + " content");
                }
                Check.Equal(expected, store.Accountant.UsedBytes, "accounted bytes are exact");
            }));

            cases.Add(Case("T-MSD-34", "64 parallel readers", async ct =>
            {
                MemoryExtentStorageDriver driver = await NewDriverAsync(ct).ConfigureAwait(false);
                byte[] data = Pattern(1024 * 1024);
                ExtentWriteResult result = await Write(driver, "k", data, ct).ConfigureAwait(false);
                List<Task> readers = new List<Task>();
                for (int r = 0; r < 64; r++)
                {
                    readers.Add(Task.Run(async () =>
                    {
                        byte[] back = await StorageTestHelper.ReadAllAsync(driver, result.Location, true, ct).ConfigureAwait(false);
                        if (!Same(data, back)) throw new Exception("content mismatch");
                    }, ct));
                }
                await Task.WhenAll(readers).ConfigureAwait(false);
            }));

            cases.Add(Case("T-MSD-35", "Reads racing deletes are never partial", async ct =>
            {
                MemoryStore store = TestTarget.NewStore();
                MemoryExtentStorageDriver driver = await TestTarget.NewMemoryStorageAsync(store, ct).ConfigureAwait(false);
                byte[] data = Pattern(200000);
                List<string> locations = new List<string>();
                for (int i = 0; i < 100; i++) locations.Add((await Write(driver, "k" + i, data, ct).ConfigureAwait(false)).Location);

                int full = 0;
                int missing = 0;
                List<Task> tasks = new List<Task>();
                foreach (string location in locations)
                {
                    string loc = location;
                    tasks.Add(Task.Run(async () =>
                    {
                        try
                        {
                            byte[] back = await StorageTestHelper.ReadAllAsync(driver, loc, false, ct).ConfigureAwait(false);
                            if (!Same(data, back)) throw new Exception("partial read of " + loc);
                            Interlocked.Increment(ref full);
                        }
                        catch (FileNotFoundException)
                        {
                            Interlocked.Increment(ref missing);
                        }
                    }, ct));
                    tasks.Add(Task.Run(async () => await driver.DeleteAsync(loc, ct).ConfigureAwait(false), ct));
                }
                await Task.WhenAll(tasks).ConfigureAwait(false);
                Check.Equal(100, full + missing, "every read either complete or not found");
                Check.Equal(0L, store.Accountant.UsedBytes, "all bytes released");
            }));

            // T-MSD-36 to 40: the payload stream.
            cases.Add(Case("T-MSD-36", "Payload stream seek semantics", ct =>
            {
                MemoryPayload payload = MemoryPayload.FromBytes(Pattern(3 * Seg));
                using (MemoryPayloadStream stream = new MemoryPayloadStream(payload, 100, 2 * Seg))
                {
                    Check.True(stream.CanSeek, "seekable");
                    Check.Equal(2L * Seg, stream.Length, "window length");
                    Check.Equal(10L, stream.Seek(10, SeekOrigin.Begin), "begin");
                    Check.Equal(15L, stream.Seek(5, SeekOrigin.Current), "current");
                    Check.Equal(2L * Seg - 1, stream.Seek(-1, SeekOrigin.End), "end");
                    Check.Equal((int)Pattern(3 * Seg)[100 + 2 * Seg - 1], stream.ReadByte(), "last byte of the window");
                    Check.Equal(-1, stream.ReadByte(), "end of window");
                    stream.Position = 5 * Seg;
                    Check.Equal(0, stream.Read(new byte[10], 0, 10), "past the end reads nothing");
                    Check.Throws<IOException>(() => stream.Seek(-1, SeekOrigin.Begin), "before the start");
                    stream.Position = Seg - 100 - 2;
                    byte[] two = new byte[4];
                    Check.Equal(4, stream.Read(two, 0, 4), "read across a segment boundary");
                    Check.Equal(Pattern(3 * Seg)[Seg - 2], two[0], "boundary byte");
                }
                return Task.CompletedTask;
            }));

            cases.Add(Case("T-MSD-37", "Payload stream rejects writes", ct =>
            {
                using (MemoryPayloadStream stream = new MemoryPayloadStream(MemoryPayload.FromBytes(Pattern(10))))
                {
                    Check.False(stream.CanWrite, "not writable");
                    Check.Throws<NotSupportedException>(() => stream.Write(new byte[1], 0, 1), "write array");
                    Check.Throws<NotSupportedException>(() => stream.Write(new byte[1].AsSpan()), "write span");
                    Check.Throws<NotSupportedException>(() => stream.SetLength(1), "set length");
                }
                return Task.CompletedTask;
            }));

            cases.Add(Case("T-MSD-38", "Span, array, and async reads agree", async ct =>
            {
                byte[] data = Pattern(300000);
                MemoryPayload payload = MemoryPayload.FromBytes(data);
                Random random = new Random(7);
                byte[] viaSpan = new byte[data.Length];
                byte[] viaArray = new byte[data.Length];
                byte[] viaAsync = new byte[data.Length];
                using (MemoryPayloadStream a = new MemoryPayloadStream(payload))
                using (MemoryPayloadStream b = new MemoryPayloadStream(payload))
                using (MemoryPayloadStream c = new MemoryPayloadStream(payload))
                {
                    int pos = 0;
                    while (pos < data.Length)
                    {
                        int n = random.Next(1, 90000);
                        int ra = a.Read(viaSpan.AsSpan(pos, Math.Min(n, data.Length - pos)));
                        int rb = b.Read(viaArray, pos, Math.Min(n, data.Length - pos));
                        int rc = await c.ReadAsync(viaAsync.AsMemory(pos, Math.Min(n, data.Length - pos)), ct).ConfigureAwait(false);
                        Check.True(ra == rb && rb == rc && ra > 0, "same counts");
                        pos += ra;
                    }
                }
                Check.True(Same(data, viaSpan) && Same(data, viaArray) && Same(data, viaAsync), "same bytes");
            }));

            cases.Add(Case("T-MSD-39", "CopyToAsync copies the rest of the window", async ct =>
            {
                byte[] data = Pattern(200000);
                using (MemoryPayloadStream stream = new MemoryPayloadStream(MemoryPayload.FromBytes(data), 1000, 150000))
                using (MemoryStream sink = new MemoryStream())
                {
                    stream.Position = 500;
                    await stream.CopyToAsync(sink, ct).ConfigureAwait(false);
                    byte[] expected = new byte[149500];
                    Array.Copy(data, 1500, expected, 0, expected.Length);
                    Check.True(Same(expected, sink.ToArray()), "remainder copied");
                    Check.Equal(150000L, stream.Position, "at the end");
                }
            }));

            cases.Add(Case("T-MSD-40", "Disposing twice is harmless and reads after dispose fail", ct =>
            {
                MemoryPayloadStream stream = new MemoryPayloadStream(MemoryPayload.FromBytes(Pattern(10)));
                stream.Dispose();
                stream.Dispose();
                Check.False(stream.CanRead, "not readable after dispose");
                Check.Throws<ObjectDisposedException>(() => { int n = stream.Read(new byte[1], 0, 1); }, "read after dispose");
                return Task.CompletedTask;
            }));

            cases.Add(Case("T-MSD-41", "An adopted array of any length reads, streams, and accounts like segments", async ct =>
            {
                foreach (int size in new int[] { 1, Seg, Seg + 1, 1048576, 1048577 })
                {
                    byte[] data = Pattern(size);
                    MemoryPayload adopted = MemoryPayload.Adopt(data);
                    MemoryPayload segmented = MemoryPayload.FromBytes(data);
                    Check.Equal(1, adopted.SegmentCount, size + ": one segment");
                    Check.Equal((long)size, adopted.Length, size + ": length");
                    Check.True(System.Runtime.InteropServices.MemoryMarshal.TryGetArray(adopted.GetSegment(0), out ArraySegment<byte> whole) && ReferenceEquals(whole.Array, data), size + ": no copy");
                    Check.True(Same(data, adopted.ToArray()), size + ": ToArray");
                    byte[] middle = new byte[Math.Min(size, 70000)];
                    long from = size - middle.Length;
                    Check.Equal(middle.Length, adopted.Read(from, middle), size + ": read count");
                    byte[] expected = new byte[middle.Length];
                    Array.Copy(data, from, expected, 0, expected.Length);
                    Check.True(Same(expected, middle), size + ": read across where a segment boundary would be");
                    using (MemoryPayloadStream stream = new MemoryPayloadStream(adopted, size / 3, size - size / 3))
                    using (MemoryStream sink = new MemoryStream())
                    {
                        await stream.CopyToAsync(sink, ct).ConfigureAwait(false);
                        byte[] window = new byte[size - size / 3];
                        Array.Copy(data, size / 3, window, 0, window.Length);
                        Check.True(Same(window, sink.ToArray()), size + ": stream window");
                    }
                    Check.Equal(new MemoryStringValue(segmented).ValueBytes, new MemoryStringValue(adopted).ValueBytes, size + ": same accounted bytes");
                    Check.Equal(MemoryAccountant.StringValueBytes(size), new MemoryStringValue(adopted).ValueBytes, size + ": the documented formula");
                }
                Check.True(ReferenceEquals(MemoryPayload.Empty, MemoryPayload.Adopt(Array.Empty<byte>())), "empty");
            }));

            return new TestSuiteDescriptor(Suite, "Memory storage driver (T-MSD)", cases);
        }

        #region Helpers

        private static TestCaseDescriptor Case(string id, string name, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, body);
        }

        private static TestCaseDescriptor RangeCase(string id, string name, long offset, long count)
        {
            return Case(id, name, async ct =>
            {
                MemoryExtentStorageDriver driver = await NewDriverAsync(ct).ConfigureAwait(false);
                byte[] data = Pattern(3 * Seg + 100);
                ExtentWriteResult result = await Write(driver, "k", data, ct).ConfigureAwait(false);
                byte[] back = await ReadRange(driver, result.Location, offset, count, ct).ConfigureAwait(false);
                byte[] expected = new byte[count];
                Array.Copy(data, offset, expected, 0, count);
                Check.True(Same(expected, back), "range content");
            });
        }

        private static async Task RoundTripAsync(long size, CancellationToken ct)
        {
            MemoryStore store = TestTarget.NewStore(512L * 1024 * 1024);
            MemoryExtentStorageDriver driver = await TestTarget.NewMemoryStorageAsync(store, ct).ConfigureAwait(false);
            ScriptedReadStream body = new ScriptedReadStream(size);
            ExtentWriteResult result = await driver.WriteAsync(StorageTestHelper.NewHeader("ctr_r", "r", "k"), body, ct).ConfigureAwait(false);
            Check.Equal(size, result.SizeBytes, "size");
            Check.Equal(MemoryAccountant.StringValueBytes(size), store.Accountant.UsedBytes, "accounted bytes");

            using (IncrementalHash expected = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            using (IncrementalHash actual = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                byte[] buffer = new byte[81920];
                ScriptedReadStream again = new ScriptedReadStream(size);
                int n;
                while ((n = again.Read(buffer, 0, buffer.Length)) > 0) expected.AppendData(buffer, 0, n);

                long total = 0;
                using (ExtentPayloadStream stream = await driver.OpenReadAsync(result.Location, false, ct).ConfigureAwait(false))
                {
                    while ((n = await stream.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false)) > 0)
                    {
                        actual.AppendData(buffer, 0, n);
                        total += n;
                    }
                }

                Check.Equal(size, total, "bytes read");
                string e = Convert.ToHexString(expected.GetHashAndReset()).ToLowerInvariant();
                Check.Equal(e, Convert.ToHexString(actual.GetHashAndReset()).ToLowerInvariant(), "content hash");
                Check.Equal(e, result.Sha256, "reported hash");
            }
        }

        private static async Task<MemoryExtentStorageDriver> NewDriverAsync(CancellationToken ct)
        {
            return await TestTarget.NewMemoryStorageAsync(TestTarget.NewStore(), ct).ConfigureAwait(false);
        }

        private static Task<ExtentWriteResult> Write(IExtentStorageDriver driver, string key, byte[] data, CancellationToken ct)
        {
            return Write(driver, StorageTestHelper.NewHeader("ctr_t", "t", key), data, ct);
        }

        private static async Task<ExtentWriteResult> Write(IExtentStorageDriver driver, ExtentHeader header, byte[] data, CancellationToken ct)
        {
            using (MemoryStream ms = new MemoryStream(data))
            {
                return await driver.WriteAsync(header, ms, ct).ConfigureAwait(false);
            }
        }

        private static async Task<MultipartStageResult> WritePart(IExtentStorageDriver driver, string uploadId, int partNumber, int size, CancellationToken ct)
        {
            using (MemoryStream ms = new MemoryStream(Pattern(size)))
            {
                return await driver.WritePartAsync(uploadId, partNumber, ms, ct).ConfigureAwait(false);
            }
        }

        private static async Task<byte[]> ReadRange(IExtentStorageDriver driver, string location, long offset, long count, CancellationToken ct)
        {
            using (ExtentPayloadStream stream = await driver.OpenReadRangeAsync(location, offset, count, ct).ConfigureAwait(false))
            using (MemoryStream sink = new MemoryStream())
            {
                await stream.CopyToAsync(sink, ct).ConfigureAwait(false);
                return sink.ToArray();
            }
        }

        private static byte[] Pattern(int length)
        {
            byte[] data = new byte[length];
            for (int i = 0; i < length; i++) data[i] = ScriptedReadStream.ByteAt(i);
            return data;
        }

        private static bool Same(byte[] a, byte[] b)
        {
            return a.AsSpan().SequenceEqual(b);
        }

        private static int Count(IEnumerable<string> items)
        {
            int n = 0;
            foreach (string item in items) n++;
            return n;
        }

        #endregion
    }
}
