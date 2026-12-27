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
        /// Every table the migrations create.
        /// </summary>
        public static readonly string[] Tables = new string[]
        {
            "accounts", "tenants", "admins", "users", "credentials", "authsessions", "userroles", "userroleassignments",
            "userrolemaps", "credentialscopeassignments", "credentialscopeoperations", "credentialscoperesourcetypes",
            "permissions", "permissionresourcetypes", "permissionoperationtypes", "rolepermissionmaps", "auditrecords",
            "requesthistory", "requesthistoryheaders", "requestnonces", "containers", "containerrespindexes", "protectionpolicypublications",
            "backupownership", "snapshotownership", "mcpsessions", "leases", "fileinstances", "authzversion", "tenantfileprotocols", "posixidcounters",
            "clientcertificates", "kerberosrealms", "kerberosprincipalmaps"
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
                    new TestCaseDescriptor("WardenDatabase", "MigrateFromEmpty", p + ": a new database gets every table at schema version 8", _ => WithDatabaseAsync(async db =>
                    {
                        Check.Equal(8, db.SchemaVersion, "schema version");
                        foreach (string table in Tables)
                        {
                            DataTable count = await db.ExecuteQueryAsync("SELECT COUNT(*) AS c FROM " + table).ConfigureAwait(false);
                            Check.Equal(0L, RowReader.GetInt64(count.Rows[0], "c"), table + " exists and is empty");
                        }

                        DataTable applied = await db.ExecuteQueryAsync("SELECT COUNT(*) AS c FROM schema_migrations").ConfigureAwait(false);
                        Check.Equal(8L, RowReader.GetInt64(applied.Rows[0], "c"), "eight migrations recorded");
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
                                Check.Equal(8, second.SchemaVersion, "schema version");
                                DataTable applied = await second.ExecuteQueryAsync("SELECT COUNT(*) AS c FROM schema_migrations").ConfigureAwait(false);
                                Check.Equal(8L, RowReader.GetInt64(applied.Rows[0], "c"), "still eight migrations recorded");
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
                                // Migrations 5 and 6 add columns, which SQLite and MySQL cannot do conditionally, so they
                                // stay recorded; versions 2 to 4 are undone and replayed.
                                await first.ExecuteQueryAsync("DELETE FROM schema_migrations WHERE version >= 2 AND version <= 4").ConfigureAwait(false);
                            }

                            await using (DatabaseDriverBase second = await WardenTestDatabase.OpenAsync(settings).ConfigureAwait(false))
                            {
                                Check.Equal(8, second.SchemaVersion, "schema version after the upgrade");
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

                    new TestCaseDescriptor("WardenDatabase", "UpgradeFromVersion5", p + ": a version 5 database gets the SMB columns; its tenants have SMB off, its users no SMB password (FP10), and its containers are offered over NFS and SMB (FP29.2)", async _ =>
                    {
                        DatabaseSettings settings = WardenTestDatabase.NewSettings();
                        try
                        {
                            User user = new User { TenantId = "ten_old", FirstName = "F", LastName = "A", Email = "old@example.com", PasswordHash = "h", PasswordSalt = "s", PasswordAlgorithm = "pbkdf2-sha256" };
                            await using (DatabaseDriverBase first = await WardenTestDatabase.OpenAsync(settings).ConfigureAwait(false))
                            {
                                await InsertTenantAsync(first, "ten_old", "old").ConfigureAwait(false);
                                TenantFileProtocols before = TenantFileProtocols.Defaults("ten_old");
                                before.Nfs.Enabled = true;
                                before.Nfs.Tls = FileAuthModeEnum.Required;
                                await first.TenantFileProtocols.WriteAsync(before).ConfigureAwait(false);
                                await first.Users.CreateAsync(user).ConfigureAwait(false);
                                await first.Containers.CreateAsync(new FrontendContainer { TenantId = "ten_old", Name = "media", BackendName = "wx-old", State = ContainerStateEnum.Active }).ConfigureAwait(false);
                                foreach (string column in new[] { "tenantfileprotocols.smbenabled", "tenantfileprotocols.smbaccesskey", "tenantfileprotocols.smbpassword", "tenantfileprotocols.smbkerberos", "tenantfileprotocols.smbencryption", "users.smbpasswordencrypted", "users.smbpasswordsetutc", "containers.filenfs", "containers.filesmb", "containers.filereadonly" })
                                {
                                    string table = column.Substring(0, column.IndexOf('.', StringComparison.Ordinal));
                                    string name = column.Substring(table.Length + 1);
                                    if (WardenTestDatabase.Provider == DatabaseTypeEnum.SqlServer)
                                    {
                                        // SQL Server names a default itself and does not drop a column that has one.
                                        await first.ExecuteQueryAsync("DECLARE @c nvarchar(256); SELECT @c = d.name FROM sys.default_constraints d JOIN sys.columns c ON c.object_id = d.parent_object_id AND c.column_id = d.parent_column_id WHERE d.parent_object_id = OBJECT_ID(N'" + table + "') AND c.name = N'" + name + "'; IF @c IS NOT NULL EXEC(N'ALTER TABLE " + table + " DROP CONSTRAINT [' + @c + N']')").ConfigureAwait(false);
                                    }

                                    await first.ExecuteQueryAsync("ALTER TABLE " + table + " DROP COLUMN " + name).ConfigureAwait(false);
                                }

                                await first.ExecuteQueryAsync("DROP TABLE fileinstances").ConfigureAwait(false);
                                await first.ExecuteQueryAsync("DELETE FROM schema_migrations WHERE version >= 6").ConfigureAwait(false);
                            }

                            await using (DatabaseDriverBase second = await WardenTestDatabase.OpenAsync(settings).ConfigureAwait(false))
                            {
                                Check.Equal(8, second.SchemaVersion, "schema version after the upgrade");
                                TenantFileProtocols? kept = await second.TenantFileProtocols.ReadAsync("ten_old").ConfigureAwait(false);
                                Check.True(kept!.Nfs.Enabled, "the NFS settings are kept");
                                Check.False(kept.Smb.Enabled || kept.Smb.AccessKey || kept.Smb.Password || kept.Smb.Kerberos, "SMB is off");
                                Check.Equal(SmbEncryptionEnum.Preferred, kept.Smb.Encryption, "encryption is preferred, not required");
                                User? read = await second.Users.ReadAsync("ten_old", user.Id).ConfigureAwait(false);
                                Check.Equal("old@example.com", read?.Email, "the user is kept");
                                ContainerFileAccess? access = (await second.Containers.ReadByNameAsync("ten_old", "media").ConfigureAwait(false))?.FileAccess;
                                Check.True(access != null && access.Nfs && access.Smb && !access.ReadOnly, "the container is offered over both, to read and write");
                                Check.True(read!.SmbPasswordEncrypted == null && read.SmbPasswordSetUtc == null, "without an SMB password");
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
                            foreach (DatabaseDriverBase d in drivers) Check.Equal(8, d.SchemaVersion, "schema version");
                            DataTable applied = await drivers[0].ExecuteQueryAsync("SELECT COUNT(*) AS c FROM schema_migrations").ConfigureAwait(false);
                            Check.Equal(8L, RowReader.GetInt64(applied.Rows[0], "c"), "eight migrations recorded");
                        }
                        finally
                        {
                            foreach (DatabaseDriverBase d in drivers) await d.DisposeAsync().ConfigureAwait(false);
                            await WardenTestDatabase.DropAsync(settings).ConfigureAwait(false);
                        }
                    }),

                    new TestCaseDescriptor("WardenDatabase", "FileInstances", p + ": NFS server names are added once, updated, listed oldest first, and deleted (FP9.8)", _ => WithDatabaseAsync(async db =>
                    {
                        FileInstance one = new FileInstance { Id = "warden-1", HostKey = "host:2049", SecretEncrypted = "sealed-1" };
                        await db.FileInstances.CreateAsync(one).ConfigureAwait(false);
                        await db.FileInstances.CreateAsync(new FileInstance { Id = "warden-2", SecretEncrypted = "sealed-2" }).ConfigureAwait(false);
                        bool refused = false;
                        try { await db.FileInstances.CreateAsync(one).ConfigureAwait(false); } catch (Exception) { refused = true; }
                        Check.True(refused, "an ID is used once");
                        one.HostKey = String.Empty;
                        one.LastUpdateUtc = DateTime.UtcNow.AddMinutes(1);
                        await db.FileInstances.UpdateAsync(one).ConfigureAwait(false);
                        List<FileInstance> all = await db.FileInstances.ListAsync().ConfigureAwait(false);
                        Check.Equal("warden-1,warden-2", String.Join(",", all.ConvertAll(i => i.Id)), "oldest first");
                        Check.Equal(String.Empty, all[0].HostKey, "the host key is cleared");
                        Check.Equal("sealed-1", all[0].SecretEncrypted, "the secret is kept");
                        Check.True(all[0].LastUpdateUtc > all[0].CreatedUtc, "last use");
                        await db.FileInstances.DeleteAsync("warden-1").ConfigureAwait(false);
                        Check.Equal(1, (await db.FileInstances.ListAsync().ConfigureAwait(false)).Count, "deleted");
                    })),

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

                    new TestCaseDescriptor("WardenDatabase", "ContainerFileAccess", p + ": a container is offered over NFS and SMB until it is changed; a change keeps what it leaves out, and reaches one container of one tenant (FP29.2)", _ => WithDatabaseAsync(async db =>
                    {
                        await InsertTenantAsync(db, "ten_ca", "ca").ConfigureAwait(false);
                        await InsertTenantAsync(db, "ten_cb", "cb").ConfigureAwait(false);
                        FrontendContainer one = (await db.Containers.CreateAsync(new FrontendContainer { TenantId = "ten_ca", Name = "one", BackendName = "wx-ca-1", State = ContainerStateEnum.Active }).ConfigureAwait(false))!;
                        FrontendContainer two = (await db.Containers.CreateAsync(new FrontendContainer { TenantId = "ten_ca", Name = "two", BackendName = "wx-ca-2", State = ContainerStateEnum.Active }).ConfigureAwait(false))!;
                        Check.Equal("NFS on, SMB on, read and write by role", one.FileAccess.ToString(), "a new container");
                        Check.True(await db.Containers.ChangeFileAccessAsync("ten_ca", one.Id, null, false, null).ConfigureAwait(false), "changed");
                        Check.True(await db.Containers.ChangeFileAccessAsync("ten_ca", one.Id, null, null, true).ConfigureAwait(false), "and again");
                        Check.Equal("NFS on, SMB off, read-only", (await db.Containers.ReadAsync("ten_ca", one.Id).ConfigureAwait(false))!.FileAccess.ToString(), "each change keeps what it leaves out");
                        Check.True(await db.Containers.ChangeFileAccessAsync("ten_ca", one.Id, false, true, false).ConfigureAwait(false), "all three");
                        Check.Equal("NFS off, SMB on, read and write by role", (await db.Containers.ReadByNameAsync("ten_ca", "one").ConfigureAwait(false))!.FileAccess.ToString(), "by name");
                        Check.Equal("NFS on, SMB on, read and write by role", (await db.Containers.ReadAsync("ten_ca", two.Id).ConfigureAwait(false))!.FileAccess.ToString(), "another container keeps its own");
                        Check.False(await db.Containers.ChangeFileAccessAsync("ten_cb", one.Id, true, true, false).ConfigureAwait(false), "another tenant does not have it");
                        Check.False((await db.Containers.ReadAsync("ten_ca", one.Id).ConfigureAwait(false))!.FileAccess.Nfs, "and changes nothing");
                    })),

                    new TestCaseDescriptor("WardenDatabase", "FileProtocolTables", p + ": tenant file-protocol settings, POSIX ids, client certificates, and Kerberos realms round trip, stay unique, and go with their owners (FP9)", _ => WithDatabaseAsync(async db =>
                    {
                        await InsertTenantAsync(db, "ten_fa", "fa").ConfigureAwait(false);
                        await InsertTenantAsync(db, "ten_fb", "fb").ConfigureAwait(false);
                        Check.True(await db.TenantFileProtocols.ReadAsync("ten_fa").ConfigureAwait(false) == null, "no settings yet");
                        TenantFileProtocols settings = TenantFileProtocols.Defaults("ten_fa");
                        settings.Nfs.Enabled = true;
                        settings.Nfs.Tls = FileAuthModeEnum.Required;
                        settings.Nfs.Kerberos = FileAuthModeEnum.Allowed;
                        settings.Nfs.KerberosMinimumFlavor = KerberosFlavorEnum.Krb5i;
                        await db.TenantFileProtocols.WriteAsync(settings).ConfigureAwait(false);
                        settings.Nfs.Kerberos = FileAuthModeEnum.Off;
                        TenantFileProtocols stored = await db.TenantFileProtocols.WriteAsync(settings).ConfigureAwait(false);
                        Check.True(stored.Nfs.Enabled, "enabled");
                        Check.Equal(FileAuthModeEnum.Required, stored.Nfs.Tls, "tls");
                        Check.Equal(FileAuthModeEnum.Off, stored.Nfs.Kerberos, "the second write replaced the first");
                        Check.Equal(KerberosFlavorEnum.Krb5i, stored.Nfs.KerberosMinimumFlavor, "minimum flavor");

                        Check.False(stored.Smb.Enabled, "SMB is off by default");
                        Check.Equal(SmbEncryptionEnum.Preferred, stored.Smb.Encryption, "and prefers encryption");
                        settings.Smb.Enabled = true;
                        settings.Smb.AccessKey = true;
                        settings.Smb.Password = true;
                        settings.Smb.Encryption = SmbEncryptionEnum.Required;
                        await db.TenantFileProtocols.WriteAsync(settings).ConfigureAwait(false);
                        TenantFileProtocols? smb = await db.TenantFileProtocols.ReadAsync("ten_fa").ConfigureAwait(false);
                        Check.True(smb!.Smb.Enabled && smb.Smb.AccessKey && smb.Smb.Password && !smb.Smb.Kerberos, "SMB settings round trip");
                        Check.Equal(SmbEncryptionEnum.Required, smb.Smb.Encryption, "SMB encryption round trips");
                        Check.True(smb.Nfs.Enabled, "NFS settings beside them");

                        Check.Equal(1L, await db.PosixIds.NextAsync("ten_fa").ConfigureAwait(false), "first counter value");
                        Check.Equal(2L, await db.PosixIds.NextAsync("ten_fa").ConfigureAwait(false), "second counter value");
                        Check.Equal(1L, await db.PosixIds.NextAsync("ten_fb").ConfigureAwait(false), "counters are per tenant");
                        List<Task<long>> takes = new List<Task<long>>();
                        for (int i = 0; i < 20; i++) takes.Add(db.PosixIds.NextAsync("ten_fa"));
                        long[] taken = await Task.WhenAll(takes).ConfigureAwait(false);
                        Check.Equal(20, new HashSet<long>(taken).Count, "concurrent takes never repeat");

                        User user = new User { TenantId = "ten_fa", FirstName = "F", LastName = "A", Email = "fa@example.com", PasswordHash = "h", PasswordSalt = "s", PasswordAlgorithm = "pbkdf2-sha256" };
                        await db.Users.CreateAsync(user).ConfigureAwait(false);
                        Credential credential = new Credential { TenantId = "ten_fa", UserId = user.Id, Name = "nfs", AccessKey = "AKFP9DBTEST000000001", SecretKeyEncrypted = "x", SecretKeyLast4 = "0001" };
                        await db.Credentials.CreateAsync(credential).ConfigureAwait(false);
                        Check.True((await db.Users.ReadAsync("ten_fa", user.Id).ConfigureAwait(false))!.PosixUid == null, "a new user has no uid until allocated");
                        DateTime smbSet = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
                        user.SmbPasswordEncrypted = "sealed";
                        user.SmbPasswordSetUtc = smbSet;
                        await db.Users.UpdateAsync(user).ConfigureAwait(false);
                        User? withSmb = await db.Users.ReadByIdAsync(user.Id).ConfigureAwait(false);
                        Check.Equal("sealed", withSmb?.SmbPasswordEncrypted, "the encrypted SMB password round trips");
                        Check.Equal(smbSet, withSmb?.SmbPasswordSetUtc, "and when it was set");
                        Check.True(await db.Users.ReadByIdAsync(user.Id.ToUpperInvariant()).ConfigureAwait(false) == null, "a user ID is matched exactly");
                        Check.True(await db.PosixIds.SetUserAsync("ten_fa", user.Id, 100001, 100001).ConfigureAwait(false), "user ids set");
                        Check.True(await db.PosixIds.SetCredentialAsync("ten_fa", credential.Id, 100002, 100001).ConfigureAwait(false), "credential ids set");
                        User? withIds = await db.Users.ReadAsync("ten_fa", user.Id).ConfigureAwait(false);
                        Check.Equal(100001L, withIds?.PosixUid ?? 0, "user uid");
                        Credential? credentialWithIds = await db.Credentials.ReadAsync("ten_fa", credential.Id).ConfigureAwait(false);
                        Check.Equal(100001L, credentialWithIds?.PosixGid ?? 0, "credential gid");
                        Check.Equal(user.Id, await db.PosixIds.UidHolderAsync("ten_fa", 100001, null).ConfigureAwait(false), "uid holder");
                        Check.True(await db.PosixIds.UidHolderAsync("ten_fa", 100001, user.Id).ConfigureAwait(false) == null, "the holder itself is ignored");
                        Check.True(await db.PosixIds.UidHolderAsync("ten_fb", 100001, null).ConfigureAwait(false) == null, "uids are per tenant");
                        withIds!.FirstName = "G";
                        User? renamed = await db.Users.UpdateAsync(withIds).ConfigureAwait(false);
                        Check.Equal(100001L, renamed?.PosixUid ?? 0, "an update keeps the uid");

                        ClientCertificate certificate = new ClientCertificate { TenantId = "ten_fa", CredentialId = credential.Id, UserId = user.Id, Name = "laptop", Thumbprint = new string('a', 64), Subject = "CN=laptop", Issuer = "CN=ca", SerialNumber = "01", NotBeforeUtc = DateTime.UtcNow.AddDays(-1), NotAfterUtc = DateTime.UtcNow.AddDays(30), CertificatePem = "-----BEGIN CERTIFICATE-----" };
                        await db.ClientCertificates.CreateAsync(certificate).ConfigureAwait(false);
                        ClientCertificate? byThumbprint = await db.ClientCertificates.ReadByThumbprintAsync(new string('a', 64)).ConfigureAwait(false);
                        Check.Equal(certificate.Id, byThumbprint?.Id, "found by thumbprint");
                        Check.Equal("CN=laptop", byThumbprint?.Subject, "subject");
                        ClientCertificate duplicate = new ClientCertificate { TenantId = "ten_fb", CredentialId = "cred_x", UserId = "usr_x", Name = "copy", Thumbprint = new string('a', 64) };
                        bool refused = false;
                        try
                        {
                            await db.ClientCertificates.CreateAsync(duplicate).ConfigureAwait(false);
                        }
                        catch (Exception)
                        {
                            refused = true;
                        }

                        Check.True(refused, "a thumbprint names one credential in the whole system");
                        byThumbprint!.Active = false;
                        byThumbprint.Name = "old laptop";
                        ClientCertificate? updated = await db.ClientCertificates.UpdateAsync(byThumbprint).ConfigureAwait(false);
                        Check.True(updated != null && !updated.Active && updated.Name == "old laptop", "updated");
                        await db.ClientCertificates.TouchAsync("ten_fa", certificate.Id, DateTime.UtcNow).ConfigureAwait(false);
                        Check.True((await db.ClientCertificates.ReadAsync("ten_fa", certificate.Id).ConfigureAwait(false))?.LastUsedUtc != null, "use recorded");
                        Check.Equal(1, (await db.ClientCertificates.EnumerateByCredentialAsync("ten_fa", credential.Id, new PepperX.Warden.Core.Requests.EnumerationQuery()).ConfigureAwait(false)).Objects.Count, "listed by credential");
                        await db.Credentials.DeleteAsync("ten_fa", credential.Id).ConfigureAwait(false);
                        Check.True(await db.ClientCertificates.ReadAsync("ten_fa", certificate.Id).ConfigureAwait(false) == null, "deleting the credential deletes its certificates");

                        KerberosRealm realm = new KerberosRealm { TenantId = "ten_fa", Realm = "ALPHA.TEST", Kdcs = new List<string> { "kdc.alpha.test" }, MappingRule = PrincipalMappingRuleEnum.NameAtDomain, MappingDomain = "alpha.test" };
                        realm.KeytabEncrypted = "sealed";
                        realm.KeytabEntries = new List<KerberosKeytabEntry> { new KerberosKeytabEntry { Principal = "nfs/warden@ALPHA.TEST", KeyVersion = 2, EncryptionType = 18, EncryptionTypeName = "aes256-cts-hmac-sha1-96", Supported = true } };
                        await db.KerberosRealms.CreateAsync(realm).ConfigureAwait(false);
                        KerberosRealm? byName = await db.KerberosRealms.ReadByRealmAsync("ALPHA.TEST").ConfigureAwait(false);
                        Check.Equal(realm.Id, byName?.Id, "found by realm name");
                        Check.Equal("kdc.alpha.test", byName?.Kdcs[0], "kdcs");
                        Check.Equal(18, byName?.KeytabEntries[0].EncryptionType ?? 0, "keytab entries");
                        Check.Equal("sealed", byName?.KeytabEncrypted, "keytab");
                        Check.Equal(1, (await db.KerberosRealms.ReadAcceptingAsync().ConfigureAwait(false)).Count, "accepting realms");
                        bool realmRefused = false;
                        try
                        {
                            await db.KerberosRealms.CreateAsync(new KerberosRealm { TenantId = "ten_fb", Realm = "ALPHA.TEST" }).ConfigureAwait(false);
                        }
                        catch (Exception)
                        {
                            realmRefused = true;
                        }

                        Check.True(realmRefused, "a realm belongs to one tenant");
                        KerberosPrincipalMap map = new KerberosPrincipalMap { TenantId = "ten_fa", RealmId = realm.Id, Principal = "alice", UserId = user.Id };
                        await db.KerberosRealms.CreateMapAsync(map).ConfigureAwait(false);
                        Check.Equal(user.Id, (await db.KerberosRealms.ReadMapByPrincipalAsync(realm.Id, "alice").ConfigureAwait(false))?.UserId, "mapping");
                        Check.True(await db.KerberosRealms.ReadMapByPrincipalAsync(realm.Id, "Alice").ConfigureAwait(false) == null, "principals compare exactly");
                        Check.Equal(1, (await db.KerberosRealms.EnumerateMapsAsync("ten_fa", realm.Id, new PepperX.Warden.Core.Requests.EnumerationQuery()).ConfigureAwait(false)).Objects.Count, "listed");
                        await db.KerberosRealms.DeleteAsync("ten_fa", realm.Id).ConfigureAwait(false);
                        Check.True(await db.KerberosRealms.ReadMapAsync("ten_fa", map.Id).ConfigureAwait(false) == null, "deleting a realm deletes its mappings");

                        await db.Tenants.DeleteAsync("ten_fa").ConfigureAwait(false);
                        Check.True(await db.TenantFileProtocols.ReadAsync("ten_fa").ConfigureAwait(false) == null, "deleting the tenant deletes its settings");
                        DataTable counters = await db.ExecuteQueryAsync("SELECT COUNT(*) AS c FROM posixidcounters WHERE tenantguid = 'ten_fa'").ConfigureAwait(false);
                        Check.Equal(0L, RowReader.GetInt64(counters.Rows[0], "c"), "and its POSIX counter");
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
