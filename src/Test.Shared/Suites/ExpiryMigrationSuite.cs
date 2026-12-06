namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.Models;
    using Touchstone.Core;

    /// <summary>
    /// Migration v6 (object expiry) over a database that already holds data written by the previous schema.
    /// </summary>
    public static class ExpiryMigrationSuite
    {
        private const string SuiteId = "ExpiryMigration";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: SuiteId,
                displayName: "Expiry migration",
                cases: new List<TestCaseDescriptor>
                {
                    ExpiryTestHelper.Case(SuiteId, "ExistingDataSurvives", "Existing containers, objects, and uploads survive v6 and never expire", async ct =>
                    {
                        string dbName = await PostgresTestFixture.CreateDatabaseAsync(ct);
                        string connString = "Host=" + TestEnvironment.Host + ";Port=" + TestEnvironment.Port + ";Database=" + dbName +
                            ";Username=" + TestEnvironment.User + ";Password=" + TestEnvironment.Password + ";";
                        try
                        {
                            // Build the v5 schema exactly as a pre-0.1.3 node left it, then write rows into it.
                            await using (NpgsqlConnection conn = new NpgsqlConnection(connString))
                            {
                                await conn.OpenAsync(ct);
                                await Exec(conn, "CREATE TABLE IF NOT EXISTS schema_migrations (version int PRIMARY KEY, description text NOT NULL, applied_utc timestamptz NOT NULL DEFAULT now());", ct);
                                foreach (SchemaMigration migration in PostgresqlMigrations.All())
                                {
                                    if (migration.Version > 5) continue;
                                    foreach (string statement in migration.Statements) await Exec(conn, statement, ct);
                                    await Exec(conn, "INSERT INTO schema_migrations (version, description) VALUES (" + migration.Version + ", 'v" + migration.Version + "');", ct);
                                }

                                await Exec(conn, "INSERT INTO containers (id, name, object_count, total_bytes) VALUES ('ctr_legacy', 'legacy', 1, 3);", ct);
                                await Exec(conn, "INSERT INTO extents (id, container_id, object_key, state, size_bytes, sha256, storage_driver, storage_location) " +
                                    "VALUES ('ext_legacy', 'ctr_legacy', 'old-key', 'Active', 3, '" + new string('0', 64) + "', 'Disk', 'ctr_legacy/00/ext_legacy.pxe');", ct);
                                await Exec(conn, "INSERT INTO multipart_uploads (id, container_id, object_key, expires_utc) VALUES ('mpu_legacy', 'ctr_legacy', 'big', now() + interval '1 day');", ct);
                            }

                            await using (IMetadataDatabaseDriver driver = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(dbName), null, ct))
                            {
                                Container? container = await driver.Containers.ReadByNameAsync("legacy", ct);
                                Check.NotNull(container, "legacy container readable after v6");
                                Check.True(container!.DefaultTtlSeconds == null, "legacy container has no default TTL");
                                Check.Equal(1L, container.ObjectCount, "legacy counters intact");

                                Extent? extent = await driver.Extents.ReadActiveAsync("ctr_legacy", "old-key", ct);
                                Check.NotNull(extent, "legacy object still live");
                                Check.True(extent!.ExpiresUtc == null, "legacy object never expires");
                                Check.Equal(1L, await driver.Extents.CountActiveAsync("ctr_legacy", ct), "legacy object counted live");
                                Check.Equal(0L, await driver.Extents.CountExpiredAsync(null, ct), "nothing expired by the migration");

                                MultipartUpload? upload = await driver.MultipartUploads.ReadUploadAsync("mpu_legacy", ct);
                                Check.NotNull(upload, "legacy upload readable");
                                Check.True(upload!.ObjectTtlSeconds == null && upload.ObjectExpiresUtc == null && !upload.ObjectNoExpiry, "legacy upload carries no object expiry");

                                IReadOnlyList<Extent> claimed = await driver.Extents.ClaimExpiredAsync(100, ct);
                                Check.Equal(0, claimed.Count, "sweeper finds nothing to claim");
                            }

                            // A second initialization is a version-gated no-op.
                            await using (IMetadataDatabaseDriver again = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(dbName), null, ct))
                            {
                                Check.NotNull(await again.Extents.ReadActiveAsync("ctr_legacy", "old-key", ct), "legacy object intact after re-init");
                            }

                            await using (NpgsqlConnection conn = new NpgsqlConnection(connString))
                            {
                                await conn.OpenAsync(ct);
                                await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT count(*) FROM pg_indexes WHERE indexname = 'ix_extents_active_expiry';", conn))
                                {
                                    Check.Equal(1L, (long)(await cmd.ExecuteScalarAsync(ct))!, "partial expiry index created");
                                }
                                await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT max(version) FROM schema_migrations;", conn))
                                {
                                    Check.True((int)(await cmd.ExecuteScalarAsync(ct))! >= 6, "schema at v6 or later");
                                }
                            }
                        }
                        finally
                        {
                            await PostgresTestFixture.DropDatabaseAsync(dbName, ct);
                        }
                    })
                });
        }

        private static async Task Exec(NpgsqlConnection conn, string sql, CancellationToken ct)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(sql, conn))
            {
                await cmd.ExecuteNonQueryAsync(ct);
            }
        }
    }
}
