namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// T-DMG-01 to T-DMG-15: migration 7 (native data types) on a fresh database and on the committed v0.1.4
    /// fixture, its idempotency, every new column and table, and existing data after the migration. Also the
    /// version bump on every extents write path (M7-02).
    /// </summary>
    public static class DurableSchemaSuite
    {
        private const string SuiteId = "DurableSchema";

        /// <summary>
        /// The newest migration version (migration 8, object versioning, follows migration 7).
        /// </summary>
        private static readonly int LatestVersion = LatestMigrationVersion();

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: SuiteId,
                displayName: "Durable schema (migration 7)",
                cases: new List<TestCaseDescriptor>
                {
                    Case("T-DMG-01", "Migration 7 applies on a fresh database", async ct =>
                    {
                        await WithFreshAsync(async (dbName, conn) =>
                        {
                            Check.Equal(LatestVersion, Convert.ToInt32(await Scalar(conn, "SELECT max(version) FROM schema_migrations;", ct)), "schema at the latest version");
                            Check.Equal("Native data types", (string)(await Scalar(conn, "SELECT description FROM schema_migrations WHERE version = 7;", ct))!, "v7 description");
                            foreach (string table in AllNewTables())
                            {
                                Check.True(await TableExistsAsync(conn, table, ct), table + " exists");
                            }
                        }, ct);
                    }),

                    Case("T-DMG-02", "Migration 7 applies on the committed v0.1.4 fixture", async ct =>
                    {
                        string dbName = await V014Fixture.CreateDatabaseAsync(ct);
                        try
                        {
                            await using (NpgsqlConnection conn = await OpenAsync(dbName, ct))
                            {
                                Check.Equal(6, Convert.ToInt32(await Scalar(conn, "SELECT max(version) FROM schema_migrations;", ct)), "fixture starts at v6");
                                Check.False(await ColumnExistsAsync(conn, "extents", "value_type", ct), "fixture has no value_type yet");
                            }

                            await using (IMetadataDatabaseDriver driver = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(dbName), null, ct))
                            {
                                Check.Equal((long)V014Fixture.ActiveExtentCount, await driver.Extents.CountActiveAsync(null, ct), "every fixture object still active");
                            }

                            await using (NpgsqlConnection conn = await OpenAsync(dbName, ct))
                            {
                                Check.Equal(LatestVersion, Convert.ToInt32(await Scalar(conn, "SELECT max(version) FROM schema_migrations;", ct)), "fixture now at the latest version");
                                foreach (string table in AllNewTables()) Check.True(await TableExistsAsync(conn, table, ct), table + " exists on the fixture");
                                Check.Equal(0L, (long)(await Scalar(conn, "SELECT count(*) FROM extents WHERE value_type <> 0 OR version <> 0 OR member_count <> 0 OR member_bytes <> 0 OR snapshot_utc IS NOT NULL OR encoding_hint IS NOT NULL;", ct))!, "existing rows take the defaults");
                            }
                        }
                        finally
                        {
                            await PostgresTestFixture.DropDatabaseAsync(dbName, ct);
                        }
                    }),

                    Case("T-DMG-02B", "Nodes starting together on an empty database take turns: every start succeeds and each migration is applied once", async ct =>
                    {
                        string dbName = await PostgresTestFixture.CreateDatabaseAsync(ct);
                        try
                        {
                            List<Task> starts = new List<Task>();
                            for (int i = 0; i < 8; i++)
                            {
                                starts.Add(Task.Run(async () =>
                                {
                                    await using (IMetadataDatabaseDriver driver = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(dbName), null, ct)) { }
                                }, ct));
                            }

                            await Task.WhenAll(starts);
                            await using (NpgsqlConnection conn = await OpenAsync(dbName, ct))
                            {
                                Check.Equal((long)PepperX.Core.Database.Postgresql.PostgresqlMigrations.All().Count, (long)(await Scalar(conn, "SELECT count(*) FROM schema_migrations;", ct))!, "each migration once");
                                Check.Equal(0L, (long)(await Scalar(conn, "SELECT count(*) FROM pg_locks l JOIN pg_database d ON d.oid = l.database WHERE l.locktype = 'advisory' AND d.datname = current_database();", ct))!, "the lock is released");
                            }
                        }
                        finally
                        {
                            await PostgresTestFixture.DropDatabaseAsync(dbName, ct);
                        }
                    }),

                    Case("T-DMG-02C", "Migrations 11 to 13 belong to 0.4.0: they are left out here, and the later ones keep their numbers", async ct =>
                    {
                        await WithFreshAsync(async (dbName, conn) =>
                        {
                            Check.Equal("1,2,3,4,5,6,7,8,9,10,14,15,16,17", (string)(await Scalar(conn, "SELECT string_agg(version::text, ',' ORDER BY version) FROM schema_migrations;", ct))!, "applied migrations");
                        }, ct);
                    }),

                    Case("T-DMG-03", "A second start is a no-op", async ct =>
                    {
                        await WithFreshAsync(async (dbName, conn) =>
                        {
                            DateTime applied = (DateTime)(await Scalar(conn, "SELECT applied_utc FROM schema_migrations WHERE version = 7;", ct))!;
                            await using (IMetadataDatabaseDriver again = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(dbName), null, ct)) { }
                            Check.Equal((long)PepperX.Core.Database.Postgresql.PostgresqlMigrations.All().Count, (long)(await Scalar(conn, "SELECT count(*) FROM schema_migrations;", ct))!, "no migration recorded twice");
                            DateTime after = (DateTime)(await Scalar(conn, "SELECT applied_utc FROM schema_migrations WHERE version = 7;", ct))!;
                            Check.Equal(applied, after, "v7 not re-applied");

                            // The statements themselves are idempotent too: replaying them changes nothing.
                            foreach (SchemaMigration m in PepperX.Core.Database.Postgresql.PostgresqlMigrations.All())
                            {
                                if (m.Version < 7) continue;
                                await using (NpgsqlTransaction tx = await conn.BeginTransactionAsync(ct))
                                {
                                    foreach (string statement in m.Statements) await Exec(conn, statement, ct);
                                    await tx.CommitAsync(ct);
                                }
                            }
                        }, ct);
                    }),

                    Case("T-DMG-04", "extents gains value_type, version, member_count, member_bytes, snapshot_utc, encoding_hint", async ct =>
                    {
                        await WithFreshAsync(async (dbName, conn) =>
                        {
                            await AssertColumnsAsync(conn, "extents", ct,
                                "value_type:smallint:NO:0", "version:bigint:NO:0", "member_count:bigint:NO:0", "member_bytes:bigint:NO:0",
                                "snapshot_utc:timestamp with time zone:YES:", "encoding_hint:character varying:YES:");
                            Check.True(await IndexExistsAsync(conn, "ix_extents_snapshot_stale", ct), "stale-snapshot partial index");
                        }, ct);
                    }),

                    Case("T-DMG-16", "Migration 8 adds the object versioning columns, sequence, and index", async ct =>
                    {
                        await WithFreshAsync(async (dbName, conn) =>
                        {
                            Check.Equal("Object versioning", (string)(await Scalar(conn, "SELECT description FROM schema_migrations WHERE version = 8;", ct))!, "v8 description");
                            await AssertColumnsAsync(conn, "containers", ct,
                                "versioning_state:character varying:NO:'Unversioned'", "noncurrent_version_expiration_days:integer:YES:",
                                "newer_noncurrent_versions:integer:YES:", "expired_object_delete_marker_cleanup:boolean:NO:false",
                                "noncurrent_version_count:bigint:NO:0", "noncurrent_bytes:bigint:NO:0", "delete_marker_count:bigint:NO:0");
                            await AssertColumnsAsync(conn, "extents", ct,
                                "version_id:character varying:NO:'null'", "version_seq:bigint:NO:nextval('extents_version_seq'",
                                "is_delete_marker:boolean:NO:false", "noncurrent_since_utc:timestamp with time zone:YES:");
                            Check.True(await IndexExistsAsync(conn, "ix_extents_versions", ct), "version lookup index");
                        }, ct);
                    }),

                    Case("T-DMG-05", "hash_fields: columns, key, cascade, and expiry index", async ct =>
                    {
                        await WithFreshAsync(async (dbName, conn) =>
                        {
                            await AssertColumnsAsync(conn, "hash_fields", ct, "extent_id:character varying:NO:", "field:bytea:NO:", "value:bytea:NO:", "expires_utc:timestamp with time zone:YES:");
                            await AssertPrimaryKeyAsync(conn, "hash_fields", ct, "extent_id", "field");
                            await AssertCascadeAsync(conn, "hash_fields", "extents", ct);
                            Check.True(await IndexExistsAsync(conn, "ix_hash_fields_expiry", ct), "field expiry index");
                        }, ct);
                    }),

                    Case("T-DMG-06", "list_items and set_members: columns, keys, cascade", async ct =>
                    {
                        await WithFreshAsync(async (dbName, conn) =>
                        {
                            await AssertColumnsAsync(conn, "list_items", ct, "extent_id:character varying:NO:", "position:bigint:NO:", "value:bytea:NO:");
                            await AssertPrimaryKeyAsync(conn, "list_items", ct, "extent_id", "position");
                            await AssertCascadeAsync(conn, "list_items", "extents", ct);
                            await AssertColumnsAsync(conn, "set_members", ct, "extent_id:character varying:NO:", "member:bytea:NO:", "expires_utc:timestamp with time zone:YES:");
                            await AssertPrimaryKeyAsync(conn, "set_members", ct, "extent_id", "member");
                            Check.True(await IndexExistsAsync(conn, "ix_set_members_expiry", ct), "member expiry index");
                            Check.True(await IndexExistsAsync(conn, "ix_set_members_expiring", ct), "per-set expiring member index");
                            await AssertCascadeAsync(conn, "set_members", "extents", ct);
                        }, ct);
                    }),

                    Case("T-DMG-07", "zset_members: columns, key, cascade, order index", async ct =>
                    {
                        await WithFreshAsync(async (dbName, conn) =>
                        {
                            await AssertColumnsAsync(conn, "zset_members", ct, "extent_id:character varying:NO:", "member:bytea:NO:", "score:double precision:NO:");
                            await AssertPrimaryKeyAsync(conn, "zset_members", ct, "extent_id", "member");
                            await AssertCascadeAsync(conn, "zset_members", "extents", ct);
                            Check.True(await IndexExistsAsync(conn, "ix_zset_order", ct), "order index");
                            string def = (string)(await Scalar(conn, "SELECT indexdef FROM pg_indexes WHERE indexname = 'ix_zset_order';", ct))!;
                            Check.True(def.Contains("(extent_id, score, member)"), "order index columns: " + def);
                        }, ct);
                    }),

                    Case("T-DMG-08", "Stream tables: columns, keys, cascades", async ct =>
                    {
                        await WithFreshAsync(async (dbName, conn) =>
                        {
                            await AssertColumnsAsync(conn, "stream_entries", ct, "extent_id:character varying:NO:", "id_ms:bigint:NO:", "id_seq:bigint:NO:", "fields:bytea:NO:");
                            await AssertPrimaryKeyAsync(conn, "stream_entries", ct, "extent_id", "id_ms", "id_seq");
                            await AssertColumnsAsync(conn, "stream_meta", ct, "last_id_ms:bigint:NO:", "last_id_seq:bigint:NO:", "max_deleted_ms:bigint:NO:", "max_deleted_seq:bigint:NO:", "entries_added:bigint:NO:0");
                            await AssertPrimaryKeyAsync(conn, "stream_meta", ct, "extent_id");
                            await AssertColumnsAsync(conn, "stream_groups", ct, "name:bytea:NO:", "last_delivered_ms:bigint:NO:", "last_delivered_seq:bigint:NO:", "entries_read:bigint:YES:");
                            await AssertPrimaryKeyAsync(conn, "stream_groups", ct, "extent_id", "name");
                            await AssertColumnsAsync(conn, "stream_consumers", ct, "group_name:bytea:NO:", "name:bytea:NO:", "seen_utc:timestamp with time zone:NO:", "active_utc:timestamp with time zone:YES:");
                            await AssertPrimaryKeyAsync(conn, "stream_consumers", ct, "extent_id", "group_name", "name");
                            await AssertColumnsAsync(conn, "stream_pending", ct, "group_name:bytea:NO:", "id_ms:bigint:NO:", "id_seq:bigint:NO:", "consumer:bytea:NO:", "delivered_unix_ms:bigint:NO:", "delivery_count:bigint:NO:1");
                            await AssertPrimaryKeyAsync(conn, "stream_pending", ct, "extent_id", "group_name", "id_ms", "id_seq");
                            foreach (string t in new string[] { "stream_entries", "stream_meta", "stream_groups" }) await AssertCascadeAsync(conn, t, "extents", ct);
                            await AssertCascadeAsync(conn, "stream_consumers", "stream_groups", ct);
                            await AssertCascadeAsync(conn, "stream_pending", "stream_consumers", ct);
                            Check.True(await IndexExistsAsync(conn, "ix_stream_pending_consumer", ct), "pending-by-consumer index");
                        }, ct);
                    }),

                    Case("T-DMG-09", "JSON and probabilistic tables", async ct =>
                    {
                        await WithFreshAsync(async (dbName, conn) =>
                        {
                            await AssertColumnsAsync(conn, "json_documents", ct, "extent_id:character varying:NO:", "document:bytea:NO:");
                            await AssertPrimaryKeyAsync(conn, "json_documents", ct, "extent_id");
                            await AssertColumnsAsync(conn, "sketch_meta", ct, "kind:smallint:NO:", "parameters:jsonb:NO:", "counters:jsonb:NO:", "page_size_bytes:integer:NO:1048576");
                            await AssertColumnsAsync(conn, "sketch_pages", ct, "page_number:integer:NO:", "page:bytea:NO:");
                            await AssertPrimaryKeyAsync(conn, "sketch_pages", ct, "extent_id", "page_number");
                            foreach (string t in new string[] { "json_documents", "sketch_meta", "sketch_pages" }) await AssertCascadeAsync(conn, t, "extents", ct);
                        }, ct);
                    }),

                    Case("T-DMG-10", "Time series and vector set tables", async ct =>
                    {
                        await WithFreshAsync(async (dbName, conn) =>
                        {
                            await AssertColumnsAsync(conn, "ts_samples", ct, "ts:bigint:NO:", "value:double precision:NO:");
                            await AssertPrimaryKeyAsync(conn, "ts_samples", ct, "extent_id", "ts");
                            await AssertColumnsAsync(conn, "ts_meta", ct, "retention_ms:bigint:NO:0", "duplicate_policy:character varying:YES:");
                            await AssertColumnsAsync(conn, "ts_labels", ct, "container_id:character varying:NO:", "name:text:NO:", "value:text:NO:");
                            Check.True(await IndexExistsAsync(conn, "ix_ts_labels_lookup", ct), "label lookup index");
                            await AssertColumnsAsync(conn, "ts_rules", ct, "source_extent_id:character varying:NO:", "destination_key:bytea:NO:", "aggregator:character varying:NO:", "bucket_duration_ms:bigint:NO:", "alignment_ms:bigint:NO:0");
                            await AssertColumnsAsync(conn, "vset_meta", ct, "dimensions:integer:NO:", "quantization:character varying:NO:", "m:integer:NO:16");
                            await AssertColumnsAsync(conn, "vset_elements", ct, "element:bytea:NO:", "vector:bytea:NO:", "attributes:bytea:YES:");
                            await AssertPrimaryKeyAsync(conn, "vset_elements", ct, "extent_id", "element");
                            foreach (string t in new string[] { "ts_samples", "ts_meta", "ts_labels", "ts_rules", "vset_meta", "vset_elements" }) await AssertCascadeAsync(conn, t, "extents", ct);
                        }, ct);
                    }),

                    Case("T-DMG-11", "Query Engine tables", async ct =>
                    {
                        await WithFreshAsync(async (dbName, conn) =>
                        {
                            await AssertColumnsAsync(conn, "search_indexes", ct, "container_id:character varying:NO:", "name:character varying:NO:", "definition:jsonb:NO:", "aliases:ARRAY:NO:");
                            Check.True(await IndexExistsAsync(conn, "ux_search_indexes_name", ct), "index name unique per container");
                            await AssertCascadeAsync(conn, "search_indexes", "containers", ct);
                            await AssertPrimaryKeyAsync(conn, "search_terms", ct, "index_id", "field", "term", "extent_id");
                            await AssertColumnsAsync(conn, "search_terms", ct, "frequency:integer:NO:1", "positions:ARRAY:NO:");
                            foreach (string t in new string[] { "search_terms", "search_numeric", "search_tags", "search_geo", "search_vectors", "search_documents" })
                            {
                                await AssertCascadeAsync(conn, t, "extents", ct);
                                await AssertCascadeAsync(conn, t, "search_indexes", ct);
                            }
                            await AssertCascadeAsync(conn, "search_dictionaries", "containers", ct);
                            await AssertCascadeAsync(conn, "search_synonyms", "search_indexes", ct);
                        }, ct);
                    }),

                    Case("T-DMG-12", "Existing extents read as strings at version 0", async ct =>
                    {
                        await WithFixtureAsync(async (stack, driver) =>
                        {
                            EnumerationResult<Extent> all = await driver.Extents.EnumerateAsync(null, new EnumerationQuery { MaxResults = 100 }, ct);
                            Check.Equal(V014Fixture.ActiveExtentCount, all.Objects.Count, "every fixture object enumerated");
                            foreach (Extent e in all.Objects)
                            {
                                Check.Equal(ValueTypeEnum.String, e.ValueType, e.Key + " is a string");
                                Check.Equal(0L, e.Version, e.Key + " at version 0");
                                Check.Equal(0L, e.MemberCount, e.Key + " member count");
                                Check.True(e.SnapshotUtc == null && e.EncodingHint == null, e.Key + " has no snapshot or hint");
                            }
                        }, ct);
                    }),

                    Case("T-DMG-13", "Existing objects are still readable after migration", async ct =>
                    {
                        await WithFixtureAsync(async (stack, driver) =>
                        {
                            Check.Equal("first quarter report (revised)", await ReadTextAsync(stack, V014Fixture.DocsContainerName, "reports/2026/q1.txt", ct), "replaced REST object");
                            Check.Equal("expires in ten years", await ReadTextAsync(stack, V014Fixture.DocsContainerName, "temp/session-1", ct), "object with a TTL");
                            Check.Equal("42", await ReadTextAsync(stack, V014Fixture.RespContainerName, "counter", ct), "RESP SET value");
                            ObjectMetadata? meta = await stack.Reads.ReadMetadataAsync(V014Fixture.DocsContainerName, "reports/2026/q2.txt", ct);
                            Check.NotNull(meta, "metadata readable");
                            Check.Equal("bob", meta!.Tags["owner"], "tags preserved");
                            Check.Equal(ValueTypeEnum.String, meta.ValueType, "metadata value type");
                            Container? resp = await driver.Containers.ReadByIdAsync(V014Fixture.RespContainerId, ct);
                            Check.Equal(3, resp!.RespDatabaseIndex ?? -1, "RESP index preserved");
                        }, ct);
                    }),

                    Case("T-DMG-14", "Existing objects are still searchable after migration", async ct =>
                    {
                        await WithFixtureAsync(async (stack, driver) =>
                        {
                            EnumerationResult<ObjectMetadata> byLabel = await stack.Search.EnumerateContainerAsync(V014Fixture.DocsContainerName, new EnumerationQuery { Labels = new List<string> { "report" } }, ct);
                            Check.Equal(2, byLabel.Objects.Count, "two reports by label");
                            EnumerationResult<ObjectMetadata> byTag = await stack.Search.EnumerateContainerAsync(V014Fixture.DocsContainerName, new EnumerationQuery { Tags = new Dictionary<string, string> { { "owner", "alice" } } }, ct);
                            Check.Equal(1, byTag.Objects.Count, "one object by tag");
                            Check.Equal("reports/2026/q1.txt", byTag.Objects[0].Key, "tag match key");
                            EnumerationResult<ObjectMetadata> byPrefix = await stack.Search.EnumerateContainerAsync(V014Fixture.DocsContainerName, new EnumerationQuery { Prefix = "reports/" }, ct);
                            Check.Equal(2, byPrefix.Objects.Count, "two by prefix");
                        }, ct);
                    }),

                    Case("T-DMG-15", "Existing objects are still deletable after migration", async ct =>
                    {
                        await WithFixtureAsync(async (stack, driver) =>
                        {
                            Container before = (await driver.Containers.ReadByIdAsync(V014Fixture.DocsContainerId, ct))!;
                            Extent target = (await driver.Extents.ReadActiveAsync(V014Fixture.DocsContainerId, "images/logo.bin", ct))!;
                            Check.True(await stack.Deletes.DeleteAsync(V014Fixture.DocsContainerName, "images/logo.bin", ct), "delete succeeds");
                            Check.True(await driver.Extents.ReadActiveAsync(V014Fixture.DocsContainerId, "images/logo.bin", ct) == null, "gone after delete");
                            Check.False(await stack.Storage.ExistsAsync(target.StorageLocation, ct), "extent file removed");
                            Container after = (await driver.Containers.ReadByIdAsync(V014Fixture.DocsContainerId, ct))!;
                            Check.Equal(before.ObjectCount - 1, after.ObjectCount, "object count released");
                            Check.Equal(before.TotalBytes - 2048, after.TotalBytes, "bytes released");
                        }, ct);
                    }),

                    DbTest.Case(SuiteId, "VersionBumpsOnEveryWritePath", "Every extents write path bumps version (M7-02)", async (driver, ct) =>
                    {
                        Container container = await DbTest.NewContainerAsync(driver, ct);
                        Extent created = await driver.Extents.CreateAsync(DbTest.MakeExtent(container.Id, "k", 10), ct);
                        Check.Equal(1L, created.Version, "create starts at 1");
                        Check.Equal(1L, (await driver.Extents.ReadActiveAsync(container.Id, "k", ct))!.Version, "persisted");

                        Extent replacement = DbTest.MakeExtent(container.Id, "k", 20);
                        await driver.Extents.ReplaceAsync(replacement, ct);
                        long v2 = (await driver.Extents.ReadActiveAsync(container.Id, "k", ct))!.Version;
                        Check.True(v2 > 1, "replace continues the key's version (" + v2 + ")");
                        Check.Equal(v2, replacement.Version, "replace reports the version");

                        ExpiryUpdateResult exp = await driver.Extents.UpdateExpiryAsync(container.Id, "k", DateTime.UtcNow.AddHours(1), ExpiryConditionEnum.Always, null, ct);
                        Check.True(exp.Applied, "expiry applied");
                        long v3 = (await driver.Extents.ReadActiveAsync(container.Id, "k", ct))!.Version;
                        Check.Equal(v2 + 1, v3, "expiry change bumps");
                        Check.Equal(v3, exp.Extent!.Version, "expiry result carries the version");

                        Extent? deleting = await driver.Extents.MarkDeletingAsync(container.Id, "k", ct);
                        Check.Equal(v3 + 1, deleting!.Version, "delete bumps");

                        Extent again = await driver.Extents.CreateAsync(DbTest.MakeExtent(container.Id, "k2", 1), ct);
                        // Well in the past, so the PostgreSQL clock sees it expired whatever its skew from the local clock.
                        await driver.Extents.UpdateExpiryAsync(container.Id, "k2", DateTime.UtcNow.AddSeconds(-60), ExpiryConditionEnum.Always, null, ct);
                        long beforeClaim = (long)(await DurableTestHelper.ScalarAsync(driver, "SELECT version FROM extents WHERE id = @p0;", ct, again.Id))!;
                        Extent fresh = await driver.Extents.CreateAsync(DbTest.MakeExtent(container.Id, "k2", 1), ct);
                        Check.Equal(beforeClaim + 2, fresh.Version, "create over an expired row continues the version");
                    }),

                    DbTest.Case(SuiteId, "NewColumnsRoundTrip", "Converters read and write the new columns", async (driver, ct) =>
                    {
                        Container container = await DbTest.NewContainerAsync(driver, ct);
                        Extent e = DbTest.MakeExtent(container.Id, "typed", 0);
                        e.ValueType = ValueTypeEnum.SortedSet;
                        e.MemberCount = 3;
                        e.MemberBytes = 27;
                        e.EncodingHint = "geo";
                        e.SnapshotUtc = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
                        await driver.Extents.CreateAsync(e, ct);
                        Extent read = (await driver.Extents.ReadByIdAsync(e.Id, ct))!;
                        Check.Equal(ValueTypeEnum.SortedSet, read.ValueType, "value type");
                        Check.Equal(3L, read.MemberCount, "member count");
                        Check.Equal(27L, read.MemberBytes, "member bytes");
                        Check.Equal("geo", read.EncodingHint ?? "", "encoding hint");
                        Check.Equal(e.SnapshotUtc, read.SnapshotUtc, "snapshot time");
                        EnumerationResult<Extent> page = await driver.Extents.EnumerateAsync(container.Id, new EnumerationQuery(), ct);
                        Check.Equal(ValueTypeEnum.SortedSet, page.Objects[0].ValueType, "enumeration maps the value type");
                    })
                });
        }

        #region Private-Methods

        private static int LatestMigrationVersion()
        {
            int latest = 0;
            foreach (SchemaMigration m in PepperX.Core.Database.Postgresql.PostgresqlMigrations.All())
            {
                if (m.Version > latest) latest = m.Version;
            }
            return latest;
        }

        private static TestCaseDescriptor Case(string caseId, string displayName, Func<CancellationToken, Task> body)
        {
            if (!PostgresTestFixture.IsAvailable())
            {
                return new TestCaseDescriptor(SuiteId, caseId, displayName, _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable");
            }
            return new TestCaseDescriptor(SuiteId, caseId, displayName, ct => body(ct));
        }

        private static string[] AllNewTables()
        {
            return new string[]
            {
                "hash_fields", "list_items", "set_members", "zset_members", "stream_entries", "stream_meta", "stream_groups",
                "stream_consumers", "stream_pending", "json_documents", "sketch_pages", "sketch_meta", "ts_samples", "ts_meta",
                "ts_labels", "ts_rules", "vset_elements", "vset_meta", "search_indexes", "search_terms", "search_numeric",
                "search_tags", "search_geo", "search_vectors", "search_documents", "search_dictionaries", "search_synonyms"
            };
        }

        private static async Task WithFreshAsync(Func<string, NpgsqlConnection, Task> body, CancellationToken ct)
        {
            string dbName = await PostgresTestFixture.CreateDatabaseAsync(ct);
            try
            {
                await using (IMetadataDatabaseDriver driver = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(dbName), null, ct)) { }
                await using (NpgsqlConnection conn = await OpenAsync(dbName, ct))
                {
                    await body(dbName, conn);
                }
            }
            finally
            {
                await PostgresTestFixture.DropDatabaseAsync(dbName, ct);
            }
        }

        private static async Task WithFixtureAsync(Func<ServiceStack, IMetadataDatabaseDriver, Task> body, CancellationToken ct)
        {
            string dbName = await V014Fixture.CreateDatabaseAsync(ct);
            string root = V014Fixture.ExtractStorage();
            try
            {
                await using (IMetadataDatabaseDriver driver = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(dbName), null, ct))
                {
                    using (ServiceStack stack = await ServiceStack.CreateAsync(driver, root, DeleteCoordinationModeEnum.Cluster, null, ct))
                    {
                        await body(stack, driver);
                    }
                }
            }
            finally
            {
                StorageTestHelper.Cleanup(root);
                await PostgresTestFixture.DropDatabaseAsync(dbName, ct);
            }
        }

        private static async Task<string> ReadTextAsync(ServiceStack stack, string container, string key, CancellationToken ct)
        {
            ObjectReadHandle? handle = await stack.Reads.ReadAsync(container, key, null, null, ct);
            Check.NotNull(handle, key + " readable");
            await using (handle!)
            using (MemoryStream ms = new MemoryStream())
            {
                await handle!.Payload.CopyToAsync(ms, ct);
                return System.Text.Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        private static async Task<NpgsqlConnection> OpenAsync(string dbName, CancellationToken ct)
        {
            NpgsqlConnection conn = new NpgsqlConnection(V014Fixture.ConnectionString(dbName));
            await conn.OpenAsync(ct);
            return conn;
        }

        private static async Task<object?> Scalar(NpgsqlConnection conn, string sql, CancellationToken ct)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(sql, conn))
            {
                return await cmd.ExecuteScalarAsync(ct);
            }
        }

        private static async Task Exec(NpgsqlConnection conn, string sql, CancellationToken ct)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(sql, conn))
            {
                await cmd.ExecuteNonQueryAsync(ct);
            }
        }

        private static async Task<bool> TableExistsAsync(NpgsqlConnection conn, string table, CancellationToken ct)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT to_regclass(@t) IS NOT NULL;", conn))
            {
                cmd.Parameters.AddWithValue("t", "public." + table);
                return (bool)(await cmd.ExecuteScalarAsync(ct))!;
            }
        }

        private static async Task<bool> ColumnExistsAsync(NpgsqlConnection conn, string table, string column, CancellationToken ct)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT count(*) FROM information_schema.columns WHERE table_name = @t AND column_name = @c;", conn))
            {
                cmd.Parameters.AddWithValue("t", table);
                cmd.Parameters.AddWithValue("c", column);
                return (long)(await cmd.ExecuteScalarAsync(ct))! > 0;
            }
        }

        private static async Task<bool> IndexExistsAsync(NpgsqlConnection conn, string index, CancellationToken ct)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT count(*) FROM pg_indexes WHERE indexname = @i;", conn))
            {
                cmd.Parameters.AddWithValue("i", index);
                return (long)(await cmd.ExecuteScalarAsync(ct))! > 0;
            }
        }

        // Each spec is "column:data_type:is_nullable:default", where an empty default means "no default".
        private static async Task AssertColumnsAsync(NpgsqlConnection conn, string table, CancellationToken ct, params string[] specs)
        {
            foreach (string spec in specs)
            {
                string[] parts = spec.Split(':');
                await using (NpgsqlCommand cmd = new NpgsqlCommand(
                    "SELECT data_type, is_nullable, COALESCE(column_default, '') FROM information_schema.columns WHERE table_name = @t AND column_name = @c;", conn))
                {
                    cmd.Parameters.AddWithValue("t", table);
                    cmd.Parameters.AddWithValue("c", parts[0]);
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(ct))
                    {
                        Check.True(await reader.ReadAsync(ct), table + "." + parts[0] + " exists");
                        Check.Equal(parts[1], reader.GetString(0), table + "." + parts[0] + " type");
                        Check.Equal(parts[2], reader.GetString(1), table + "." + parts[0] + " nullability");
                        string def = reader.GetString(2);
                        if (parts[3].Length == 0 && parts[2] == "YES") Check.Equal("", def, table + "." + parts[0] + " has no default");
                        else if (parts[3].Length > 0) Check.True(def.StartsWith(parts[3], StringComparison.Ordinal), table + "." + parts[0] + " default '" + def + "'");
                    }
                }
            }
        }

        private static async Task AssertPrimaryKeyAsync(NpgsqlConnection conn, string table, CancellationToken ct, params string[] columns)
        {
            List<string> actual = new List<string>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "SELECT a.attname FROM pg_index i JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = ANY(i.indkey) " +
                "WHERE i.indrelid = @t::regclass AND i.indisprimary ORDER BY array_position(i.indkey::int2[], a.attnum);", conn))
            {
                cmd.Parameters.AddWithValue("t", table);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(ct))
                {
                    while (await reader.ReadAsync(ct)) actual.Add(reader.GetString(0));
                }
            }
            Check.Equal(String.Join(",", columns), String.Join(",", actual), table + " primary key");
        }

        private static async Task AssertCascadeAsync(NpgsqlConnection conn, string table, string referenced, CancellationToken ct)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "SELECT count(*) FROM pg_constraint WHERE conrelid = @t::regclass AND confrelid = @r::regclass AND contype = 'f' AND confdeltype = 'c';", conn))
            {
                cmd.Parameters.AddWithValue("t", table);
                cmd.Parameters.AddWithValue("r", referenced);
                Check.True((long)(await cmd.ExecuteScalarAsync(ct))! >= 1, table + " cascades from " + referenced);
            }
        }

        #endregion
    }
}
