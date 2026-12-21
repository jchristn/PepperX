namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Data;
    using System.Data.Common;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using Touchstone.Core;

    /// <summary>
    /// W2.8 provider matrix: migrations from empty, a second start, concurrent starts, every column type round trip,
    /// constraints, transactions, and concurrent writes, on the provider <see cref="WardenTestDatabase.Provider"/>
    /// selects.
    /// </summary>
    public static class WardenDatabaseSuite
    {
        /// <summary>
        /// Every table migration 1 creates.
        /// </summary>
        public static readonly string[] Tables = new string[]
        {
            "accounts", "tenants", "admins", "users", "credentials", "authsessions", "userroles", "userroleassignments",
            "userrolemaps", "credentialscopeassignments", "credentialscopeoperations", "credentialscoperesourcetypes",
            "permissions", "permissionresourcetypes", "permissionoperationtypes", "rolepermissionmaps", "auditrecords",
            "requesthistory", "requesthistoryheaders", "requestnonces", "containers", "containerrespindexes", "protectionpolicypublications",
            "backupownership", "snapshotownership", "mcpsessions", "leases", "authzversion"
        };

        /// <summary>
        /// Build the suite for the selected provider.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            string p = WardenTestDatabase.Provider.ToString();
            return new TestSuiteDescriptor(
                suiteId: "WardenDatabase",
                displayName: "Warden database (" + p + ")",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor("WardenDatabase", "MigrateFromEmpty", p + ": a new database gets every table at schema version 4", _ => WithDatabaseAsync(async db =>
                    {
                        Check.Equal(4, db.SchemaVersion, "schema version");
                        foreach (string table in Tables)
                        {
                            DataTable count = await db.ExecuteQueryAsync("SELECT COUNT(*) AS c FROM " + table).ConfigureAwait(false);
                            Check.Equal(0L, RowReader.GetInt64(count.Rows[0], "c"), table + " exists and is empty");
                        }

                        DataTable applied = await db.ExecuteQueryAsync("SELECT COUNT(*) AS c FROM schema_migrations").ConfigureAwait(false);
                        Check.Equal(4L, RowReader.GetInt64(applied.Rows[0], "c"), "four migrations recorded");
                    })),

                    new TestCaseDescriptor("WardenDatabase", "SecondStart", p + ": initializing an existing database changes nothing", async _ =>
                    {
                        DatabaseSettings settings = WardenTestDatabase.NewSettings();
                        try
                        {
                            await using (DatabaseDriverBase first = await WardenTestDatabase.OpenAsync(settings).ConfigureAwait(false))
                            {
                                await InsertTenantAsync(first, "ten_keep", "keep").ConfigureAwait(false);
                            }

                            await using (DatabaseDriverBase second = await WardenTestDatabase.OpenAsync(settings).ConfigureAwait(false))
                            {
                                Check.Equal(4, second.SchemaVersion, "schema version");
                                DataTable applied = await second.ExecuteQueryAsync("SELECT COUNT(*) AS c FROM schema_migrations").ConfigureAwait(false);
                                Check.Equal(4L, RowReader.GetInt64(applied.Rows[0], "c"), "still four migrations recorded");
                                DataTable tenants = await second.ExecuteQueryAsync("SELECT COUNT(*) AS c FROM tenants").ConfigureAwait(false);
                                Check.Equal(1L, RowReader.GetInt64(tenants.Rows[0], "c"), "data kept");
                            }
                        }
                        finally
                        {
                            await WardenTestDatabase.DropAsync(settings).ConfigureAwait(false);
                        }
                    }),

                    new TestCaseDescriptor("WardenDatabase", "UpgradeFromVersion1", p + ": a version 1 database gets the audit details column and keeps its records", async _ =>
                    {
                        DatabaseSettings settings = WardenTestDatabase.NewSettings();
                        try
                        {
                            AuditRecord old = new AuditRecord { EventType = AuditEventTypeEnum.TenantCreated, StatusDescription = "before the upgrade" };
                            await using (DatabaseDriverBase first = await WardenTestDatabase.OpenAsync(settings).ConfigureAwait(false))
                            {
                                await first.AuditRecords.CreateAsync(old).ConfigureAwait(false);
                                await first.ExecuteQueryAsync("ALTER TABLE auditrecords DROP COLUMN details").ConfigureAwait(false);
                                await first.ExecuteQueryAsync("DROP TABLE protectionpolicypublications").ConfigureAwait(false);
                                await first.ExecuteQueryAsync("DROP TABLE snapshotownership").ConfigureAwait(false);
                                await first.ExecuteQueryAsync("DELETE FROM schema_migrations WHERE version >= 2").ConfigureAwait(false);
                            }

                            await using (DatabaseDriverBase second = await WardenTestDatabase.OpenAsync(settings).ConfigureAwait(false))
                            {
                                Check.Equal(4, second.SchemaVersion, "schema version after the upgrade");
                                AuditRecord? kept = await second.AuditRecords.ReadAsync(old.Id).ConfigureAwait(false);
                                Check.Equal("before the upgrade", kept?.StatusDescription, "the record from before the upgrade");
                                Check.True(kept!.Details == null, "it has no details");
                                AuditRecord added = new AuditRecord { EventType = AuditEventTypeEnum.ScriptManaged, Details = new string('x', AuditRecord.MaxDetailsLength + 10) };
                                await second.AuditRecords.CreateAsync(added).ConfigureAwait(false);
                                AuditRecord? read = await second.AuditRecords.ReadAsync(added.Id).ConfigureAwait(false);
                                Check.Equal(AuditRecord.MaxDetailsLength, read?.Details?.Length ?? 0, "details are stored and cut to the limit");
                            }
                        }
                        finally
                        {
                            await WardenTestDatabase.DropAsync(settings).ConfigureAwait(false);
                        }
                    }),

                    new TestCaseDescriptor("WardenDatabase", "ConcurrentStarts", p + ": several replicas starting at once migrate exactly once", async _ =>
                    {
                        if (WardenTestDatabase.Provider == DatabaseTypeEnum.Sqlite) return;
                        DatabaseSettings settings = WardenTestDatabase.NewSettings();
                        List<DatabaseDriverBase> drivers = new List<DatabaseDriverBase>();
                        try
                        {
                            List<Task<DatabaseDriverBase>> starts = new List<Task<DatabaseDriverBase>>();
                            for (int i = 0; i < 4; i++) starts.Add(Task.Run(() => WardenTestDatabase.OpenAsync(settings)));
                            drivers.AddRange(await Task.WhenAll(starts).ConfigureAwait(false));
                            foreach (DatabaseDriverBase d in drivers) Check.Equal(4, d.SchemaVersion, "schema version");
                            DataTable applied = await drivers[0].ExecuteQueryAsync("SELECT COUNT(*) AS c FROM schema_migrations").ConfigureAwait(false);
                            Check.Equal(4L, RowReader.GetInt64(applied.Rows[0], "c"), "four migrations recorded");
                        }
                        finally
                        {
                            foreach (DatabaseDriverBase d in drivers) await d.DisposeAsync().ConfigureAwait(false);
                            await WardenTestDatabase.DropAsync(settings).ConfigureAwait(false);
                        }
                    }),

                    new TestCaseDescriptor("WardenDatabase", "Ownership", p + ": snapshot and backup ownership records are kept once, read, listed by container, and deleted", _ => WithDatabaseAsync(async db =>
                    {
                        foreach (OwnershipKindEnum kind in new OwnershipKindEnum[] { OwnershipKindEnum.Snapshot, OwnershipKindEnum.Backup })
                        {
                            string prefix = kind == OwnershipKindEnum.Snapshot ? "snp_" : "bkp_";
                            OwnershipRecord first = new OwnershipRecord { Kind = kind, ResourceId = prefix + "1", TenantId = "ten_a", ContainerId = "wct_1", ContainerName = "orders", BackendName = "wx-0001" };
                            await db.Ownership.RecordAsync(first).ConfigureAwait(false);
                            OwnershipRecord again = new OwnershipRecord { Kind = kind, ResourceId = prefix + "1", TenantId = "ten_b", ContainerId = "wct_9", ContainerName = "other", BackendName = "wx-0009" };
                            await db.Ownership.RecordAsync(again).ConfigureAwait(false);
                            await db.Ownership.RecordAsync(new OwnershipRecord { Kind = kind, ResourceId = prefix + "2", TenantId = "ten_a", ContainerId = "wct_1", ContainerName = "orders", BackendName = "wx-0001" }).ConfigureAwait(false);
                            await db.Ownership.RecordAsync(new OwnershipRecord { Kind = kind, ResourceId = prefix + "3", TenantId = "ten_a", ContainerId = "wct_2", ContainerName = "orders", BackendName = "wx-0002" }).ConfigureAwait(false);

                            OwnershipRecord? read = await db.Ownership.ReadAsync(kind, prefix + "1").ConfigureAwait(false);
                            Check.Equal("ten_a", read?.TenantId, kind + ": the first owner stays");
                            Check.Equal("wx-0001", read?.BackendName, kind + ": backend name");
                            Check.Equal("orders", read?.ContainerName, kind + ": frontend name");
                            List<OwnershipRecord> containers = await db.Ownership.ListContainersAsync(kind, "ten_a").ConfigureAwait(false);
                            Check.Equal(2, containers.Count, kind + ": one entry per container");
                            Check.Equal(0, (await db.Ownership.ListContainersAsync(kind, "ten_b").ConfigureAwait(false)).Count, kind + ": the other tenant has none");
                            await db.Ownership.DeleteAsync(kind, prefix + "1").ConfigureAwait(false);
                            Check.True(await db.Ownership.ReadAsync(kind, prefix + "1").ConfigureAwait(false) == null, kind + ": deleted");
                        }

                        await db.Tenants.PurgeAuxiliaryAsync("ten_a").ConfigureAwait(false);
                        Check.Equal(0, (await db.Ownership.ListContainersAsync(OwnershipKindEnum.Snapshot, "ten_a").ConfigureAwait(false)).Count, "the tenant purge removes snapshot ownership");
                        Check.Equal(0, (await db.Ownership.ListContainersAsync(OwnershipKindEnum.Backup, "ten_a").ConfigureAwait(false)).Count, "the tenant purge removes backup ownership");
                    })),

                    new TestCaseDescriptor("WardenDatabase", "TypeRoundTrip", p + ": strings, text, integers, doubles, booleans, timestamps, and nulls round trip", _ => WithDatabaseAsync(async db =>
                    {
                        DateTime created = new DateTime(2026, 12, 9, 15, 4, 5, DateTimeKind.Utc).AddTicks(1234560);
                        string body = new string('x', 100000) + " é中";
                        await db.ExecuteAsync(new SqlStatement(
                            "INSERT INTO requesthistory (guid, tenantguid, userguid, principalname, protocol, method, path, url, statuscode, durationms, sourceip, requestbody, requestbodybytes, requestbodytruncated, responsebody, responsebodybytes, responsebodytruncated, completedutc, active, createdutc, lastupdateutc) " +
                            "VALUES (@guid, @tenant, NULL, @principal, @protocol, @method, @path, @url, @status, @duration, @ip, @body, @bytes, @truncated, NULL, @rbytes, @rtruncated, NULL, @active, @created, @updated)")
                            .With("guid", "req_1").With("tenant", "ten_1").With("principal", "Jo O'Brien").With("protocol", "Rest")
                            .With("method", "GET").With("path", "/v1.0/containers").With("url", "http://127.0.0.1:8000/v1.0/containers?x=1")
                            .With("status", 404).With("duration", 12.5).With("ip", "10.0.0.1").With("body", body)
                            .With("bytes", 5000000000L).With("truncated", true).With("rbytes", 0L).With("rtruncated", false)
                            .With("active", true).With("created", created).With("updated", created)).ConfigureAwait(false);

                        DataTable rows = await db.ExecuteAsync(new SqlStatement("SELECT * FROM requesthistory WHERE guid = @guid").With("guid", "req_1")).ConfigureAwait(false);
                        Check.Equal(1, rows.Rows.Count, "one row");
                        DataRow row = rows.Rows[0];
                        Check.Equal("ten_1", RowReader.GetString(row, "tenantguid"), "string");
                        Check.Equal("Jo O'Brien", RowReader.GetString(row, "principalname"), "quote bound safely");
                        Check.True(RowReader.GetString(row, "userguid") == null, "null string");
                        Check.Equal(body, RowReader.GetString(row, "requestbody"), "long unicode text");
                        Check.Equal(404, RowReader.GetInt32(row, "statuscode"), "int");
                        Check.Equal(5000000000L, RowReader.GetInt64(row, "requestbodybytes"), "bigint");
                        Check.Equal(12.5, RowReader.GetDouble(row, "durationms"), "double");
                        Check.True(RowReader.GetBoolean(row, "requestbodytruncated"), "bool true");
                        Check.False(RowReader.GetBoolean(row, "responsebodytruncated"), "bool false");
                        Check.True(RowReader.GetNullableDateTime(row, "completedutc") == null, "null timestamp");
                        DateTime read = RowReader.GetDateTime(row, "createdutc");
                        Check.Equal(DateTimeKind.Utc, read.Kind, "timestamp kind");
                        Check.True(Math.Abs((read - created).TotalMilliseconds) < 0.001, "timestamp to the microsecond (" + read.ToString("o") + " vs " + created.ToString("o") + ")");
                    })),

                    new TestCaseDescriptor("WardenDatabase", "Constraints", p + ": tenant-scoped and global uniqueness hold", _ => WithDatabaseAsync(async db =>
                    {
                        await InsertUserAsync(db, "usr_1", "ten_a", "a@example.com").ConfigureAwait(false);
                        await InsertUserAsync(db, "usr_2", "ten_b", "a@example.com").ConfigureAwait(false);
                        await Check.ThrowsAsync<DbException>(() => InsertUserAsync(db, "usr_3", "ten_a", "a@example.com"), "same email in one tenant").ConfigureAwait(false);
                        await Check.ThrowsAsync<DbException>(() => InsertUserAsync(db, "usr_1", "ten_c", "c@example.com"), "duplicate guid").ConfigureAwait(false);

                        await InsertContainerAsync(db, "wct_1", "ten_a", "images", "wx-0001").ConfigureAwait(false);
                        await InsertContainerAsync(db, "wct_2", "ten_b", "images", "wx-0002").ConfigureAwait(false);
                        await Check.ThrowsAsync<DbException>(() => InsertContainerAsync(db, "wct_3", "ten_c", "other", "wx-0001"), "backend names are global").ConfigureAwait(false);
                        await Check.ThrowsAsync<DbException>(() => InsertContainerAsync(db, "wct_4", "ten_a", "images", "wx-0004"), "frontend names unique per tenant").ConfigureAwait(false);

                        await InsertTenantAsync(db, "ten_x", "x", null).ConfigureAwait(false);
                        await InsertTenantAsync(db, "ten_y", "y", null).ConfigureAwait(false);
                    })),

                    new TestCaseDescriptor("WardenDatabase", "Transactions", p + ": a failing statement rolls back the whole batch", _ => WithDatabaseAsync(async db =>
                    {
                        List<SqlStatement> batch = new List<SqlStatement>
                        {
                            TenantInsert("ten_t1", "t1", null),
                            TenantInsert("ten_t1", "duplicate guid", null)
                        };
                        await Check.ThrowsAsync<DbException>(() => db.ExecuteAsync(batch, true), "batch fails").ConfigureAwait(false);
                        DataTable count = await db.ExecuteQueryAsync("SELECT COUNT(*) AS c FROM tenants").ConfigureAwait(false);
                        Check.Equal(0L, RowReader.GetInt64(count.Rows[0], "c"), "first insert rolled back");

                        await db.ExecuteAsync(new List<SqlStatement> { TenantInsert("ten_t2", "t2", null), TenantInsert("ten_t3", "t3", null) }, true).ConfigureAwait(false);
                        count = await db.ExecuteQueryAsync("SELECT COUNT(*) AS c FROM tenants").ConfigureAwait(false);
                        Check.Equal(2L, RowReader.GetInt64(count.Rows[0], "c"), "committed batch");
                    })),

                    new TestCaseDescriptor("WardenDatabase", "ConcurrentWrites", p + ": parallel writers lose nothing", _ => WithDatabaseAsync(async db =>
                    {
                        List<Task> writers = new List<Task>();
                        for (int w = 0; w < 8; w++)
                        {
                            int writer = w;
                            writers.Add(Task.Run(async () =>
                            {
                                for (int i = 0; i < 25; i++)
                                {
                                    await InsertTenantAsync(db, "ten_" + writer + "_" + i, "tenant " + writer + " " + i, null).ConfigureAwait(false);
                                }
                            }));
                        }

                        await Task.WhenAll(writers).ConfigureAwait(false);
                        DataTable count = await db.ExecuteQueryAsync("SELECT COUNT(*) AS c FROM tenants").ConfigureAwait(false);
                        Check.Equal(200L, RowReader.GetInt64(count.Rows[0], "c"), "every write kept");
                    })),

                    new TestCaseDescriptor("WardenDatabase", "Closed", p + ": a closed driver refuses work", async _ =>
                    {
                        DatabaseSettings settings = WardenTestDatabase.NewSettings();
                        try
                        {
                            DatabaseDriverBase db = await WardenTestDatabase.OpenAsync(settings).ConfigureAwait(false);
                            await db.DisposeAsync().ConfigureAwait(false);
                            await Check.ThrowsAsync<ObjectDisposedException>(() => db.ExecuteQueryAsync("SELECT 1"), "closed").ConfigureAwait(false);
                        }
                        finally
                        {
                            await WardenTestDatabase.DropAsync(settings).ConfigureAwait(false);
                        }
                    })
                });
        }

        private static async Task WithDatabaseAsync(Func<DatabaseDriverBase, Task> body)
        {
            DatabaseSettings settings = WardenTestDatabase.NewSettings();
            try
            {
                await using (DatabaseDriverBase db = await WardenTestDatabase.OpenAsync(settings).ConfigureAwait(false))
                {
                    await body(db).ConfigureAwait(false);
                }
            }
            finally
            {
                await WardenTestDatabase.DropAsync(settings).ConfigureAwait(false);
            }
        }

        private static SqlStatement TenantInsert(string guid, string name, string? account)
        {
            DateTime now = DateTime.UtcNow;
            return new SqlStatement("INSERT INTO tenants (guid, accountguid, parentguid, name, region, s3basedomain, restbasedomain, isprotected, active, createdutc, lastupdateutc) VALUES (@guid, @account, NULL, @name, NULL, NULL, NULL, @protected, @active, @now, @now)")
                .With("guid", guid).With("account", account).With("name", name).With("protected", false).With("active", true).With("now", now);
        }

        private static Task InsertTenantAsync(DatabaseDriverBase db, string guid, string name, string? account = null)
        {
            return db.ExecuteAsync(TenantInsert(guid, name, account));
        }

        private static Task InsertUserAsync(DatabaseDriverBase db, string guid, string tenant, string email)
        {
            DateTime now = DateTime.UtcNow;
            return db.ExecuteAsync(new SqlStatement("INSERT INTO users (guid, tenantguid, firstname, lastname, email, passwordsha256, passwordsalt, passwordalgorithm, isadmin, istenantadmin, isprotected, active, createdutc, lastupdateutc) VALUES (@guid, @tenant, 'A', 'B', @email, 'h', 's', 'pbkdf2-sha256', @f, @f, @f, @t, @now, @now)")
                .With("guid", guid).With("tenant", tenant).With("email", email).With("f", false).With("t", true).With("now", now));
        }

        private static Task InsertContainerAsync(DatabaseDriverBase db, string guid, string tenant, string name, string backend)
        {
            DateTime now = DateTime.UtcNow;
            return db.ExecuteAsync(new SqlStatement("INSERT INTO containers (guid, tenantguid, name, backendname, createdbyguid, state, active, createdutc, lastupdateutc) VALUES (@guid, @tenant, @name, @backend, NULL, 'Active', @t, @now, @now)")
                .With("guid", guid).With("tenant", tenant).With("name", name).With("backend", backend).With("t", true).With("now", now));
        }
    }
}
