namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// W3.5: identity records and services on the provider <see cref="WardenTestDatabase.Provider"/> selects. Tenant
    /// isolation for every method, protected-record refusals, one-time secret display, passwords, cascades,
    /// enumeration, built-in records, child lists, authorization versions, and session revocation.
    /// </summary>
    public static class WardenIdentitySuite
    {
        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            string p = WardenTestDatabase.Provider.ToString();
            return new TestSuiteDescriptor(
                suiteId: "WardenIdentity",
                displayName: "Warden identity (" + p + ")",
                cases: new List<TestCaseDescriptor>
                {
                    Case("TenantIsolation", p + ": no data method or service returns or changes another tenant's records", TenantIsolationAsync),
                    Case("ProtectedRecords", p + ": protected records refuse deletion and renaming", ProtectedAsync),
                    Case("SecretShownOnce", p + ": a credential secret is returned once, stored encrypted, and verifiable", SecretOnceAsync),
                    Case("Passwords", p + ": passwords are PBKDF2-SHA256, verified in constant time, never serialized", PasswordsAsync),
                    Case("Emails", p + ": emails are lowercase and unique per tenant, not across tenants", EmailsAsync),
                    Case("TenantNames", p + ": tenant names are unique ignoring case on create and rename; older duplicates are listed, not changed (UT-11)", TenantNamesAsync),
                    Case("Cascades", p + ": deleting a parent deletes everything beneath it in one transaction", CascadesAsync),
                    Case("Enumeration", p + ": paging by token and offset, ordering, search, and scoped tokens", EnumerationAsync),
                    Case("BuiltIns", p + ": built-in records are separate from tenant records and refuse tenant changes", BuiltInsAsync),
                    Case("ChildLists", p + ": permission and grant lists round trip and are replaced on update", ChildListsAsync),
                    Case("AuthzVersion", p + ": identity writes increment their scope's authorization version", AuthzVersionAsync),
                    Case("Revocation", p + ": disabling, password changes, and rotation revoke sessions", RevocationAsync)
                });
        }

        private static TestCaseDescriptor Case(string id, string name, Func<WardenIdentityFixture, Task> body)
        {
            return new TestCaseDescriptor("WardenIdentity", id, name, async _ =>
            {
                await using (WardenIdentityFixture f = await WardenIdentityFixture.OpenAsync().ConfigureAwait(false))
                {
                    await body(f).ConfigureAwait(false);
                }
            });
        }

        private static async Task ExpectRuleAsync(IdentityRuleEnum rule, Func<Task> action, string message)
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (IdentityRuleException ex)
            {
                Check.Equal(rule, ex.Rule, message + " (" + ex.Message + ")");
                return;
            }

            throw new Exception("Assertion failed: " + message + " (expected " + rule + ", nothing thrown)");
        }

        private static async Task TenantNamesAsync(WardenIdentityFixture f)
        {
            Tenant acme = await f.Tenants.CreateAsync(new Tenant { Name = "Acme" }).ConfigureAwait(false);
            Tenant globex = await f.Tenants.CreateAsync(new Tenant { Name = "globex" }).ConfigureAwait(false);
            await ExpectRuleAsync(IdentityRuleEnum.Conflict, () => f.Tenants.CreateAsync(new Tenant { Name = "Acme" }), "the same name is refused").ConfigureAwait(false);
            await ExpectRuleAsync(IdentityRuleEnum.Conflict, () => f.Tenants.CreateAsync(new Tenant { Name = "aCME" }), "a different case of the name is refused").ConfigureAwait(false);
            await ExpectRuleAsync(IdentityRuleEnum.Conflict, () => f.Tenants.CreateAsync(new Tenant { Name = "  acme " }), "surrounding spaces are trimmed before the check").ConfigureAwait(false);
            await ExpectRuleAsync(IdentityRuleEnum.Conflict, () => f.Tenants.UpdateAsync(new Tenant { Id = globex.Id, Name = "ACME", Active = true }), "a rename to another tenant's name is refused").ConfigureAwait(false);
            Check.Equal("globex", (await f.Tenants.ReadAsync(globex.Id).ConfigureAwait(false)).Name, "the refused rename changed nothing");

            Tenant renamed = await f.Tenants.UpdateAsync(new Tenant { Id = acme.Id, Name = "ACME", Active = true }).ConfigureAwait(false);
            Check.Equal("ACME", renamed.Name, "a tenant may change the case of its own name");
            Tenant same = await f.Tenants.UpdateAsync(new Tenant { Id = acme.Id, Name = "ACME", Region = "eu", Active = true }).ConfigureAwait(false);
            Check.Equal("eu", same.Region, "an update that keeps the name succeeds");
            Tenant initech = await f.Tenants.CreateAsync(new Tenant { Name = "Initech" }).ConfigureAwait(false);
            Check.Equal("Initech", initech.Name, "an unused name is accepted");
            Check.Equal(0, (await f.Tenants.DuplicateNamesAsync().ConfigureAwait(false)).Count, "no duplicates yet");

            // Duplicates written before names were unique, straight through the data layer.
            Tenant oldA = await f.Database.Tenants.CreateAsync(new Tenant { Name = "legacy" }).ConfigureAwait(false);
            Tenant oldB = await f.Database.Tenants.CreateAsync(new Tenant { Name = "LEGACY" }).ConfigureAwait(false);
            List<Tenant> duplicates = await f.Tenants.DuplicateNamesAsync().ConfigureAwait(false);
            Check.Equal(2, duplicates.Count, "both older duplicates are listed");
            Check.True(duplicates.Exists(t => t.Id == oldA.Id) && duplicates.Exists(t => t.Id == oldB.Id), "by ID");
            Tenant kept = await f.Tenants.UpdateAsync(new Tenant { Id = oldB.Id, Name = "LEGACY", Region = "us", Active = true }).ConfigureAwait(false);
            Check.Equal("us", kept.Region, "an older duplicate can still be updated while it keeps its name");
            await ExpectRuleAsync(IdentityRuleEnum.Conflict, () => f.Tenants.CreateAsync(new Tenant { Name = "Legacy" }), "a third is refused").ConfigureAwait(false);
            await f.Tenants.UpdateAsync(new Tenant { Id = oldB.Id, Name = "legacy-2", Active = true }).ConfigureAwait(false);
            Check.Equal(0, (await f.Tenants.DuplicateNamesAsync().ConfigureAwait(false)).Count, "renaming one clears the duplicate");
        }

        private static async Task TenantIsolationAsync(WardenIdentityFixture f)
        {
            DatabaseDriverBase db = f.Database;
            Tenant a = await f.TenantAsync("a").ConfigureAwait(false);
            Tenant b = await f.TenantAsync("b").ConfigureAwait(false);
            User user = await f.UserAsync(a.Id, "a@example.com").ConfigureAwait(false);
            CredentialSecret cred = await f.Credentials.CreateAsync(a.Id, user.Id, "ci", AuthModeEnum.Hybrid).ConfigureAwait(false);
            UserRole role = await f.Roles.CreateRoleAsync(a.Id, "editors", null).ConfigureAwait(false);
            Permission perm = await f.Roles.CreatePermissionAsync(a.Id, "read", PermissionTypeEnum.Permit, new[] { ResourceTypeEnum.Object }, new[] { OperationTypeEnum.Read }).ConfigureAwait(false);
            RolePermissionMap rpm = await f.Roles.MapAsync(a.Id, role.Id, perm.Id).ConfigureAwait(false);
            UserRoleAssignment ura = await f.Assignments.AssignAsync(a.Id, new UserRoleAssignment { UserId = user.Id, RoleId = role.Id }).ConfigureAwait(false);
            UserRoleMap urm = await f.Assignments.MapAsync(a.Id, user.Id, role.Id).ConfigureAwait(false);
            CredentialScopeAssignment csa = await f.Assignments.GrantAsync(a.Id, new CredentialScopeAssignment { CredentialId = cred.Credential.Id, RoleId = role.Id }).ConfigureAwait(false);
            AuthSession session = await f.SessionAsync(a.Id, user.Id, null).ConfigureAwait(false);
            EnumerationQuery q = new EnumerationQuery();

            // Data layer: reads, lookups, and enumerations from tenant B see nothing.
            Check.True(await db.Users.ReadAsync(b.Id, user.Id).ConfigureAwait(false) == null, "user read");
            Check.True(await db.Users.ReadByEmailAsync(b.Id, "a@example.com").ConfigureAwait(false) == null, "user by email");
            Check.True(await db.Credentials.ReadAsync(b.Id, cred.Credential.Id).ConfigureAwait(false) == null, "credential read");
            Check.True(await db.Roles.ReadAsync(b.Id, role.Id).ConfigureAwait(false) == null, "role read");
            Check.True(await db.Roles.ReadByNameAsync(b.Id, "editors").ConfigureAwait(false) == null, "role by name");
            Check.True(await db.Permissions.ReadAsync(b.Id, perm.Id).ConfigureAwait(false) == null, "permission read");
            Check.True(await db.RolePermissionMaps.ReadAsync(b.Id, rpm.Id).ConfigureAwait(false) == null, "map read");
            Check.True(await db.UserRoleAssignments.ReadAsync(b.Id, ura.Id).ConfigureAwait(false) == null, "assignment read");
            Check.True(await db.UserRoleMaps.ReadAsync(b.Id, urm.Id).ConfigureAwait(false) == null, "legacy map read");
            Check.True(await db.CredentialScopeAssignments.ReadAsync(b.Id, csa.Id).ConfigureAwait(false) == null, "grant read");
            Check.True(await db.Sessions.ReadAsync(b.Id, session.Id).ConfigureAwait(false) == null, "session read");
            Check.Equal(0L, (await db.Users.EnumerateAsync(b.Id, q).ConfigureAwait(false)).TotalRecords, "users");
            Check.Equal(0L, (await db.Credentials.EnumerateAsync(b.Id, q).ConfigureAwait(false)).TotalRecords, "credentials");
            Check.Equal(0L, (await db.Credentials.EnumerateByUserAsync(b.Id, user.Id, q).ConfigureAwait(false)).TotalRecords, "credentials by user");
            Check.Equal(0L, (await db.Roles.EnumerateAsync(b.Id, q).ConfigureAwait(false)).TotalRecords, "roles");
            Check.Equal(0L, (await db.Permissions.EnumerateAsync(b.Id, q).ConfigureAwait(false)).TotalRecords, "permissions");
            Check.Equal(0L, (await db.RolePermissionMaps.EnumerateByRoleAsync(b.Id, role.Id, q).ConfigureAwait(false)).TotalRecords, "maps by role");
            Check.Equal(0L, (await db.RolePermissionMaps.EnumerateByPermissionAsync(b.Id, perm.Id, q).ConfigureAwait(false)).TotalRecords, "maps by permission");
            Check.Equal(0L, (await db.UserRoleAssignments.EnumerateByUserAsync(b.Id, user.Id, q).ConfigureAwait(false)).TotalRecords, "assignments by user");
            Check.Equal(0L, (await db.UserRoleMaps.EnumerateByUserAsync(b.Id, user.Id, q).ConfigureAwait(false)).TotalRecords, "legacy maps by user");
            Check.Equal(0L, (await db.CredentialScopeAssignments.EnumerateByCredentialAsync(b.Id, cred.Credential.Id, q).ConfigureAwait(false)).TotalRecords, "grants by credential");
            Check.Equal(0L, (await db.Sessions.EnumerateAsync(b.Id, q).ConfigureAwait(false)).TotalRecords, "sessions");

            // Data layer: updates and deletes aimed at tenant B change nothing in A.
            User moved = (await db.Users.ReadAsync(a.Id, user.Id).ConfigureAwait(false))!;
            moved.TenantId = b.Id;
            moved.FirstName = "Hijacked";
            Check.True(await db.Users.UpdateAsync(moved).ConfigureAwait(false) == null, "update through another tenant");
            Check.Equal("Test", (await db.Users.ReadAsync(a.Id, user.Id).ConfigureAwait(false))!.FirstName, "user unchanged");
            Check.False(await db.Users.DeleteAsync(b.Id, user.Id).ConfigureAwait(false), "user delete");
            Check.False(await db.Credentials.DeleteAsync(b.Id, cred.Credential.Id).ConfigureAwait(false), "credential delete");
            Check.False(await db.Roles.DeleteAsync(b.Id, role.Id).ConfigureAwait(false), "role delete");
            Check.False(await db.Permissions.DeleteAsync(b.Id, perm.Id).ConfigureAwait(false), "permission delete");
            Check.False(await db.RolePermissionMaps.DeleteAsync(b.Id, rpm.Id).ConfigureAwait(false), "map delete");
            Check.False(await db.UserRoleAssignments.DeleteAsync(b.Id, ura.Id).ConfigureAwait(false), "assignment delete");
            Check.False(await db.UserRoleMaps.DeleteAsync(b.Id, urm.Id).ConfigureAwait(false), "legacy map delete");
            Check.False(await db.CredentialScopeAssignments.DeleteAsync(b.Id, csa.Id).ConfigureAwait(false), "grant delete");
            Check.False(await db.Sessions.DeleteAsync(b.Id, session.Id).ConfigureAwait(false), "session delete");
            Check.False(await db.Credentials.TouchAsync(b.Id, cred.Credential.Id, DateTime.UtcNow).ConfigureAwait(false), "credential touch");
            Check.Equal(0, await db.Sessions.RevokeByUserAsync(b.Id, user.Id, "x").ConfigureAwait(false), "revoke by user");
            Check.Equal(0, await db.Sessions.RevokeByTenantAsync(b.Id, "x").ConfigureAwait(false), "revoke by tenant");
            Check.Equal(1L, (await db.Users.EnumerateAsync(a.Id, q).ConfigureAwait(false)).TotalRecords, "user still in A");
            Check.True((await db.Sessions.ReadAsync(a.Id, session.Id).ConfigureAwait(false))!.RevokedUtc == null, "session still live");

            // Services: references across tenants are refused as not found.
            await ExpectRuleAsync(IdentityRuleEnum.NotFound, () => f.Users.ReadAsync(b.Id, user.Id), "service read").ConfigureAwait(false);
            await ExpectRuleAsync(IdentityRuleEnum.NotFound, () => f.Credentials.CreateAsync(b.Id, user.Id, "x", AuthModeEnum.Hybrid), "credential for another tenant's user").ConfigureAwait(false);
            await ExpectRuleAsync(IdentityRuleEnum.NotFound, () => f.Assignments.AssignAsync(b.Id, new UserRoleAssignment { UserId = user.Id, RoleId = role.Id }), "assign another tenant's user").ConfigureAwait(false);
            User userB = await f.UserAsync(b.Id, "b@example.com").ConfigureAwait(false);
            await ExpectRuleAsync(IdentityRuleEnum.NotFound, () => f.Assignments.AssignAsync(b.Id, new UserRoleAssignment { UserId = userB.Id, RoleId = role.Id }), "assign another tenant's role").ConfigureAwait(false);
            await ExpectRuleAsync(IdentityRuleEnum.NotFound, () => f.Assignments.AssignAsync(b.Id, new UserRoleAssignment { UserId = userB.Id, RoleName = "editors" }), "assign another tenant's role by name").ConfigureAwait(false);
            await ExpectRuleAsync(IdentityRuleEnum.NotFound, () => f.Assignments.GrantAsync(b.Id, new CredentialScopeAssignment { CredentialId = cred.Credential.Id, RoleId = role.Id }), "grant on another tenant's credential").ConfigureAwait(false);
            UserRole roleB = await f.Roles.CreateRoleAsync(b.Id, "editors", null).ConfigureAwait(false);
            await ExpectRuleAsync(IdentityRuleEnum.NotFound, () => f.Roles.MapAsync(b.Id, roleB.Id, perm.Id), "map another tenant's permission").ConfigureAwait(false);
            await ExpectRuleAsync(IdentityRuleEnum.NotFound, () => f.Roles.DeleteRoleAsync(b.Id, role.Id), "delete another tenant's role").ConfigureAwait(false);
            UserRoleAssignment forged = await f.Assignments.AssignAsync(b.Id, new UserRoleAssignment { TenantId = a.Id, UserId = userB.Id, RoleId = roleB.Id }).ConfigureAwait(false);
            Check.Equal(b.Id, forged.TenantId, "the record's tenant is replaced by the caller's");
        }

        private static async Task ProtectedAsync(WardenIdentityFixture f)
        {
            Account account = await f.Accounts.CreateAsync("root", true).ConfigureAwait(false);
            await ExpectRuleAsync(IdentityRuleEnum.Protected, () => f.Accounts.DeleteAsync(account.Id), "account delete").ConfigureAwait(false);
            await ExpectRuleAsync(IdentityRuleEnum.Protected, () => f.Accounts.UpdateAsync(account.Id, "renamed", true), "account rename").ConfigureAwait(false);
            Account deactivated = await f.Accounts.UpdateAsync(account.Id, "root", false).ConfigureAwait(false);
            Check.False(deactivated.Active, "a protected account can still be deactivated");

            Tenant tenant = await f.Tenants.CreateAsync(new Tenant { Name = "default", IsProtected = true }).ConfigureAwait(false);
            await ExpectRuleAsync(IdentityRuleEnum.Protected, () => f.Tenants.DeleteAsync(tenant.Id), "tenant delete").ConfigureAwait(false);
            await ExpectRuleAsync(IdentityRuleEnum.Protected, () => f.Tenants.UpdateAsync(new Tenant { Id = tenant.Id, Name = "other", Active = true }), "tenant rename").ConfigureAwait(false);

            User user = await f.Users.CreateAsync(tenant.Id, new User { FirstName = "A", LastName = "B", Email = "admin@example.com", IsProtected = true }, "correct horse battery").ConfigureAwait(false);
            await ExpectRuleAsync(IdentityRuleEnum.Protected, () => f.Users.DeleteAsync(tenant.Id, user.Id), "user delete").ConfigureAwait(false);
            await ExpectRuleAsync(IdentityRuleEnum.Protected, () => f.Users.UpdateAsync(tenant.Id, new User { Id = user.Id, FirstName = "A", LastName = "B", Email = "new@example.com", Active = true }), "user email change").ConfigureAwait(false);

            Administrator admin = await f.Administrators.CreateAsync(new Administrator { FirstName = "Sys", LastName = "Admin", Email = "root@example.com", IsProtected = true }, "correct horse battery").ConfigureAwait(false);
            await ExpectRuleAsync(IdentityRuleEnum.Protected, () => f.Administrators.DeleteAsync(admin.Id), "administrator delete").ConfigureAwait(false);

            UserRole role = await f.Roles.CreateRoleAsync(tenant.Id, "owners", null).ConfigureAwait(false);
            role.IsProtected = true;
            await f.Database.Roles.UpdateAsync(role).ConfigureAwait(false);
            await ExpectRuleAsync(IdentityRuleEnum.Protected, () => f.Roles.DeleteRoleAsync(tenant.Id, role.Id), "role delete").ConfigureAwait(false);
            await ExpectRuleAsync(IdentityRuleEnum.Protected, () => f.Roles.UpdateRoleAsync(tenant.Id, new UserRole { Id = role.Id, Name = "renamed", Active = true }), "role rename").ConfigureAwait(false);

            CredentialSecret cred = await f.Credentials.CreateAsync(tenant.Id, user.Id, "deploy", AuthModeEnum.Hybrid).ConfigureAwait(false);
            Credential c = cred.Credential;
            c.IsProtected = true;
            await f.Database.Credentials.UpdateAsync(c).ConfigureAwait(false);
            await ExpectRuleAsync(IdentityRuleEnum.Protected, () => f.Credentials.DeleteAsync(tenant.Id, c.Id), "credential delete").ConfigureAwait(false);
            Check.NotNull(await f.Database.Credentials.ReadAsync(tenant.Id, c.Id).ConfigureAwait(false), "credential kept");
        }

        private static async Task SecretOnceAsync(WardenIdentityFixture f)
        {
            Tenant tenant = await f.TenantAsync("t").ConfigureAwait(false);
            User user = await f.UserAsync(tenant.Id, "u@example.com").ConfigureAwait(false);
            CredentialSecret created = await f.Credentials.CreateAsync(tenant.Id, user.Id, "ci", AuthModeEnum.SignedRequest).ConfigureAwait(false);
            Check.True(created.Credential.AccessKey.StartsWith(CredentialKeys.AccessKeyPrefix, StringComparison.Ordinal) && created.Credential.AccessKey.Length == 39, "access key shape");
            Check.True(created.SecretKey.StartsWith(CredentialKeys.SecretKeyPrefix, StringComparison.Ordinal) && created.SecretKey.Length == 47, "secret key shape");

            Credential stored = (await f.Database.Credentials.ReadAsync(tenant.Id, created.Credential.Id).ConfigureAwait(false))!;
            Check.Equal(created.SecretKey.Substring(created.SecretKey.Length - 4), stored.SecretKeyLast4, "last 4 kept");
            Check.False(stored.SecretKeyEncrypted.Contains(created.SecretKey, StringComparison.Ordinal), "secret not stored in plaintext");
            string json = JsonSerializer.Serialize(stored);
            Check.False(json.Contains(created.SecretKey.Substring(7), StringComparison.Ordinal) || json.Contains("SecretKeyEncrypted", StringComparison.Ordinal), "secret never serialized");
            Check.True(f.Credentials.VerifySecret(stored, created.SecretKey), "right secret");
            Check.False(f.Credentials.VerifySecret(stored, created.SecretKey + "x"), "wrong secret");
            Check.Equal(created.SecretKey, f.Credentials.RevealSecret(stored), "decrypts for signing");

            Credential byKey = (await f.Database.Credentials.ReadByAccessKeyAsync(created.Credential.AccessKey).ConfigureAwait(false))!;
            Check.Equal(tenant.Id, byKey.TenantId, "access key finds the tenant");

            CredentialSecret rotated = await f.Credentials.RotateAsync(tenant.Id, created.Credential.Id).ConfigureAwait(false);
            Check.True(rotated.SecretKey != created.SecretKey, "new secret");
            Check.Equal(created.Credential.AccessKey, rotated.Credential.AccessKey, "access key kept");
            Credential after = (await f.Database.Credentials.ReadAsync(tenant.Id, created.Credential.Id).ConfigureAwait(false))!;
            Check.False(f.Credentials.VerifySecret(after, created.SecretKey), "old secret refused");
            Check.True(f.Credentials.VerifySecret(after, rotated.SecretKey), "new secret accepted");

            CredentialService otherKey = new CredentialService(f.Database, new SecretProtector(new byte[32]));
            Check.False(otherKey.VerifySecret(after, rotated.SecretKey), "another key cannot decrypt");
        }

        private static async Task PasswordsAsync(WardenIdentityFixture f)
        {
            PasswordHash standard = PasswordHasher.Hash("correct horse battery");
            Check.Equal("pbkdf2-sha256:600000", standard.Algorithm, "default cost");
            Check.True(PasswordHasher.Verify("correct horse battery", standard.Hash, standard.Salt, standard.Algorithm), "verifies");
            Check.False(PasswordHasher.Verify("correct horse batterz", standard.Hash, standard.Salt, standard.Algorithm), "wrong password");
            Check.False(PasswordHasher.Verify("correct horse battery", standard.Hash, standard.Salt, "sha256"), "unknown algorithm");
            PasswordHash again = PasswordHasher.Hash("correct horse battery", 1000);
            Check.True(again.Salt != standard.Salt, "salt per password");

            Tenant tenant = await f.TenantAsync("t").ConfigureAwait(false);
            User user = await f.UserAsync(tenant.Id, "User@Example.com").ConfigureAwait(false);
            Check.True(await f.Users.VerifyPasswordAsync(tenant.Id, "user@example.com", "correct horse battery").ConfigureAwait(false) != null, "login");
            Check.True(await f.Users.VerifyPasswordAsync(tenant.Id, "USER@example.com", "correct horse battery").ConfigureAwait(false) != null, "email case ignored");
            Check.True(await f.Users.VerifyPasswordAsync(tenant.Id, "user@example.com", "wrong password!").ConfigureAwait(false) == null, "wrong password");
            Check.True(await f.Users.VerifyPasswordAsync(tenant.Id, "nobody@example.com", "correct horse battery").ConfigureAwait(false) == null, "unknown email");
            // The one public field with the word in its name says when the SMB password was set (FP10.2a).
            user.SmbPasswordEncrypted = "sealed-nt-hash";
            string json = JsonSerializer.Serialize(user).Replace("SmbPasswordSetUtc", String.Empty, StringComparison.Ordinal);
            Check.False(json.Contains("sealed-nt-hash", StringComparison.Ordinal), "the stored SMB password is never serialized");
            Check.False(json.Contains("Password", StringComparison.Ordinal) || json.Contains(user.PasswordHash, StringComparison.Ordinal), "password fields never serialized");
            await ExpectRuleAsync(IdentityRuleEnum.Invalid, () => f.Users.SetPasswordAsync(tenant.Id, user.Id, "short"), "minimum length").ConfigureAwait(false);
            await f.Users.SetPasswordAsync(tenant.Id, user.Id, "a brand new password").ConfigureAwait(false);
            Check.True(await f.Users.VerifyPasswordAsync(tenant.Id, "user@example.com", "a brand new password").ConfigureAwait(false) != null, "new password");
            Check.True(await f.Users.VerifyPasswordAsync(tenant.Id, "user@example.com", "correct horse battery").ConfigureAwait(false) == null, "old password refused");

            Administrator admin = await f.Administrators.CreateAsync(new Administrator { FirstName = "A", LastName = "B", Email = "Root@Example.com" }, "correct horse battery").ConfigureAwait(false);
            Check.Equal("root@example.com", admin.Email, "admin email lowercase");
            Check.True(await f.Administrators.VerifyPasswordAsync("root@example.com", "correct horse battery").ConfigureAwait(false) != null, "admin login");
            Check.True(await f.Administrators.VerifyPasswordAsync("root@example.com", "nope nope nope").ConfigureAwait(false) == null, "admin wrong password");
        }

        private static async Task EmailsAsync(WardenIdentityFixture f)
        {
            Tenant a = await f.TenantAsync("a").ConfigureAwait(false);
            Tenant b = await f.TenantAsync("b").ConfigureAwait(false);
            User first = await f.UserAsync(a.Id, " Same@Example.com ").ConfigureAwait(false);
            Check.Equal("same@example.com", first.Email, "normalized");
            await ExpectRuleAsync(IdentityRuleEnum.Conflict, () => f.UserAsync(a.Id, "SAME@example.com"), "unique in tenant").ConfigureAwait(false);
            await f.UserAsync(b.Id, "same@example.com").ConfigureAwait(false);
            User second = await f.UserAsync(a.Id, "other@example.com").ConfigureAwait(false);
            await ExpectRuleAsync(IdentityRuleEnum.Conflict, () => f.Users.UpdateAsync(a.Id, new User { Id = second.Id, FirstName = "x", LastName = "y", Email = "same@example.com", Active = true }), "update into a taken email").ConfigureAwait(false);
            await ExpectRuleAsync(IdentityRuleEnum.Invalid, () => f.UserAsync(a.Id, "not-an-email"), "malformed").ConfigureAwait(false);
            await ExpectRuleAsync(IdentityRuleEnum.NotFound, () => f.UserAsync("ten_missing", "x@example.com"), "unknown tenant").ConfigureAwait(false);
        }

        private static async Task CascadesAsync(WardenIdentityFixture f)
        {
            DatabaseDriverBase db = f.Database;
            Account account = await f.Accounts.CreateAsync("acme").ConfigureAwait(false);
            Tenant tenant = await f.Tenants.CreateAsync(new Tenant { Name = "t", AccountId = account.Id }).ConfigureAwait(false);
            Tenant keep = await f.TenantAsync("keep").ConfigureAwait(false);
            Administrator admin = await f.Administrators.CreateAsync(new Administrator { FirstName = "A", LastName = "B", Email = "acme-admin@example.com", AccountId = account.Id }, "correct horse battery").ConfigureAwait(false);

            // A user with a credential, a grant (with child rows), sessions, an assignment, and a legacy map.
            User user = await f.UserAsync(tenant.Id, "u@example.com").ConfigureAwait(false);
            User other = await f.UserAsync(tenant.Id, "other@example.com").ConfigureAwait(false);
            UserRole role = await f.Roles.CreateRoleAsync(tenant.Id, "r", null).ConfigureAwait(false);
            CredentialSecret cred = await f.Credentials.CreateAsync(tenant.Id, user.Id, "c", AuthModeEnum.Hybrid).ConfigureAwait(false);
            CredentialScopeAssignment grant = await f.Assignments.GrantAsync(tenant.Id, new CredentialScopeAssignment { CredentialId = cred.Credential.Id, ResourceTypes = new List<ResourceTypeEnum> { ResourceTypeEnum.Object }, OperationTypes = new List<OperationTypeEnum> { OperationTypeEnum.Read } }).ConfigureAwait(false);
            await f.SessionAsync(tenant.Id, null, cred.Credential.Id).ConfigureAwait(false);
            await f.SessionAsync(tenant.Id, user.Id, null).ConfigureAwait(false);
            await f.Assignments.AssignAsync(tenant.Id, new UserRoleAssignment { UserId = user.Id, RoleId = role.Id }).ConfigureAwait(false);
            await f.Assignments.MapAsync(tenant.Id, user.Id, role.Id).ConfigureAwait(false);
            await f.Assignments.AssignAsync(tenant.Id, new UserRoleAssignment { UserId = other.Id, RoleId = role.Id }).ConfigureAwait(false);

            await f.Users.DeleteAsync(tenant.Id, user.Id).ConfigureAwait(false);
            Check.Equal(0L, await CountAsync(db, "credentials WHERE userguid = '" + user.Id + "'").ConfigureAwait(false), "credentials of the user");
            Check.Equal(0L, await CountAsync(db, "credentialscopeassignments WHERE guid = '" + grant.Id + "'").ConfigureAwait(false), "grants of its credentials");
            Check.Equal(0L, await CountAsync(db, "credentialscopeoperations WHERE assignmentguid = '" + grant.Id + "'").ConfigureAwait(false), "grant operations");
            Check.Equal(0L, await CountAsync(db, "credentialscoperesourcetypes WHERE assignmentguid = '" + grant.Id + "'").ConfigureAwait(false), "grant resource types");
            Check.Equal(0L, await CountAsync(db, "authsessions WHERE userguid = '" + user.Id + "' OR credentialguid = '" + cred.Credential.Id + "'").ConfigureAwait(false), "sessions");
            Check.Equal(0L, await CountAsync(db, "userroleassignments WHERE userguid = '" + user.Id + "'").ConfigureAwait(false), "assignments");
            Check.Equal(0L, await CountAsync(db, "userrolemaps WHERE userguid = '" + user.Id + "'").ConfigureAwait(false), "legacy maps");
            Check.Equal(1L, await CountAsync(db, "userroleassignments WHERE userguid = '" + other.Id + "'").ConfigureAwait(false), "other users untouched");

            // Deleting a role removes its maps and the assignments that name it.
            Permission perm = await f.Roles.CreatePermissionAsync(tenant.Id, "p", PermissionTypeEnum.Permit, new[] { ResourceTypeEnum.All }, new[] { OperationTypeEnum.All }).ConfigureAwait(false);
            await f.Roles.MapAsync(tenant.Id, role.Id, perm.Id).ConfigureAwait(false);
            await f.Roles.DeleteRoleAsync(tenant.Id, role.Id).ConfigureAwait(false);
            Check.Equal(0L, await CountAsync(db, "rolepermissionmaps WHERE roleguid = '" + role.Id + "'").ConfigureAwait(false), "role maps");
            Check.Equal(0L, await CountAsync(db, "userroleassignments WHERE roleguid = '" + role.Id + "'").ConfigureAwait(false), "role assignments");
            Check.NotNull(await db.Permissions.ReadAsync(tenant.Id, perm.Id).ConfigureAwait(false), "permission kept");

            // Deleting a permission removes its child rows.
            await f.Roles.DeletePermissionAsync(tenant.Id, perm.Id).ConfigureAwait(false);
            Check.Equal(0L, await CountAsync(db, "permissionresourcetypes WHERE permissionguid = '" + perm.Id + "'").ConfigureAwait(false), "permission resource types");

            // Deleting the account removes its tenants with everything in them, and its administrators.
            await f.UserAsync(keep.Id, "keep@example.com").ConfigureAwait(false);
            await f.Accounts.DeleteAsync(account.Id).ConfigureAwait(false);
            Check.True(await db.Tenants.ReadAsync(tenant.Id).ConfigureAwait(false) == null, "tenant deleted");
            Check.Equal(0L, await CountAsync(db, "users WHERE tenantguid = '" + tenant.Id + "'").ConfigureAwait(false), "tenant users deleted");
            Check.True(await db.Administrators.ReadAsync(admin.Id).ConfigureAwait(false) == null, "account administrators deleted");
            Check.Equal(1L, await CountAsync(db, "users WHERE tenantguid = '" + keep.Id + "'").ConfigureAwait(false), "other tenant untouched");
        }

        private static async Task EnumerationAsync(WardenIdentityFixture f)
        {
            Tenant a = await f.TenantAsync("a").ConfigureAwait(false);
            Tenant b = await f.TenantAsync("b").ConfigureAwait(false);
            for (int i = 0; i < 25; i++) await f.UserAsync(a.Id, "user" + i.ToString("D2") + "@example.com").ConfigureAwait(false);
            await f.UserAsync(a.Id, "100%_match!@example.com").ConfigureAwait(false);
            User inB = await f.UserAsync(b.Id, "b@example.com").ConfigureAwait(false);

            EnumerationQuery q = new EnumerationQuery { MaxResults = 10, Ordering = EnumerationOrderEnum.NameAscending };
            List<string> seen = new List<string>();
            int pages = 0;
            while (true)
            {
                EnumerationResult<User> page = await f.Users.EnumerateAsync(a.Id, q).ConfigureAwait(false);
                pages++;
                Check.Equal(26L, page.TotalRecords, "total");
                foreach (User u in page.Objects) seen.Add(u.Email);
                Check.Equal(26L - seen.Count, page.RecordsRemaining, "remaining");
                if (page.EndOfResults)
                {
                    Check.True(page.ContinuationToken == null, "no token on the last page");
                    break;
                }

                q.ContinuationToken = page.ContinuationToken;
            }

            Check.Equal(3, pages, "pages");
            Check.Equal(26, new HashSet<string>(seen).Count, "no duplicates");
            List<string> sorted = new List<string>(seen);
            sorted.Sort(StringComparer.Ordinal);
            Check.Equal(String.Join(",", sorted), String.Join(",", seen), "name order");

            EnumerationResult<User> offset = await f.Users.EnumerateAsync(a.Id, new EnumerationQuery { MaxResults = 5, Skip = 20, Ordering = EnumerationOrderEnum.NameAscending }).ConfigureAwait(false);
            Check.Equal(5, offset.Objects.Count, "offset page");
            Check.Equal(seen[20], offset.Objects[0].Email, "offset start");
            Check.Equal(1L, offset.RecordsRemaining, "offset remaining");

            EnumerationResult<User> newest = await f.Users.EnumerateAsync(a.Id, new EnumerationQuery { MaxResults = 1 }).ConfigureAwait(false);
            Check.Equal("100%_match!@example.com", newest.Objects[0].Email, "newest first by default");

            EnumerationResult<User> search = await f.Users.EnumerateAsync(a.Id, new EnumerationQuery { Search = "USER1" }).ConfigureAwait(false);
            Check.Equal(10L, search.TotalRecords, "case-insensitive search");
            EnumerationResult<User> literal = await f.Users.EnumerateAsync(a.Id, new EnumerationQuery { Search = "100%_m" }).ConfigureAwait(false);
            Check.Equal(1L, literal.TotalRecords, "wildcards matched literally");

            await Check.ThrowsAsync<EnumerationQueryException>(() => f.Users.EnumerateAsync(a.Id, new EnumerationQuery { ContinuationToken = inB.Id }), "another tenant's record is not a valid token").ConfigureAwait(false);
            await Check.ThrowsAsync<EnumerationQueryException>(() => f.Database.Sessions.EnumerateAsync(a.Id, new EnumerationQuery { Ordering = EnumerationOrderEnum.NameAscending }), "no name ordering on sessions").ConfigureAwait(false);
        }

        private static async Task BuiltInsAsync(WardenIdentityFixture f)
        {
            DatabaseDriverBase db = f.Database;
            UserRole viewer = await db.Roles.CreateAsync(new UserRole { TenantId = null, Name = "Viewer", IsBuiltIn = true, IsProtected = true }).ConfigureAwait(false);
            Permission read = await db.Permissions.CreateAsync(new Permission { TenantId = null, Name = "Read objects", ResourceTypes = new List<ResourceTypeEnum> { ResourceTypeEnum.Object }, OperationTypes = new List<OperationTypeEnum> { OperationTypeEnum.Read } }).ConfigureAwait(false);
            await db.RolePermissionMaps.CreateAsync(new RolePermissionMap { TenantId = null, RoleId = viewer.Id, PermissionId = read.Id }).ConfigureAwait(false);
            Tenant tenant = await f.TenantAsync("t").ConfigureAwait(false);

            Check.True(await db.Roles.ReadAsync(tenant.Id, viewer.Id).ConfigureAwait(false) == null, "tenant read does not return built-ins");
            Check.NotNull(await db.Roles.ReadBuiltInAsync(viewer.Id).ConfigureAwait(false), "built-in read");
            Check.NotNull(await db.Roles.ReadBuiltInByNameAsync("Viewer").ConfigureAwait(false), "built-in by name");
            Check.Equal(1L, (await f.Roles.EnumerateBuiltInRolesAsync(new EnumerationQuery()).ConfigureAwait(false)).TotalRecords, "built-in list");
            Check.Equal(0L, (await f.Roles.EnumerateRolesAsync(tenant.Id, new EnumerationQuery()).ConfigureAwait(false)).TotalRecords, "tenant list excludes built-ins");
            Check.Equal(1L, (await db.RolePermissionMaps.EnumerateBuiltInByRoleAsync(viewer.Id, new EnumerationQuery()).ConfigureAwait(false)).TotalRecords, "built-in maps");

            await ExpectRuleAsync(IdentityRuleEnum.BuiltIn, () => f.Roles.UpdateRoleAsync(tenant.Id, new UserRole { Id = viewer.Id, Name = "Mine", Active = true }), "built-in role update").ConfigureAwait(false);
            await ExpectRuleAsync(IdentityRuleEnum.BuiltIn, () => f.Roles.DeleteRoleAsync(tenant.Id, viewer.Id), "built-in role delete").ConfigureAwait(false);
            await ExpectRuleAsync(IdentityRuleEnum.BuiltIn, () => f.Roles.MapAsync(tenant.Id, viewer.Id, read.Id), "mapping into a built-in role").ConfigureAwait(false);
            await ExpectRuleAsync(IdentityRuleEnum.BuiltIn, () => f.Roles.DeletePermissionAsync(tenant.Id, read.Id), "built-in permission delete").ConfigureAwait(false);

            User user = await f.UserAsync(tenant.Id, "u@example.com").ConfigureAwait(false);
            UserRoleAssignment byId = await f.Assignments.AssignAsync(tenant.Id, new UserRoleAssignment { UserId = user.Id, RoleId = viewer.Id }).ConfigureAwait(false);
            UserRoleAssignment byName = await f.Assignments.AssignAsync(tenant.Id, new UserRoleAssignment { UserId = user.Id, RoleName = "Viewer", ResourceScope = ResourceScopeEnum.Resource, ResourceId = "wct_x", InheritsToChildren = false }).ConfigureAwait(false);
            Check.Equal(viewer.Id, byId.RoleId, "assign a built-in by ID");
            Check.Equal("wct_x", byName.ResourceId, "resource scope kept");
            Check.False(byName.InheritsToChildren, "inheritance kept");
            await ExpectRuleAsync(IdentityRuleEnum.Invalid, () => f.Assignments.AssignAsync(tenant.Id, new UserRoleAssignment { UserId = user.Id, RoleName = "Viewer", ResourceScope = ResourceScopeEnum.Resource }), "resource scope without a resource").ConfigureAwait(false);
            UserRole custom = await f.Roles.CreateRoleAsync(tenant.Id, "Viewer", "same name as a built-in").ConfigureAwait(false);
            Check.Equal(tenant.Id, custom.TenantId, "a tenant role may reuse a built-in name");
            RolePermissionMap tenantMap = await f.Roles.MapAsync(tenant.Id, custom.Id, read.Id).ConfigureAwait(false);
            Check.Equal(tenant.Id, tenantMap.TenantId, "a tenant role may map a built-in permission");
        }

        private static async Task ChildListsAsync(WardenIdentityFixture f)
        {
            Tenant tenant = await f.TenantAsync("t").ConfigureAwait(false);
            Permission perm = await f.Roles.CreatePermissionAsync(tenant.Id, "p", PermissionTypeEnum.Deny, new[] { ResourceTypeEnum.Object, ResourceTypeEnum.Object, ResourceTypeEnum.Channel }, new[] { OperationTypeEnum.Delete, OperationTypeEnum.Update }).ConfigureAwait(false);
            Permission read = await f.Roles.ReadPermissionAsync(tenant.Id, perm.Id).ConfigureAwait(false);
            Check.Equal(PermissionTypeEnum.Deny, read.PermissionType, "type");
            Check.Equal("Object,Channel", String.Join(",", read.ResourceTypes), "resource types deduplicated in order");
            Check.Equal("Delete,Update", String.Join(",", read.OperationTypes), "operations");

            read.ResourceTypes = new List<ResourceTypeEnum> { ResourceTypeEnum.All };
            read.OperationTypes = new List<OperationTypeEnum> { OperationTypeEnum.Read };
            await f.Roles.UpdatePermissionAsync(tenant.Id, read).ConfigureAwait(false);
            EnumerationResult<Permission> listed = await f.Roles.EnumeratePermissionsAsync(tenant.Id, new EnumerationQuery()).ConfigureAwait(false);
            Check.Equal("All", String.Join(",", listed.Objects[0].ResourceTypes), "replaced on update (and loaded on enumerate)");
            Check.Equal("Read", String.Join(",", listed.Objects[0].OperationTypes), "operations replaced");
            Check.Equal(1L, await CountAsync(f.Database, "permissionresourcetypes WHERE permissionguid = '" + perm.Id + "'").ConfigureAwait(false), "old child rows removed");
            await ExpectRuleAsync(IdentityRuleEnum.Invalid, () => f.Roles.CreatePermissionAsync(tenant.Id, "empty", PermissionTypeEnum.Permit, new ResourceTypeEnum[0], new[] { OperationTypeEnum.Read }), "empty list").ConfigureAwait(false);

            User user = await f.UserAsync(tenant.Id, "u@example.com").ConfigureAwait(false);
            CredentialSecret cred = await f.Credentials.CreateAsync(tenant.Id, user.Id, "c", AuthModeEnum.Hybrid).ConfigureAwait(false);
            CredentialScopeAssignment grant = await f.Assignments.GrantAsync(tenant.Id, new CredentialScopeAssignment { CredentialId = cred.Credential.Id, ResourceScope = ResourceScopeEnum.Resource, ResourceId = "wct_1", ResourceTypes = new List<ResourceTypeEnum> { ResourceTypeEnum.Object }, OperationTypes = new List<OperationTypeEnum> { OperationTypeEnum.Read, OperationTypeEnum.Write } }).ConfigureAwait(false);
            EnumerationResult<CredentialScopeAssignment> grants = await f.Assignments.EnumerateByCredentialAsync(tenant.Id, cred.Credential.Id, new EnumerationQuery()).ConfigureAwait(false);
            Check.Equal(1, grants.Objects.Count, "one grant");
            Check.Equal("Object", String.Join(",", grants.Objects[0].ResourceTypes), "grant resource types");
            Check.Equal(2, grants.Objects[0].OperationTypes.Count, "grant operations");
            Check.Equal(grant.Id, grants.Objects[0].Id, "grant ID");
            await ExpectRuleAsync(IdentityRuleEnum.Invalid, () => f.Assignments.GrantAsync(tenant.Id, new CredentialScopeAssignment { CredentialId = cred.Credential.Id }), "grant with nothing").ConfigureAwait(false);
        }

        private static async Task AuthzVersionAsync(WardenIdentityFixture f)
        {
            DatabaseDriverBase db = f.Database;
            Tenant tenant = await f.TenantAsync("t").ConfigureAwait(false);
            long v0 = await db.AuthzVersions.ReadAsync(tenant.Id).ConfigureAwait(false);
            Check.Equal(1L, v0, "tenant creation counts");
            User user = await f.UserAsync(tenant.Id, "u@example.com").ConfigureAwait(false);
            long v1 = await db.AuthzVersions.ReadAsync(tenant.Id).ConfigureAwait(false);
            Check.True(v1 > v0, "user creation increments");
            await f.SessionAsync(tenant.Id, user.Id, null).ConfigureAwait(false);
            Check.Equal(v1, await db.AuthzVersions.ReadAsync(tenant.Id).ConfigureAwait(false), "a new session does not");
            await db.Sessions.RevokeByUserAsync(tenant.Id, user.Id, "test").ConfigureAwait(false);
            long v2 = await db.AuthzVersions.ReadAsync(tenant.Id).ConfigureAwait(false);
            Check.True(v2 > v1, "revocation increments");
            await db.Credentials.TouchAsync(tenant.Id, "crd_missing", DateTime.UtcNow).ConfigureAwait(false);
            Check.Equal(v2, await db.AuthzVersions.ReadAsync(tenant.Id).ConfigureAwait(false), "touch does not");

            long g0 = await db.AuthzVersions.ReadAsync(AuthzScopes.Global).ConfigureAwait(false);
            await f.Accounts.CreateAsync("acme").ConfigureAwait(false);
            Check.True(await db.AuthzVersions.ReadAsync(AuthzScopes.Global).ConfigureAwait(false) > g0, "accounts count globally");
            Check.Equal(v2, await db.AuthzVersions.ReadAsync(tenant.Id).ConfigureAwait(false), "and not in the tenant");

            List<Task> writers = new List<Task>();
            for (int i = 0; i < 8; i++) writers.Add(Task.Run(() => db.AuthzVersions.IncrementAsync("scope_race")));
            await Task.WhenAll(writers).ConfigureAwait(false);
            Check.Equal(8L, await db.AuthzVersions.ReadAsync("scope_race").ConfigureAwait(false), "concurrent increments are not lost");
        }

        private static async Task RevocationAsync(WardenIdentityFixture f)
        {
            DatabaseDriverBase db = f.Database;
            Tenant tenant = await f.TenantAsync("t").ConfigureAwait(false);
            User user = await f.UserAsync(tenant.Id, "u@example.com").ConfigureAwait(false);
            CredentialSecret cred = await f.Credentials.CreateAsync(tenant.Id, user.Id, "c", AuthModeEnum.Hybrid).ConfigureAwait(false);

            AuthSession s1 = await f.SessionAsync(tenant.Id, user.Id, null).ConfigureAwait(false);
            AuthSession s2 = await f.SessionAsync(tenant.Id, null, cred.Credential.Id).ConfigureAwait(false);
            await f.Users.UpdateAsync(tenant.Id, new User { Id = user.Id, FirstName = user.FirstName, LastName = user.LastName, Email = user.Email, Active = false }).ConfigureAwait(false);
            Check.True((await db.Sessions.ReadAsync(s1.Id).ConfigureAwait(false))!.RevokedUtc != null, "user session revoked on disable");
            Check.True((await db.Sessions.ReadAsync(s2.Id).ConfigureAwait(false))!.RevokedUtc != null, "its credential's session too");
            Check.Equal("User disabled", (await db.Sessions.ReadAsync(s1.Id).ConfigureAwait(false))!.RevocationReason, "reason");

            AuthSession s3 = await f.SessionAsync(tenant.Id, user.Id, null).ConfigureAwait(false);
            await f.Users.SetPasswordAsync(tenant.Id, user.Id, "another good password").ConfigureAwait(false);
            Check.True((await db.Sessions.ReadAsync(s3.Id).ConfigureAwait(false))!.RevokedUtc != null, "password change revokes");

            AuthSession s4 = await f.SessionAsync(tenant.Id, null, cred.Credential.Id).ConfigureAwait(false);
            await f.Credentials.RotateAsync(tenant.Id, cred.Credential.Id).ConfigureAwait(false);
            Check.True((await db.Sessions.ReadAsync(s4.Id).ConfigureAwait(false))!.RevokedUtc != null, "rotation revokes");

            AuthSession s5 = await f.SessionAsync(tenant.Id, null, cred.Credential.Id).ConfigureAwait(false);
            Credential c = (await db.Credentials.ReadAsync(tenant.Id, cred.Credential.Id).ConfigureAwait(false))!;
            c.Active = false;
            await f.Credentials.UpdateAsync(tenant.Id, c).ConfigureAwait(false);
            Check.True((await db.Sessions.ReadAsync(s5.Id).ConfigureAwait(false))!.RevokedUtc != null, "credential disable revokes");

            AuthSession s6 = await f.SessionAsync(tenant.Id, user.Id, null).ConfigureAwait(false);
            await f.Tenants.UpdateAsync(new Tenant { Id = tenant.Id, Name = tenant.Name, Active = false }).ConfigureAwait(false);
            Check.True((await db.Sessions.ReadAsync(s6.Id).ConfigureAwait(false))!.RevokedUtc != null, "tenant disable revokes");

            Check.True(await db.Sessions.TouchAsync(s6.Id, DateTime.UtcNow).ConfigureAwait(false), "touch");
            Check.Equal(0, await db.Sessions.RevokeAsync(s6.Id, "again").ConfigureAwait(false), "a revoked session is not revoked twice");
            Check.True(await db.Sessions.DeleteExpiredAsync(DateTime.UtcNow.AddMinutes(1)).ConfigureAwait(false) >= 6, "revoked sessions pruned");
        }

        private static async Task<long> CountAsync(DatabaseDriverBase db, string fromWhere)
        {
            System.Data.DataTable t = await db.ExecuteQueryAsync("SELECT COUNT(*) AS c FROM " + fromWhere).ConfigureAwait(false);
            return RowReader.GetInt64(t.Rows[0], "c");
        }
    }
}
