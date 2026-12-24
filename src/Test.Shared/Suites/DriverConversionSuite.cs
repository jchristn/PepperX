namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;
    using PepperX.Core.Storage.Conversion;
    using PepperX.Core.Storage.Distributed;
    using PepperX.Server;
    using SyslogLogging;
    using Test.Shared.Legacy;
    using Touchstone.Core;

    /// <summary>
    /// The conversion of files of the old Disk driver (archive/STORAGE_BACKEND_PLAN.md, ST14).
    /// </summary>
    public static class DriverConversionSuite
    {
        private const string _Suite = "DriverConversion";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(_Suite, "Conversion from the old Disk driver (ST14)", new List<TestCaseDescriptor>
            {
                Case("Command", "A version 0.1.4 deployment is refused, converted by the command, served, and its old files deleted when asked", CommandAsync),
                Case("Everything", "Every kind of value, version, part, backup, and manifest converts, when the tool is stopped again and again", EverythingAsync),
                Case("Damaged", "Damaged and missing files are listed and keep the controller from starting, until they are given up", DamagedAsync),
                Case("Refusals", "The command refuses a running controller, wrong options, and no terminal, and changes nothing", RefusalsAsync)
            });
        }

        private static TestCaseDescriptor Case(string id, string name, Func<CancellationToken, Task> run)
        {
            return new TestCaseDescriptor(_Suite, id, name, run, skipReason: PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable");
        }

        private static PepperXSettings SettingsOf(string database, string root)
        {
            PepperXSettings settings = new PepperXSettings();
            settings.Database = TestEnvironment.SettingsFor(database);
            settings.Storage.Driver = StorageDriverTypeEnum.Disk;
            TestStorage.HostInProcess(settings, root);
            settings.Storage.Disk.RootDirectory = OldRoot(root);
            settings.Logging.FileLogging = false;
            settings.Logging.ConsoleLogging = false;
            return settings;
        }

        private static string OldRoot(string root)
        {
            return Path.Combine(root, "extents");
        }

        private static async Task<string> RunAsync(string database, string root, int exitCode, string? answer, CancellationToken ct, params string[] args)
        {
            TestStorage.Close(root);
            using (StringWriter output = new StringWriter())
            using (LoggingModule logging = new LoggingModule())
            {
                logging.Settings.EnableConsole = false;
                StorageConversionCommand command = new StorageConversionCommand(SettingsOf(database, root), logging, output, answer == null ? null : new StringReader(answer + "\n"));
                int code = await command.RunAsync(args, ct).ConfigureAwait(false);
                Check.Equal(exitCode, code, "exit code of " + String.Join(" ", args) + ": " + output);
                return output.ToString();
            }
        }

        private static async Task<string> TextAsync(ServiceStack stack, string container, string key, CancellationToken ct, string? versionId = null)
        {
            await using (ObjectReadHandle? handle = versionId == null
                ? await stack.Reads.ReadAsync(container, key, null, null, ct).ConfigureAwait(false)
                : await stack.Reads.ReadVersionAsync(container, key, versionId, null, null, ct).ConfigureAwait(false))
            {
                if (handle == null) return "(nothing)";
                using (StreamReader reader = new StreamReader(handle.Payload)) return await reader.ReadToEndAsync(ct).ConfigureAwait(false);
            }
        }

        private static async Task CommandAsync(CancellationToken ct)
        {
            string database = await V014Fixture.CreateDatabaseAsync(ct).ConfigureAwait(false);
            string root = StorageTestHelper.NewRoot();
            try
            {
                string extracted = V014Fixture.ExtractStorage();
                Directory.CreateDirectory(root);
                Directory.Move(extracted, OldRoot(root));

                await using (IMetadataDatabaseDriver db = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(database), null, ct).ConfigureAwait(false))
                {
                    try
                    {
                        await ExtentStorageDriverFactory.CreateDistributedAsync(SettingsOf(database, root).Storage, db, "refused", null, ct).ConfigureAwait(false);
                        throw new InvalidDataException("started on old extents");
                    }
                    catch (InvalidOperationException ex)
                    {
                        Check.True(ex.Message.Contains("convert-storage", StringComparison.Ordinal), ex.Message);
                    }
                }

                string verified = await RunAsync(database, root, 0, null, ct, "--verify-only").ConfigureAwait(false);
                Check.True(verified.Contains(" 0 damaged", StringComparison.Ordinal), verified);
                Check.True((await RunAsync(database, root, 1, "delete", ct, "--delete-old-files").ConfigureAwait(false)).Contains("still in the old format", StringComparison.Ordinal), "nothing is deleted before the end");
                string converted = await RunAsync(database, root, 0, "yes", ct).ConfigureAwait(false);
                Check.True(converted.Contains("Done.", StringComparison.Ordinal) && converted.Contains("Set Storage.Driver to Distributed", StringComparison.Ordinal), converted);
                Check.True((await RunAsync(database, root, 0, "yes", ct).ConfigureAwait(false)).Contains("nothing to convert", StringComparison.Ordinal), "a second run");

                Check.True((await RunAsync(database, root, 1, "no", ct, "--delete-old-files").ConfigureAwait(false)).Contains("The old files were kept", StringComparison.Ordinal), "kept");
                Check.True(new LegacyDiskReader(OldRoot(root)).ListExtents().Any(), "old files");
                await RunAsync(database, root, 0, "delete", ct, "--delete-old-files").ConfigureAwait(false);
                Check.False(new LegacyDiskReader(OldRoot(root)).ListExtents().Any(), "old files after they were deleted");

                await using (IMetadataDatabaseDriver db = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(database), null, ct).ConfigureAwait(false))
                using (ServiceStack stack = await ServiceStack.CreateAsync(db, root, DeleteCoordinationModeEnum.Cluster, null, ct).ConfigureAwait(false))
                {
                    Check.Equal("first quarter report (revised)", await TextAsync(stack, V014Fixture.DocsContainerName, "reports/2026/q1.txt", ct).ConfigureAwait(false), "an old object");
                    Check.Equal((long)V014Fixture.ActiveExtentCount, await db.Extents.CountActiveAsync(null, ct).ConfigureAwait(false), "objects");
                }
            }
            finally
            {
                StorageTestHelper.Cleanup(root);
                await PostgresTestFixture.DropDatabaseAsync(database, CancellationToken.None).ConfigureAwait(false);
            }
        }

        private static async Task EverythingAsync(CancellationToken ct)
        {
            string database = await PostgresTestFixture.CreateDatabaseAsync(ct).ConfigureAwait(false);
            string root = StorageTestHelper.NewRoot();
            try
            {
                await using (IMetadataDatabaseDriver db = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(database), null, ct).ConfigureAwait(false))
                {
                    Dictionary<string, string> texts = new Dictionary<string, string>(StringComparer.Ordinal);
                    string plain;
                    string versioned;
                    string versionedId;
                    string backupId;
                    string uploadId;
                    Extent hash;
                    byte[] hashValue;
                    DateTime expires = DateTime.UtcNow.AddHours(5);
                    List<string> versions = new List<string>();
                    DiskExtentStorageDriver disk = await StorageTestHelper.NewDriverAsync(OldRoot(root), ct).ConfigureAwait(false);
                    using (ServiceStack old = await ServiceStack.CreateAsync(db, root, DeleteCoordinationModeEnum.Cluster, null, ct, null, disk).ConfigureAwait(false))
                    using (StructuredSnapshotWriter snapshots = DurableTestHelper.Writer(old, 0))
                    {
                        plain = (await DurableTestHelper.NewContainerAsync(old, ct).ConfigureAwait(false)).Name;
                        ContainerResponse second = await DurableTestHelper.NewContainerAsync(old, ct).ConfigureAwait(false);
                        versioned = second.Name;
                        versionedId = second.Id;
                        await old.Containers.SetVersioningAsync(versioned, ContainerVersioningStateEnum.Enabled, ct).ConfigureAwait(false);
                        for (int i = 0; i < 700; i++) texts["k" + i] = new string((char)('a' + i % 26), i);
                        await Parallel.ForEachAsync(texts, new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = ct }, async (text, token) => await WriteAsync(old, plain, text.Key, text.Value, token).ConfigureAwait(false)).ConfigureAwait(false);
                        texts["large"] = new string('L', 3000000);
                        await WriteAsync(old, plain, "large", texts["large"], ct).ConfigureAwait(false);
                        await old.Expiry.SetExpiryAsync(plain, "k5", expires, ExpiryConditionEnum.Always, ct).ConfigureAwait(false);
                        await old.Writes.WriteAsync(plain, "rich", new MemoryStream(Encoding.UTF8.GetBytes("rich")), "text/x-rich", new List<string> { "red" }, new Dictionary<string, string> { { "owner", "ops" } }, new Dictionary<string, object> { { "Revision", 7 } }, false, ct).ConfigureAwait(false);
                        for (int i = 0; i < 3; i++) versions.Add((await WriteAsync(old, versioned, "v", "version " + i, ct).ConfigureAwait(false)).VersionId);
                        hash = await DurableTestHelper.SeedAsync(db, second.Id, "hash", DurableTestHelper.Hash("a", "1"), ct).ConfigureAwait(false);
                        await snapshots.WriteSnapshotAsync(hash.Id, ct).ConfigureAwait(false);
                        await DurableTestHelper.SeedAsync(db, second.Id, "unsaved", DurableTestHelper.List("x"), ct).ConfigureAwait(false);
                        hashValue = (await DurableTestHelper.EncodedAsync(db, hash.Id, ct).ConfigureAwait(false))!;
                        BackupService backups = new BackupService(db, disk, old.Settings, old.Containers, old.Deletes, old.Cache, snapshots, old.Events, old.NodeId);
                        backupId = (await backups.CreateAsync(new BackupCreateRequest { Container = plain }, ct).ConfigureAwait(false)).Id;
                        // Two rows share a file, and one is kept for the backup only.
                        await old.Deletes.DeleteAsync(plain, "k600", ct).ConfigureAwait(false);
                        await WriteAsync(old, plain, "k601", "changed after the backup", ct).ConfigureAwait(false);
                        texts["k601"] = "changed after the backup";
                        // Data of that time names the driver of that time.
                        await DurableTestHelper.ExecAsync(db, "UPDATE extents SET storage_driver = 'Disk';", ct).ConfigureAwait(false);
                        // A node of that time stored parts as files of their own, never as data extents (FP2.6).
                        old.Writes.MultiPieceGate = _ => throw new PepperX.Core.Exceptions.PepperXException(ApiErrorEnum.Conflict, 409, "the old driver stores parts as files");
                        uploadId = (await old.Multipart.InitiateAsync(plain, "assembled", null, null, ct).ConfigureAwait(false)).Id;
                        for (int i = 1; i <= 2; i++) await old.Multipart.UploadPartAsync(plain, uploadId, i, new MemoryStream(Encoding.UTF8.GetBytes(new string((char)('0' + i), 5242880))), ct).ConfigureAwait(false);
                    }
                    texts.Remove("k600");

                    LegacyTotals before = await db.StorageConversion!.CountAsync(ct).ConfigureAwait(false);
                    Check.True(before.Extents > 700, "extents to convert");
                    int stops = 0;
                    await using (DistributedExtentStorageDriver storage = await TestStorage.StartDriverAsync(db, root, "convert", null, ct).ConfigureAwait(false))
                    {
                        ObjectDeleteService deletes = new ObjectDeleteService(db, storage, new PepperXSettings(), new LocalLockRegistry(), new PepperX.Core.Caching.ContainerCacheManager());
                        while (true)
                        {
                            // A process that is killed leaves the same behind as a token that is cancelled at that moment.
                            using (CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(ct))
                            {
                                StorageConverter converter = new StorageConverter(db, new LegacyDiskReader(OldRoot(root)), storage, deletes);
                                if (stops < 6) stop.CancelAfter(60 + 30 * stops);
                                try
                                {
                                    ConversionReport report = await converter.ConvertAsync(false, stop.Token).ConfigureAwait(false);
                                    Check.Equal(0, report.Damaged.Count + report.Problems.Count + report.Unreferenced.Count, "damaged");
                                    break;
                                }
                                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                                {
                                    stops++;
                                }
                            }
                        }
                    }
                    Check.True(stops > 1, "it was stopped");
                    Check.Equal(0L, (await db.StorageConversion.CountAsync(ct).ConfigureAwait(false)).Extents, "extents left");
                    new LegacyDiskReader(OldRoot(root)).DeleteAll(ct);

                    using (ServiceStack stack = await ServiceStack.CreateAsync(db, root, DeleteCoordinationModeEnum.Cluster, null, ct).ConfigureAwait(false))
                    {
                        Check.Equal((long)texts.Count + 1, (await db.Containers.ReadByNameAsync(plain, ct).ConfigureAwait(false))!.ObjectCount, "objects");
                        foreach (KeyValuePair<string, string> text in texts) Check.Equal(text.Value, await TextAsync(stack, plain, text.Key, ct).ConfigureAwait(false), text.Key);
                        ObjectMetadata now = (await stack.Reads.ReadMetadataAsync(plain, "rich", ct).ConfigureAwait(false))!;
                        Check.Equal("text/x-rich red ops", now.ContentType + " " + String.Join(",", now.Labels) + " " + now.Tags["owner"], "what belongs to an object");
                        Check.Equal("{\"Revision\":7}", now.Object?.ToString(), "metadata object");
                        Check.True(ExpiryTestHelper.Near(expires, (await stack.Reads.ReadMetadataAsync(plain, "k5", ct).ConfigureAwait(false))!.ExpiresUtc, 0.01), "an expiry that was changed");
                        Extent expiring = (await db.Extents.ReadActiveAsync((await db.Containers.ReadByNameAsync(plain, ct).ConfigureAwait(false))!.Id, "k5", ct).ConfigureAwait(false))!;
                        ExtentExpiryRecord? record = await stack.Storage.ReadExpiryRecordAsync(expiring.StorageLocation, ct).ConfigureAwait(false);
                        Check.NotNull(record, "its record in storage");
                        Check.True(ExpiryTestHelper.Near(expires, record!.ExpiresUtc, 0.01), "the expiry in its record");
                        for (int i = 0; i < versions.Count; i++) Check.Equal("version " + i, await TextAsync(stack, versioned, "v", ct, versions[i]).ConfigureAwait(false), "version " + i);
                        Check.True(DurableTestHelper.Same(hashValue, (await DurableTestHelper.EncodedAsync(db, hash.Id, ct).ConfigureAwait(false))!), "hash");
                        Check.Equal(versioned, (await stack.Storage.ReadContainerManifestAsync(versionedId, ct).ConfigureAwait(false))!.Name, "manifest");

                        BackupService backups = new BackupService(db, stack.Storage, stack.Settings, stack.Containers, stack.Deletes, stack.Cache, null, stack.Events, stack.NodeId);
                        BackupRestoreResult restored = await backups.RestoreAsync(backupId, null, ct).ConfigureAwait(false);
                        Check.Equal(0L, restored.Failed, "failed: " + String.Join("; ", restored.Warnings));
                        Check.Equal(new string((char)('a' + 600 % 26), 600), await TextAsync(stack, plain, "k600", ct).ConfigureAwait(false), "an object that only the backup had");
                        Check.Equal(new string((char)('a' + 601 % 26), 601), await TextAsync(stack, plain, "k601", ct).ConfigureAwait(false), "an object as of the backup");

                        CompleteMultipartUploadRequest complete = new CompleteMultipartUploadRequest();
                        for (int i = 1; i <= 2; i++) complete.Parts.Add(new CompletedPart { PartNumber = i, ETag = (await stack.Multipart.GetPartAsync(plain, uploadId, i, ct).ConfigureAwait(false))!.Md5 });
                        await stack.Multipart.CompleteAsync(plain, uploadId, complete, ct).ConfigureAwait(false);
                        string assembled = await TextAsync(stack, plain, "assembled", ct).ConfigureAwait(false);
                        Check.True(assembled.Length == 10485760 && assembled[5242879] == '1' && assembled[5242880] == '2', "an upload that was half done");
                    }

                    // What is in storage now is enough to make the database anew.
                    await DurableTestHelper.WithFreshDriverAsync(async fresh =>
                    {
                        await using (DistributedExtentStorageDriver storage = await TestStorage.StartDriverAsync(fresh, root, "rebuild", null, ct).ConfigureAwait(false))
                        {
                            RehydrationReport report = await new RehydrationService(fresh, storage).RehydrateAsync(RehydrationModeEnum.Rebuild, ct).ConfigureAwait(false);
                            Check.Equal((await db.Containers.ReadByNameAsync(plain, ct).ConfigureAwait(false))!.ObjectCount, (await fresh.Containers.ReadByNameAsync(plain, ct).ConfigureAwait(false))!.ObjectCount, "objects after a rebuild: " + String.Join("; ", report.Drift.Take(3)));
                        }
                    }, ct).ConfigureAwait(false);
                }
            }
            finally
            {
                StorageTestHelper.Cleanup(root);
                await PostgresTestFixture.DropDatabaseAsync(database, CancellationToken.None).ConfigureAwait(false);
            }
        }

        private static Task<ObjectWriteResponse> WriteAsync(ServiceStack stack, string container, string key, string text, CancellationToken ct)
        {
            return stack.Writes.WriteAsync(container, key, new MemoryStream(Encoding.UTF8.GetBytes(text)), "text/plain", null, null, null, false, ct);
        }

        private static async Task DamagedAsync(CancellationToken ct)
        {
            string database = await PostgresTestFixture.CreateDatabaseAsync(ct).ConfigureAwait(false);
            string root = StorageTestHelper.NewRoot();
            try
            {
                string name;
                string versioned;
                string[] versions = new string[2];
                await using (IMetadataDatabaseDriver db = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(database), null, ct).ConfigureAwait(false))
                {
                    DiskExtentStorageDriver disk = await StorageTestHelper.NewDriverAsync(OldRoot(root), ct).ConfigureAwait(false);
                    using (ServiceStack old = await ServiceStack.CreateAsync(db, root, DeleteCoordinationModeEnum.Cluster, null, ct, null, disk).ConfigureAwait(false))
                    using (StructuredSnapshotWriter snapshots = DurableTestHelper.Writer(old, 0))
                    {
                        ContainerResponse container = await DurableTestHelper.NewContainerAsync(old, ct).ConfigureAwait(false);
                        ContainerResponse second = await DurableTestHelper.NewContainerAsync(old, ct).ConfigureAwait(false);
                        name = container.Name;
                        versioned = second.Name;
                        await old.Containers.SetVersioningAsync(versioned, ContainerVersioningStateEnum.Enabled, ct).ConfigureAwait(false);
                        foreach (string key in new string[] { "good", "missing", "flipped", "=formula" }) await WriteAsync(old, name, key, "value of " + key, ct).ConfigureAwait(false);
                        for (int i = 0; i < 2; i++) versions[i] = (await WriteAsync(old, versioned, "v", "version " + i, ct).ConfigureAwait(false)).VersionId;
                        Extent hash = await DurableTestHelper.SeedAsync(db, container.Id, "hash", DurableTestHelper.Hash("a", "1"), ct).ConfigureAwait(false);
                        await snapshots.WriteSnapshotAsync(hash.Id, ct).ConfigureAwait(false);
                        foreach (string key in new string[] { "missing", "hash", "=formula" }) File.Delete(await PathAsync(db, container.Id, key, root, ct).ConfigureAwait(false));
                        File.Delete(await PathAsync(db, second.Id, "v", root, ct).ConfigureAwait(false));
                        string flipped = await PathAsync(db, container.Id, "flipped", root, ct).ConfigureAwait(false);
                        byte[] bytes = await File.ReadAllBytesAsync(flipped, ct).ConfigureAwait(false);
                        int at = bytes.AsSpan().LastIndexOf("value of flipped"u8);
                        bytes[at] ^= 0xFF;
                        await File.WriteAllBytesAsync(flipped, bytes, ct).ConfigureAwait(false);
                        // Data of that time names the driver of that time.
                        await DurableTestHelper.ExecAsync(db, "UPDATE extents SET storage_driver = 'Disk';", ct).ConfigureAwait(false);
                        // A file of an object that the database does not know.
                        File.Copy(await PathAsync(db, container.Id, "good", root, ct).ConfigureAwait(false), Path.Combine(OldRoot(root), container.Id, "ext_unknown.pxe"));
                    }
                }

                // The snapshot of the hash is no loss: its value is in the database.
                string output = await RunAsync(database, root, 2, "yes", ct).ConfigureAwait(false);
                Check.True(output.Contains("4 could not be", StringComparison.Ordinal) && output.Contains("1 old files are not in the database", StringComparison.Ordinal), output);
                string csv = await File.ReadAllTextAsync(Path.Combine(root, "convert-damaged.csv"), ct).ConfigureAwait(false);
                Check.True(csv.Contains("\"missing\"", StringComparison.Ordinal) && csv.Contains("\"'=formula\"", StringComparison.Ordinal) && csv.Contains("SHA-256", StringComparison.Ordinal) && !csv.Contains("\"good\"", StringComparison.Ordinal), csv);
                await RunAsync(database, root, 2, null, ct, "--yes").ConfigureAwait(false);

                await RunAsync(database, root, 0, "yes", ct, "--skip-damaged").ConfigureAwait(false);
                await using (IMetadataDatabaseDriver db = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(database), null, ct).ConfigureAwait(false))
                using (ServiceStack stack = await ServiceStack.CreateAsync(db, root, DeleteCoordinationModeEnum.Cluster, null, ct).ConfigureAwait(false))
                {
                    await stack.Janitor.RunOnceAsync(ct).ConfigureAwait(false);
                    Check.Equal("value of good", await TextAsync(stack, name, "good", ct).ConfigureAwait(false), "good");
                    Check.Equal("version 0", await TextAsync(stack, versioned, "v", ct).ConfigureAwait(false), "the version before the damaged one is current");
                    Container container = (await db.Containers.ReadByNameAsync(name, ct).ConfigureAwait(false))!;
                    Check.Equal(2L, container.ObjectCount, "good and hash are left");
                    Extent hash = (await db.Extents.ReadActiveAsync(container.Id, "hash", ct).ConfigureAwait(false))!;
                    using (StructuredSnapshotWriter snapshots = DurableTestHelper.Writer(stack, 0)) await snapshots.WriteSnapshotAsync(hash.Id, ct).ConfigureAwait(false);
                    hash = (await db.Extents.ReadActiveAsync(container.Id, "hash", ct).ConfigureAwait(false))!;
                    Check.True(await stack.Storage.ExistsAsync(hash.StorageLocation, ct).ConfigureAwait(false), "a new snapshot");
                }
            }
            finally
            {
                StorageTestHelper.Cleanup(root);
                await PostgresTestFixture.DropDatabaseAsync(database, CancellationToken.None).ConfigureAwait(false);
            }
        }

        private static async Task<string> PathAsync(IMetadataDatabaseDriver db, string containerId, string key, string root, CancellationToken ct)
        {
            Extent extent = (await db.Extents.ReadActiveAsync(containerId, key, ct).ConfigureAwait(false))!;
            return Path.Combine(OldRoot(root), extent.StorageLocation);
        }

        private static async Task RefusalsAsync(CancellationToken ct)
        {
            string database = await PostgresTestFixture.CreateDatabaseAsync(ct).ConfigureAwait(false);
            string root = StorageTestHelper.NewRoot();
            try
            {
                await using (IMetadataDatabaseDriver db = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(database), null, ct).ConfigureAwait(false))
                {
                    DiskExtentStorageDriver disk = await StorageTestHelper.NewDriverAsync(OldRoot(root), ct).ConfigureAwait(false);
                    using (ServiceStack old = await ServiceStack.CreateAsync(db, root, DeleteCoordinationModeEnum.Cluster, null, ct, null, disk).ConfigureAwait(false))
                    {
                        await WriteAsync(old, (await DurableTestHelper.NewContainerAsync(old, ct).ConfigureAwait(false)).Name, "k", "v", ct).ConfigureAwait(false);
                    }
                    await db.Nodes.UpsertHeartbeatAsync(new NodeRecord { Id = "ctl-1" }, ct).ConfigureAwait(false);
                    Check.True((await RunAsync(database, root, 1, "yes", ct).ConfigureAwait(false)).Contains("A controller is running (ctl-1", StringComparison.Ordinal), "a running controller");
                    await DurableTestHelper.ExecAsync(db, "DELETE FROM nodes;", ct).ConfigureAwait(false);
                    Check.True((await RunAsync(database, root, 1, null, ct).ConfigureAwait(false)).Contains("--yes", StringComparison.Ordinal), "no terminal");
                    await RunAsync(database, root, 1, "maybe", ct).ConfigureAwait(false);
                    Check.True((await RunAsync(database, root, 1, "yes", ct, "--force").ConfigureAwait(false)).Contains("Unknown option '--force'", StringComparison.Ordinal), "unknown option");
                    await RunAsync(database, root, 1, "yes", ct, "--verify-only", "--skip-damaged").ConfigureAwait(false);
                    Check.Equal(1L, (await db.StorageConversion!.CountAsync(ct).ConfigureAwait(false)).Extents, "nothing was converted");
                }
            }
            finally
            {
                StorageTestHelper.Cleanup(root);
                await PostgresTestFixture.DropDatabaseAsync(database, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }
}
