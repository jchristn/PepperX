namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Reflection;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.Services;

    /// <summary>
    /// The committed v0.6.0 fixture (<c>Fixtures/v060</c>): a <c>pg_dump --inserts</c> of a database written by a real
    /// v0.6.0 controller (schema migration 21), the shard files of its in-process storage node, and a backup of every
    /// container taken by that controller with <c>IncludeVersions</c>, whose export has <c>FormatVersion</c> 1.
    /// <para>
    /// How it was produced (2026-12-25), so it can be regenerated:
    /// </para>
    /// <list type="number">
    /// <item><description><c>git worktree add ../PepperX-v060fixture v0.6.0</c> (commit
    /// 5f4ea09d812e25bc84717a8a82bbc519e6c1a56c), <c>dotnet build src/PepperX.Server -c Release</c>.</description></item>
    /// <item><description>A fresh PostgreSQL 17 database, and <c>pepperx.json</c> copied from
    /// <c>docker/config/single.json</c> with the database pointed at it and
    /// <c>Storage.Distributed.InProcessStorageNode.Volumes</c> set to one volume at <c>&lt;run&gt;/storage/volume</c>
    /// (<c>Seeds</c> empty: Durable, single node, the storage node inside the controller, policy <c>pol_default</c>
    /// with one copy). REST on 18600, S3 on 18601, RESP on 16679.</description></item>
    /// <item><description>REST: <c>PUT /v1.0/containers</c> <c>legacy060-docs</c> (tags origin=v0.6.0,
    /// purpose=fixture), <c>PUT .../versioning</c> <c>Enabled</c>; <c>legacy060-cache</c> with
    /// <c>RespDatabaseIndex</c> 3. Then raw <c>PUT .../object</c> writes: <c>reports/2026/q1.txt</c> three times,
    /// <c>reports/2026/q2.txt</c>, <c>config/app.json</c> (labels, tags, <c>x-pepperx-object</c>,
    /// <c>x-pepperx-user-*</c>, <c>Content-Disposition</c>, <c>Cache-Control</c>), <c>archive/keep-forever.txt</c>
    /// (<c>x-pepperx-expires-utc: 2099-12-31T23:59:59Z</c>), <c>drafts/discarded.txt</c> and then a <c>DELETE</c> of it
    /// (a delete marker).</description></item>
    /// <item><description>S3 (<c>aws s3api</c>, anonymous credentials pepperx/pepperx): a multipart upload of
    /// <c>media/blob.bin</c> with <c>--metadata source=multipart,parts=2</c>, part 1 of 5 MiB and part 2 of 1 MiB (the
    /// bytes of <see cref="BlobContent"/>).</description></item>
    /// <item><description>RESP database 3: <c>SET session:greeting</c>, <c>HSET user:1001</c>,
    /// <c>RPUSH queue:jobs</c>.</description></item>
    /// <item><description><c>POST /v1.0/backups</c> with <c>{"Name":"legacy060-full","IncludeVersions":true,"RetentionDays":0}</c>,
    /// answered <c>Completed</c> at once.</description></item>
    /// <item><description>The controller stopped (SIGTERM), then <c>pg_dump --inserts --no-owner --no-privileges</c>
    /// (pg_dump 17.12) with its <c>\restrict</c> and <c>\unrestrict</c> lines removed, since they are psql commands and
    /// not SQL; and every file under the volume except the empty <c>.lock</c> (empty directories are not kept either).</description></item>
    /// </list>
    /// <para>
    /// Storage layout: <c>storage/volume/volume.json</c> (the label: storage node <see cref="StorageNodeId"/>, volume
    /// <see cref="VolumeId"/>, format version 1) and <c>storage/volume/shards/&lt;xx&gt;/&lt;extent&gt;.0.1.pxs</c>, one
    /// shard file per extent: 11 strings and structured snapshots of clients, two container manifests, and the backup
    /// export. <see cref="ExtractStorage"/> writes the volume to <c>&lt;root&gt;/volume</c>, which is where
    /// <see cref="TestStorage"/> opens the storage node of a root, so the 0.7.0 code reads it as it is, with no
    /// conversion. <see cref="StartStackAsync"/> brings it up.
    /// </para>
    /// </summary>
    public static class V060Fixture
    {
        #region Public-Members

        /// <summary>The commit of the v0.6.0 tag the fixture was produced with.</summary>
        public static string SourceCommit => "5f4ea09d812e25bc84717a8a82bbc519e6c1a56c";

        /// <summary>The highest schema migration in the dump.</summary>
        public static int SchemaVersion => 21;

        /// <summary>The controller that wrote the data and took the backup.</summary>
        public static string SourceNodeId => "nod_my36qwdi_kwkwrhHm9ek";

        /// <summary>The storage node inside that controller, named by the volume label.</summary>
        public static string StorageNodeId => "stn_my36qwjl_P0xe3mwj0Xj";

        /// <summary>Its one volume.</summary>
        public static string VolumeId => "vol_my36qwjm_K4CS33HkjJS";

        /// <summary>Id of the versioned REST and S3 container.</summary>
        public static string DocsContainerId => "ctr_my36r0a1_oiQameZiAUg";

        /// <summary>Name of the versioned REST and S3 container.</summary>
        public static string DocsContainerName => "legacy060-docs";

        /// <summary>Tags of the docs container.</summary>
        public static IReadOnlyDictionary<string, string> DocsContainerTags { get; } = new Dictionary<string, string> { { "origin", "v0.6.0" }, { "purpose", "fixture" } };

        /// <summary>Id of the unversioned RESP container.</summary>
        public static string CacheContainerId => "ctr_my36r0cc_wuwON5VjBqL";

        /// <summary>Name of the unversioned RESP container.</summary>
        public static string CacheContainerName => "legacy060-cache";

        /// <summary>RESP database index of the cache container.</summary>
        public static int CacheRespDatabaseIndex => 3;

        /// <summary>The backup of every container.</summary>
        public static string BackupId => "bkp_my36rxxk_ncyBKhPgWeP";

        /// <summary>Name of the backup.</summary>
        public static string BackupName => "legacy060-full";

        /// <summary>The backup was taken with <c>IncludeVersions</c>.</summary>
        public static bool BackupIncludesVersions => true;

        /// <summary>Records in the backup: 9 of the docs container (5 current, 3 noncurrent, 1 delete marker) and 3 of the cache container.</summary>
        public static long BackupObjectCount => 12;

        /// <summary>Extents the backup references (the delete marker has none).</summary>
        public static long BackupExtentCount => 11;

        /// <summary>Bytes the backup reports.</summary>
        public static long BackupTotalBytes => 6291703;

        /// <summary>The extent that holds the backup export.</summary>
        public static string BackupExportExtentId => "ext_my36rxz2_JE4TXradcNS";

        /// <summary><c>FormatVersion</c> of the backup export.</summary>
        public static int BackupExportFormatVersion => 1;

        /// <summary>Number of shard files in the fixture's volume.</summary>
        public static int ShardFileCount => 14;

        /// <summary>Version 1 of <c>reports/2026/q1.txt</c>, noncurrent.</summary>
        public static StringVersion Q1Draft1 { get; } = Text("reports/2026/q1.txt", "00my36rbgd6w7ixenhqxms3t1o1fprbl", "ext_my36rbgd_a7dP4u4q7hk", false,
            "first quarter report (draft 1)", "text/plain", "351d69a15788ba64210fd2c8d687967247d25031399469522cceacbac0b09f24", "wBcSKP0CO7o=");

        /// <summary>Version 2 of <c>reports/2026/q1.txt</c>, noncurrent.</summary>
        public static StringVersion Q1Draft2 { get; } = Text("reports/2026/q1.txt", "00my36rbhr507ndc3on3pcuv24ecdyht", "ext_my36rbhr_k0BR1UXhoqj", false,
            "first quarter report (draft 2)", "text/plain", "99e4db339f87743724a66336a8d6db55f0447c28fc526a0538a21feb4a64502b", "fVXP/DFTyWo=");

        /// <summary>Version 3 of <c>reports/2026/q1.txt</c>, current.</summary>
        public static StringVersion Q1Final { get; } = Text("reports/2026/q1.txt", "00my36rbiaacp5yyx801votcpagnxtjh", "ext_my36rbia_fds6ZXWjKTR", true,
            "first quarter report (final)", "text/plain", "7c3409386173011e68ecdd97187d809123576e238839994fa45a97f50df68560", "aCMUZv7BcuY=");

        /// <summary><c>reports/2026/q2.txt</c>, with a content type that has a parameter.</summary>
        public static StringVersion Q2 { get; } = Text("reports/2026/q2.txt", "00my36rbipd9sk0vl8x9j850b5r2jmoy", "ext_my36rbip_y0Fx9HwkEGN", true,
            "second quarter report", "text/plain; charset=utf-8", "052058bae64c3a57da18056d6c95ce4e2c97ee294252646fd3c538e17e257a4e", "Szvi85mIOI4=");

        /// <summary><c>config/app.json</c>: labels, tags, a metadata object, user metadata, and content headers.</summary>
        public static StringVersion AppConfig { get; } = new StringVersion
        {
            Key = "config/app.json",
            VersionId = "00my36rbj674xx00fgpydl6n0is8tmlw",
            ExtentId = "ext_my36rbj6_NWBO33dietb",
            IsLatest = true,
            Text = "{\"feature\":\"legacy\",\"enabled\":true}",
            SizeBytes = 35,
            ContentType = "application/json",
            Sha256 = "575e06c3bc852b54f80b8812ab5bdeb054050423fb736a0ec0c217a05126b3ee",
            Md5 = "39cfc3b0cf490c4c757538046f6b9456",
            ChecksumValue = "wtA2Bf1f5GE=",
            Labels = new List<string> { "config", "production" },
            Tags = new Dictionary<string, string> { { "env", "prod" }, { "owner", "platform" } },
            MetadataObjectJson = "{\"pipeline\":\"ingest\",\"revision\":3}",
            UserMetadata = new Dictionary<string, string> { { "author", "fixture-bot" }, { "mtime", "1766678400" } },
            ContentDisposition = "attachment; filename=\"app.json\"",
            CacheControl = "max-age=3600"
        };

        /// <summary><c>archive/keep-forever.txt</c>, which expires at the end of 2099.</summary>
        public static StringVersion KeepForever { get; } = WithExpiry(Text("archive/keep-forever.txt", "00my36rbjl7k9m7vuxfszuk2dxkckf25", "ext_my36rbjl_8KXr9NumabJ", true,
            "kept until the end of 2099", "text/plain", "9819347ef8b45c8b3c22cd1b909843eca0877255e5bbb4f72bdf86b3f9e87d28", "fXHCNRp++LQ="),
            new DateTime(2099, 12, 31, 23, 59, 59, DateTimeKind.Utc));

        /// <summary><c>drafts/discarded.txt</c> before its delete, noncurrent.</summary>
        public static StringVersion DiscardedDraft { get; } = Text("drafts/discarded.txt", "00my36rbjyyvn4xccq13grojaxjk1wo4", "ext_my36rbjy_Qe7Fg0inM7x", false,
            "this draft was deleted", "text/plain", "d5489d26d78337c4095583ad1204cb9ae4b6713e4f8a5809c19e18ebe83aaf66", "egU3K0TmgC8=");

        /// <summary>The delete marker of <c>drafts/discarded.txt</c>, its latest version.</summary>
        public static StringVersion DiscardedMarker { get; } = new StringVersion
        {
            Key = "drafts/discarded.txt",
            VersionId = "00my36rbkh19k6mnhuqrylysgsx3yarq",
            ExtentId = "ext_my36rbkh_fBEMA4opKiH",
            IsLatest = true,
            IsDeleteMarker = true,
            SizeBytes = 0
        };

        /// <summary><c>media/blob.bin</c>, uploaded over S3 in two parts. Its bytes are <see cref="BlobContent"/>.</summary>
        public static StringVersion Blob { get; } = new StringVersion
        {
            Key = "media/blob.bin",
            VersionId = "00my36rpb0u343ebsj6xc2qfok7d8qf9",
            ExtentId = "ext_my36rpb0_mtS1Ntwp3me",
            IsLatest = true,
            SizeBytes = 6291456,
            ContentType = "application/octet-stream",
            Sha256 = "106afac658937122dab4f509c208e412071b3fa205d068ba4f1921d044420995",
            Md5 = "89020f91a3463b8f9e87b8bc45190064",
            Etag = "b7f87509e13976fc66b1bea55d3969a2-2",
            ChecksumValue = "l8Bxb06AlhA=",
            UserMetadata = new Dictionary<string, string> { { "source", "multipart" }, { "parts", "2" } },
            PartSizes = new List<long> { 5242880, 1048576 }
        };

        /// <summary>
        /// Every version of the docs container, each key's history oldest first. Latest versions have
        /// <see cref="StringVersion.IsLatest"/> set; the latest of <c>drafts/discarded.txt</c> is a delete marker.
        /// </summary>
        public static IReadOnlyList<StringVersion> DocsVersions { get; } = new List<StringVersion>
        {
            Q1Draft1, Q1Draft2, Q1Final, Q2, AppConfig, KeepForever, DiscardedDraft, DiscardedMarker, Blob
        };

        /// <summary>The live objects of the docs container (the latest version of each key that is not a delete marker).</summary>
        public static IReadOnlyList<StringVersion> DocsCurrent { get; } = new List<StringVersion> { Q1Final, Q2, AppConfig, KeepForever, Blob };

        /// <summary>Versions of each key in the docs container, delete markers included.</summary>
        public static IReadOnlyDictionary<string, int> DocsVersionCounts { get; } = new Dictionary<string, int>
        {
            { "reports/2026/q1.txt", 3 },
            { "reports/2026/q2.txt", 1 },
            { "config/app.json", 1 },
            { "archive/keep-forever.txt", 1 },
            { "drafts/discarded.txt", 2 },
            { "media/blob.bin", 1 }
        };

        /// <summary>The RESP string in the cache container (an extent, version id <c>null</c>).</summary>
        public static StringVersion CacheGreeting { get; } = new StringVersion
        {
            Key = "session:greeting",
            VersionId = "null",
            ExtentId = "ext_my36rtc4_FxZqwCdgaNG",
            IsLatest = true,
            Text = "hello from 0.6.0",
            SizeBytes = 16
        };

        /// <summary>Key of the RESP hash.</summary>
        public static string CacheHashKey => "user:1001";

        /// <summary>Live extent of the RESP hash in the dump.</summary>
        public static string CacheHashExtentId => "ext_my36rtli_cJyUBWAlIjl";

        /// <summary>Snapshot extent of the RESP hash that the backup references.</summary>
        public static string CacheHashSnapshotExtentId => "ext_my36rxnk_SpQHpRbreft";

        /// <summary>Fields of the RESP hash, in the order they were set.</summary>
        public static IReadOnlyList<KeyValuePair<string, string>> CacheHashFields { get; } = new List<KeyValuePair<string, string>>
        {
            new KeyValuePair<string, string>("name", "Ada"),
            new KeyValuePair<string, string>("role", "admin"),
            new KeyValuePair<string, string>("visits", "42")
        };

        /// <summary>Key of the RESP list.</summary>
        public static string CacheListKey => "queue:jobs";

        /// <summary>Live extent of the RESP list in the dump.</summary>
        public static string CacheListExtentId => "ext_my36rts7_LGaRaFXcsnv";

        /// <summary>Snapshot extent of the RESP list that the backup references.</summary>
        public static string CacheListSnapshotExtentId => "ext_my36rxyf_QYenASxlxc6";

        /// <summary>Items of the RESP list, head first.</summary>
        public static IReadOnlyList<string> CacheListItems { get; } = new List<string> { "job-1", "job-2", "job-3" };

        #endregion

        #region Private-Members

        private static readonly string _SqlResource = "Fixtures/v060/pepperx_v060.sql";
        private static readonly string _StoragePrefix = "Fixtures/v060/storage/";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Create a fresh database and load the v0.6.0 dump into it. The 0.7.0 migrations run when a driver is
        /// initialized over it (<see cref="MetadataDatabaseDriverFactory.CreateAndInitializeAsync"/>).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The database name (drop it with <see cref="PostgresTestFixture.DropDatabaseAsync"/>).</returns>
        public static async Task<string> CreateDatabaseAsync(CancellationToken token = default)
        {
            string dbName = await PostgresTestFixture.CreateDatabaseAsync(token).ConfigureAwait(false);
            string sql = ReadText(_SqlResource);
            await using (NpgsqlConnection conn = new NpgsqlConnection(ConnectionString(dbName)))
            {
                await conn.OpenAsync(token).ConfigureAwait(false);
                await using (NpgsqlCommand cmd = new NpgsqlCommand(sql, conn))
                {
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }
            return dbName;
        }

        /// <summary>
        /// Extract the fixture's volume into a new storage root, at <c>&lt;root&gt;/volume</c>.
        /// </summary>
        /// <returns>The storage root (remove it with <see cref="StorageTestHelper.Cleanup"/>).</returns>
        public static string ExtractStorage()
        {
            string root = StorageTestHelper.NewRoot();
            Assembly assembly = typeof(V060Fixture).Assembly;
            foreach (string name in assembly.GetManifestResourceNames())
            {
                string normalized = name.Replace('\\', '/');
                if (!normalized.StartsWith(_StoragePrefix, StringComparison.Ordinal)) continue;
                string relative = normalized.Substring(_StoragePrefix.Length);
                string path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using (Stream source = OpenResource(name))
                using (FileStream target = File.Create(path))
                {
                    source.CopyTo(target);
                }
            }
            return root;
        }

        /// <summary>
        /// Start a Durable service stack over a database loaded with <see cref="CreateDatabaseAsync"/> and a root from
        /// <see cref="ExtractStorage"/>. The storage node of the root opens the fixture's volume, whose label names
        /// <see cref="StorageNodeId"/>, the storage node the dump knows.
        /// </summary>
        /// <param name="driver">Database driver, initialized (and so migrated) over the fixture's database.</param>
        /// <param name="root">Storage root.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The stack. The caller disposes it.</returns>
        public static Task<ServiceStack> StartStackAsync(IMetadataDatabaseDriver driver, string root, CancellationToken token = default)
        {
            return ServiceStack.CreateAsync(driver, root, DeleteCoordinationModeEnum.Cluster, null, token);
        }

        /// <summary>
        /// A backup service over a stack, as the server wires it.
        /// </summary>
        /// <param name="stack">Stack.</param>
        /// <param name="snapshots">Structured snapshot writer, for example <c>DurableTestHelper.Writer(stack, 3600)</c>. The caller disposes it.</param>
        /// <returns>Backup service.</returns>
        public static BackupService CreateBackupService(ServiceStack stack, StructuredSnapshotWriter snapshots)
        {
            if (stack == null) throw new ArgumentNullException(nameof(stack));
            if (snapshots == null) throw new ArgumentNullException(nameof(snapshots));
            return new BackupService(stack.Db, stack.Storage, stack.Settings, stack.Containers, stack.Deletes, stack.Cache, snapshots, stack.Events, stack.NodeId);
        }

        /// <summary>
        /// The bytes of <see cref="Blob"/>: part 1 is 5 MiB of <c>((i * 31 + 7) ^ (i &gt;&gt; 8)) &amp; 0xff</c>, part 2 is
        /// 1 MiB of <c>((i * 17 + 3) ^ (i &gt;&gt; 10)) &amp; 0xff</c>, each counting from zero.
        /// </summary>
        /// <returns>6291456 bytes with SHA-256 <c>106afac6...0995</c>.</returns>
        public static byte[] BlobContent()
        {
            byte[] bytes = new byte[6291456];
            int first = 5242880;
            for (int i = 0; i < first; i++) bytes[i] = (byte)(((i * 31 + 7) ^ (i >> 8)) & 0xff);
            for (int i = 0; i < bytes.Length - first; i++) bytes[first + i] = (byte)(((i * 17 + 3) ^ (i >> 10)) & 0xff);
            return bytes;
        }

        /// <summary>
        /// The expected bytes of a string version: its text in UTF-8, the blob, or none for a delete marker.
        /// </summary>
        /// <param name="version">Version.</param>
        /// <returns>Bytes.</returns>
        public static byte[] ContentOf(StringVersion version)
        {
            if (version == null) throw new ArgumentNullException(nameof(version));
            if (version.IsDeleteMarker) return Array.Empty<byte>();
            if (version.Text != null) return Encoding.UTF8.GetBytes(version.Text);
            if (String.Equals(version.Key, Blob.Key, StringComparison.Ordinal)) return BlobContent();
            throw new InvalidOperationException("No content recorded for " + version.Key + ".");
        }

        /// <summary>
        /// Build a connection string for a test database.
        /// </summary>
        /// <param name="dbName">Database name.</param>
        /// <returns>Connection string.</returns>
        public static string ConnectionString(string dbName)
        {
            return "Host=" + TestEnvironment.Host + ";Port=" + TestEnvironment.Port + ";Database=" + dbName +
                ";Username=" + TestEnvironment.User + ";Password=" + TestEnvironment.Password + ";";
        }

        #endregion

        #region Private-Methods

        private static StringVersion Text(string key, string versionId, string extentId, bool isLatest, string text, string contentType, string sha256, string checksumValue)
        {
            return new StringVersion
            {
                Key = key,
                VersionId = versionId,
                ExtentId = extentId,
                IsLatest = isLatest,
                Text = text,
                SizeBytes = Encoding.UTF8.GetByteCount(text),
                ContentType = contentType,
                Sha256 = sha256,
                ChecksumValue = checksumValue
            };
        }

        private static StringVersion WithExpiry(StringVersion version, DateTime expiresUtc)
        {
            version.ExpiresUtc = expiresUtc;
            return version;
        }

        private static string ReadText(string resource)
        {
            using (Stream stream = OpenResource(resource))
            using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
            {
                return reader.ReadToEnd();
            }
        }

        private static Stream OpenResource(string resource)
        {
            Assembly assembly = typeof(V060Fixture).Assembly;
            Stream? stream = assembly.GetManifestResourceStream(resource);
            if (stream != null) return stream;

            // Resource names keep the separator of the machine that built them.
            foreach (string name in assembly.GetManifestResourceNames())
            {
                if (String.Equals(name.Replace('\\', '/'), resource, StringComparison.Ordinal))
                {
                    Stream? found = assembly.GetManifestResourceStream(name);
                    if (found != null) return found;
                }
            }
            throw new FileNotFoundException("Fixture resource not found: " + resource);
        }

        #endregion

        #region Public-Classes

        /// <summary>
        /// One version of a string object in the fixture, as v0.6.0 reported it.
        /// </summary>
        public sealed class StringVersion
        {
            /// <summary>Key.</summary>
            public string Key { get; set; } = String.Empty;

            /// <summary>Version id; the string <c>null</c> in the unversioned container.</summary>
            public string VersionId { get; set; } = "null";

            /// <summary>Extent id in the dump and in the backup export.</summary>
            public string ExtentId { get; set; } = String.Empty;

            /// <summary>The key's latest version.</summary>
            public bool IsLatest { get; set; } = false;

            /// <summary>A delete marker, with no content.</summary>
            public bool IsDeleteMarker { get; set; } = false;

            /// <summary>The content as UTF-8 text, or null when it is binary (see <see cref="ContentOf"/>) or a delete marker.</summary>
            public string? Text { get; set; } = null;

            /// <summary>Size in bytes.</summary>
            public long SizeBytes { get; set; } = 0;

            /// <summary>Content type, or null.</summary>
            public string? ContentType { get; set; } = null;

            /// <summary>SHA-256 of the content, lowercase hex, or null for a value v0.6.0 did not report one for.</summary>
            public string? Sha256 { get; set; } = null;

            /// <summary>MD5 of the content, lowercase hex, where recorded.</summary>
            public string? Md5 { get; set; } = null;

            /// <summary>S3 ETag without quotes, where it is not the MD5 (a multipart upload).</summary>
            public string? Etag { get; set; } = null;

            /// <summary>Full-object CRC64NVME checksum in base64, where the write computed one.</summary>
            public string? ChecksumValue { get; set; } = null;

            /// <summary>Labels.</summary>
            public List<string> Labels { get; set; } = new List<string>();

            /// <summary>Tags.</summary>
            public Dictionary<string, string> Tags { get; set; } = new Dictionary<string, string>();

            /// <summary>The metadata object as compact JSON, or null.</summary>
            public string? MetadataObjectJson { get; set; } = null;

            /// <summary>User metadata (<c>x-pepperx-user-*</c>, S3 <c>x-amz-meta-*</c>).</summary>
            public Dictionary<string, string> UserMetadata { get; set; } = new Dictionary<string, string>();

            /// <summary><c>Content-Disposition</c>, or null.</summary>
            public string? ContentDisposition { get; set; } = null;

            /// <summary><c>Cache-Control</c>, or null.</summary>
            public string? CacheControl { get; set; } = null;

            /// <summary>Expiry, or null.</summary>
            public DateTime? ExpiresUtc { get; set; } = null;

            /// <summary>Part sizes of a multipart upload, or null.</summary>
            public List<long>? PartSizes { get; set; } = null;
        }

        #endregion
    }
}
