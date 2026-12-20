namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Backend;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// W7: the container namespace. The data layer on the selected provider; two tenants with the same frontend name;
    /// concurrent creates of one name; the create and delete flows against a node that refuses, collides, or does not
    /// answer; a crash between forward and commit finished by the reconciler; orphan and missing backend detection;
    /// per-tenant RESP indexes; reserved names; adoption and release; cache invalidation between replicas; and the
    /// acceptance criterion against a real in-process PepperX node.
    /// </summary>
    public static class WardenNamespaceSuite
    {
        private const string _SuiteId = "WardenNamespace";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>The suite.</returns>
        public static TestSuiteDescriptor Build()
        {
            string p = WardenTestDatabase.Provider.ToString();
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden container namespace (" + p + ")",
                cases: new List<TestCaseDescriptor>
                {
                    Case("DataLayer", p + ": container and RESP index records: uniqueness, compare-and-set states, scans, tenant isolation", DataLayerAsync),
                    Case("Names", "Backend names are wx- plus 20 lowercase sortable characters; reserved names; create bodies lose Name and RespDatabaseIndex", _ => NamesAsync(), false),
                    Case("TwoTenants", p + ": two tenants create the same frontend name and get separate backend containers", TwoTenantsAsync),
                    Case("CreateRules", p + ": create rejects bad, reserved, and taken names, denies principals without Container:Create, and audits", CreateRulesAsync),
                    Case("ConcurrentCreates", p + ": concurrent creates of one name: one wins, the rest get 409, one backend container", ConcurrentCreatesAsync),
                    Case("BackendFailures", p + ": a backend 409 is retried once with a new name; definite failures remove the record", BackendFailuresAsync),
                    Case("Delete", p + ": delete removes the record and the backend container; not empty keeps both; denied and missing", DeleteAsync),
                    Case("CrashRecovery", p + ": a crash between forward and commit is finished or rolled back by the reconciler", CrashRecoveryAsync),
                    Case("Orphans", p + ": the reconciler reports orphans and missing backends once, never deletes, and skips reserved names", OrphansAsync),
                    Case("RespIndexes", p + ": SELECT n resolves through the tenant's mapping or resp<n>, created on first use when allowed", RespIndexesAsync),
                    Case("Adoption", p + ": administrators adopt and release backend containers; reserved and prefixed names are refused", AdoptionAsync),
                    Case("Invalidation", p + ": a change on one replica invalidates the other's cache; without a channel the short lifetime applies", InvalidationAsync),
                    Case("Acceptance", p + ": tenants A and B each create images on a real node, write different data over REST and RESP, and see only their own", AcceptanceAsync, false)
                });
        }

        private static TestCaseDescriptor Case(string id, string name, Func<WardenNamespaceFixture?, Task> body, bool ownFixture = true)
        {
            return new TestCaseDescriptor(_SuiteId, id, name, async _ =>
            {
                if (!ownFixture)
                {
                    await body(null).ConfigureAwait(false);
                    return;
                }

                await using (WardenNamespaceFixture f = await WardenNamespaceFixture.OpenAsync().ConfigureAwait(false))
                {
                    await body(f).ConfigureAwait(false);
                }
            });
        }

        private static FrontendContainer Record(string tenantId, string name, string backendName, ContainerStateEnum state)
        {
            FrontendContainer c = new FrontendContainer();
            c.TenantId = tenantId;
            c.Name = name;
            c.BackendName = backendName;
            c.State = state;
            return c;
        }

        private static async Task<int> CountAuditAsync(WardenNamespaceFixture f, AuditEventTypeEnum eventType)
        {
            AuditFilter filter = new AuditFilter();
            filter.EventTypes = new List<AuditEventTypeEnum> { eventType };
            EnumerationQuery query = new EnumerationQuery();
            query.MaxResults = 1000;
            EnumerationResult<AuditRecord> page = await f.Audit.EnumerateSystemAsync(filter, query).ConfigureAwait(false);
            return page.Objects.Count;
        }

        private static async Task DataLayerAsync(WardenNamespaceFixture? fx)
        {
            WardenNamespaceFixture f = fx!;
            DatabaseDriverBase db = f.Database;
            string a = f.TenantA.Id;
            string b = f.TenantB.Id;

            FrontendContainer? c1 = await db.Containers.CreateAsync(Record(a, "images", "wx-test000000000000001", ContainerStateEnum.Provisioning)).ConfigureAwait(false);
            Check.NotNull(c1, "created");
            Check.Equal(ContainerStateEnum.Provisioning, c1!.State, "state stored");
            Check.True(c1.Id.StartsWith("wct_", StringComparison.Ordinal), "wct_ ID");
            Check.True(await db.Containers.CreateAsync(Record(a, "images", "wx-test000000000000002", ContainerStateEnum.Active)).ConfigureAwait(false) == null, "same name in the tenant refused");
            Check.True(await db.Containers.CreateAsync(Record(b, "other", "wx-test000000000000001", ContainerStateEnum.Active)).ConfigureAwait(false) == null, "same backend name refused");
            FrontendContainer? c2 = await db.Containers.CreateAsync(Record(b, "images", "wx-test000000000000002", ContainerStateEnum.Active)).ConfigureAwait(false);
            Check.NotNull(c2, "same name in another tenant");

            Check.True(await db.Containers.ReadAsync(b, c1.Id).ConfigureAwait(false) == null, "read is tenant-scoped");
            Check.Equal(c1.Id, (await db.Containers.ReadByNameAsync(a, "images").ConfigureAwait(false))?.Id, "read by name");
            Check.Equal(c2!.Id, (await db.Containers.ReadByBackendNameAsync("wx-test000000000000002").ConfigureAwait(false))?.Id, "read by backend name");
            List<FrontendContainer> many = await db.Containers.ReadByBackendNamesAsync(new List<string> { "wx-test000000000000001", "wx-test000000000000002", "wx-none", "wx-test000000000000001" }).ConfigureAwait(false);
            Check.Equal(2, many.Count, "read by several backend names, duplicates and unknown names skipped");
            Check.Equal(0, (await db.Containers.ReadByBackendNamesAsync(new List<string>()).ConfigureAwait(false)).Count, "empty list");

            Check.False(await db.Containers.TransitionAsync(a, c1.Id, ContainerStateEnum.Active, ContainerStateEnum.Deleting).ConfigureAwait(false), "transition from the wrong state refused");
            Check.False(await db.Containers.TransitionAsync(b, c1.Id, ContainerStateEnum.Provisioning, ContainerStateEnum.Active).ConfigureAwait(false), "transition in another tenant refused");
            Check.True(await db.Containers.ChangeBackendNameAsync(a, c1.Id, "wx-test000000000000003").ConfigureAwait(false), "backend name changed while provisioning");
            Check.False(await db.Containers.ChangeBackendNameAsync(a, c1.Id, "wx-test000000000000002").ConfigureAwait(false), "a mapped backend name is refused");
            Check.True(await db.Containers.TransitionAsync(a, c1.Id, ContainerStateEnum.Provisioning, ContainerStateEnum.Active).ConfigureAwait(false), "provisioning to active");
            Check.False(await db.Containers.TransitionAsync(a, c1.Id, ContainerStateEnum.Provisioning, ContainerStateEnum.Active).ConfigureAwait(false), "second transition refused");
            Check.False(await db.Containers.ChangeBackendNameAsync(a, c1.Id, "wx-test000000000000009").ConfigureAwait(false), "backend name fixed once active");
            FrontendContainer? now = await db.Containers.ReadAsync(a, c1.Id).ConfigureAwait(false);
            Check.Equal(ContainerStateEnum.Active, now!.State, "active");
            Check.Equal("wx-test000000000000003", now.BackendName, "new backend name");

            for (int i = 0; i < 3; i++)
            {
                await db.Containers.CreateAsync(Record(a, "bulk-" + i, "wx-bulk" + i, i == 0 ? ContainerStateEnum.Deleting : ContainerStateEnum.Active)).ConfigureAwait(false);
            }

            List<FrontendContainer> pending = await db.Containers.ListPendingAsync(DateTime.UtcNow.AddMinutes(1), 10).ConfigureAwait(false);
            Check.Equal(1, pending.Count, "one record pending");
            Check.Equal("bulk-0", pending[0].Name, "the deleting record");
            Check.Equal(0, (await db.Containers.ListPendingAsync(DateTime.UtcNow.AddMinutes(-5), 10).ConfigureAwait(false)).Count, "nothing pending before the grace cutoff");

            List<string> seen = new List<string>();
            string? after = null;
            while (true)
            {
                List<FrontendContainer> page = await db.Containers.ListPageAsync(after, 2).ConfigureAwait(false);
                foreach (FrontendContainer row in page) seen.Add(row.Id);
                if (page.Count < 2) break;
                after = page[page.Count - 1].Id;
            }

            Check.Equal(5, seen.Count, "keyset pages cover every record");
            Check.Equal(5, new HashSet<string>(seen).Count, "no record twice");

            Dictionary<ContainerStateEnum, long> counts = await db.Containers.CountByStateAsync().ConfigureAwait(false);
            Check.Equal(4L, counts[ContainerStateEnum.Active], "active count");
            Check.Equal(1L, counts[ContainerStateEnum.Deleting], "deleting count");
            Check.Equal(0L, counts[ContainerStateEnum.Provisioning], "provisioning count");

            EnumerationResult<FrontendContainer> listA = await db.Containers.EnumerateAsync(a, new EnumerationQuery { MaxResults = 100, Ordering = EnumerationOrderEnum.NameAscending }).ConfigureAwait(false);
            Check.Equal(4, listA.Objects.Count, "tenant A enumerates its four");
            Check.Equal("bulk-0", listA.Objects[0].Name, "ordered by name");
            EnumerationResult<FrontendContainer> listB = await db.Containers.EnumerateAsync(b, null).ConfigureAwait(false);
            Check.Equal(1, listB.Objects.Count, "tenant B enumerates its one");

            ContainerRespIndex? m1 = await db.ContainerRespIndexes.AssignAsync(a, c1.Id, 3).ConfigureAwait(false);
            Check.NotNull(m1, "index assigned");
            Check.True(m1!.Id.StartsWith("cri_", StringComparison.Ordinal), "cri_ ID");
            Check.Equal(c1.Id, (await db.ContainerRespIndexes.ReadAsync(a, 3).ConfigureAwait(false))?.ContainerId, "read by index");
            Check.True(await db.ContainerRespIndexes.ReadAsync(b, 3).ConfigureAwait(false) == null, "index is per tenant");
            Check.NotNull(await db.ContainerRespIndexes.AssignAsync(b, c2.Id, 3).ConfigureAwait(false), "tenant B claims the same index");
            FrontendContainer? bulk1 = await db.Containers.ReadByNameAsync(a, "bulk-1").ConfigureAwait(false);
            Check.True(await db.ContainerRespIndexes.AssignAsync(a, bulk1!.Id, 3).ConfigureAwait(false) == null, "an index held by another container is refused");
            Check.NotNull(await db.ContainerRespIndexes.AssignAsync(a, c1.Id, 3).ConfigureAwait(false), "reassigning the holder's own index is a no-op");
            Check.NotNull(await db.ContainerRespIndexes.AssignAsync(a, c1.Id, 5).ConfigureAwait(false), "moving to another index");
            Check.True(await db.ContainerRespIndexes.ReadAsync(a, 3).ConfigureAwait(false) == null, "the old index is free");
            Check.Equal(5, (await db.ContainerRespIndexes.ReadByContainerAsync(a, c1.Id).ConfigureAwait(false))?.RespIndex, "read by container");
            Check.NotNull(await db.ContainerRespIndexes.AssignAsync(a, bulk1.Id, 3).ConfigureAwait(false), "freed index claimed by another");
            Check.Equal(2, (await db.ContainerRespIndexes.ListAsync(a).ConfigureAwait(false)).Count, "list");
            Check.True(await db.ContainerRespIndexes.ClearAsync(a, bulk1.Id).ConfigureAwait(false), "clear");
            Check.False(await db.ContainerRespIndexes.ClearAsync(a, bulk1.Id).ConfigureAwait(false), "clear again");

            Check.False(await db.Containers.DeleteInStateAsync(a, c1.Id, ContainerStateEnum.Deleting).ConfigureAwait(false), "delete in the wrong state refused");
            Check.NotNull(await db.ContainerRespIndexes.ReadByContainerAsync(a, c1.Id).ConfigureAwait(false), "mapping kept by the refused delete");
            Check.True(await db.Containers.DeleteInStateAsync(a, c1.Id, ContainerStateEnum.Active).ConfigureAwait(false), "delete in state");
            Check.True(await db.ContainerRespIndexes.ReadByContainerAsync(a, c1.Id).ConfigureAwait(false) == null, "mapping deleted with the container");
            Check.False(await db.Containers.DeleteAsync(a, c1.Id).ConfigureAwait(false), "delete again");
            Check.False(await db.Containers.DeleteAsync(a, c2.Id).ConfigureAwait(false), "delete in another tenant refused");
            Check.True(await db.Containers.DeleteAsync(b, c2.Id).ConfigureAwait(false), "delete");
            Check.True(await db.ContainerRespIndexes.ReadAsync(b, 3).ConfigureAwait(false) == null, "tenant B's mapping deleted with its container");
        }

        private static Task NamesAsync()
        {
            NamespaceOptions options = new NamespaceOptions();
            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            string previous = String.Empty;
            for (int i = 0; i < 200; i++)
            {
                string name = ContainerNameRules.NewBackendName(options.BackendPrefix);
                Check.Equal(23, name.Length, "wx- plus 20 characters");
                Check.True(name.StartsWith("wx-", StringComparison.Ordinal), "prefix");
                Check.True(ContainerNameRules.IsValidName(name), "valid container and S3 bucket name");
                Check.True(String.CompareOrdinal(name.Substring(3, 9), previous) >= 0, "time part sorts");
                previous = name.Substring(3, 9);
                names.Add(name);
            }

            Check.Equal(200, names.Count, "unique");

            options.ReservedNames = new List<string> { " Admin ", null!, "" };
            Check.Equal(1, options.ReservedNames.Count, "reserved names trimmed, lowercased, blanks dropped");
            Check.True(ContainerNameRules.IsReserved("wx-system-state", options), "wx-system-* reserved");
            Check.True(ContainerNameRules.IsReserved("wx-system-anything", options), "any wx-system- name reserved");
            Check.True(ContainerNameRules.IsReserved("admin", options), "configured name reserved");
            Check.False(ContainerNameRules.IsReserved("images", options), "ordinary name");
            Check.False(ContainerNameRules.IsReserved("wx-images", options), "wx- alone is not reserved for frontend names");
            options.BackendPrefix = "px-";
            Check.True(ContainerNameRules.IsReserved("px-system-x", options), "prefix plus system- reserved");
            Check.True(ContainerNameRules.IsReserved("wx-system-x", options), "wx-system- reserved whatever the prefix");
            Check.Throws<ArgumentException>(() => options.BackendPrefix = "-x", "prefix starting with a hyphen");
            Check.Throws<ArgumentException>(() => options.BackendPrefix = "WX", "uppercase prefix");
            Check.Throws<ArgumentOutOfRangeException>(() => options.RespDatabasesPerTenant = 0, "zero indexes");
            Check.Equal("resp7", ContainerNameRules.RespContainerName(7, new NamespaceOptions()), "resp<n>");

            string body = RestBackendContainerClient.BuildCreateBody("wx-abc", "{\"name\":\"images\",\"RespDatabaseIndex\":4,\"Tags\":{\"team\":\"a\"}}");
            JsonObject parsed = JsonNode.Parse(body)!.AsObject();
            Check.Equal("wx-abc", parsed["Name"]!.GetValue<string>(), "name replaced");
            Check.False(parsed.ContainsKey("name"), "client name removed");
            Check.False(parsed.ContainsKey("RespDatabaseIndex"), "global RESP index never claimed");
            Check.Equal("a", parsed["Tags"]!["team"]!.GetValue<string>(), "other properties kept");
            Check.Equal("{\"Name\":\"wx-abc\"}", RestBackendContainerClient.BuildCreateBody("wx-abc", null), "no body");
            Check.Throws<ArgumentException>(() => RestBackendContainerClient.BuildCreateBody("wx-abc", "[1]"), "array body");
            Check.Throws<ArgumentException>(() => RestBackendContainerClient.BuildCreateBody("wx-abc", "{"), "bad JSON");
            return Task.CompletedTask;
        }

        private static async Task TwoTenantsAsync(WardenNamespaceFixture? fx)
        {
            WardenNamespaceFixture f = fx!;
            ContainerOperationResult a = await f.Provisioning.CreateAsync(WardenNamespaceFixture.Admin(f.TenantA), "images").ConfigureAwait(false);
            ContainerOperationResult b = await f.Provisioning.CreateAsync(WardenNamespaceFixture.Admin(f.TenantB), "images").ConfigureAwait(false);
            Check.True(a.IsSuccess, "tenant A creates images: " + a);
            Check.True(b.IsSuccess, "tenant B creates images: " + b);
            Check.Equal(201, a.StatusCode, "201");
            Check.Equal(ContainerStateEnum.Active, a.Container!.State, "active");
            Check.True(a.Container.BackendName != b.Container!.BackendName, "different backend names");
            Check.True(f.Fake!.Containers.ContainsKey(a.Container.BackendName) && f.Fake.Containers.ContainsKey(b.Container.BackendName), "both backend containers exist");
            Check.False(f.Fake.Containers.ContainsKey("images"), "the frontend name never reaches the node");

            Check.Equal(a.Container.BackendName, await f.Namespace.ToBackendNameAsync(f.TenantA.Id, "images").ConfigureAwait(false), "A resolves to its own");
            Check.Equal(b.Container.BackendName, await f.Namespace.ToBackendNameAsync(f.TenantB.Id, "images").ConfigureAwait(false), "B resolves to its own");
            Check.Equal("images", await f.Namespace.ToFrontendNameAsync(f.TenantA.Id, a.Container.BackendName).ConfigureAwait(false), "reverse for A");
            Check.True(await f.Namespace.ToFrontendNameAsync(f.TenantA.Id, b.Container.BackendName).ConfigureAwait(false) == null, "A cannot reverse-resolve B's backend name");
            Check.True(await f.Namespace.ToBackendNameAsync(f.TenantA.Id, "videos").ConfigureAwait(false) == null, "unknown name");

            Dictionary<string, FrontendContainer> visible = await f.Namespace.ResolveBackendManyAsync(f.TenantA.Id, new List<string> { a.Container.BackendName, b.Container.BackendName, "wx-unknown" }).ConfigureAwait(false);
            Check.Equal(1, visible.Count, "a list response keeps only A's container");
            Check.True(visible.ContainsKey(a.Container.BackendName), "A's container");
            Dictionary<string, FrontendContainer> again = await f.Namespace.ResolveBackendManyAsync(f.TenantB.Id, new List<string> { a.Container.BackendName, b.Container.BackendName }).ConfigureAwait(false);
            Check.Equal(1, again.Count, "from the cache, B sees only B's");
            Check.True(again.ContainsKey(b.Container.BackendName), "B's container");
        }

        private static async Task CreateRulesAsync(WardenNamespaceFixture? fx)
        {
            WardenNamespaceFixture f = fx!;
            RequestContext admin = WardenNamespaceFixture.Admin(f.TenantA);
            Check.Equal(ContainerOperationResultEnum.Invalid, (await f.Provisioning.CreateAsync(admin, "Bad_Name").ConfigureAwait(false)).Outcome, "invalid name");
            Check.Equal(400, (await f.Provisioning.CreateAsync(admin, "ab").ConfigureAwait(false)).StatusCode, "too short");
            ContainerOperationResult reserved = await f.Provisioning.CreateAsync(admin, "wx-system-state").ConfigureAwait(false);
            Check.Equal(ContainerOperationResultEnum.Reserved, reserved.Outcome, "wx-system- reserved");
            Check.Equal("ReservedName", reserved.Error, "error code");
            Check.Equal(ContainerOperationResultEnum.Reserved, (await f.Provisioning.CreateAsync(admin, "admin").ConfigureAwait(false)).Outcome, "configured reserved name");
            Check.Equal(ContainerOperationResultEnum.Reserved, (await f.Provisioning.CreateAsync(admin, "legacy-reserved").ConfigureAwait(false)).Outcome, "configured reserved name, case-insensitive");

            foreach (string body in new string[] { "{\"ProtectionPolicyId\":\"pol_default\"}", "{\"volatile\":true}" })
            {
                ContainerOperationResult protection = await f.Provisioning.CreateAsync(admin, "protected", body).ConfigureAwait(false);
                Check.Equal("403 ProtectionNotAllowed", protection.StatusCode + " " + protection.Error, "a tenant does not choose its protection: " + body);
            }

            ContainerOperationResult denied = await f.Provisioning.CreateAsync(WardenNamespaceFixture.Member(f.TenantA), "photos").ConfigureAwait(false);
            Check.Equal(ContainerOperationResultEnum.Denied, denied.Outcome, "member without Container:Create denied (D17)");
            Check.Equal(403, denied.StatusCode, "403");

            RequestContext noTenant = WardenNamespaceFixture.Admin(f.TenantA);
            noTenant.TenantId = null;
            Check.Equal(401, (await f.Provisioning.CreateAsync(noTenant, "photos").ConfigureAwait(false)).StatusCode, "no tenant");
            Check.Equal(0, f.Fake!.CreateCalls, "nothing reached the node");

            ContainerOperationResult ok = await f.Provisioning.CreateAsync(admin, "photos", "{\"Tags\":{\"k\":\"v\"},\"RespDatabaseIndex\":2,\"ProtectionPolicyId\":null,\"Volatile\":false}").ConfigureAwait(false);
            Check.True(ok.IsSuccess, "created: " + ok);
            JsonObject sent = JsonNode.Parse(f.Fake.LastCreateBody!)!.AsObject();
            Check.Equal(ok.Container!.BackendName, sent["Name"]!.GetValue<string>(), "the node got the backend name");
            Check.False(sent.ContainsKey("RespDatabaseIndex"), "no global RESP index");
            Check.Equal("ContainerCreate", admin.RequestType, "classified as ContainerCreate");
            Check.Equal(ResourceTypeEnum.Container, admin.Authorization.ResourceType, "authorized on Container");
            Check.Equal(OperationTypeEnum.Create, admin.Authorization.OperationType, "authorized for Create");

            ContainerOperationResult taken = await f.Provisioning.CreateAsync(admin, "photos").ConfigureAwait(false);
            Check.Equal(409, taken.StatusCode, "taken name");
            Check.Equal("ContainerExists", taken.Error, "error code");
            Check.Equal(1, f.Fake.CreateCalls, "the taken name never reached the node");
            Check.Equal(1, await CountAuditAsync(f, AuditEventTypeEnum.ContainerProvisioned).ConfigureAwait(false), "one ContainerProvisioned record");

            AuditFilter filter = new AuditFilter();
            filter.EventTypes = new List<AuditEventTypeEnum> { AuditEventTypeEnum.ContainerProvisioned };
            EnumerationResult<AuditRecord> records = await f.Audit.EnumerateAsync(f.TenantA.Id, filter, null).ConfigureAwait(false);
            Check.Equal(1, records.Objects.Count, "visible to the tenant");
            Check.Equal(ok.Container.Id, records.Objects[0].ResourceId, "resource is the container ID");
            Check.False((records.Objects[0].StatusDescription ?? String.Empty).Contains("wx-", StringComparison.Ordinal), "no backend name in a tenant's audit");
        }

        private static async Task ConcurrentCreatesAsync(WardenNamespaceFixture? fx)
        {
            WardenNamespaceFixture f = fx!;
            f.Fake!.CreateDelay = TimeSpan.FromMilliseconds(50);
            List<Task<ContainerOperationResult>> tasks = new List<Task<ContainerOperationResult>>();
            for (int i = 0; i < 8; i++) tasks.Add(Task.Run(() => f.Provisioning.CreateAsync(WardenNamespaceFixture.Admin(f.TenantA), "photos")));
            ContainerOperationResult[] results = await Task.WhenAll(tasks).ConfigureAwait(false);
            int ok = 0;
            int conflict = 0;
            foreach (ContainerOperationResult r in results)
            {
                if (r.IsSuccess) ok++;
                else if (r.Outcome == ContainerOperationResultEnum.Conflict && r.StatusCode == 409) conflict++;
            }

            Check.Equal(1, ok, "exactly one create wins");
            Check.Equal(7, conflict, "the rest get 409");
            Check.Equal(1, f.Fake.CreateCalls, "one backend container created");
            Check.Equal(1, f.Fake.Containers.Count, "one backend container exists");
            EnumerationResult<FrontendContainer> list = await f.Database.Containers.EnumerateAsync(f.TenantA.Id, null).ConfigureAwait(false);
            Check.Equal(1, list.Objects.Count, "one record");
            Check.Equal(ContainerStateEnum.Active, list.Objects[0].State, "active");
        }

        private static async Task BackendFailuresAsync(WardenNamespaceFixture? fx)
        {
            WardenNamespaceFixture f = fx!;
            RequestContext admin = WardenNamespaceFixture.Admin(f.TenantA);
            f.Fake!.NextCreate.Enqueue(BackendOutcomeEnum.Conflict);
            ContainerOperationResult retried = await f.Provisioning.CreateAsync(admin, "retry").ConfigureAwait(false);
            Check.True(retried.IsSuccess, "a backend 409 is retried with a new name: " + retried);
            Check.Equal(2, f.Fake.CreateCalls, "two calls");
            Check.True(f.Fake.Containers.ContainsKey(retried.Container!.BackendName), "the second name exists");

            f.Fake.NextCreate.Enqueue(BackendOutcomeEnum.Conflict);
            f.Fake.NextCreate.Enqueue(BackendOutcomeEnum.Conflict);
            ContainerOperationResult twice = await f.Provisioning.CreateAsync(admin, "twice").ConfigureAwait(false);
            Check.Equal(ContainerOperationResultEnum.BackendRejected, twice.Outcome, "a second 409 fails");
            Check.Equal(502, twice.StatusCode, "502, not the tenant's name conflict");
            Check.True(await f.Database.Containers.ReadByNameAsync(f.TenantA.Id, "twice").ConfigureAwait(false) == null, "record removed");

            f.Fake.NextCreate.Enqueue(BackendOutcomeEnum.Rejected);
            ContainerOperationResult rejected = await f.Provisioning.CreateAsync(admin, "rejected").ConfigureAwait(false);
            Check.Equal(ContainerOperationResultEnum.BackendRejected, rejected.Outcome, "definite failure");
            Check.Equal(400, rejected.StatusCode, "the node's status");
            Check.NotNull(rejected.Backend, "the node's answer is passed on");
            Check.True(await f.Database.Containers.ReadByNameAsync(f.TenantA.Id, "rejected").ConfigureAwait(false) == null, "record removed");
            Check.True((await f.Provisioning.CreateAsync(admin, "rejected").ConfigureAwait(false)).IsSuccess, "the name is free again");

            f.Fake.NextCreate.Enqueue(BackendOutcomeEnum.Unavailable);
            ContainerOperationResult lost = await f.Provisioning.CreateAsync(admin, "lost").ConfigureAwait(false);
            Check.True(lost.IsSuccess, "a lost answer is settled by checking existence: " + lost);
            Check.Equal(ContainerStateEnum.Active, lost.Container!.State, "active");

            f.Fake.Unreachable = true;
            ContainerOperationResult down = await f.Provisioning.CreateAsync(admin, "down").ConfigureAwait(false);
            Check.Equal(ContainerOperationResultEnum.BackendUnavailable, down.Outcome, "unknown outcome");
            Check.Equal(503, down.StatusCode, "503");
            Check.Equal(ContainerStateEnum.Provisioning, (await f.Database.Containers.ReadByNameAsync(f.TenantA.Id, "down").ConfigureAwait(false))?.State, "left provisioning for the reconciler");
            Check.True(await f.Namespace.ResolveAsync(f.TenantA.Id, "down").ConfigureAwait(false) == null, "a provisioning container does not resolve");
            Check.Equal(3, await CountAuditAsync(f, AuditEventTypeEnum.ContainerProvisionFailed).ConfigureAwait(false), "failures audited");
        }

        private static async Task DeleteAsync(WardenNamespaceFixture? fx)
        {
            WardenNamespaceFixture f = fx!;
            RequestContext admin = WardenNamespaceFixture.Admin(f.TenantA);
            ContainerOperationResult created = await f.Provisioning.CreateAsync(admin, "images").ConfigureAwait(false);
            string backend = created.Container!.BackendName;
            await f.Resp.SetIndexAsync(admin, "images", 4).ConfigureAwait(false);
            Check.NotNull(await f.Namespace.ResolveAsync(f.TenantA.Id, "images").ConfigureAwait(false), "resolves (and is cached)");

            RequestContext member = WardenNamespaceFixture.Member(f.TenantA);
            ContainerOperationResult denied = await f.Provisioning.DeleteAsync(member, "images").ConfigureAwait(false);
            Check.Equal(403, denied.StatusCode, "member denied");
            Check.Equal(created.Container.Id, member.Authorization.ResourceId, "authorized against the container ID");
            Check.Equal(OperationTypeEnum.Delete, member.Authorization.OperationType, "for Delete");
            Check.Equal(404, (await f.Provisioning.DeleteAsync(admin, "missing").ConfigureAwait(false)).StatusCode, "missing");
            Check.Equal(404, (await f.Provisioning.DeleteAsync(WardenNamespaceFixture.Admin(f.TenantB), "images").ConfigureAwait(false)).StatusCode, "another tenant's name is not found");

            f.Fake!.NotEmpty[backend] = true;
            ContainerOperationResult notEmpty = await f.Provisioning.DeleteAsync(admin, "images").ConfigureAwait(false);
            Check.Equal(409, notEmpty.StatusCode, "not empty");
            Check.Equal("NotEmpty", notEmpty.Error, "error code");
            Check.Equal(ContainerStateEnum.Active, (await f.Database.Containers.ReadByNameAsync(f.TenantA.Id, "images").ConfigureAwait(false))?.State, "back to active");
            Check.NotNull(await f.Namespace.ResolveAsync(f.TenantA.Id, "images").ConfigureAwait(false), "resolves again");
            Check.True(f.Fake.Containers.ContainsKey(backend), "backend kept");

            ContainerOperationResult deleted = await f.Provisioning.DeleteAsync(admin, "images", true).ConfigureAwait(false);
            Check.True(deleted.IsSuccess, "force delete: " + deleted);
            Check.Equal(204, deleted.StatusCode, "204");
            Check.False(f.Fake.Containers.ContainsKey(backend), "backend deleted");
            Check.True(await f.Database.Containers.ReadByNameAsync(f.TenantA.Id, "images").ConfigureAwait(false) == null, "record deleted");
            Check.True(await f.Database.ContainerRespIndexes.ReadAsync(f.TenantA.Id, 4).ConfigureAwait(false) == null, "RESP index mapping deleted");
            Check.True(await f.Namespace.ResolveAsync(f.TenantA.Id, "images").ConfigureAwait(false) == null, "cache invalidated");
            Check.Equal(1, await CountAuditAsync(f, AuditEventTypeEnum.ContainerDeleted).ConfigureAwait(false), "audited");

            ContainerOperationResult again = await f.Provisioning.CreateAsync(admin, "images").ConfigureAwait(false);
            Check.True(again.IsSuccess && again.Container!.BackendName != backend, "the name can be created again, with a new backend name");

            f.Fake.NextDelete.Enqueue(BackendOutcomeEnum.Unavailable);
            Check.True((await f.Provisioning.DeleteAsync(admin, "images").ConfigureAwait(false)).IsSuccess, "a lost delete answer is settled by checking existence");

            await f.Provisioning.CreateAsync(admin, "stuck").ConfigureAwait(false);
            f.Fake.Unreachable = true;
            ContainerOperationResult stuck = await f.Provisioning.DeleteAsync(admin, "stuck").ConfigureAwait(false);
            Check.Equal(503, stuck.StatusCode, "unknown outcome");
            Check.Equal(ContainerStateEnum.Deleting, (await f.Database.Containers.ReadByNameAsync(f.TenantA.Id, "stuck").ConfigureAwait(false))?.State, "left deleting");
            Check.True(await f.Namespace.ResolveAsync(f.TenantA.Id, "stuck").ConfigureAwait(false) == null, "a deleting container does not resolve");
        }

        private static async Task CrashRecoveryAsync(WardenNamespaceFixture? fx)
        {
            WardenNamespaceFixture f = fx!;
            string a = f.TenantA.Id;
            RequestContext admin = WardenNamespaceFixture.Admin(f.TenantA);

            // A replica forwarded the create (the backend container exists) and stopped before marking the record.
            f.Fake!.Unreachable = true;
            await f.Provisioning.CreateAsync(admin, "crashed").ConfigureAwait(false);
            f.Fake.Unreachable = false;
            FrontendContainer crashed = (await f.Database.Containers.ReadByNameAsync(a, "crashed").ConfigureAwait(false))!;
            f.Fake.Containers[crashed.BackendName] = DateTime.UtcNow;

            // A replica stopped before forwarding the create.
            await f.Database.Containers.CreateAsync(Record(a, "never", "wx-never0000000000000", ContainerStateEnum.Provisioning)).ConfigureAwait(false);

            // Deletes interrupted after and before the forward.
            await f.Database.Containers.CreateAsync(Record(a, "gone", "wx-gone00000000000000", ContainerStateEnum.Deleting)).ConfigureAwait(false);
            await f.Database.Containers.CreateAsync(Record(a, "kept", "wx-kept00000000000000", ContainerStateEnum.Deleting)).ConfigureAwait(false);
            f.Fake.Containers["wx-kept00000000000000"] = DateTime.UtcNow;

            List<ReconcileFinding> early = await f.Reconciler.RunOnceAsync().ConfigureAwait(false);
            Check.Equal(0, early.Count, "records within the grace period are left to their replica");

            f.Options.PendingGraceSeconds = 0;
            await Task.Delay(20).ConfigureAwait(false);
            List<ReconcileFinding> findings = await f.Reconciler.RunOnceAsync().ConfigureAwait(false);
            Dictionary<string, ReconcileFindingKindEnum> kinds = new Dictionary<string, ReconcileFindingKindEnum>(StringComparer.Ordinal);
            foreach (ReconcileFinding finding in findings) kinds[finding.Name ?? finding.BackendName] = finding.Kind;
            Check.Equal(ReconcileFindingKindEnum.ProvisionCompleted, kinds["crashed"], "crash between forward and commit: finished");
            Check.Equal(ReconcileFindingKindEnum.ProvisionRolledBack, kinds["never"], "crash before forward: rolled back");
            Check.Equal(ReconcileFindingKindEnum.DeleteCompleted, kinds["gone"], "delete forwarded: finished");
            Check.Equal(ReconcileFindingKindEnum.DeleteRolledBack, kinds["kept"], "delete not forwarded: rolled back, data kept");
            Check.Equal(4, findings.Count, "no other findings");

            Check.Equal(crashed.BackendName, await f.Namespace.ToBackendNameAsync(a, "crashed").ConfigureAwait(false), "the finished container resolves");
            Check.True(await f.Database.Containers.ReadByNameAsync(a, "never").ConfigureAwait(false) == null, "rolled-back record gone");
            Check.True(await f.Database.Containers.ReadByNameAsync(a, "gone").ConfigureAwait(false) == null, "deleted record gone");
            Check.Equal(ContainerStateEnum.Active, (await f.Database.Containers.ReadByNameAsync(a, "kept").ConfigureAwait(false))?.State, "kept record active");
            Check.True(f.Fake.Containers.ContainsKey("wx-kept00000000000000"), "backend data never deleted by the reconciler");
            Check.Equal(0, f.Fake.DeleteCalls, "the reconciler made no delete calls");
            Check.Equal(0, (await f.Reconciler.RunOnceAsync().ConfigureAwait(false)).Count, "a second pass finds nothing");
            Check.Equal(3L, f.Reconciler.Passes, "passes counted");

            Check.Equal(1, await CountAuditAsync(f, AuditEventTypeEnum.ContainerProvisioned).ConfigureAwait(false), "completion audited");
            Check.Equal(1, await CountAuditAsync(f, AuditEventTypeEnum.ContainerDeleted).ConfigureAwait(false), "deletion audited");
        }

        private static async Task OrphansAsync(WardenNamespaceFixture? fx)
        {
            WardenNamespaceFixture f = fx!;
            RequestContext admin = WardenNamespaceFixture.Admin(f.TenantA);
            ContainerOperationResult mapped = await f.Provisioning.CreateAsync(admin, "mapped").ConfigureAwait(false);
            ContainerOperationResult missing = await f.Provisioning.CreateAsync(admin, "missing").ConfigureAwait(false);
            f.Fake!.Containers.TryRemove(missing.Container!.BackendName, out _);
            f.Fake.Containers["wx-orphan000000000000"] = DateTime.UtcNow;
            f.Fake.Containers["wx-system-state"] = DateTime.UtcNow;
            f.Fake.Containers["legacy"] = DateTime.UtcNow;
            await Task.Delay(20).ConfigureAwait(false);

            List<ReconcileFinding> first = await f.Reconciler.RunOnceAsync().ConfigureAwait(false);
            Check.Equal(2, first.Count, "two findings");
            ReconcileFinding? orphan = first.Find(x => x.Kind == ReconcileFindingKindEnum.Orphaned);
            ReconcileFinding? gone = first.Find(x => x.Kind == ReconcileFindingKindEnum.MissingBackend);
            Check.Equal("wx-orphan000000000000", orphan?.BackendName, "orphan found; reserved and unprefixed names skipped");
            Check.True(orphan!.TenantId == null, "an orphan has no tenant");
            Check.Equal("missing", gone?.Name, "missing backend found");
            Check.Equal(f.TenantA.Id, gone!.TenantId, "with its tenant");
            Check.True(f.Fake.Containers.ContainsKey("wx-orphan000000000000"), "orphan never deleted");
            Check.True(f.Fake.Containers.ContainsKey(mapped.Container!.BackendName), "mapped container untouched");
            Check.Equal(0, f.Fake.DeleteCalls, "no deletes");

            await f.Reconciler.RunOnceAsync().ConfigureAwait(false);
            Check.Equal(2, await CountAuditAsync(f, AuditEventTypeEnum.ReconcileFinding).ConfigureAwait(false), "standing findings audited once");
            List<ReconcileFinding> standing = f.Reconciler.Findings;
            Check.Equal(2, standing.Count, "standing findings listed");

            f.Fake.Containers.TryRemove("wx-orphan000000000000", out _);
            await f.Reconciler.RunOnceAsync().ConfigureAwait(false);
            Check.Equal(1, f.Reconciler.Findings.Count, "a resolved finding drops off");

            f.Fake.Unreachable = true;
            await f.Reconciler.RunOnceAsync().ConfigureAwait(false);
            Check.Equal(1, f.Reconciler.Findings.Count, "an unreachable node keeps the last findings");
        }

        private static async Task RespIndexesAsync(WardenNamespaceFixture? fx)
        {
            WardenNamespaceFixture f = fx!;
            RequestContext admin = WardenNamespaceFixture.Admin(f.TenantA);
            ContainerOperationResult images = await f.Provisioning.CreateAsync(admin, "images").ConfigureAwait(false);
            await f.Provisioning.CreateAsync(admin, "videos").ConfigureAwait(false);

            ContainerOperationResult set = await f.Resp.SetIndexAsync(admin, "images", 3).ConfigureAwait(false);
            Check.True(set.IsSuccess, "mapped: " + set);
            Check.Equal(3, set.RespIndex, "index");
            Check.Equal(0, f.Fake!.CreateCalls - 2, "never forwarded");
            ContainerOperationResult selected = await f.Resp.ResolveSelectAsync(admin, 3, false).ConfigureAwait(false);
            Check.Equal(images.Container!.BackendName, selected.Container?.BackendName, "SELECT 3 reaches images");
            Check.Equal(3, await f.Resp.GetIndexAsync(f.TenantA.Id, images.Container.Id).ConfigureAwait(false), "index readable for responses");

            Check.Equal(409, (await f.Resp.SetIndexAsync(admin, "videos", 3).ConfigureAwait(false)).StatusCode, "an index held by another container");
            Check.Equal(400, (await f.Resp.SetIndexAsync(admin, "videos", 16).ConfigureAwait(false)).StatusCode, "index past RespDatabasesPerTenant");
            Check.Equal(400, (await f.Resp.SetIndexAsync(admin, "videos", -1).ConfigureAwait(false)).StatusCode, "negative index");
            Check.Equal(404, (await f.Resp.SetIndexAsync(admin, "nothing", 2).ConfigureAwait(false)).StatusCode, "missing container");
            Check.Equal(403, (await f.Resp.SetIndexAsync(WardenNamespaceFixture.Member(f.TenantA), "videos", 2).ConfigureAwait(false)).StatusCode, "member without Container:Update");

            ContainerOperationResult unmapped = await f.Resp.ResolveSelectAsync(admin, 0, false).ConfigureAwait(false);
            Check.Equal(ContainerOperationResultEnum.NotFound, unmapped.Outcome, "SELECT 0 with nothing there");
            Check.Equal("resp0", unmapped.Name, "names the default container");
            Check.Equal(ContainerOperationResultEnum.Invalid, (await f.Resp.ResolveSelectAsync(admin, 16, true).ConfigureAwait(false)).Outcome, "SELECT 16 is out of range");

            ContainerOperationResult memberCreate = await f.Resp.ResolveSelectAsync(WardenNamespaceFixture.Member(f.TenantA), 0, true).ConfigureAwait(false);
            Check.Equal(ContainerOperationResultEnum.Denied, memberCreate.Outcome, "first write by a principal that may not create containers");
            ContainerOperationResult firstWrite = await f.Resp.ResolveSelectAsync(admin, 0, true).ConfigureAwait(false);
            Check.True(firstWrite.IsSuccess, "resp0 created on first use: " + firstWrite);
            Check.Equal("resp0", firstWrite.Container!.Name, "frontend name resp0");
            Check.True(firstWrite.Container.BackendName.StartsWith("wx-", StringComparison.Ordinal), "with its own backend name");
            Check.Equal(firstWrite.Container.Id, (await f.Resp.ResolveSelectAsync(admin, 0, true).ConfigureAwait(false)).Container?.Id, "the next SELECT 0 reuses it");

            ContainerOperationResult otherTenant = await f.Resp.ResolveSelectAsync(WardenNamespaceFixture.Admin(f.TenantB), 3, false).ConfigureAwait(false);
            Check.Equal(ContainerOperationResultEnum.NotFound, otherTenant.Outcome, "tenant B's SELECT 3 is its own");
            ContainerOperationResult otherCreate = await f.Resp.ResolveSelectAsync(WardenNamespaceFixture.Admin(f.TenantB), 0, true).ConfigureAwait(false);
            Check.True(otherCreate.IsSuccess && otherCreate.Container!.BackendName != firstWrite.Container.BackendName, "tenant B's resp0 is a different backend container");

            Check.True((await f.Resp.SetIndexAsync(admin, "images", null).ConfigureAwait(false)).IsSuccess, "clear");
            Check.Equal(ContainerOperationResultEnum.NotFound, (await f.Resp.ResolveSelectAsync(admin, 3, false).ConfigureAwait(false)).Outcome, "SELECT 3 falls back to resp3");
            Check.True((await f.Resp.SetIndexAsync(admin, "videos", 0).ConfigureAwait(false)).IsSuccess, "map videos to 0");
            Check.Equal("videos", (await f.Resp.ResolveSelectAsync(admin, 0, true).ConfigureAwait(false)).Container?.Name, "the mapping wins over resp0");
        }

        private static async Task AdoptionAsync(WardenNamespaceFixture? fx)
        {
            WardenNamespaceFixture f = fx!;
            RequestContext admin = WardenTestContexts.Administrator();
            f.Fake!.Containers["legacy-photos"] = DateTime.UtcNow;
            f.Fake.Containers["admin"] = DateTime.UtcNow;
            f.Fake.Containers["wx-system-state"] = DateTime.UtcNow;
            f.Fake.Containers["wx-abcdefghij0123456789"] = DateTime.UtcNow;

            ContainerOperationResult tenantAdmin = await f.Provisioning.AdoptAsync(WardenNamespaceFixture.Admin(f.TenantA), f.TenantA.Id, "legacy-photos", "photos").ConfigureAwait(false);
            Check.Equal(403, tenantAdmin.StatusCode, "tenant administrators cannot adopt");
            Check.Equal(404, (await f.Provisioning.AdoptAsync(admin, "ten_missing", "legacy-photos", "photos").ConfigureAwait(false)).StatusCode, "unknown tenant");
            Check.Equal(ContainerOperationResultEnum.Reserved, (await f.Provisioning.AdoptAsync(admin, f.TenantA.Id, "wx-system-state", "state").ConfigureAwait(false)).Outcome, "wx-system- cannot be adopted");
            Check.Equal(ContainerOperationResultEnum.Reserved, (await f.Provisioning.AdoptAsync(admin, f.TenantA.Id, "admin", "photos").ConfigureAwait(false)).Outcome, "configured reserved backend name");
            Check.Equal(ContainerOperationResultEnum.Reserved, (await f.Provisioning.AdoptAsync(admin, f.TenantA.Id, "legacy-photos", "admin").ConfigureAwait(false)).Outcome, "configured reserved frontend name");
            Check.Equal(ContainerOperationResultEnum.Reserved, (await f.Provisioning.AdoptAsync(admin, f.TenantA.Id, "wx-abcdefghij0123456789", "photos").ConfigureAwait(false)).Outcome, "Warden's own containers are not adopted");
            Check.Equal(404, (await f.Provisioning.AdoptAsync(admin, f.TenantA.Id, "not-there", "photos").ConfigureAwait(false)).StatusCode, "missing backend container");

            ContainerOperationResult adopted = await f.Provisioning.AdoptAsync(admin, f.TenantA.Id, "legacy-photos", "photos").ConfigureAwait(false);
            Check.True(adopted.IsSuccess, "adopted: " + adopted);
            Check.Equal(201, adopted.StatusCode, "201");
            Check.Equal("legacy-photos", await f.Namespace.ToBackendNameAsync(f.TenantA.Id, "photos").ConfigureAwait(false), "resolves to the adopted container");
            Check.True(await f.Namespace.ToBackendNameAsync(f.TenantB.Id, "photos").ConfigureAwait(false) == null, "only in that tenant");
            Check.Equal(409, (await f.Provisioning.AdoptAsync(admin, f.TenantB.Id, "legacy-photos", "photos").ConfigureAwait(false)).StatusCode, "a mapped container cannot be adopted twice");
            Check.Equal(ContainerOperationResultEnum.Reserved, (await f.Provisioning.CreateAsync(WardenNamespaceFixture.Admin(f.TenantA), "admin").ConfigureAwait(false)).Outcome, "reserved names cannot be created either");

            Check.Equal(403, (await f.Provisioning.ReleaseAsync(WardenNamespaceFixture.Admin(f.TenantA), f.TenantA.Id, adopted.Container!.Id).ConfigureAwait(false)).StatusCode, "tenant administrators cannot release");
            Check.Equal(404, (await f.Provisioning.ReleaseAsync(admin, f.TenantB.Id, adopted.Container.Id).ConfigureAwait(false)).StatusCode, "release in the wrong tenant");
            ContainerOperationResult released = await f.Provisioning.ReleaseAsync(admin, f.TenantA.Id, adopted.Container.Id).ConfigureAwait(false);
            Check.True(released.IsSuccess, "released: " + released);
            Check.True(await f.Namespace.ToBackendNameAsync(f.TenantA.Id, "photos").ConfigureAwait(false) == null, "no longer resolves");
            Check.True(f.Fake.Containers.ContainsKey("legacy-photos"), "backend container kept");
            Check.Equal(0, f.Fake.DeleteCalls, "nothing deleted");
            Check.True((await f.Provisioning.AdoptAsync(admin, f.TenantB.Id, "legacy-photos", "photos").ConfigureAwait(false)).IsSuccess, "a released container can be adopted elsewhere");

            Check.Equal(2, await CountAuditAsync(f, AuditEventTypeEnum.ContainerAdopted).ConfigureAwait(false), "adoptions audited");
            Check.Equal(1, await CountAuditAsync(f, AuditEventTypeEnum.ContainerReleased).ConfigureAwait(false), "release audited");
        }

        private static async Task InvalidationAsync(WardenNamespaceFixture? fx)
        {
            WardenNamespaceFixture f = fx!;
            RequestContext admin = WardenNamespaceFixture.Admin(f.TenantA);
            using (ContainerNamespaceService other = f.Replica())
            {
                ContainerOperationResult created = await f.Provisioning.CreateAsync(admin, "images").ConfigureAwait(false);
                Check.Equal(created.Container!.BackendName, await other.ToBackendNameAsync(f.TenantA.Id, "images").ConfigureAwait(false), "the other replica resolves");
                Check.Equal(1, other.CachedEntries, "and caches");

                ContainerOperationResult deleted = await f.Provisioning.DeleteAsync(admin, "images").ConfigureAwait(false);
                Check.True(deleted.IsSuccess, "deleted");
                Check.Equal(0, other.CachedEntries, "the invalidation reached the other replica");
                Check.True(await other.ResolveAsync(f.TenantA.Id, "images").ConfigureAwait(false) == null, "no stale resolution");

                ContainerOperationResult recreated = await f.Provisioning.CreateAsync(admin, "images").ConfigureAwait(false);
                Check.Equal(recreated.Container!.BackendName, await other.ToBackendNameAsync(f.TenantA.Id, "images").ConfigureAwait(false), "the new backend name");
                Check.True(f.Channel.Published > 0, "published on the channel");

                await other.ToBackendNameAsync(f.TenantA.Id, "images").ConfigureAwait(false);
                f.Peers[1].RaiseReconnected();
                Check.Equal(0, other.CachedEntries, "a reconnection clears the cache");
            }

            DateTime now = DateTime.UtcNow;
            NamespaceOptions options = new NamespaceOptions();
            options.FallbackCacheMs = 1000;
            using (ContainerNamespaceService alone = new ContainerNamespaceService(f.Database, options, null, () => now))
            {
                await alone.ResolveAsync(f.TenantA.Id, "images").ConfigureAwait(false);
                Check.Equal(1, alone.CachedEntries, "without a channel, cached briefly");
                FrontendContainer row = (await f.Database.Containers.ReadByNameAsync(f.TenantA.Id, "images").ConfigureAwait(false))!;
                await f.Database.Containers.TransitionAsync(f.TenantA.Id, row.Id, ContainerStateEnum.Active, ContainerStateEnum.Deleting).ConfigureAwait(false);
                Check.NotNull(await alone.ResolveAsync(f.TenantA.Id, "images").ConfigureAwait(false), "within the fallback lifetime the cached entry answers");
                now = now.AddMilliseconds(1500);
                Check.True(await alone.ResolveAsync(f.TenantA.Id, "images").ConfigureAwait(false) == null, "after it, the database answers");
                await f.Database.Containers.TransitionAsync(f.TenantA.Id, row.Id, ContainerStateEnum.Deleting, ContainerStateEnum.Active).ConfigureAwait(false);
            }

            NamespaceOptions none = new NamespaceOptions();
            none.FallbackCacheMs = 0;
            using (ContainerNamespaceService uncached = new ContainerNamespaceService(f.Database, none))
            {
                Check.NotNull(await uncached.ResolveAsync(f.TenantA.Id, "images").ConfigureAwait(false), "resolves");
                Check.Equal(0, uncached.CachedEntries, "a fallback lifetime of 0 caches nothing");
            }

            f.Channel.Available = false;
            f.Namespace.Clear();
            await f.Namespace.ResolveAsync(f.TenantA.Id, "images").ConfigureAwait(false);
            Check.Equal(1, f.Namespace.CachedEntries, "an unavailable channel falls back to the short lifetime");
        }

        private static async Task AcceptanceAsync(WardenNamespaceFixture? unused)
        {
            await using (RestTestServer node = await RestTestServer.StartAsync(TestTargetEnum.Memory, false, true, false, false, null, CancellationToken.None).ConfigureAwait(false))
            using (RestBackendContainerClient client = new RestBackendContainerClient(node.BaseUrl))
            {
                await using (WardenNamespaceFixture f = await WardenNamespaceFixture.OpenAsync(client).ConfigureAwait(false))
                {
                    RequestContext a = WardenNamespaceFixture.Admin(f.TenantA);
                    RequestContext b = WardenNamespaceFixture.Admin(f.TenantB);
                    ContainerOperationResult ca = await f.Provisioning.CreateAsync(a, "images", "{\"Tags\":{\"owner\":\"a\"}}").ConfigureAwait(false);
                    ContainerOperationResult cb = await f.Provisioning.CreateAsync(b, "images").ConfigureAwait(false);
                    Check.True(ca.IsSuccess, "A creates images on the node: " + ca);
                    Check.True(cb.IsSuccess, "B creates images on the node: " + cb);
                    Check.Equal(201, ca.Backend?.StatusCode, "the node answered 201");
                    Check.Equal(ContainerOperationResultEnum.Conflict, (await f.Provisioning.CreateAsync(a, "images").ConfigureAwait(false)).Outcome, "A's second images is a conflict");

                    // REST: each tenant writes the same key under its own frontend name.
                    foreach (RequestContext ctx in new RequestContext[] { a, b })
                    {
                        string backend = (await f.Namespace.ToBackendNameAsync(ctx.TenantId!, "images").ConfigureAwait(false))!;
                        using (HttpRequestMessage put = new HttpRequestMessage(HttpMethod.Put, "/v1.0/containers/" + backend + "/object?key=greeting"))
                        {
                            put.Content = new StringContent("hello from " + ctx.TenantId, Encoding.UTF8, "text/plain");
                            HttpResponseMessage response = await node.Client.SendAsync(put).ConfigureAwait(false);
                            Check.True(response.IsSuccessStatusCode, "REST write for " + ctx.TenantId + ": " + (int)response.StatusCode);
                        }
                    }

                    // RESP: each tenant's connection selects its own backend container by name (P1).
                    foreach (RequestContext ctx in new RequestContext[] { a, b })
                    {
                        string backend = (await f.Namespace.ToBackendNameAsync(ctx.TenantId!, "images").ConfigureAwait(false))!;
                        using (RespPushClient resp = await RespPushClient.ConnectAsync(node.RespPort, CancellationToken.None).ConfigureAwait(false))
                        {
                            Check.Equal("+OK\r\n", await resp.CommandAsync("PEPPERX.SELECT", backend).ConfigureAwait(false), "RESP select for " + ctx.TenantId);
                            Check.Equal("+OK\r\n", await resp.CommandAsync("SET", "counter", ctx.TenantId!).ConfigureAwait(false), "RESP write for " + ctx.TenantId);
                        }
                    }

                    foreach (RequestContext ctx in new RequestContext[] { a, b })
                    {
                        string backend = (await f.Namespace.ToBackendNameAsync(ctx.TenantId!, "images").ConfigureAwait(false))!;
                        string body = await node.Client.GetStringAsync("/v1.0/containers/" + backend + "/object?key=greeting").ConfigureAwait(false);
                        Check.Equal("hello from " + ctx.TenantId, body, "REST read sees only " + ctx.TenantId + "'s data");
                        using (RespPushClient resp = await RespPushClient.ConnectAsync(node.RespPort, CancellationToken.None).ConfigureAwait(false))
                        {
                            await resp.CommandAsync("PEPPERX.SELECT", backend).ConfigureAwait(false);
                            string value = await resp.CommandAsync("GET", "counter").ConfigureAwait(false);
                            Check.Equal("$" + ctx.TenantId!.Length + "\r\n" + ctx.TenantId + "\r\n", value, "RESP read sees only " + ctx.TenantId + "'s data");
                        }
                    }

                    List<BackendContainer> listed = await client.ListAsync("wx-").ConfigureAwait(false);
                    List<string> names = new List<string>();
                    foreach (BackendContainer item in listed) names.Add(item.Name);
                    Check.True(names.Contains(ca.Container!.BackendName) && names.Contains(cb.Container!.BackendName), "the node lists both backend containers");
                    Check.False(names.Contains("images"), "no container named images on the node");
                    Dictionary<string, FrontendContainer> visible = await f.Namespace.ResolveBackendManyAsync(f.TenantA.Id, names).ConfigureAwait(false);
                    Check.Equal(1, visible.Count, "a listing rewritten for A shows one images");
                    Check.Equal("images", visible[ca.Container.BackendName].Name, "under its frontend name");

                    f.Options.PendingGraceSeconds = 0;
                    Check.Equal(0, (await f.Reconciler.RunOnceAsync().ConfigureAwait(false)).Count, "a consistent node has no findings");
                    Check.True((await client.CreateAsync("wx-orphanacceptance01", null).ConfigureAwait(false)).IsSuccess, "a container made behind Warden's back");
                    List<ReconcileFinding> findings = await f.Reconciler.RunOnceAsync().ConfigureAwait(false);
                    Check.True(findings.Count == 1 && findings[0].Kind == ReconcileFindingKindEnum.Orphaned, "found as an orphan");
                    Check.Equal(BackendOutcomeEnum.Success, (await client.ExistsAsync("wx-orphanacceptance01").ConfigureAwait(false)).Outcome, "and kept");

                    ContainerOperationResult notEmpty = await f.Provisioning.DeleteAsync(a, "images").ConfigureAwait(false);
                    Check.Equal(409, notEmpty.StatusCode, "the node refuses to delete a container with objects");
                    ContainerOperationResult deleted = await f.Provisioning.DeleteAsync(a, "images", true).ConfigureAwait(false);
                    Check.True(deleted.IsSuccess, "A deletes its images: " + deleted);
                    Check.Equal(BackendOutcomeEnum.NotFound, (await client.ExistsAsync(ca.Container.BackendName).ConfigureAwait(false)).Outcome, "A's backend container is gone");
                    string still = await node.Client.GetStringAsync("/v1.0/containers/" + cb.Container!.BackendName + "/object?key=greeting").ConfigureAwait(false);
                    Check.Equal("hello from " + f.TenantB.Id, still, "B's images and data are untouched");
                }
            }
        }
    }
}
