namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.Http;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server.Settings;
    using Touchstone.Core;

    /// <summary>
    /// The first-run example data (<see cref="ExampleDataSeeder"/>, <c>Bootstrap.ExampleData</c>): an <c>example</c>
    /// container holding <c>hello.txt</c> in the default tenant, seeded once per database across replicas, never
    /// recreated after it is deleted, skipped when the default tenant already has containers, opt-out, and readable
    /// through Warden's REST and S3 data planes and listed by the management API like any other container.
    /// </summary>
    public static class WardenExampleDataSuite
    {
        private const string _SuiteId = "WardenExampleData";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden first-run example data: the example container and hello.txt in the default tenant",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "OnceAcrossReplicas", "Four replicas seeding together create one container, one object, and one audit record", ct => OnceAcrossReplicasAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "NotRecreated", "After the example container is deleted, a later start does not create it again", ct => NotRecreatedAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "ExistingContainers", "A database whose default tenant already has containers gets nothing, now or later", ct => ExistingContainersAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Upgrade", "A database bootstrapped before this release, never seeded and with an empty default tenant, gets the example", ct => UpgradeAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "NotReady", "Nodes that never become ready: the seeder gives up without recording, and a later start seeds", ct => NotReadyAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Resume", "A replica that stopped after creating the container is finished by the next one, without a second container", ct => ResumeAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "SomeoneElsesExample", "A container named example that a user created counts as done and is left alone", ct => SomeoneElsesAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Settings", "Bootstrap.ExampleData defaults to true and PEPPERX_WARDEN_BOOTSTRAP_EXAMPLE_DATA sets it", ct => SettingsAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "EndToEnd", "A real Warden seeds on first run; the object reads through REST as admin@pepperx and through S3; a replica and a restart after deletion add nothing", ct => EndToEndAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "OptOut", "With Bootstrap.ExampleData false the default tenant stays empty and nothing is recorded", ct => OptOutAsync(ct))
                });
        }

        private static ExampleDataOptions Fast(int attempts)
        {
            ExampleDataOptions options = new ExampleDataOptions();
            options.InitialDelayMs = 10;
            options.MaxDelayMs = 50;
            options.MaxAttempts = attempts;
            return options;
        }

        private static RequestContext AdminIn(string tenantId)
        {
            RequestContext context = WardenTestContexts.Administrator();
            context.TenantId = tenantId;
            return context;
        }

        private static Task<bool> Ready(CancellationToken token)
        {
            return Task.FromResult(true);
        }

        private static async Task<Tenant> DefaultTenantAsync(DatabaseDriverBase db, CancellationToken ct)
        {
            Tenant tenant = new Tenant();
            tenant.Id = FirstRunOptions.TenantId;
            tenant.Name = "default";
            tenant.IsProtected = true;
            return await db.Tenants.CreateAsync(tenant, ct).ConfigureAwait(false);
        }

        private static async Task<long> ContainerCountAsync(DatabaseDriverBase db, string tenantId, CancellationToken ct)
        {
            EnumerationQuery query = new EnumerationQuery { MaxResults = 100 };
            return (await db.Containers.EnumerateAsync(tenantId, query, ct).ConfigureAwait(false)).TotalRecords;
        }

        private static async Task<List<AuditRecord>> ProvisionedAsync(DatabaseDriverBase db, string tenantId, CancellationToken ct)
        {
            AuditFilter filter = new AuditFilter();
            filter.EventTypes = new List<AuditEventTypeEnum> { AuditEventTypeEnum.ContainerProvisioned };
            EnumerationQuery query = new EnumerationQuery { MaxResults = 100 };
            EnumerationResult<AuditRecord> result = await db.AuditRecords.EnumerateAsync(tenantId, filter, query, ct).ConfigureAwait(false);
            return result.Objects;
        }

        private static async Task OnceAcrossReplicasAsync(CancellationToken ct)
        {
            await using (WardenNamespaceFixture f = await WardenNamespaceFixture.OpenAsync().ConfigureAwait(false))
            {
                Tenant tenant = await DefaultTenantAsync(f.Database, ct).ConfigureAwait(false);
                f.Fake!.CreateDelay = TimeSpan.FromMilliseconds(100);
                List<Task<ExampleDataOutcomeEnum>> runs = new List<Task<ExampleDataOutcomeEnum>>();
                for (int i = 0; i < 4; i++)
                {
                    ExampleDataSeeder seeder = new ExampleDataSeeder(f.Database, f.Provisioning, "replica-" + i, Fast(200));
                    runs.Add(Task.Run(() => seeder.SeedAsync(Ready, ct)));
                }

                ExampleDataOutcomeEnum[] outcomes = await Task.WhenAll(runs).ConfigureAwait(false);
                int seeded = 0;
                foreach (ExampleDataOutcomeEnum outcome in outcomes)
                {
                    if (outcome == ExampleDataOutcomeEnum.Seeded) seeded++;
                    else Check.Equal(ExampleDataOutcomeEnum.AlreadySeeded, outcome, "every other replica finds it seeded");
                }

                Check.Equal(1, seeded, "exactly one replica seeds");
                Check.Equal(1, f.Fake.CreateCalls, "one backend create");
                Check.Equal(1L, await ContainerCountAsync(f.Database, tenant.Id, ct).ConfigureAwait(false), "one container in the default tenant");
                FrontendContainer? example = await f.Database.Containers.ReadByNameAsync(tenant.Id, ExampleDataSeeder.ContainerName, ct).ConfigureAwait(false);
                Check.NotNull(example, "the container is named example");
                Check.Equal(ContainerStateEnum.Active, example!.State, "the container is active");
                Check.True(example.BackendName.StartsWith(f.Options.BackendPrefix, StringComparison.Ordinal), "a normal wx- backend name: " + example.BackendName);
                Check.True(example.CreatedBy == null, "created by the system, not a principal");
                Check.Equal(1, f.Fake.Objects.Count, "one object written");
                string stored;
                Check.True(f.Fake.Objects.TryGetValue(example.BackendName + "/" + ExampleDataSeeder.ObjectKey, out stored!), "hello.txt is in the example container");
                Check.True(stored.StartsWith(ExampleDataSeeder.ContentType + "\n", StringComparison.Ordinal), "text/plain");
                Check.True(stored.Contains("127.0.0.1", StringComparison.Ordinal) && !stored.Contains("localhost", StringComparison.Ordinal), "the instructions use 127.0.0.1");
                Check.True(stored.Contains("aws s3 cp s3://example/hello.txt", StringComparison.Ordinal), "an S3 one-liner");
                Check.True(stored.Contains("/v1.0/containers/example/object?key=hello.txt", StringComparison.Ordinal), "a REST one-liner");

                List<AuditRecord> audits = await ProvisionedAsync(f.Database, tenant.Id, ct).ConfigureAwait(false);
                Check.Equal(1, audits.Count, "one ContainerProvisioned audit record");
                Check.Equal(example.Id, audits[0].ResourceId, "for the example container");
                Check.True(audits[0].PrincipalType == null && audits[0].PrincipalId == null, "a system event, with no principal");
                Check.True(await ExampleDataSeeder.IsRecordedAsync(f.Database, ct).ConfigureAwait(false), "recorded as seeded");
                Lease? done = await f.Database.Leases.ReadAsync(ExampleDataSeeder.DoneLeaseName, ct).ConfigureAwait(false);
                Check.Equal(ExampleDataSeeder.DoneHolder, done!.Holder, "the record's holder is not a replica");
                Check.True(done.ExpiresUtc.Year >= 9999, "the record does not expire");
                Check.True(await f.Database.Leases.ReadAsync(ExampleDataSeeder.LockLeaseName, ct).ConfigureAwait(false) == null, "the work lock is released");
            }
        }

        private static async Task NotRecreatedAsync(CancellationToken ct)
        {
            await using (WardenNamespaceFixture f = await WardenNamespaceFixture.OpenAsync().ConfigureAwait(false))
            {
                Tenant tenant = await DefaultTenantAsync(f.Database, ct).ConfigureAwait(false);
                Check.Equal(ExampleDataOutcomeEnum.Seeded, await new ExampleDataSeeder(f.Database, f.Provisioning, "first", Fast(5)).SeedAsync(Ready, ct).ConfigureAwait(false), "seeded");
                ContainerOperationResult deleted = await f.Provisioning.DeleteAsync(AdminIn(tenant.Id), ExampleDataSeeder.ContainerName, true, null, ct).ConfigureAwait(false);
                Check.True(deleted.IsSuccess, "the administrator deletes the example container: " + deleted);
                Check.Equal(0L, await ContainerCountAsync(f.Database, tenant.Id, ct).ConfigureAwait(false), "the default tenant is empty");

                Check.Equal(ExampleDataOutcomeEnum.AlreadySeeded, await new ExampleDataSeeder(f.Database, f.Provisioning, "second", Fast(5)).SeedAsync(Ready, ct).ConfigureAwait(false), "a later start finds it seeded");
                Check.Equal(0L, await ContainerCountAsync(f.Database, tenant.Id, ct).ConfigureAwait(false), "the example container is not recreated");
                Check.Equal(1, f.Fake!.CreateCalls, "no second backend create");
            }
        }

        private static async Task ExistingContainersAsync(CancellationToken ct)
        {
            await using (WardenNamespaceFixture f = await WardenNamespaceFixture.OpenAsync().ConfigureAwait(false))
            {
                Tenant tenant = await DefaultTenantAsync(f.Database, ct).ConfigureAwait(false);
                ContainerOperationResult mine = await f.Provisioning.CreateAsync(AdminIn(tenant.Id), "reports", null, null, ct).ConfigureAwait(false);
                Check.True(mine.IsSuccess, "the default tenant has a container of its own: " + mine);

                Check.Equal(ExampleDataOutcomeEnum.Skipped, await new ExampleDataSeeder(f.Database, f.Provisioning, "upgrade", Fast(5)).SeedAsync(Ready, ct).ConfigureAwait(false), "skipped");
                Check.True(await f.Database.Containers.ReadByNameAsync(tenant.Id, ExampleDataSeeder.ContainerName, ct).ConfigureAwait(false) == null, "no example container");
                Check.True(await ExampleDataSeeder.IsRecordedAsync(f.Database, ct).ConfigureAwait(false), "recorded, so it is never offered again");

                // Even once the tenant is emptied.
                await f.Provisioning.DeleteAsync(AdminIn(tenant.Id), "reports", true, null, ct).ConfigureAwait(false);
                Check.Equal(ExampleDataOutcomeEnum.AlreadySeeded, await new ExampleDataSeeder(f.Database, f.Provisioning, "later", Fast(5)).SeedAsync(Ready, ct).ConfigureAwait(false), "a later start does nothing");
                Check.Equal(0L, await ContainerCountAsync(f.Database, tenant.Id, ct).ConfigureAwait(false), "still empty");
            }
        }

        private static async Task UpgradeAsync(CancellationToken ct)
        {
            await using (WardenNamespaceFixture f = await WardenNamespaceFixture.OpenAsync().ConfigureAwait(false))
            {
                // A database from before this release: a default tenant with no containers and no record. Other
                // tenants' containers do not count.
                Tenant tenant = await DefaultTenantAsync(f.Database, ct).ConfigureAwait(false);
                ContainerOperationResult other = await f.Provisioning.CreateAsync(WardenNamespaceFixture.Admin(f.TenantA), "images", null, null, ct).ConfigureAwait(false);
                Check.True(other.IsSuccess, "another tenant has a container: " + other);
                Check.False(await ExampleDataSeeder.IsRecordedAsync(f.Database, ct).ConfigureAwait(false), "never seeded");

                Check.Equal(ExampleDataOutcomeEnum.Seeded, await new ExampleDataSeeder(f.Database, f.Provisioning, "upgrade", Fast(5)).SeedAsync(Ready, ct).ConfigureAwait(false), "seeded on upgrade");
                Check.NotNull(await f.Database.Containers.ReadByNameAsync(tenant.Id, ExampleDataSeeder.ContainerName, ct).ConfigureAwait(false), "the example container exists");
                Check.Equal(1L, await ContainerCountAsync(f.Database, f.TenantA.Id, ct).ConfigureAwait(false), "the other tenant is unchanged");
            }
        }

        private static async Task NotReadyAsync(CancellationToken ct)
        {
            await using (WardenNamespaceFixture f = await WardenNamespaceFixture.OpenAsync().ConfigureAwait(false))
            {
                Tenant tenant = await DefaultTenantAsync(f.Database, ct).ConfigureAwait(false);
                int probes = 0;
                Func<CancellationToken, Task<bool>> never = t =>
                {
                    Interlocked.Increment(ref probes);
                    return Task.FromResult(false);
                };

                ExampleDataOutcomeEnum outcome = await new ExampleDataSeeder(f.Database, f.Provisioning, "early", Fast(4)).SeedAsync(never, ct).ConfigureAwait(false);
                Check.Equal(ExampleDataOutcomeEnum.GaveUp, outcome, "gives up");
                Check.Equal(4, probes, "one readiness probe per attempt");
                Check.Equal(0, f.Fake!.CreateCalls, "nothing is sent to a node that is not ready");
                Check.False(await ExampleDataSeeder.IsRecordedAsync(f.Database, ct).ConfigureAwait(false), "nothing is recorded");

                // The node answers containers but not objects: still not recorded, and the next start finishes.
                f.Fake.ObjectsUnreachable = true;
                Check.Equal(ExampleDataOutcomeEnum.GaveUp, await new ExampleDataSeeder(f.Database, f.Provisioning, "flaky", Fast(3)).SeedAsync(Ready, ct).ConfigureAwait(false), "gives up while objects fail");
                Check.False(await ExampleDataSeeder.IsRecordedAsync(f.Database, ct).ConfigureAwait(false), "still not recorded");
                f.Fake.ObjectsUnreachable = false;
                Check.Equal(ExampleDataOutcomeEnum.Seeded, await new ExampleDataSeeder(f.Database, f.Provisioning, "later", Fast(3)).SeedAsync(Ready, ct).ConfigureAwait(false), "a later start seeds");
                Check.Equal(1L, await ContainerCountAsync(f.Database, tenant.Id, ct).ConfigureAwait(false), "one container");
                Check.Equal(1, f.Fake.CreateCalls, "the container from the failed run is reused");
            }
        }

        private static async Task ResumeAsync(CancellationToken ct)
        {
            await using (WardenNamespaceFixture f = await WardenNamespaceFixture.OpenAsync().ConfigureAwait(false))
            {
                Tenant tenant = await DefaultTenantAsync(f.Database, ct).ConfigureAwait(false);

                // A replica created the container and stopped while holding the lock (it expires).
                ContainerOperationResult created = await f.Provisioning.CreateAsSystemAsync(tenant.Id, ExampleDataSeeder.ContainerName, ct).ConfigureAwait(false);
                Check.True(created.IsSuccess, "the container exists: " + created);
                DateTime now = DateTime.UtcNow;
                await f.Database.Leases.TryAcquireAsync(ExampleDataSeeder.LockLeaseName, "crashed", now.AddMinutes(-10), now.AddSeconds(1), ct).ConfigureAwait(false);
                ExampleDataOptions options = Fast(200);
                Check.Equal(ExampleDataOutcomeEnum.Seeded, await new ExampleDataSeeder(f.Database, f.Provisioning, "next", options).SeedAsync(Ready, ct).ConfigureAwait(false), "the next replica finishes once the lock expires");
                Check.Equal(1L, await ContainerCountAsync(f.Database, tenant.Id, ct).ConfigureAwait(false), "one container");
                Check.Equal(1, f.Fake!.Objects.Count, "the object is written");
            }
        }

        private static async Task SomeoneElsesAsync(CancellationToken ct)
        {
            await using (WardenNamespaceFixture f = await WardenNamespaceFixture.OpenAsync().ConfigureAwait(false))
            {
                Tenant tenant = await DefaultTenantAsync(f.Database, ct).ConfigureAwait(false);
                ContainerOperationResult theirs = await f.Provisioning.CreateAsync(AdminIn(tenant.Id), ExampleDataSeeder.ContainerName, null, null, ct).ConfigureAwait(false);
                Check.True(theirs.IsSuccess, "an administrator created example: " + theirs);
                Check.Equal(ExampleDataOutcomeEnum.Skipped, await new ExampleDataSeeder(f.Database, f.Provisioning, "seeder", Fast(5)).SeedAsync(Ready, ct).ConfigureAwait(false), "counts as done");
                Check.Equal(0, f.Fake!.Objects.Count, "no object is written into it");
                Check.True(await ExampleDataSeeder.IsRecordedAsync(f.Database, ct).ConfigureAwait(false), "recorded");
            }
        }

        private static Task SettingsAsync(CancellationToken ct)
        {
            WardenSettings settings = new WardenSettings();
            Check.True(settings.Bootstrap.ExampleData, "on by default");
            WardenSettingsManager.ApplyEnvironmentOverrides(settings, name => name == "PEPPERX_WARDEN_BOOTSTRAP_EXAMPLE_DATA" ? "false" : null);
            Check.False(settings.Bootstrap.ExampleData, "the variable turns it off");
            Check.True(settings.OverriddenFields.Contains("Bootstrap.ExampleData"), "the override is reported");
            WardenSettingsManager.ApplyEnvironmentOverrides(settings, name => name == "PEPPERX_WARDEN_BOOTSTRAP_EXAMPLE_DATA" ? "TRUE" : null);
            Check.True(settings.Bootstrap.ExampleData, "and back on");
            Check.Throws<WardenConfigurationException>(() => WardenSettingsManager.ApplyEnvironmentOverrides(new WardenSettings(), name => name == "PEPPERX_WARDEN_BOOTSTRAP_EXAMPLE_DATA" ? "maybe" : null), "a value that is not a boolean is refused");
            string json = JsonSerializer.Serialize(settings.Bootstrap, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
            Check.True(json.Contains("\"exampleData\":true", StringComparison.Ordinal), "the field is bootstrap.exampleData: " + json);
            return Task.CompletedTask;
        }

        private static async Task EndToEndAsync(CancellationToken ct)
        {
            WardenHarnessOptions options = new WardenHarnessOptions();
            options.NodeCount = 1;
            options.ExampleData = true;
            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            {
                Check.NotNull(h.Server.ExampleDataSeeding, "seeding started");
                Check.Equal(ExampleDataOutcomeEnum.Seeded, await Wait(h.Server.ExampleDataSeeding!, ct).ConfigureAwait(false), "the first run seeds");
                DatabaseDriverBase db = h.Server.Database!;
                string expected = ExampleDataSeeder.HelloText(FirstRunOptions.TenantId, ExpectedOptions(h));

                // REST as the bootstrap administrator, naming the default tenant.
                Dictionary<string, string> signIn = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                signIn["x-email"] = FirstRunOptions.DefaultAdministratorEmail;
                signIn["x-password"] = FirstRunOptions.DefaultAdministratorPassword;
                WardenRestReply tokenReply = await h.HttpAsync(HttpMethod.Post, h.RestUrl + "/v1.0/token", signIn, null, ct).ConfigureAwait(false);
                Check.Equal(200, tokenReply.Status, "admin@pepperx signs in: " + tokenReply);
                string token;
                using (JsonDocument doc = JsonDocument.Parse(tokenReply.Body)) token = doc.RootElement.GetProperty("token").GetString()!;
                Dictionary<string, string> admin = WardenHarness.Bearer(token, FirstRunOptions.TenantId);
                WardenRestReply read = await h.RestAsync(HttpMethod.Get, "/v1.0/containers/example/object?key=hello.txt", admin, null, ct).ConfigureAwait(false);
                Check.Equal(200, read.Status, "REST reads hello.txt: " + read);
                Check.Equal(expected, read.Body, "the REST body is the example text");
                Check.True(read.Headers.Contains("text/plain", StringComparison.OrdinalIgnoreCase), "text/plain over REST: " + read.Headers);

                // Listed like any other container: the REST data plane and the management registry the dashboard uses.
                WardenRestReply list = await h.RestAsync(HttpMethod.Get, "/v1.0/containers", admin, null, ct).ConfigureAwait(false);
                Check.True(list.Status == 200 && list.Body.Contains("\"example\"", StringComparison.Ordinal), "REST lists example: " + list);
                WardenRestReply registry = await h.HttpAsync(HttpMethod.Get, h.ManagementUrl + "/v1.0/tenants/" + FirstRunOptions.TenantId + "/containers", WardenHarness.Bearer(token, null), null, ct).ConfigureAwait(false);
                Check.True(registry.Status == 200 && registry.Body.Contains("\"example\"", StringComparison.Ordinal), "the management registry lists example: " + registry);

                // S3 with a credential of the default tenant (S3 has no administrator sign-in).
                CredentialSecret reader = await h.CredentialAsync(FirstRunOptions.TenantId, "reader@default.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                using (AmazonS3Client s3 = h.S3Client(reader))
                {
                    ListBucketsResponse buckets = await s3.ListBucketsAsync(ct).ConfigureAwait(false);
                    bool found = false;
                    foreach (S3Bucket bucket in buckets.Buckets ?? new List<S3Bucket>()) found = found || bucket.BucketName == ExampleDataSeeder.ContainerName;
                    Check.True(found, "S3 lists example as a bucket");
                    using (GetObjectResponse get = await s3.GetObjectAsync(ExampleDataSeeder.ContainerName, ExampleDataSeeder.ObjectKey, ct).ConfigureAwait(false))
                    using (StreamReader body = new StreamReader(get.ResponseStream))
                    {
                        Check.Equal(expected, await body.ReadToEndAsync(ct).ConfigureAwait(false), "the S3 body is the example text");
                        Check.True(get.Headers.ContentType.StartsWith("text/plain", StringComparison.OrdinalIgnoreCase), "text/plain over S3: " + get.Headers.ContentType);
                    }
                }

                List<AuditRecord> audits = await ProvisionedAsync(db, FirstRunOptions.TenantId, ct).ConfigureAwait(false);
                Check.Equal(1, audits.Count, "one ContainerProvisioned audit record");
                Check.True(audits[0].PrincipalId == null, "by the system");

                // A second replica on the same database adds nothing.
                await h.StartReplicaAsync(ct).ConfigureAwait(false);
                Check.Equal(ExampleDataOutcomeEnum.AlreadySeeded, await Wait(h.Servers[h.Servers.Count - 1].ExampleDataSeeding!, ct).ConfigureAwait(false), "the replica finds it seeded");
                Check.Equal(1L, await ContainerCountAsync(db, FirstRunOptions.TenantId, ct).ConfigureAwait(false), "still one container");

                // Delete it, restart: it does not come back.
                WardenRestReply deleted = await h.RestAsync(HttpMethod.Delete, "/v1.0/containers/example?force=true", admin, null, ct).ConfigureAwait(false);
                Check.True(deleted.Status == 200 || deleted.Status == 204, "the administrator deletes example: " + deleted);
                await h.FailOverAsync(h.ActiveNode, ct).ConfigureAwait(false);
                Check.Equal(ExampleDataOutcomeEnum.AlreadySeeded, await Wait(h.Server.ExampleDataSeeding!, ct).ConfigureAwait(false), "the restart finds it seeded");
                Check.Equal(0L, await ContainerCountAsync(h.Server.Database!, FirstRunOptions.TenantId, ct).ConfigureAwait(false), "the example container is not recreated");
            }
        }

        private static async Task OptOutAsync(CancellationToken ct)
        {
            WardenHarnessOptions options = new WardenHarnessOptions();
            options.NodeCount = 1;
            options.ExampleData = false;
            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            {
                Check.True(h.Server.ExampleDataSeeding == null, "no seeding with Bootstrap.ExampleData false");
                Check.NotNull(await h.Server.Database!.Tenants.ReadAsync(FirstRunOptions.TenantId, ct).ConfigureAwait(false), "the default tenant is still bootstrapped");
                await Task.Delay(1500, ct).ConfigureAwait(false);
                Check.Equal(0L, await ContainerCountAsync(h.Server.Database!, FirstRunOptions.TenantId, ct).ConfigureAwait(false), "the default tenant stays empty");
                Check.False(await ExampleDataSeeder.IsRecordedAsync(h.Server.Database!, ct).ConfigureAwait(false), "nothing is recorded, so turning it on later still seeds an empty tenant");
            }
        }

        private static ExampleDataOptions ExpectedOptions(WardenHarness h)
        {
            ExampleDataOptions options = new ExampleDataOptions();
            options.AdministratorEmail = h.Settings.Bootstrap.AdministratorEmail;
            options.RestPort = h.Settings.DataPlane.Rest.Port;
            options.S3Port = h.Settings.DataPlane.S3.Port;
            options.S3Region = h.Settings.DataPlane.S3Protocol.Regions[0];
            return options;
        }

        private static async Task<ExampleDataOutcomeEnum> Wait(Task<ExampleDataOutcomeEnum> seeding, CancellationToken ct)
        {
            Task done = await Task.WhenAny(seeding, Task.Delay(60000, ct)).ConfigureAwait(false);
            if (done != seeding) throw new TimeoutException("the example data was not seeded within 60 seconds");
            return await seeding.ConfigureAwait(false);
        }
    }
}
