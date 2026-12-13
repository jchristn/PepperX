namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.S3;
    using PepperX.Core.Responses;
    using PepperX.Core.Serialization;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage.Format;
    using Test.Shared.Suites.EngineContract;
    using Touchstone.Core;

    /// <summary>
    /// T-ATTR: the per-object storage model of S3_IMPROVEMENTS_PLAN.md S06 (user metadata, content headers, checksum,
    /// part layout) through the service layer and the key engine: write, read, version reads, metadata updates, every
    /// copy path (S3-style single-part copy, version restore, RENAME, COPY, MOVE), in-place changes, multipart
    /// completion, the cache, limits, backups (with versions), rehydration, and a restart. Runs on the Durable target
    /// and, retargeted, on the Memory target (backups, rehydration, and restarts are Durable only).
    /// </summary>
    public static class ObjectAttributesSuite
    {
        #region Public-Members

        /// <summary>
        /// Cases that do not apply to the Memory target, with the reason.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, string> MemorySkips = new Dictionary<string, string>
        {
            { "Backup", "Backups are a Durable-mode feature" },
            { "BackupBeforeAttributes", "Backups are a Durable-mode feature" },
            { "Rehydrate", "Rehydration is a Durable-mode feature" },
            { "Restart", "Memory mode keeps nothing across a restart" },
            { "PreMigrationRow", "Schema migrations are a Durable-mode feature" }
        };

        #endregion

        #region Private-Members

        private const string SuiteId = "ObjectAttributes";
        private static readonly PepperXSerializer _Serializer = new PepperXSerializer();

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            cases.AddRange(ModelCases());
            cases.AddRange(WriteCases());
            cases.AddRange(VersionCases());
            cases.AddRange(CopyCases());
            cases.AddRange(MultipartCases());
            cases.AddRange(DurableCases());
            return new TestSuiteDescriptor(SuiteId, "Per-object storage model (S06)", cases);
        }

        #endregion

        #region Model

        private static IEnumerable<TestCaseDescriptor> ModelCases()
        {
            yield return new TestCaseDescriptor(SuiteId, "Rules", "Normalize lowercases names and refuses reserved, malformed, oversized, and incomplete values", _ =>
            {
                ObjectAttributes? normalized = ObjectAttributesRules.Normalize(new ObjectAttributes
                {
                    UserMetadata = new Dictionary<string, string> { { "Mtime", "1700000000" }, { "Color", "blue" } },
                    ContentDisposition = "attachment; filename=\"a.txt\"",
                    ContentEncoding = "",
                    ChecksumAlgorithm = ChecksumAlgorithmEnum.Crc32c,
                    ChecksumValue = "yZRlqg=="
                }, 2048);
                Check.NotNull(normalized, "normalized");
                Check.True(normalized!.UserMetadata!.ContainsKey("mtime") && normalized.UserMetadata.ContainsKey("color"), "names lowercased");
                Check.True(normalized.ContentEncoding == null, "an empty content header is unset");
                Check.True(normalized.ChecksumType == ChecksumTypeEnum.FullObject, "a checksum without a type is full-object");
                Check.True(ObjectAttributesRules.Normalize(new ObjectAttributes(), 2048) == null, "empty attributes normalize to null");
                Check.True(ObjectAttributesRules.Normalize(null, 2048) == null, "null stays null");

                Check.Throws<ArgumentException>(() => ObjectAttributesRules.Normalize(Meta("pepperx-ttl-seconds", "5"), 2048), "reserved prefix");
                Check.Throws<ArgumentException>(() => ObjectAttributesRules.Normalize(Meta("bad name", "v"), 2048), "space in a name");
                Check.Throws<ArgumentException>(() => ObjectAttributesRules.Normalize(Meta("ok", "a\r\nx-injected: 1"), 2048), "CR LF in a value");
                Check.Throws<ArgumentException>(() => ObjectAttributesRules.Normalize(new ObjectAttributes { UserMetadata = new Dictionary<string, string> { { "A", "1" }, { "a", "2" } } }, 2048), "names differing by case");
                Check.Throws<ArgumentException>(() => ObjectAttributesRules.Normalize(new ObjectAttributes { CacheControl = "no-cache\n" }, 2048), "control character in a content header");
                Check.Throws<ArgumentException>(() => ObjectAttributesRules.Normalize(new ObjectAttributes { ChecksumAlgorithm = ChecksumAlgorithmEnum.Sha256 }, 2048), "algorithm without a value");
                Check.Throws<ArgumentException>(() => ObjectAttributesRules.Normalize(new ObjectAttributes { ChecksumAlgorithm = ChecksumAlgorithmEnum.Crc32, ChecksumValue = "AAAAAA==", ChecksumType = ChecksumTypeEnum.Composite }, 2048), "composite without a part layout");
                Check.Throws<ArgumentException>(() => ObjectAttributesRules.Normalize(new ObjectAttributes { PartSizes = new List<long> { 1, 2 }, PartChecksums = new List<string> { "x" } }, 2048), "part checksums for some parts");
                Check.Throws<ArgumentException>(() => ObjectAttributesRules.Normalize(new ObjectAttributes { PartSizes = new List<long> { -1 } }, 2048), "negative part size");

                // Amazon S3 counts the UTF-8 bytes of every name and value.
                ObjectAttributes exact = Meta("k", new string('v', 2047));
                Check.NotNull(ObjectAttributesRules.Normalize(exact, 2048), "exactly 2048 bytes is accepted");
                UserMetadataTooLargeException? tooLarge = null;
                try
                {
                    ObjectAttributesRules.Normalize(Meta("k", new string('v', 2047) + "é"), 2048);
                }
                catch (UserMetadataTooLargeException ex)
                {
                    tooLarge = ex;
                }
                Check.NotNull(tooLarge, "one multi-byte character over is refused");
                Check.Equal(2050, tooLarge!.ActualBytes, "actual bytes counted in UTF-8");
                Check.True(tooLarge is ObjectTooLargeException, "a kind of ObjectTooLargeException");

                Check.Throws<ArgumentException>(() => ObjectAttributesRules.RequireLayoutMatches(new ObjectAttributes { PartSizes = new List<long> { 2, 3 } }, 6), "layout that does not sum to the size");
                ObjectAttributesRules.RequireLayoutMatches(new ObjectAttributes { PartSizes = new List<long> { 2, 3 } }, 5);
                return Task.CompletedTask;
            });

            yield return new TestCaseDescriptor(SuiteId, "CopyRules", "Single-part copies drop the part layout and a composite checksum; in-place changes drop every checksum", _ =>
            {
                ObjectAttributes multipart = Full(ChecksumTypeEnum.Composite);
                ObjectAttributes? copy = ObjectAttributes.ForSinglePartCopy(multipart);
                Check.NotNull(copy, "copy keeps user metadata");
                Check.Equal("v", copy!.UserMetadata!["k"], "user metadata kept");
                Check.Equal("inline", copy.ContentDisposition, "content headers kept");
                Check.True(copy.PartSizes == null && copy.PartChecksums == null, "part layout dropped");
                Check.True(copy.ChecksumAlgorithm == null && copy.ChecksumValue == null && copy.ChecksumType == null, "composite checksum dropped");

                ObjectAttributes? fullCopy = ObjectAttributes.ForSinglePartCopy(Full(ChecksumTypeEnum.FullObject));
                Check.True(fullCopy!.ChecksumType == ChecksumTypeEnum.FullObject && fullCopy.ChecksumValue == "AAAAAAAAAAA=", "full-object checksum kept");

                ObjectAttributes? replaced = ObjectAttributes.ForMetadataReplace(Full(ChecksumTypeEnum.FullObject));
                Check.True(replaced!.UserMetadata == null && replaced.ContentDisposition == null, "REPLACE drops user metadata and content headers");
                Check.True(replaced.ChecksumValue == "AAAAAAAAAAA=", "REPLACE keeps a full-object checksum");
                Check.True(ObjectAttributes.ForMetadataReplace(Full(ChecksumTypeEnum.Composite)) == null, "REPLACE of a composite source keeps nothing");

                ObjectAttributes? changed = ObjectAttributes.ForChangedPayload(Full(ChecksumTypeEnum.FullObject));
                Check.True(changed!.ChecksumValue == null && changed.PartSizes == null, "changed bytes drop checksum and layout");
                Check.Equal("v", changed.UserMetadata!["k"], "changed bytes keep user metadata");
                Check.True(ObjectAttributes.ForChangedPayload(new ObjectAttributes { ChecksumAlgorithm = ChecksumAlgorithmEnum.Sha1, ChecksumValue = "x" }) == null, "nothing left is null");

                ObjectAttributes clone = multipart.Clone();
                clone.UserMetadata!["k"] = "changed";
                clone.PartSizes![0] = 99;
                Check.Equal("v", multipart.UserMetadata!["k"], "clone is deep (metadata)");
                Check.Equal(3L, multipart.PartSizes![0], "clone is deep (parts)");
                Check.True(multipart.AccountedBytes() > new ObjectAttributes().AccountedBytes(), "accounted bytes grow with content");
                return Task.CompletedTask;
            });

            yield return new TestCaseDescriptor(SuiteId, "HeaderJson", "Extent headers and backup records carry attributes additively; unknown properties are ignored", _ =>
            {
                ExtentHeader plain = new ExtentHeader { ExtentId = "ext_a", ContainerId = "c", ContainerName = "c", Key = "k", SizeBytes = 5, Sha256 = new string('0', 64) };
                string plainJson = _Serializer.SerializeJson(plain) ?? "";
                Check.False(plainJson.Contains("\"Attributes\""), "a header without attributes does not write them");

                ExtentHeader rich = new ExtentHeader { ExtentId = "ext_b", ContainerId = "c", ContainerName = "c", Key = "k", SizeBytes = 5, Sha256 = new string('0', 64), Attributes = Full(ChecksumTypeEnum.Composite) };
                string richJson = _Serializer.SerializeJson(rich) ?? "";
                Check.True(richJson.Contains("\"Attributes\""), "attributes written");
                ExtentHeader back = _Serializer.DeserializeJson<ExtentHeader>(richJson);
                Check.NotNull(back.Attributes, "attributes read back");
                Check.Equal("v", back.Attributes!.UserMetadata!["k"], "user metadata");
                Check.True(back.Attributes.ChecksumAlgorithm == ChecksumAlgorithmEnum.Crc64Nvme, "algorithm");
                Check.True(back.Attributes.ChecksumType == ChecksumTypeEnum.Composite, "type");
                Check.Equal(2, back.Attributes.PartSizes!.Count, "part sizes");
                Check.Equal("p2", back.Attributes.PartChecksums![1], "part checksums");

                // An older node reading a newer header: an unknown property is skipped.
                string future = plainJson.Insert(1, "\"SomeFutureField\":{\"x\":[1,2,3]},");
                ExtentHeader tolerant = _Serializer.DeserializeJson<ExtentHeader>(future);
                Check.Equal("ext_a", tolerant.ExtentId, "a header with an unknown property still reads");
                Check.True(tolerant.Attributes == null, "a header written before attributes reads as none");

                BackupObjectRecord old = _Serializer.DeserializeJson<BackupObjectRecord>("{\"ContainerId\":\"c\",\"ContainerName\":\"c\",\"Key\":\"k\",\"ExtentId\":\"ext_a\"}");
                Check.True(old.Attributes == null, "a backup record written before attributes reads as none");
                return Task.CompletedTask;
            });
        }

        #endregion

        #region Write

        private static IEnumerable<TestCaseDescriptor> WriteCases()
        {
            yield return DbTest.StackCase(SuiteId, "WriteRead", "A write stores every field; reads, handles, headers, and listings return them", async (stack, ct) =>
            {
                string container = await NewContainerAsync(stack, ContainerVersioningStateEnum.Unversioned, ct);
                ObjectAttributes given = new ObjectAttributes
                {
                    UserMetadata = new Dictionary<string, string> { { "Mtime", "1700000000.5" }, { "owner", "équipe" } },
                    ContentDisposition = "attachment; filename=\"report.pdf\"",
                    ContentEncoding = "gzip",
                    ContentLanguage = "en-US",
                    CacheControl = "max-age=60",
                    ExpiresHeader = "Thu, 01 Dec 1994 16:00:00 GMT",
                    ChecksumAlgorithm = ChecksumAlgorithmEnum.Crc64Nvme,
                    ChecksumValue = "AAAAAAAAAAA="
                };
                ObjectWriteResponse written = await WriteAsync(stack, container, "a", "hello", given, ct);
                await WriteAsync(stack, container, "plain", "plain", null, ct);
                Check.True(given.UserMetadata.ContainsKey("Mtime"), "the caller's instance is not changed");

                ObjectMetadata? m = await stack.Reads.ReadMetadataAsync(container, "a", ct);
                Check.NotNull(m, "metadata");
                CheckFull(m!.Attributes, "metadata");
                Check.Equal("1700000000.5", m.UserMetadata!["mtime"], "flat user metadata, lowercased");
                Check.Equal("gzip", m.ContentEncoding, "flat content encoding");
                Check.True(m.ChecksumType == ChecksumTypeEnum.FullObject, "flat checksum type");
                Check.True(m.PartCount == null, "single part");
                string json = _Serializer.SerializeJson(m) ?? "";
                Check.True(json.Contains("\"UserMetadata\"") && json.Contains("\"ContentDisposition\"") && json.Contains("\"ChecksumValue\""), "fields in the JSON view");
                Check.False(json.Contains("\"PartSizes\"") || json.Contains("\"Attributes\""), "no part list or holder in the JSON view");

                ObjectMetadata? plain = await stack.Reads.ReadMetadataAsync(container, "plain", ct);
                Check.True(plain!.Attributes == null && plain.UserMetadata == null && plain.ChecksumValue == null, "an object without attributes has none");
                string plainJson = _Serializer.SerializeJson(plain) ?? "";
                Check.False(plainJson.Contains("\"UserMetadata\"") || plainJson.Contains("\"ContentEncoding\""), "absent fields are omitted from JSON");

                await using (ObjectReadHandle? handle = await stack.Reads.ReadAsync(container, "a", null, null, ct))
                {
                    Check.NotNull(handle, "handle");
                    CheckFull(handle!.Extent.Attributes, "handle extent");
                    CheckFull(handle.Payload.Header.Attributes, "payload header");
                }
                await using (ObjectReadHandle? ranged = await stack.Reads.ReadAsync(container, "a", 1, 2, ct))
                {
                    CheckFull(ranged!.Extent.Attributes, "ranged handle extent");
                }

                Extent? row = await stack.Db.Extents.ReadByIdAsync(written.ExtentId, ct);
                CheckFull(row!.Attributes, "row by id");

                Container info = await RowAsync(stack, container, ct);
                PepperX.Core.Enumeration.EnumerationResult<Extent> page = await stack.Db.Extents.EnumerateAsync(info.Id, new PepperX.Core.Enumeration.EnumerationQuery(), ct);
                Extent listed = page.Objects.Find(e => e.Key == "a")!;
                Check.Equal("équipe", listed.Attributes!.UserMetadata!["owner"], "listings carry user metadata");
                Check.Equal("en-US", listed.Attributes.ContentLanguage, "listings carry content headers");
            });

            yield return DbTest.StackCase(SuiteId, "Limits", "A refused write commits nothing; the limit is a setting", async (stack, ct) =>
            {
                string container = await NewContainerAsync(stack, ContainerVersioningStateEnum.Unversioned, ct);
                await Check.ThrowsAsync<UserMetadataTooLargeException>(() => WriteAsync(stack, container, "big", "x", Meta("k", new string('v', 3000)), ct), "over 2 KB");
                await Check.ThrowsAsync<ArgumentException>(() => WriteAsync(stack, container, "reserved", "x", Meta("pepperx-no-expiry", "1"), ct), "reserved name");
                await Check.ThrowsAsync<ArgumentException>(() => WriteAsync(stack, container, "layout", "12345", new ObjectAttributes { PartSizes = new List<long> { 2, 2 } }, ct), "layout that does not sum to the size");
                foreach (string key in new string[] { "big", "reserved", "layout" })
                    Check.True(await stack.Reads.ReadMetadataAsync(container, key, ct) == null, key + ": nothing committed");
                Check.Equal(0L, (await RowAsync(stack, container, ct)).ObjectCount, "counters unchanged");

                StorageSettings settings = new StorageSettings();
                Check.Equal(2048, settings.MaxUserMetadataBytes, "default 2048");
                settings.MaxUserMetadataBytes = 100000;
                Check.Equal(8192, settings.MaxUserMetadataBytes, "clamped to 8192");
                settings.MaxUserMetadataBytes = -1;
                Check.Equal(0, settings.MaxUserMetadataBytes, "clamped to 0");

                stack.Settings.Storage.MaxUserMetadataBytes = 4096;
                try
                {
                    await WriteAsync(stack, container, "bigger", "x", Meta("k", new string('v', 3000)), ct);
                    Check.Equal(3001, (await stack.Reads.ReadMetadataAsync(container, "bigger", ct))!.Attributes!.UserMetadataBytes(), "a raised limit admits it");
                }
                finally
                {
                    stack.Settings.Storage.MaxUserMetadataBytes = 2048;
                }
            });

            yield return DbTest.StackCase(SuiteId, "MetadataUpdate", "A labels, tags, or metadata object update keeps the attributes", async (stack, ct) =>
            {
                string container = await NewContainerAsync(stack, ContainerVersioningStateEnum.Unversioned, ct);
                await WriteAsync(stack, container, "k", "payload", Full(ChecksumTypeEnum.FullObject, 7), ct);
                await stack.Writes.UpdateMetadataAsync(container, "k", new UpdateMetadataRequest { Tags = new Dictionary<string, string> { { "t", "1" } }, Labels = new List<string> { "l" } }, ct);
                ObjectMetadata? m = await stack.Reads.ReadMetadataAsync(container, "k", ct);
                Check.Equal("1", m!.Tags["t"], "tag applied");
                CheckRich(m.Attributes, true, "after a metadata update");
            });

            yield return DbTest.StackCase(SuiteId, "Cache", "A cached object's metadata keeps the attributes", async (stack, ct) =>
            {
                string container = DbTest.NewContainerName();
                await stack.Containers.CreateAsync(new ContainerCreateRequest { Name = container, Cache = new UpdateCacheSettingsRequest { Enabled = true } }, ct);
                await WriteAsync(stack, container, "k", "cached", Full(ChecksumTypeEnum.FullObject, 6), ct);
                for (int i = 0; i < 2; i++)
                {
                    await using (ObjectReadHandle? handle = await stack.Reads.ReadAsync(container, "k", null, null, ct))
                    {
                        CheckRich(handle!.Extent.Attributes, true, "cached read " + i);
                    }
                    ObjectMetadata? m = await stack.Reads.ReadMetadataAsync(container, "k", ct);
                    CheckRich(m!.Attributes, true, "cached metadata " + i);
                }
            });

            yield return DbTest.StackCase(SuiteId, "Accounting", "Memory mode counts the attributes against the memory limit", async (stack, ct) =>
            {
                if (stack.Target != TestTargetEnum.Memory) return;
                string container = await NewContainerAsync(stack, ContainerVersioningStateEnum.Unversioned, ct);
                long before = stack.MemoryStore!.Accountant.UsedBytes;
                await WriteAsync(stack, container, "plain", "same", null, ct);
                long plain = stack.MemoryStore.Accountant.UsedBytes - before;
                long mid = stack.MemoryStore.Accountant.UsedBytes;
                await WriteAsync(stack, container, "rich", "same", Meta("k", new string('v', 1500)), ct);
                long rich = stack.MemoryStore.Accountant.UsedBytes - mid;
                Check.True(rich >= plain + 3000, "1500 characters of user metadata are charged (plain " + plain + ", rich " + rich + ")");
                await stack.Deletes.DeleteWithResultAsync(container, "rich", ct);
                Check.Equal(mid, stack.MemoryStore.Accountant.UsedBytes, "the charge is released on delete");
            });
        }

        #endregion

        #region Versions

        private static IEnumerable<TestCaseDescriptor> VersionCases()
        {
            yield return DbTest.StackCase(SuiteId, "Versions", "Each version keeps its own attributes: version reads, noncurrent tag updates, promotion, restore", async (stack, ct) =>
            {
                string container = await NewContainerAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                ObjectWriteResponse v1 = await WriteAsync(stack, container, "k", "one", Meta("rev", "1"), ct);
                ObjectWriteResponse v2 = await WriteAsync(stack, container, "k", "two", Meta("rev", "2"), ct);
                ObjectWriteResponse v3 = await WriteAsync(stack, container, "k", "three", null, ct);

                ObjectMetadata? m1 = await stack.Reads.ReadVersionMetadataAsync(container, "k", v1.VersionId, ct);
                ObjectMetadata? m2 = await stack.Reads.ReadVersionMetadataAsync(container, "k", v2.VersionId, ct);
                ObjectMetadata? m3 = await stack.Reads.ReadVersionMetadataAsync(container, "k", v3.VersionId, ct);
                Check.Equal("1", m1!.UserMetadata!["rev"], "v1 keeps its user metadata");
                Check.Equal("2", m2!.UserMetadata!["rev"], "v2 keeps its user metadata");
                Check.True(m3!.Attributes == null, "v3 has none");
                await using (ObjectReadHandle? h = await stack.Reads.ReadVersionAsync(container, "k", v1.VersionId, null, null, ct))
                {
                    Check.Equal("1", h!.Extent.Attributes!.UserMetadata!["rev"], "version read handle");
                }

                await stack.Writes.UpdateMetadataAsync(container, "k", new UpdateMetadataRequest { Tags = new Dictionary<string, string> { { "t", "x" } } }, v1.VersionId, ct);
                Check.Equal("1", (await stack.Reads.ReadVersionMetadataAsync(container, "k", v1.VersionId, ct))!.UserMetadata!["rev"], "a noncurrent tag update keeps the attributes");

                // Deleting the current version promotes v2, with its own attributes.
                Container info = await RowAsync(stack, container, ct);
                await stack.Deletes.DeleteVersionAsync(container, "k", v3.VersionId, ct);
                ObjectMetadata? current = await stack.Reads.ReadMetadataAsync(container, "k", ct);
                Check.Equal(v2.VersionId, current!.VersionId, "v2 promoted");
                Check.Equal("2", current.UserMetadata!["rev"], "the promoted version keeps its attributes");

                // Restoring v1 makes a new current version with v1's attributes.
                string restored = await stack.Writes.RestoreVersionAsync(container, "k", v1.VersionId, ct);
                ObjectMetadata? after = await stack.Reads.ReadMetadataAsync(container, "k", ct);
                Check.Equal(restored, after!.VersionId, "restored is current");
                Check.Equal("1", after.UserMetadata!["rev"], "restore carries the user metadata");
                Check.Equal("2", (await stack.Reads.ReadVersionMetadataAsync(container, "k", v2.VersionId, ct))!.UserMetadata!["rev"], "v2 unchanged");
            });

            yield return DbTest.StackCase(SuiteId, "RestoreSinglePart", "Restoring a multipart version keeps its user metadata and drops its part layout and ETag", async (stack, ct) =>
            {
                string container = await NewContainerAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                string versionId = await MultipartAsync(stack, container, "k", Meta("from", "mpu"), ct);
                await WriteAsync(stack, container, "k", "newer", null, ct);
                ObjectMetadata? mpu = await stack.Reads.ReadVersionMetadataAsync(container, "k", versionId, ct);
                Check.Equal(3, mpu!.PartCount ?? 0, "the multipart version has three parts");
                Check.NotNull(mpu.Etag, "the multipart version has a multipart ETag");

                await stack.Writes.RestoreVersionAsync(container, "k", versionId, ct);
                ObjectMetadata? restored = await stack.Reads.ReadMetadataAsync(container, "k", ct);
                Check.Equal("mpu", restored!.UserMetadata!["from"], "user metadata restored");
                Check.True(restored.PartCount == null && restored.Etag == null, "a restore is a single-part copy");
                Check.Equal(3, (await stack.Reads.ReadVersionMetadataAsync(container, "k", versionId, ct))!.PartCount ?? 0, "the source version keeps its layout");
            });
        }

        #endregion

        #region Copy

        private static IEnumerable<TestCaseDescriptor> CopyCases()
        {
            yield return DbTest.StackCase(SuiteId, "EngineCopyRename", "RENAME, MOVE, and COPY keep every field; APPEND keeps only user metadata and content headers", async (stack, ct) =>
            {
                string db0 = await NewContainerAsync(stack, ContainerVersioningStateEnum.Unversioned, ct);
                string db1 = await NewContainerAsync(stack, ContainerVersioningStateEnum.Unversioned, ct);
                Container row0 = await RowAsync(stack, db0, ct);
                Container row1 = await RowAsync(stack, db1, ct);
                await MultipartAsync(stack, db0, "src", Full(ChecksumTypeEnum.FullObject, 0), ct);
                ObjectMetadata? source = await stack.Reads.ReadMetadataAsync(db0, "src", ct);
                string etag = source!.Etag!;
                Check.Equal(3, source.PartCount ?? 0, "source has a part layout");

                List<DataTypeContainer> dbs = new List<DataTypeContainer> { new DataTypeContainer(row0.Id, row0.Name, 0), new DataTypeContainer(row1.Id, row1.Name, 1) };
                DataTypeContext context = new DataTypeContext(dbs[0]);
                context.ReplyProtocol = ReplyProtocolEnum.Resp2;
                context.ContainerResolver = new ListedContainerResolver(dbs, true);
                IDataTypeEngine engine = Engine(stack);
                try
                {
                    await EngineScript.ExpectAsync(engine, context, ":1\r\n", ct, "COPY", "src", "copied");
                    await CheckMultipartCopyAsync(stack, db0, "copied", etag, "COPY", ct);

                    await EngineScript.ExpectAsync(engine, context, "+OK\r\n", ct, "RENAME", "copied", "renamed");
                    await CheckMultipartCopyAsync(stack, db0, "renamed", etag, "RENAME", ct);
                    Check.True(await stack.Reads.ReadMetadataAsync(db0, "copied", ct) == null, "renamed away");

                    await EngineScript.ExpectAsync(engine, context, ":1\r\n", ct, "MOVE", "renamed", "1");
                    await CheckMultipartCopyAsync(stack, db1, "renamed", etag, "MOVE", ct);

                    await EngineScript.ExpectAsync(engine, context, ":1\r\n", ct, "COPY", "src", "src2", "DB", "1");
                    await CheckMultipartCopyAsync(stack, db1, "src2", etag, "COPY DB", ct);

                    // An in-place change of the bytes: the checksum, layout, and multipart ETag no longer apply.
                    DataTypeContext context1 = new DataTypeContext(dbs[1]);
                    context1.ReplyProtocol = ReplyProtocolEnum.Resp2;
                    context1.ContainerResolver = new ListedContainerResolver(dbs, true);
                    long size = source.SizeBytes;
                    await EngineScript.ExpectAsync(engine, context1, ":" + (size + 3) + "\r\n", ct, "APPEND", "src2", "abc");
                    ObjectMetadata? appended = await stack.Reads.ReadMetadataAsync(db1, "src2", ct);
                    Check.Equal("v", appended!.UserMetadata!["k"], "APPEND keeps user metadata");
                    Check.Equal("inline", appended.ContentDisposition, "APPEND keeps content headers");
                    Check.True(appended.ChecksumValue == null && appended.PartCount == null && appended.Etag == null, "APPEND drops checksum, layout, and ETag");

                    // SET replaces the value: nothing carries.
                    await EngineScript.ExpectAsync(engine, context, "+OK\r\n", ct, "SET", "src", "fresh");
                    Check.True((await stack.Reads.ReadMetadataAsync(db0, "src", ct))!.Attributes == null, "SET starts with none");

                    // S07: SET over an engine-written string that kept user metadata through APPEND starts with none
                    // too. Memory mode swaps such a string in place in an unversioned container; Durable writes a new row.
                    await EngineScript.ExpectAsync(engine, context1, "+OK\r\n", ct, "SET", "src2", "fresh");
                    Check.True((await stack.Reads.ReadMetadataAsync(db1, "src2", ct))!.Attributes == null, "SET over an engine-written string starts with none");
                    await EngineScript.ExpectAsync(engine, context1, ":1\r\n", ct, "COPY", "renamed", "src3");
                    await EngineScript.ExpectAsync(engine, context1, ":" + (size + 3) + "\r\n", ct, "APPEND", "src3", "abc");
                    Check.Equal("v", (await stack.Reads.ReadMetadataAsync(db1, "src3", ct))!.UserMetadata!["k"], "APPEND keeps user metadata");
                    await EngineScript.ExpectAsync(engine, context1, "+OK\r\n", ct, "MSET", "src3", "fresh");
                    Check.True((await stack.Reads.ReadMetadataAsync(db1, "src3", ct))!.Attributes == null, "MSET over an engine-written string starts with none");
                }
                finally
                {
                    if (stack.Target != TestTargetEnum.Memory) (engine as IDisposable)?.Dispose();
                }
            });

            yield return DbTest.StackCase(SuiteId, "S3StyleCopy", "A copy through the write path with ForSinglePartCopy is a single-part object with the source's fields", async (stack, ct) =>
            {
                string container = await NewContainerAsync(stack, ContainerVersioningStateEnum.Unversioned, ct);
                await MultipartAsync(stack, container, "src", Full(ChecksumTypeEnum.FullObject, 0), ct);
                await using (ObjectReadHandle? handle = await stack.Reads.ReadAsync(container, "src", null, null, ct))
                {
                    await stack.Writes.WriteAsync(container, "dst", handle!.Payload, handle.Extent.ContentType, null, null, null, false, ct, null, null, ObjectAttributes.ForSinglePartCopy(handle.Extent.Attributes));
                }
                ObjectMetadata? dst = await stack.Reads.ReadMetadataAsync(container, "dst", ct);
                Check.Equal("v", dst!.UserMetadata!["k"], "user metadata copied");
                Check.Equal("AAAAAAAAAAA=", dst.ChecksumValue, "full-object checksum copied");
                Check.True(dst.PartCount == null, "no part layout");
            });
        }

        #endregion

        #region Multipart

        private static IEnumerable<TestCaseDescriptor> MultipartCases()
        {
            yield return DbTest.StackCase(SuiteId, "Multipart", "An upload keeps its attributes; completion records the part layout and part checksums", async (stack, ct) =>
            {
                string container = await NewContainerAsync(stack, ContainerVersioningStateEnum.Unversioned, ct);
                ObjectAttributes initiate = new ObjectAttributes
                {
                    UserMetadata = new Dictionary<string, string> { { "Source", "upload" } },
                    ContentDisposition = "inline",
                    CacheControl = "no-store",
                    ChecksumAlgorithm = ChecksumAlgorithmEnum.Crc32,
                    ChecksumType = ChecksumTypeEnum.Composite
                };
                await Check.ThrowsAsync<ArgumentException>(() => stack.Multipart.InitiateAsync(container, "bad", null, null, ct, null, null, false, new ObjectAttributes { ChecksumAlgorithm = ChecksumAlgorithmEnum.Crc32, ChecksumValue = "x" }), "a checksum value at initiate");
                await Check.ThrowsAsync<UserMetadataTooLargeException>(() => stack.Multipart.InitiateAsync(container, "bad", null, null, ct, null, null, false, Meta("k", new string('v', 5000))), "too much user metadata at initiate");

                stack.S3.MultipartMinPartBytes = 0;
                MultipartUpload upload = await stack.Multipart.InitiateAsync(container, "k", "text/plain", null, ct, null, null, false, initiate);
                MultipartUpload? stored = await stack.Db.MultipartUploads.ReadUploadAsync(upload.Id, ct);
                Check.Equal("upload", stored!.Attributes!.UserMetadata!["source"], "upload user metadata stored");
                Check.Equal("no-store", stored.Attributes.CacheControl, "upload content headers stored");
                Check.True(stored.Attributes.ChecksumAlgorithm == ChecksumAlgorithmEnum.Crc32 && stored.Attributes.ChecksumType == ChecksumTypeEnum.Composite, "upload checksum algorithm and type stored");

                List<CompletedPart> parts = new List<CompletedPart>();
                string[] texts = new string[] { "alpha-", "bravo--", "c" };
                for (int i = 0; i < texts.Length; i++)
                {
                    MultipartPart part;
                    using (MemoryStream ms = new MemoryStream(Encoding.UTF8.GetBytes(texts[i])))
                    {
                        part = await stack.Multipart.UploadPartAsync(container, upload.Id, i + 1, ms, ct);
                    }
                    // S11 computes each part's checksum in the upload's algorithm; the storage model keeps it.
                    Check.Equal(S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc32, Encoding.UTF8.GetBytes(texts[i])), part.Checksum, "part " + (i + 1) + " checksum computed");
                    parts.Add(new CompletedPart(i + 1, part.Md5) { ChecksumAlgorithm = S3ChecksumAlgorithmEnum.Crc32, Checksum = part.Checksum });
                }
                Check.Equal(parts[1].Checksum, (await stack.Db.MultipartUploads.ReadPartAsync(upload.Id, 2, ct))!.Checksum, "part checksum stored");

                CompleteMultipartUploadRequest request = new CompleteMultipartUploadRequest();
                foreach (CompletedPart p in parts) request.Parts.Add(p);
                await stack.Multipart.CompleteAsync(container, upload.Id, request, ct);

                ObjectMetadata? m = await stack.Reads.ReadMetadataAsync(container, "k", ct);
                Check.Equal("upload", m!.UserMetadata!["source"], "object user metadata");
                Check.Equal("inline", m.ContentDisposition, "object content headers");
                Check.Equal(3, m.PartCount ?? 0, "three parts");
                Check.Equal(6L, m.PartSizes![0], "part 1 size");
                Check.Equal(7L, m.PartSizes[1], "part 2 size");
                Check.Equal(1L, m.PartSizes[2], "part 3 size");
                Check.Equal(parts[2].Checksum, m.PartChecksums![2], "part checksums");
                Check.Equal(S3MultipartChecksum.Composite(S3ChecksumAlgorithmEnum.Crc32, parts.Select(x => x.Checksum!).ToList()), m.ChecksumValue, "the composite object checksum (S11)");
                Check.True(m.ChecksumType == ChecksumTypeEnum.Composite, "composite type");
            });
        }

        #endregion

        #region Durable

        private static IEnumerable<TestCaseDescriptor> DurableCases()
        {
            yield return DurableOnly("Backup", "Backups with IncludeVersions keep every version's attributes; a restore brings them back", async (stack, root, ct) =>
            {
                BackupService backups = new BackupService(stack.Db, stack.Storage, stack.Settings, stack.Containers, stack.Deletes, stack.Cache, null, stack.Events, stack.NodeId);
                string container = await NewContainerAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                ObjectWriteResponse v1 = await WriteAsync(stack, container, "k", "one", Meta("rev", "1"), ct);
                string v2 = await MultipartAsync(stack, container, "k", Full(ChecksumTypeEnum.FullObject, 0), ct);
                await WriteAsync(stack, container, "plain", "p", null, ct);

                Backup all = await backups.CreateAsync(new BackupCreateRequest { Container = container, IncludeVersions = true }, ct);
                await stack.Containers.DeleteAsync(container, true, ct);
                BackupRestoreResult restored = await backups.RestoreAsync(all.Id, null, ct);
                Check.Equal(0, restored.Failed, "nothing failed");

                Check.Equal("1", (await stack.Reads.ReadVersionMetadataAsync(container, "k", v1.VersionId, ct))!.UserMetadata!["rev"], "v1 attributes restored");
                ObjectMetadata? current = await stack.Reads.ReadMetadataAsync(container, "k", ct);
                Check.Equal(v2, current!.VersionId, "v2 current");
                CheckRich(current.Attributes, false, "v2 attributes restored");
                Check.Equal(3, current.PartCount ?? 0, "v2 part layout restored");
                Check.True((await stack.Reads.ReadMetadataAsync(container, "plain", ct))!.Attributes == null, "an object without attributes restores without");
            });

            yield return DurableOnly("BackupBeforeAttributes", "A backup record without attributes (taken before S06) restores an object without them", async (stack, root, ct) =>
            {
                BackupService backups = new BackupService(stack.Db, stack.Storage, stack.Settings, stack.Containers, stack.Deletes, stack.Cache, null, stack.Events, stack.NodeId);
                string container = await NewContainerAsync(stack, ContainerVersioningStateEnum.Unversioned, ct);
                ObjectWriteResponse w = await WriteAsync(stack, container, "k", "old", null, ct);
                Backup backup = await backups.CreateAsync(new BackupCreateRequest { Container = container }, ct);
                // Model a row from before migration 9: its attribute columns and child rows are empty.
                await DurableTestHelper.ExecAsync(stack.Db, "UPDATE extents SET content_disposition = NULL, checksum_algorithm = NULL, checksum_value = NULL, checksum_type = NULL WHERE id = @p0;", ct, w.ExtentId);
                string target = DbTest.NewContainerName();
                await backups.RestoreAsync(backup.Id, new BackupRestoreRequest { TargetContainer = target }, ct);
                ObjectMetadata? m = await stack.Reads.ReadMetadataAsync(target, "k", ct);
                Check.True(m != null && m.Attributes == null, "restored with empty fields");
            });

            yield return DurableOnly("Rehydrate", "Rehydration rebuilds the attributes, user metadata, and part layout from extent headers", async (stack, root, ct) =>
            {
                string container = await NewContainerAsync(stack, ContainerVersioningStateEnum.Unversioned, ct);
                await MultipartAsync(stack, container, "k", Full(ChecksumTypeEnum.FullObject, 0), ct);
                await WriteAsync(stack, container, "s", "single", Meta("one", "1"), ct);
                Container row = await RowAsync(stack, container, ct);
                await DurableTestHelper.ExecAsync(stack.Db, "DELETE FROM extents WHERE container_id = @p0;", ct, row.Id);
                await DurableTestHelper.ExecAsync(stack.Db, "UPDATE containers SET object_count = 0, total_bytes = 0 WHERE id = @p0;", ct, row.Id);
                Check.Equal(0L, Convert.ToInt64(await DurableTestHelper.ScalarAsync(stack.Db, "SELECT count(*) FROM extent_parts p JOIN extents e ON e.id = p.extent_id WHERE e.container_id = @p0;", ct, row.Id)), "child rows cascade with the extent");

                RehydrationReport report = await stack.Rehydration.RehydrateAsync(RehydrationModeEnum.Repair, ct);
                Check.True(report.Success, "rehydration succeeded");
                ObjectMetadata? k = await stack.Reads.ReadMetadataAsync(container, "k", ct);
                CheckRich(k!.Attributes, false, "rebuilt multipart object");
                Check.Equal(3, k.PartCount ?? 0, "part layout rebuilt");
                Check.Equal("1", (await stack.Reads.ReadMetadataAsync(container, "s", ct))!.UserMetadata!["one"], "rebuilt user metadata");
            });

            yield return DurableOnly("Restart", "The attributes survive a node restart (a new service stack over the same database and storage)", async (stack, root, ct) =>
            {
                string container = await NewContainerAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                ObjectWriteResponse v1 = await WriteAsync(stack, container, "k", "one", Full(ChecksumTypeEnum.FullObject, 3), ct);
                await MultipartAsync(stack, container, "k", Meta("rev", "2"), ct);
                using (ServiceStack restarted = await ServiceStack.CreateAsync(stack.Db, root, DeleteCoordinationModeEnum.Cluster, null, ct))
                {
                    CheckRich((await restarted.Reads.ReadVersionMetadataAsync(container, "k", v1.VersionId, ct))!.Attributes, true, "noncurrent after restart");
                    ObjectMetadata? current = await restarted.Reads.ReadMetadataAsync(container, "k", ct);
                    Check.Equal("2", current!.UserMetadata!["rev"], "current after restart");
                    Check.Equal(3, current.PartCount ?? 0, "layout after restart");
                }
            });

            yield return DurableOnly("PreMigrationRow", "A row with no attribute columns or child rows (written before migration 9) reads with empty fields", async (stack, root, ct) =>
            {
                string container = await NewContainerAsync(stack, ContainerVersioningStateEnum.Unversioned, ct);
                ObjectWriteResponse w = await WriteAsync(stack, container, "k", "x", null, ct);
                Check.Equal(1L, Convert.ToInt64(await DurableTestHelper.ScalarAsync(stack.Db, "SELECT count(*) FROM extents WHERE id = @p0 AND content_disposition IS NULL AND checksum_type IS NULL;", ct, w.ExtentId)), "columns are null");
                ObjectMetadata? m = await stack.Reads.ReadMetadataAsync(container, "k", ct);
                Check.True(m!.Attributes == null, "no attributes");
                Check.Equal(0L, Convert.ToInt64(await DurableTestHelper.ScalarAsync(stack.Db, "SELECT count(*) FROM extent_user_metadata WHERE extent_id = @p0;", ct, w.ExtentId)), "no user metadata rows");
            });
        }

        #endregion

        #region Helpers

        private static ObjectAttributes Meta(string name, string value)
        {
            return new ObjectAttributes { UserMetadata = new Dictionary<string, string> { { name, value } } };
        }

        private static ObjectAttributes Full(ChecksumTypeEnum type, long size = 3)
        {
            ObjectAttributes a = new ObjectAttributes
            {
                UserMetadata = new Dictionary<string, string> { { "k", "v" } },
                ContentDisposition = "inline",
                ChecksumAlgorithm = ChecksumAlgorithmEnum.Crc64Nvme,
                ChecksumValue = "AAAAAAAAAAA=",
                ChecksumType = type
            };
            if (type == ChecksumTypeEnum.Composite)
            {
                a.ChecksumValue = "AAAAAAAAAAA=-2";
                a.PartSizes = new List<long> { 3, 4 };
                a.PartChecksums = new List<string> { "p1", "p2" };
            }
            return a;
        }

        private static void CheckFull(ObjectAttributes? a, string where)
        {
            Check.NotNull(a, where + ": attributes");
            Check.Equal("1700000000.5", a!.UserMetadata!["mtime"], where + ": mtime");
            Check.Equal("équipe", a.UserMetadata["owner"], where + ": non-ASCII value");
            Check.False(a.UserMetadata.ContainsKey("Mtime"), where + ": names lowercased");
            Check.Equal("attachment; filename=\"report.pdf\"", a.ContentDisposition, where + ": Content-Disposition");
            Check.Equal("gzip", a.ContentEncoding, where + ": Content-Encoding");
            Check.Equal("en-US", a.ContentLanguage, where + ": Content-Language");
            Check.Equal("max-age=60", a.CacheControl, where + ": Cache-Control");
            Check.Equal("Thu, 01 Dec 1994 16:00:00 GMT", a.ExpiresHeader, where + ": Expires");
            Check.True(a.ChecksumAlgorithm == ChecksumAlgorithmEnum.Crc64Nvme, where + ": algorithm");
            Check.Equal("AAAAAAAAAAA=", a.ChecksumValue, where + ": value");
            Check.True(a.ChecksumType == ChecksumTypeEnum.FullObject, where + ": type");
        }

        private static void CheckRich(ObjectAttributes? a, bool withChecksum, string where)
        {
            Check.NotNull(a, where + ": attributes");
            Check.Equal("v", a!.UserMetadata!["k"], where + ": user metadata");
            Check.Equal("inline", a.ContentDisposition, where + ": content header");
            if (withChecksum) Check.Equal("AAAAAAAAAAA=", a.ChecksumValue, where + ": checksum");
        }

        private static async Task CheckMultipartCopyAsync(ServiceStack stack, string container, string key, string etag, string what, CancellationToken ct)
        {
            ObjectMetadata? m = await stack.Reads.ReadMetadataAsync(container, key, ct);
            Check.NotNull(m, what + ": exists");
            CheckRich(m!.Attributes, true, what);
            Check.Equal(3, m.PartCount ?? 0, what + ": part layout");
            Check.Equal(etag, m.Etag, what + ": multipart ETag");
        }

        /// <summary>
        /// Write a three-part object (6, 7, and 1 bytes) through the multipart service with the given attributes on
        /// the upload. Returns the version ID.
        /// </summary>
        private static async Task<string> MultipartAsync(ServiceStack stack, string container, string key, ObjectAttributes attributes, CancellationToken ct)
        {
            stack.S3.MultipartMinPartBytes = 0;
            ObjectAttributes forUpload = ObjectAttributes.ForChangedPayload(attributes) ?? new ObjectAttributes();
            MultipartUpload upload = await stack.Multipart.InitiateAsync(container, key, "application/octet-stream", null, ct, null, null, false, forUpload).ConfigureAwait(false);
            CompleteMultipartUploadRequest request = new CompleteMultipartUploadRequest();
            string[] texts = new string[] { "alpha-", "bravo--", "c" };
            for (int i = 0; i < texts.Length; i++)
            {
                using (MemoryStream ms = new MemoryStream(Encoding.UTF8.GetBytes(texts[i])))
                {
                    MultipartPart part = await stack.Multipart.UploadPartAsync(container, upload.Id, i + 1, ms, ct).ConfigureAwait(false);
                    request.Parts.Add(new CompletedPart(i + 1, part.Md5));
                }
            }
            await stack.Multipart.CompleteAsync(container, upload.Id, request, ct).ConfigureAwait(false);

            ObjectMetadata? written = await stack.Reads.ReadMetadataAsync(container, key, ct).ConfigureAwait(false);
            if (attributes.ChecksumValue == null) return written!.VersionId;

            // S11 computes a multipart checksum from the parts; these cases want a chosen value (often not a real
            // checksum), so write the same bytes again with the completed layout, the multipart ETag, and that value.
            ObjectAttributes withChecksum = written!.Attributes!.Clone();
            withChecksum.ChecksumAlgorithm = attributes.ChecksumAlgorithm;
            withChecksum.ChecksumValue = attributes.ChecksumValue;
            withChecksum.ChecksumType = attributes.ChecksumType;
            byte[] bytes;
            await using (ObjectReadHandle? handle = await stack.Reads.ReadAsync(container, key, null, null, ct).ConfigureAwait(false))
            {
                using (MemoryStream ms = new MemoryStream())
                {
                    await handle!.Payload.CopyToAsync(ms, ct).ConfigureAwait(false);
                    bytes = ms.ToArray();
                }
            }
            ObjectWriteResponse rewritten = await stack.Writes.WriteAsync(container, key, new MemoryStream(bytes), "application/octet-stream", null, null, null, false, ct, written.Etag, null, withChecksum).ConfigureAwait(false);
            return rewritten.VersionId;
        }

        private static IDataTypeEngine Engine(ServiceStack stack)
        {
            if (stack.Target == TestTargetEnum.Memory) return stack.DataTypes!;
            return stack.CreateEngine();
        }

        private static TestCaseDescriptor DurableOnly(string caseId, string name, Func<ServiceStack, string, CancellationToken, Task> body)
        {
            if (!PostgresTestFixture.IsAvailable())
                return new TestCaseDescriptor(SuiteId, caseId, name, _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable");
            return new TestCaseDescriptor(SuiteId, caseId, name, ct => DurableTestHelper.WithFreshStackAsync((stack, root) => body(stack, root, ct), ct));
        }

        private static async Task<string> NewContainerAsync(ServiceStack stack, ContainerVersioningStateEnum state, CancellationToken ct)
        {
            string name = DbTest.NewContainerName();
            await stack.Containers.CreateAsync(new ContainerCreateRequest { Name = name }, ct).ConfigureAwait(false);
            if (state != ContainerVersioningStateEnum.Unversioned) await stack.Containers.SetVersioningAsync(name, state, ct).ConfigureAwait(false);
            return name;
        }

        private static async Task<Container> RowAsync(ServiceStack stack, string name, CancellationToken ct)
        {
            Container? row = await stack.Db.Containers.ReadByNameAsync(name, ct).ConfigureAwait(false);
            if (row == null) throw new InvalidOperationException("container " + name + " missing");
            return row;
        }

        private static Task<ObjectWriteResponse> WriteAsync(ServiceStack stack, string container, string key, string text, ObjectAttributes? attributes, CancellationToken ct)
        {
            return stack.Writes.WriteAsync(container, key, new MemoryStream(Encoding.UTF8.GetBytes(text)), "text/plain", null, null, null, false, ct, null, null, attributes);
        }

        #endregion
    }
}
