namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Core.Telemetry;
    using Touchstone.Core;

    /// <summary>
    /// W6.1 and W6.2: the audit store and <see cref="AuditService"/> on the provider <see cref="WardenTestDatabase.Provider"/>
    /// selects. Insert and read, filtered search and paging, tenant isolation (including null-tenant records), single
    /// and bulk deletes, pruning, records built from a request context, and the denial counter.
    /// </summary>
    public static class WardenAuditSuite
    {
        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            string p = WardenTestDatabase.Provider.ToString();
            return new TestSuiteDescriptor(
                suiteId: "WardenAudit",
                displayName: "Warden audit (" + p + ")",
                cases: new List<TestCaseDescriptor>
                {
                    Case("CreateRead", p + ": every field round trips; long text is cut to its column", CreateReadAsync),
                    Case("Filters", p + ": event types, principal, protocol, results, time range, and search narrow the search", FiltersAsync),
                    Case("Paging", p + ": paging by token and by offset across equal timestamps, both orderings, clamp at 1000", PagingAsync),
                    Case("TenantIsolation", p + ": tenant methods never see another tenant's records or null-tenant records", TenantIsolationAsync),
                    Case("Deletes", p + ": single and bulk deletes, tenant-scoped and system", DeletesAsync),
                    Case("Prune", p + ": prune removes only records older than the cutoff, in every tenant", PruneAsync),
                    Case("FromContext", p + ": records built from a request context carry request, correlation, and trace IDs", FromContextAsync),
                    Case("DenialCounted", p + ": a denial stores one record and adds one authz_denials_total", DenialAsync),
                    Case("StoreFailure", p + ": a failing store is logged and counted, never thrown", StoreFailureAsync)
                });
        }

        private static TestCaseDescriptor Case(string id, string name, Func<DatabaseDriverBase, Task> body)
        {
            return new TestCaseDescriptor("WardenAudit", id, name, async _ =>
            {
                DatabaseSettings settings = WardenTestDatabase.NewSettings();
                DatabaseDriverBase db = await WardenTestDatabase.OpenAsync(settings).ConfigureAwait(false);
                try
                {
                    await body(db).ConfigureAwait(false);
                }
                finally
                {
                    await db.DisposeAsync().ConfigureAwait(false);
                    await WardenTestDatabase.DropAsync(settings).ConfigureAwait(false);
                }
            });
        }

        private static DateTime Ms(DateTime value)
        {
            return new DateTime(value.Ticks - (value.Ticks % TimeSpan.TicksPerMillisecond), DateTimeKind.Utc);
        }

        private static AuditRecord Record(string? tenantId, AuditEventTypeEnum type, DateTime created, string? principal = null)
        {
            AuditRecord record = new AuditRecord();
            record.EventType = type;
            record.TenantId = tenantId;
            record.PrincipalId = principal;
            record.RequestId = Guid.NewGuid().ToString();
            record.CreatedUtc = created;
            return record;
        }

        private static async Task CreateReadAsync(DatabaseDriverBase db)
        {
            DateTime now = Ms(DateTime.UtcNow);
            AuditRecord record = new AuditRecord();
            record.EventType = AuditEventTypeEnum.AuthorizationDenied;
            record.RequestId = "req-1";
            record.CorrelationId = "corr-1";
            record.TraceId = "0af7651916cd43dd8448eb211c80319c";
            record.Protocol = ProtocolEnum.S3;
            record.AuthScheme = AuthSchemeEnum.AccessKeySignature;
            record.PrincipalType = PrincipalTypeEnum.Credential;
            record.PrincipalId = "crd_1";
            record.SessionId = "ses_1";
            record.TenantId = "ten_a";
            record.ResourceId = "wct_1";
            record.UserId = "usr_1";
            record.CredentialId = "crd_1";
            record.RequestType = "ObjectWrite";
            record.HttpMethod = "PUT";
            record.UrlPath = "/bucket/" + new string('k', 3000);
            record.SourceIp = "10.0.0.1";
            record.AuthenticationResult = AuthenticationResultEnum.Success;
            record.AuthorizationResult = AuthorizationResultEnum.DeniedImplicit;
            record.DenialReason = "credential scope missing Write";
            record.BypassReason = null;
            record.RequiredPermission = "Update";
            record.ResourceType = "Object";
            record.StatusCode = 403;
            record.StatusDescription = new string('d', 400);
            record.CreatedUtc = now;

            AuditRecord stored = await db.AuditRecords.CreateAsync(record).ConfigureAwait(false);
            Check.Equal(record.Id, stored.Id, "id");
            Check.True(stored.Id.StartsWith("aud_", StringComparison.Ordinal), "aud_ prefix");
            AuditRecord read = (await db.AuditRecords.ReadAsync("ten_a", record.Id).ConfigureAwait(false))!;
            Check.NotNull(read, "read in tenant");
            Check.Equal(AuditEventTypeEnum.AuthorizationDenied, read.EventType, "event type");
            Check.Equal("req-1", read.RequestId, "request id");
            Check.Equal("corr-1", read.CorrelationId, "correlation id");
            Check.Equal("0af7651916cd43dd8448eb211c80319c", read.TraceId, "trace id");
            Check.Equal((ProtocolEnum?)ProtocolEnum.S3, read.Protocol, "protocol");
            Check.Equal((AuthSchemeEnum?)AuthSchemeEnum.AccessKeySignature, read.AuthScheme, "scheme");
            Check.Equal((PrincipalTypeEnum?)PrincipalTypeEnum.Credential, read.PrincipalType, "principal type");
            Check.Equal("crd_1", read.PrincipalId, "principal");
            Check.Equal("ses_1", read.SessionId, "session");
            Check.Equal("wct_1", read.ResourceId, "resource");
            Check.Equal("usr_1", read.UserId, "user");
            Check.Equal("crd_1", read.CredentialId, "credential");
            Check.Equal("ObjectWrite", read.RequestType, "request type");
            Check.Equal("PUT", read.HttpMethod, "method");
            Check.Equal(2048, read.UrlPath!.Length, "path cut to 2048");
            Check.Equal("10.0.0.1", read.SourceIp, "source ip");
            Check.Equal((AuthenticationResultEnum?)AuthenticationResultEnum.Success, read.AuthenticationResult, "authn");
            Check.Equal((AuthorizationResultEnum?)AuthorizationResultEnum.DeniedImplicit, read.AuthorizationResult, "authz");
            Check.Equal("credential scope missing Write", read.DenialReason, "reason");
            Check.True(read.BypassReason == null, "no bypass");
            Check.Equal("Update", read.RequiredPermission, "permission");
            Check.Equal("Object", read.ResourceType, "resource type");
            Check.Equal((int?)403, read.StatusCode, "status");
            Check.Equal(256, read.StatusDescription!.Length, "description cut to 256");
            Check.Equal(now, read.CreatedUtc, "created");

            AuditRecord minimal = await db.AuditRecords.CreateAsync(Record(null, AuditEventTypeEnum.RestartRequested, now)).ConfigureAwait(false);
            Check.True(minimal.Protocol == null && minimal.StatusCode == null && minimal.AuthenticationResult == null, "nulls round trip");
            Check.NotNull(await db.AuditRecords.ReadAsync(minimal.Id).ConfigureAwait(false), "system read of a null-tenant record");
        }

        private static async Task FiltersAsync(DatabaseDriverBase db)
        {
            DateTime t0 = Ms(DateTime.UtcNow.AddMinutes(-30));
            AuditRecord denied = Record("ten_a", AuditEventTypeEnum.AuthorizationDenied, t0, "usr_1");
            denied.Protocol = ProtocolEnum.Rest;
            denied.AuthorizationResult = AuthorizationResultEnum.DeniedExplicit;
            denied.UrlPath = "/v1.0/containers/photos/object";
            await db.AuditRecords.CreateAsync(denied).ConfigureAwait(false);
            AuditRecord failure = Record("ten_a", AuditEventTypeEnum.AuthFailure, t0.AddMinutes(10), "usr_2");
            failure.Protocol = ProtocolEnum.Resp;
            failure.AuthenticationResult = AuthenticationResultEnum.Invalid;
            failure.CorrelationId = "corr-x";
            await db.AuditRecords.CreateAsync(failure).ConfigureAwait(false);
            AuditRecord issued = Record("ten_a", AuditEventTypeEnum.SessionIssued, t0.AddMinutes(20), "usr_1");
            issued.Protocol = ProtocolEnum.Management;
            issued.CredentialId = "crd_9";
            await db.AuditRecords.CreateAsync(issued).ConfigureAwait(false);

            AuditFilter f = new AuditFilter();
            f.EventTypes = new List<AuditEventTypeEnum> { AuditEventTypeEnum.AuthorizationDenied, AuditEventTypeEnum.AuthFailure };
            Check.Equal(2L, (await db.AuditRecords.EnumerateAsync("ten_a", f, null).ConfigureAwait(false)).TotalRecords, "event types");
            Check.Equal(2L, (await db.AuditRecords.EnumerateAsync("ten_a", new AuditFilter { PrincipalId = "usr_1" }, null).ConfigureAwait(false)).TotalRecords, "principal");
            Check.Equal(1L, (await db.AuditRecords.EnumerateAsync("ten_a", new AuditFilter { Protocol = ProtocolEnum.Resp }, null).ConfigureAwait(false)).TotalRecords, "protocol");
            Check.Equal(1L, (await db.AuditRecords.EnumerateAsync("ten_a", new AuditFilter { AuthorizationResult = AuthorizationResultEnum.DeniedExplicit }, null).ConfigureAwait(false)).TotalRecords, "authz result");
            Check.Equal(1L, (await db.AuditRecords.EnumerateAsync("ten_a", new AuditFilter { AuthenticationResult = AuthenticationResultEnum.Invalid }, null).ConfigureAwait(false)).TotalRecords, "authn result");
            Check.Equal(1L, (await db.AuditRecords.EnumerateAsync("ten_a", new AuditFilter { CorrelationId = "corr-x" }, null).ConfigureAwait(false)).TotalRecords, "correlation");
            Check.Equal(1L, (await db.AuditRecords.EnumerateAsync("ten_a", new AuditFilter { CredentialId = "crd_9" }, null).ConfigureAwait(false)).TotalRecords, "credential");
            Check.Equal(1L, (await db.AuditRecords.EnumerateAsync("ten_a", new AuditFilter { RequestId = denied.RequestId }, null).ConfigureAwait(false)).TotalRecords, "request id");
            AuditFilter range = new AuditFilter { FromUtc = t0.AddMinutes(5), ToUtc = t0.AddMinutes(20) };
            EnumerationResult<AuditRecord> ranged = await db.AuditRecords.EnumerateAsync("ten_a", range, null).ConfigureAwait(false);
            Check.Equal(1L, ranged.TotalRecords, "from inclusive, to exclusive");
            Check.Equal(failure.Id, ranged.Objects[0].Id, "range match");
            EnumerationQuery search = new EnumerationQuery { Search = "PHOTOS" };
            Check.Equal(1L, (await db.AuditRecords.EnumerateAsync("ten_a", null, search).ConfigureAwait(false)).TotalRecords, "search is case-insensitive over the path");
            await Check.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            {
                AuditFilter many = new AuditFilter();
                List<AuditEventTypeEnum> types = new List<AuditEventTypeEnum>();
                for (int i = 0; i < 65; i++) types.Add(AuditEventTypeEnum.AuthFailure);
                many.EventTypes = types;
                return Task.CompletedTask;
            }, "more than 64 event types refused").ConfigureAwait(false);
        }

        private static async Task PagingAsync(DatabaseDriverBase db)
        {
            DateTime same = Ms(DateTime.UtcNow.AddMinutes(-5));
            HashSet<string> ids = new HashSet<string>();
            for (int i = 0; i < 7; i++)
            {
                AuditRecord r = await db.AuditRecords.CreateAsync(Record("ten_a", AuditEventTypeEnum.AuthFailure, i < 4 ? same : same.AddSeconds(i))).ConfigureAwait(false);
                ids.Add(r.Id);
            }

            foreach (EnumerationOrderEnum ordering in new EnumerationOrderEnum[] { EnumerationOrderEnum.CreatedAscending, EnumerationOrderEnum.CreatedDescending })
            {
                HashSet<string> byToken = new HashSet<string>();
                EnumerationQuery q = new EnumerationQuery { MaxResults = 3, Ordering = ordering };
                int pages = 0;
                DateTime? last = null;
                while (true)
                {
                    EnumerationResult<AuditRecord> page = await db.AuditRecords.EnumerateAsync("ten_a", null, q).ConfigureAwait(false);
                    Check.True(page.Objects.Count <= 3, "page size");
                    foreach (AuditRecord r in page.Objects)
                    {
                        Check.True(byToken.Add(r.Id), "no duplicate by token");
                        if (last != null) Check.True(ordering == EnumerationOrderEnum.CreatedAscending ? r.CreatedUtc >= last.Value : r.CreatedUtc <= last.Value, "ordered");
                        last = r.CreatedUtc;
                    }

                    pages++;
                    if (page.EndOfResults) break;
                    q.ContinuationToken = page.ContinuationToken;
                }

                Check.Equal(3, pages, "three pages by token (" + ordering + ")");
                Check.True(byToken.SetEquals(ids), "every record by token");

                HashSet<string> bySkip = new HashSet<string>();
                for (int skip = 0; skip < 9; skip += 3)
                {
                    EnumerationResult<AuditRecord> page = await db.AuditRecords.EnumerateAsync("ten_a", null, new EnumerationQuery { MaxResults = 3, Skip = skip, Ordering = ordering }).ConfigureAwait(false);
                    foreach (AuditRecord r in page.Objects) Check.True(bySkip.Add(r.Id), "no duplicate by skip");
                    if (skip == 6) Check.True(page.EndOfResults && page.RecordsRemaining == 0, "last page");
                    if (skip == 0) Check.Equal(4L, page.RecordsRemaining, "remaining after first page");
                }

                Check.True(bySkip.SetEquals(ids), "every record by skip");
            }

            EnumerationQuery clamp = new EnumerationQuery { MaxResults = 5000 };
            Check.Equal(1000, clamp.MaxResults, "clamped to 1000");
            EnumerationResult<AuditRecord> empty = await db.AuditRecords.EnumerateAsync("ten_none", null, null).ConfigureAwait(false);
            Check.True(empty.Objects.Count == 0 && empty.EndOfResults && empty.TotalRecords == 0, "empty page");
            await Check.ThrowsAsync<EnumerationQueryException>(() => db.AuditRecords.EnumerateAsync("ten_a", null, new EnumerationQuery { Ordering = EnumerationOrderEnum.NameAscending }), "no name ordering").ConfigureAwait(false);
        }

        private static async Task TenantIsolationAsync(DatabaseDriverBase db)
        {
            DateTime now = Ms(DateTime.UtcNow);
            AuditRecord a = await db.AuditRecords.CreateAsync(Record("ten_a", AuditEventTypeEnum.AuthorizationDenied, now)).ConfigureAwait(false);
            AuditRecord b = await db.AuditRecords.CreateAsync(Record("ten_b", AuditEventTypeEnum.AuthorizationDenied, now)).ConfigureAwait(false);
            AuditRecord platform = await db.AuditRecords.CreateAsync(Record(null, AuditEventTypeEnum.RestartRequested, now)).ConfigureAwait(false);

            Check.True(await db.AuditRecords.ReadAsync("ten_b", a.Id).ConfigureAwait(false) == null, "read across tenants");
            Check.True(await db.AuditRecords.ReadAsync("ten_a", platform.Id).ConfigureAwait(false) == null, "tenant read of a null-tenant record");
            EnumerationResult<AuditRecord> onlyA = await db.AuditRecords.EnumerateAsync("ten_a", new AuditFilter { TenantId = "ten_b" }, null).ConfigureAwait(false);
            Check.Equal(1L, onlyA.TotalRecords, "tenant enumeration ignores filter.TenantId");
            Check.Equal(a.Id, onlyA.Objects[0].Id, "only A");
            await Check.ThrowsAsync<EnumerationQueryException>(() => db.AuditRecords.EnumerateAsync("ten_a", null, new EnumerationQuery { ContinuationToken = b.Id }), "another tenant's record is not a token").ConfigureAwait(false);
            Check.False(await db.AuditRecords.DeleteAsync("ten_b", a.Id).ConfigureAwait(false), "delete across tenants");
            Check.Equal(0L, await db.AuditRecords.DeleteManyAsync("ten_c", null).ConfigureAwait(false), "bulk delete of an empty tenant");
            Check.NotNull(await db.AuditRecords.ReadAsync(a.Id).ConfigureAwait(false), "A still there");
            Check.Equal(3L, (await db.AuditRecords.EnumerateAsync(null, null).ConfigureAwait(false)).TotalRecords, "system sees every record");
            Check.Equal(1L, (await db.AuditRecords.EnumerateAsync(new AuditFilter { TenantId = "ten_b" }, null).ConfigureAwait(false)).TotalRecords, "system narrowed to B");

            AuditService service = new AuditService(db);
            Check.True(await service.ReadAsync("ten_b", a.Id).ConfigureAwait(false) == null, "service tenant read");
            Check.Equal(1L, (await service.EnumerateAsync("ten_b", null, null).ConfigureAwait(false)).TotalRecords, "service tenant enumeration");
            Check.Equal(3L, (await service.EnumerateSystemAsync(null, null).ConfigureAwait(false)).TotalRecords, "service system enumeration");
        }

        private static async Task DeletesAsync(DatabaseDriverBase db)
        {
            DateTime now = Ms(DateTime.UtcNow);
            AuditRecord a1 = await db.AuditRecords.CreateAsync(Record("ten_a", AuditEventTypeEnum.AuthFailure, now)).ConfigureAwait(false);
            await db.AuditRecords.CreateAsync(Record("ten_a", AuditEventTypeEnum.AuthFailure, now)).ConfigureAwait(false);
            await db.AuditRecords.CreateAsync(Record("ten_a", AuditEventTypeEnum.SessionIssued, now)).ConfigureAwait(false);
            await db.AuditRecords.CreateAsync(Record("ten_b", AuditEventTypeEnum.AuthFailure, now)).ConfigureAwait(false);
            AuditRecord platform = await db.AuditRecords.CreateAsync(Record(null, AuditEventTypeEnum.AuthFailure, now)).ConfigureAwait(false);

            Check.True(await db.AuditRecords.DeleteAsync("ten_a", a1.Id).ConfigureAwait(false), "tenant delete");
            Check.False(await db.AuditRecords.DeleteAsync("ten_a", a1.Id).ConfigureAwait(false), "second delete");
            AuditFilter failures = new AuditFilter { EventTypes = new List<AuditEventTypeEnum> { AuditEventTypeEnum.AuthFailure } };
            Check.Equal(1L, await db.AuditRecords.DeleteManyAsync("ten_a", failures).ConfigureAwait(false), "tenant bulk delete by filter");
            Check.Equal(1L, (await db.AuditRecords.EnumerateAsync("ten_a", null, null).ConfigureAwait(false)).TotalRecords, "session record kept");
            Check.Equal(1L, (await db.AuditRecords.EnumerateAsync("ten_b", null, null).ConfigureAwait(false)).TotalRecords, "B untouched");
            Check.True(await db.AuditRecords.DeleteAsync(platform.Id).ConfigureAwait(false), "system delete");
            Check.Equal(1L, await db.AuditRecords.DeleteManyAsync(new AuditFilter { TenantId = "ten_b" }).ConfigureAwait(false), "system bulk delete narrowed to B");
            Check.Equal(1L, await db.AuditRecords.DeleteManyAsync(null).ConfigureAwait(false), "system bulk delete of everything left");
        }

        private static async Task PruneAsync(DatabaseDriverBase db)
        {
            DateTime now = Ms(DateTime.UtcNow);
            await db.AuditRecords.CreateAsync(Record("ten_a", AuditEventTypeEnum.AuthFailure, now.AddDays(-400))).ConfigureAwait(false);
            await db.AuditRecords.CreateAsync(Record(null, AuditEventTypeEnum.AuthFailure, now.AddDays(-366))).ConfigureAwait(false);
            AuditRecord recent = await db.AuditRecords.CreateAsync(Record("ten_b", AuditEventTypeEnum.AuthFailure, now.AddDays(-364))).ConfigureAwait(false);
            AuditService service = new AuditService(db);
            Check.Equal(2L, await service.PruneAsync(now.AddDays(-365)).ConfigureAwait(false), "two pruned");
            Check.Equal(0L, await service.PruneAsync(now.AddDays(-365)).ConfigureAwait(false), "idempotent");
            Check.NotNull(await db.AuditRecords.ReadAsync(recent.Id).ConfigureAwait(false), "recent kept");

            AccountingPruner pruner = new AccountingPruner(db, () => 30, () => 1);
            Check.Equal(1L, await pruner.RunOnceAsync().ConfigureAwait(false), "pruner uses the audit retention");
            Check.Equal(1L, pruner.Passes, "one pass");
        }

        private static async Task FromContextAsync(DatabaseDriverBase db)
        {
            RequestContext context = WardenTestContexts.User("ten_a", "usr_1");
            context.RequestType = "ContainerRead";
            context.RawUrl = "/v1.0/containers/photos?x=1";
            context.Authorization.Result = AuthorizationResultEnum.Permitted;
            context.Authorization.Bypass = "IsTenantAdmin";
            context.Authorization.ResourceType = ResourceTypeEnum.Container;
            context.Authorization.OperationType = OperationTypeEnum.Read;
            context.Authorization.ResourceId = "wct_1";
            AuditService service = new AuditService(db);
            Check.True(await service.RecordBypassAsync(context).ConfigureAwait(false), "bypass stored");
            Check.True(await service.RecordSystemAsync(AuditEventTypeEnum.ReconcileFinding, "ten_a", "orphan wx-abc").ConfigureAwait(false), "system event stored");
            Check.True(await service.RecordAsync(AuditEventTypeEnum.SessionIssued, context, "token issued", 200).ConfigureAwait(false), "event stored");

            EnumerationResult<AuditRecord> page = await service.EnumerateAsync("ten_a", new AuditFilter { EventTypes = new List<AuditEventTypeEnum> { AuditEventTypeEnum.AuthorizationBypass } }, null).ConfigureAwait(false);
            AuditRecord bypass = page.Objects[0];
            Check.Equal(context.RequestId, bypass.RequestId, "request id");
            Check.Equal(context.CorrelationId, bypass.CorrelationId, "correlation id");
            Check.Equal(context.TraceId, bypass.TraceId, "trace id");
            Check.Equal("usr_1", bypass.PrincipalId, "principal");
            Check.Equal("usr_1", bypass.UserId, "user");
            Check.Equal("ses_usr_1", bypass.SessionId, "session");
            Check.Equal("IsTenantAdmin", bypass.BypassReason, "bypass reason");
            Check.Equal("/v1.0/containers/photos", bypass.UrlPath, "path without the query");
            Check.Equal("container", bypass.ResourceType, "resource type (camelCase, like every JSON enum)");
            Check.Equal("container:read", bypass.RequiredPermission, "resourceType:operationType, the same text as a denial's requiredPermission");
            Check.Equal("wct_1", bypass.ResourceId, "resource");
            Check.Equal((AuthenticationResultEnum?)AuthenticationResultEnum.Success, bypass.AuthenticationResult, "authn result");

            RequestContext bare = new RequestContext();
            bare.Authentication.Result = AuthenticationResultEnum.Invalid;
            bare.Authentication.FailureReason = "signature mismatch";
            AuditRecord failure = AuditRecordFactory.FromContext(AuditEventTypeEnum.AuthFailure, bare);
            Check.Equal(bare.RequestId, failure.CorrelationId, "correlation falls back to the request id");
            Check.Equal("signature mismatch", failure.DenialReason, "failure reason recorded");
            Check.True(failure.TenantId == null && failure.AuthorizationResult == null, "unresolved fields stay null");
        }

        private static async Task DenialAsync(DatabaseDriverBase db)
        {
            using (WardenMetricCapture metrics = new WardenMetricCapture())
            {
                string requestType = "DenialTest" + Guid.NewGuid().ToString("N").Substring(0, 6);
                RequestContext context = WardenTestContexts.User("ten_a", "usr_1");
                context.Protocol = ProtocolEnum.Rest;
                context.RequestType = requestType;
                context.Authorization.Result = AuthorizationResultEnum.DeniedImplicit;
                context.Authorization.ResourceType = ResourceTypeEnum.Container;
                context.Authorization.OperationType = OperationTypeEnum.Delete;
                AuditService service = new AuditService(db);
                Check.True(await service.RecordDenialAsync(context, "no Delete on Container", 403).ConfigureAwait(false), "denial stored");
                EnumerationResult<AuditRecord> page = await service.EnumerateAsync("ten_a", new AuditFilter { RequestId = context.RequestId }, null).ConfigureAwait(false);
                Check.Equal(1L, page.TotalRecords, "exactly one record");
                AuditRecord record = page.Objects[0];
                Check.Equal(AuditEventTypeEnum.AuthorizationDenied, record.EventType, "event");
                Check.Equal(context.CorrelationId, record.CorrelationId, "correlation id");
                Check.Equal(context.TraceId, record.TraceId, "trace id");
                Check.Equal((int?)403, record.StatusCode, "status");
                Check.Equal("no Delete on Container", record.DenialReason, "reason");
                Check.True(metrics.Sum(WardenTelemetry.AuthzDenialsTotal, "reason=denied_implicit", "required_permission=Delete", "resource_type=Container") >= 1, "authz_denials_total incremented");
            }
        }

        private static async Task StoreFailureAsync(DatabaseDriverBase db)
        {
            using (WardenMetricCapture metrics = new WardenMetricCapture())
            {
                await db.CloseAsync().ConfigureAwait(false);
                AuditService service = new AuditService(db);
                bool stored = await service.RecordSystemAsync(AuditEventTypeEnum.RestartRequested, null, "after close").ConfigureAwait(false);
                Check.False(stored, "store failure returns false");
                Check.True(metrics.Sum(WardenTelemetry.AuditWriteErrorsTotal) >= 1, "write error counted");
            }
        }
    }
}
