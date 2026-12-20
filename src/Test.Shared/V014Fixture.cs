namespace Test.Shared
{
    using System;
    using System.IO;
    using System.Reflection;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Caching;
    using PepperX.Core.Database;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage.Conversion;
    using PepperX.Core.Storage.Distributed;

    /// <summary>
    /// The committed v0.1.4 fixture (<c>Fixtures/v014</c>): a <c>pg_dump --inserts</c> of a database written by a
    /// real v0.1.4 node (schema version 6) and the extent files it wrote. Produced by running the v0.1.4 server
    /// (commit 2bf4dd0) against a fresh database, writing objects over REST and RESP, and dumping it.
    /// </summary>
    public static class V014Fixture
    {
        #region Public-Members

        /// <summary>Id of the fixture's REST container.</summary>
        public static string DocsContainerId => "ctr_mxbf8noz_8ugQMpbo01q";

        /// <summary>Name of the fixture's REST container.</summary>
        public static string DocsContainerName => "legacy-docs";

        /// <summary>Id of the fixture's RESP container (database index 3).</summary>
        public static string RespContainerId => "ctr_mxbf8npg_630xflsgrT1";

        /// <summary>Name of the fixture's RESP container.</summary>
        public static string RespContainerName => "legacy-cache";

        /// <summary>Number of active extents in the fixture.</summary>
        public static int ActiveExtentCount => 6;

        #endregion

        #region Private-Members

        private static readonly string _SqlResource = "Fixtures/v014/pepperx_v014.sql";
        private static readonly string _StoragePrefix = "Fixtures/v014/storage/";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Create a fresh database and load the v0.1.4 dump into it.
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
        /// Extract the fixture's extent files into a new storage root.
        /// </summary>
        /// <returns>The storage root (remove it with <see cref="StorageTestHelper.Cleanup"/>).</returns>
        public static string ExtractStorage()
        {
            string root = StorageTestHelper.NewRoot();
            Assembly assembly = typeof(V014Fixture).Assembly;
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
        /// Convert the fixture's extent files to a storage node below the same root.
        /// </summary>
        /// <param name="driver">Database.</param>
        /// <param name="root">Storage root.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task ConvertAsync(IMetadataDatabaseDriver driver, string root, CancellationToken token = default)
        {
            await using (DistributedExtentStorageDriver storage = await TestStorage.StartDriverAsync(driver, root, "convert", null, token).ConfigureAwait(false))
            {
                ObjectDeleteService deletes = new ObjectDeleteService(driver, storage, new PepperXSettings(), new LocalLockRegistry(), new ContainerCacheManager());
                ConversionReport report = await new StorageConverter(driver, new LegacyDiskReader(root), storage, deletes).ConvertAsync(false, token).ConfigureAwait(false);
                if (report.Damaged.Count > 0) throw new InvalidDataException(report.Damaged[0].Reason);
            }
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
            Assembly assembly = typeof(V014Fixture).Assembly;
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
    }
}
