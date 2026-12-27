namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// archive/SNAPSHOTS_AND_CLONES_PLAN.md SN13 on a Durable node behind Warden: snapshots through the tenant's names, clones
    /// created in the tenant's namespace, ownership that outlives the container (snapshots and backups of a deleted
    /// container stay the tenant's, by its old name and by ID), refusals for another tenant, snapshot sessions over RESP,
    /// and the audit records.
    /// </summary>
    public static class WardenSnapshotSuite
    {
        private const string _SuiteId = "WardenSnapshot";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>The suite.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden snapshots and clones: tenant names, clones in the namespace, ownership after delete, audit",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "Lifecycle", "Snapshots, rollback, clones, and deleting a container keep everything the tenant's and nothing another tenant's", ct => LifecycleAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Resp", "A RESP snapshot session reads the snapshot of the tenant's container, refuses writes, and ends on NONE", ct => RespAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "SeeOnly", "Editor and Viewer, of the tenant or of one container, see snapshots and clones, and can neither open nor change them over REST, WebSocket, MCP, RESP, and S3", ct => SeeOnlyAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Protocols", "WebSocket and MCP restore, delete, space, schedules, clones, clone status, and lineage: tenant names, clones in the namespace, ownership, audit, and nothing for another tenant", ct => ProtocolsAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "CloneFailed", "A clone with Wait whose copy fails answers 409 CloneFailed with tenant names, and the partial container stays the tenant's to read and delete", ct => CloneFailedAsync(ct))
                });
        }

        private static WardenHarnessOptions Options(bool resp)
        {
            return new WardenHarnessOptions { NodeCount = 1, NodeTarget = TestTargetEnum.Durable, S3 = false, McpHttp = false, McpTcp = false, Resp = resp };
        }

        private static async Task CloneFailedAsync(CancellationToken ct)
        {
            WardenHarnessOptions options = Options(false);
            options.NodeTarget = TestTargetEnum.Memory;
            options.McpHttp = true;
            options.ConfigureNode = s =>
            {
                s.Storage.Memory.MaxMemoryBytes = 24L * 1024 * 1024;
                s.Storage.Memory.EvictionPolicy = "noeviction";
            };
            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            {
                Tenant a = await h.TenantAsync("snap-f", ct).ConfigureAwait(false);
                Dictionary<string, string> admin = WardenHarness.Headers(await h.CredentialAsync(a.Id, "admin@snap-f.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false));
                await CallAsync(h, HttpMethod.Put, "/v1.0/containers", admin, "{\"Name\":\"orders\"}", 201, ct).ConfigureAwait(false);
                string mib = new string('x', 1024 * 1024);
                for (int i = 0; i < 8; i++) await WriteAsync(h, admin, "orders", "blob" + i, mib, ct).ConfigureAwait(false);
                await CallAsync(h, HttpMethod.Post, "/v1.0/containers/orders/snapshots", admin, "{\"Name\":\"base\"}", 201, ct).ConfigureAwait(false);

                // Live data and the snapshot take about 16 MiB of 24: the clone's 8 MiB do not all fit.
                string refused = (await CallAsync(h, HttpMethod.Post, "/v1.0/containers/orders/snapshots/base/clone", admin, "{\"Name\":\"partial\",\"Wait\":true}", 409, ct).ConfigureAwait(false)).GetRawText();
                Check.True(refused.Contains("CloneFailed", StringComparison.Ordinal) && refused.Contains("partial", StringComparison.Ordinal), "the node's answer with the tenant's name: " + refused);
                Check.False(refused.Contains("wx-", StringComparison.Ordinal), "no backend name: " + refused);
                string record = (await CallAsync(h, HttpMethod.Get, "/v1.0/containers/partial/clone", admin, null, 200, ct).ConfigureAwait(false)).GetRawText();
                Check.True(record.Contains("Failed", StringComparison.Ordinal), "the tenant reads the failed clone's record: " + record);
                await CallAsync(h, HttpMethod.Delete, "/v1.0/containers/partial?force=true", admin, null, 204, ct).ConfigureAwait(false);
                await CallAsync(h, HttpMethod.Get, "/v1.0/containers/partial/clone", admin, null, 404, ct).ConfigureAwait(false);
            }
        }

        private static async Task ProtocolsAsync(CancellationToken ct)
        {
            WardenHarnessOptions options = Options(false);
            options.McpHttp = true;
            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            {
                Tenant a = await h.TenantAsync("snap-p", ct).ConfigureAwait(false);
                Tenant b = await h.TenantAsync("snap-q", ct).ConfigureAwait(false);
                Dictionary<string, string> adminA = WardenHarness.Headers(await h.CredentialAsync(a.Id, "admin@snap-p.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false));
                Dictionary<string, string> adminB = WardenHarness.Headers(await h.CredentialAsync(b.Id, "admin@snap-q.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false));
                await CallAsync(h, HttpMethod.Put, "/v1.0/containers", adminA, "{\"Name\":\"orders\"}", 201, ct).ConfigureAwait(false);
                await WriteAsync(h, adminA, "orders", "k", "v1", ct).ConfigureAwait(false);
                await CallAsync(h, HttpMethod.Post, "/v1.0/containers/orders/snapshots", adminA, "{\"Name\":\"first\"}", 201, ct).ConfigureAwait(false);
                await CallAsync(h, HttpMethod.Put, "/v1.0/containers/orders/snapshot-schedules/nightly", adminA, "{\"Cron\":\"0 2 * * *\",\"KeepDaily\":7}", 201, ct).ConfigureAwait(false);
                await WriteAsync(h, adminA, "orders", "k", "v2", ct).ConfigureAwait(false);

                await using (WardenWsClient ws = await h.WebsocketAsync(adminA, ct).ConfigureAwait(false))
                {
                    string space = await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"SnapshotSpace\",\"Container\":\"orders\"}", ct).ConfigureAwait(false);
                    Check.True(space.Contains("\"StatusCode\":200", StringComparison.Ordinal) && space.Contains("\"orders\"", StringComparison.Ordinal) && !space.Contains("wx-", StringComparison.Ordinal), "WS space with the frontend name: " + space);
                    string schedules = await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"SnapshotScheduleList\",\"Container\":\"orders\",\"Body\":{\"MaxResults\":10}}", ct).ConfigureAwait(false);
                    Check.True(schedules.Contains("nightly", StringComparison.Ordinal) && !schedules.Contains("wx-", StringComparison.Ordinal), "WS schedule list: " + schedules);
                    string schedule = await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"SnapshotScheduleRead\",\"Container\":\"orders\",\"Key\":\"nightly\"}", ct).ConfigureAwait(false);
                    Check.True(schedule.Contains("0 2 * * *", StringComparison.Ordinal) && schedule.Contains("\"StatusCode\":200", StringComparison.Ordinal), "WS schedule read: " + schedule);

                    string restored = await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"SnapshotRestore\",\"Container\":\"orders\",\"Snapshot\":\"first\",\"Body\":{\"All\":true,\"TargetContainer\":\"orders-ws-restored\"}}", ct).ConfigureAwait(false);
                    Check.True(restored.Contains("\"StatusCode\":200", StringComparison.Ordinal) && !restored.Contains("wx-", StringComparison.Ordinal), "WS restore into a new container: " + restored);
                    Check.True(await h.Server.Namespace!.ResolveAsync(a.Id, "orders-ws-restored", ct).ConfigureAwait(false) != null, "the WS restore target is in A's namespace");
                    Check.Equal("v1", await ReadAsync(h, adminA, "/v1.0/containers/orders-ws-restored/object?key=k", ct).ConfigureAwait(false), "restored");

                    string cloned = await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"CloneCreate\",\"Container\":\"orders\",\"Snapshot\":\"first\",\"Body\":{\"Name\":\"orders-ws-copy\",\"Wait\":true}}", ct).ConfigureAwait(false);
                    Check.True(cloned.Contains("\"StatusCode\":201", StringComparison.Ordinal) && cloned.Contains("\"orders-ws-copy\"", StringComparison.Ordinal) && !cloned.Contains("wx-", StringComparison.Ordinal), "WS clone from a snapshot: " + cloned);
                    FrontendContainer? copy = await h.Server.Namespace!.ResolveAsync(a.Id, "orders-ws-copy", ct).ConfigureAwait(false);
                    Check.True(copy != null && copy.TenantId == a.Id, "the WS clone is in A's namespace");
                    Check.Equal("v1", await ReadAsync(h, adminA, "/v1.0/containers/orders-ws-copy/object?key=k", ct).ConfigureAwait(false), "the WS clone holds the snapshot's objects");
                    string live = await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"CloneCreate\",\"Container\":\"orders\",\"Body\":{\"Name\":\"orders-ws-live\",\"Wait\":true}}", ct).ConfigureAwait(false);
                    Check.True(live.Contains("\"StatusCode\":201", StringComparison.Ordinal), "WS clone of the live container: " + live);
                    Check.Equal("v2", await ReadAsync(h, adminA, "/v1.0/containers/orders-ws-live/object?key=k", ct).ConfigureAwait(false), "the live clone holds the current objects");
                    string taken = await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"CloneCreate\",\"Container\":\"orders\",\"Body\":{\"Name\":\"orders-ws-copy\"}}", ct).ConfigureAwait(false);
                    Check.True(taken.Contains("\"StatusCode\":409", StringComparison.Ordinal), "WS clone into an existing name: " + taken);

                    string record = await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"CloneRead\",\"Container\":\"orders-ws-copy\"}", ct).ConfigureAwait(false);
                    Check.True(record.Contains("\"SourceContainerName\":\"orders\"", StringComparison.Ordinal) && !record.Contains("wx-", StringComparison.Ordinal), "WS clone record with frontend names: " + record);
                    string lineage = await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ContainerLineage\",\"Container\":\"orders\"}", ct).ConfigureAwait(false);
                    Check.True(lineage.Contains("\"ContainerName\":\"orders-ws-copy\"", StringComparison.Ordinal) && lineage.Contains("\"ContainerName\":\"orders-ws-live\"", StringComparison.Ordinal) && !lineage.Contains("Name\":\"wx-", StringComparison.Ordinal), "WS lineage with frontend container names: " + lineage);
                }

                // Tenant B can name none of it.
                await using (WardenWsClient ws = await h.WebsocketAsync(adminB, ct).ConfigureAwait(false))
                {
                    foreach (string op in new string[]
                    {
                        "{\"RequestId\":\"$id\",\"Operation\":\"SnapshotSpace\",\"Container\":\"orders\"}",
                        "{\"RequestId\":\"$id\",\"Operation\":\"SnapshotDelete\",\"Container\":\"orders\",\"Snapshot\":\"first\"}",
                        "{\"RequestId\":\"$id\",\"Operation\":\"SnapshotRestore\",\"Container\":\"orders\",\"Snapshot\":\"first\",\"Body\":{\"All\":true}}",
                        "{\"RequestId\":\"$id\",\"Operation\":\"CloneCreate\",\"Container\":\"orders\",\"Snapshot\":\"first\",\"Body\":{\"Name\":\"stolen\"}}",
                        "{\"RequestId\":\"$id\",\"Operation\":\"ContainerLineage\",\"Container\":\"orders\"}"
                    })
                    {
                        string reply = await ws.RequestAsync(op, ct).ConfigureAwait(false);
                        Check.True(reply.Contains("\"StatusCode\":404", StringComparison.Ordinal) || reply.Contains("\"StatusCode\":403", StringComparison.Ordinal), "B refused: " + op + " -> " + reply);
                    }
                }

                Check.True(await h.Server.Namespace!.ResolveAsync(b.Id, "stolen", ct).ConfigureAwait(false) == null, "no clone for B");

                WardenMcpHttpClient mcp = h.Mcp(adminA);
                Check.Equal(200, (await mcp.InitializeAsync(ct).ConfigureAwait(false)).Status, "MCP initialize");
                WardenRestReply mcpClone = await mcp.CallAsync("pepperx_clone_create", "{\"container\":\"orders\",\"snapshot\":\"first\",\"name\":\"orders-mcp-copy\",\"wait\":true}", ct).ConfigureAwait(false);
                Check.False(WardenMcpHttpClient.Failed(mcpClone), "MCP clone from a snapshot: " + mcpClone);
                Check.True(mcpClone.Body.Contains("orders-mcp-copy", StringComparison.Ordinal) && !mcpClone.Body.Contains("wx-", StringComparison.Ordinal), "the MCP clone record with frontend names: " + mcpClone);
                Check.True(await h.Server.Namespace!.ResolveAsync(a.Id, "orders-mcp-copy", ct).ConfigureAwait(false) != null, "the MCP clone is in A's namespace");
                WardenRestReply mcpLive = await mcp.CallAsync("pepperx_clone_create", "{\"container\":\"orders\",\"name\":\"orders-mcp-live\",\"wait\":true}", ct).ConfigureAwait(false);
                Check.False(WardenMcpHttpClient.Failed(mcpLive), "MCP clone of the live container: " + mcpLive);
                WardenRestReply mcpRecord = await mcp.CallAsync("pepperx_clone_read", "{\"container\":\"orders-mcp-copy\"}", ct).ConfigureAwait(false);
                Check.True(!WardenMcpHttpClient.Failed(mcpRecord) && mcpRecord.Body.Contains("orders", StringComparison.Ordinal) && !mcpRecord.Body.Contains("wx-", StringComparison.Ordinal), "MCP clone record: " + mcpRecord);
                WardenRestReply mcpLineage = await mcp.CallAsync("pepperx_container_lineage", "{\"container\":\"orders\"}", ct).ConfigureAwait(false);
                Check.True(!WardenMcpHttpClient.Failed(mcpLineage) && mcpLineage.Body.Contains("orders-mcp-live", StringComparison.Ordinal) && !mcpLineage.Body.Replace("\\", String.Empty, StringComparison.Ordinal).Contains("Name\":\"wx-", StringComparison.Ordinal), "MCP lineage: " + mcpLineage);
                WardenRestReply mcpSpace = await mcp.CallAsync("pepperx_snapshot_space", "{\"container\":\"orders\"}", ct).ConfigureAwait(false);
                Check.False(WardenMcpHttpClient.Failed(mcpSpace), "MCP space: " + mcpSpace);
                WardenRestReply mcpSchedule = await mcp.CallAsync("pepperx_snapshot_schedule_read", "{\"container\":\"orders\",\"schedule\":\"nightly\"}", ct).ConfigureAwait(false);
                Check.True(!WardenMcpHttpClient.Failed(mcpSchedule) && mcpSchedule.Body.Contains("0 2 * * *", StringComparison.Ordinal), "MCP schedule read: " + mcpSchedule);
                WardenRestReply mcpSchedules = await mcp.CallAsync("pepperx_snapshot_schedule_list", "{\"container\":\"orders\"}", ct).ConfigureAwait(false);
                Check.True(!WardenMcpHttpClient.Failed(mcpSchedules) && mcpSchedules.Body.Contains("nightly", StringComparison.Ordinal), "MCP schedule list: " + mcpSchedules);
                WardenRestReply mcpRestore = await mcp.CallAsync("pepperx_snapshot_restore", "{\"container\":\"orders\",\"snapshot\":\"first\",\"all\":true,\"targetContainer\":\"orders-mcp-restored\"}", ct).ConfigureAwait(false);
                Check.False(WardenMcpHttpClient.Failed(mcpRestore), "MCP restore into a new container: " + mcpRestore);
                Check.True(await h.Server.Namespace!.ResolveAsync(a.Id, "orders-mcp-restored", ct).ConfigureAwait(false) != null, "the MCP restore target is in A's namespace");

                WardenMcpHttpClient mcpB = h.Mcp(adminB);
                Check.Equal(200, (await mcpB.InitializeAsync(ct).ConfigureAwait(false)).Status, "MCP initialize B");
                Check.True(WardenMcpHttpClient.Failed(await mcpB.CallAsync("pepperx_clone_create", "{\"container\":\"orders\",\"snapshot\":\"first\",\"name\":\"stolen-mcp\"}", ct).ConfigureAwait(false)), "B's MCP clone is refused");
                Check.True(await h.Server.Namespace!.ResolveAsync(b.Id, "stolen-mcp", ct).ConfigureAwait(false) == null, "no MCP clone for B");
                Check.True(WardenMcpHttpClient.Failed(await mcpB.CallAsync("pepperx_snapshot_delete", "{\"container\":\"orders\",\"snapshot\":\"first\"}", ct).ConfigureAwait(false)), "B's MCP delete is refused");
                Check.True(WardenMcpHttpClient.Failed(await mcpB.CallAsync("pepperx_container_lineage", "{\"container\":\"orders\"}", ct).ConfigureAwait(false)), "B's MCP lineage is refused");

                // A WebSocket delete forgets the owner, and is audited.
                JsonElement second = await CallAsync(h, HttpMethod.Post, "/v1.0/containers/orders/snapshots", adminA, "{\"Name\":\"second\"}", 201, ct).ConfigureAwait(false);
                string secondId = Text(second, "Id");
                await ExpectOwnerAsync(h, OwnershipKindEnum.Snapshot, secondId, a.Id, ct).ConfigureAwait(false);
                await using (WardenWsClient ws = await h.WebsocketAsync(adminA, ct).ConfigureAwait(false))
                {
                    string deleted = await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"SnapshotDelete\",\"Container\":\"orders\",\"Snapshot\":\"second\"}", ct).ConfigureAwait(false);
                    Check.True(deleted.Contains("\"StatusCode\":204", StringComparison.Ordinal), "WS delete: " + deleted);
                }

                await ExpectOwnerAsync(h, OwnershipKindEnum.Snapshot, secondId, null, ct).ConfigureAwait(false);
                WardenRestReply mcpDelete = await mcp.CallAsync("pepperx_snapshot_delete", "{\"container\":\"orders\",\"snapshot\":\"first\"}", ct).ConfigureAwait(false);
                Check.False(WardenMcpHttpClient.Failed(mcpDelete), "MCP delete: " + mcpDelete);
                await CallAsync(h, HttpMethod.Get, "/v1.0/containers/orders/snapshots/first", adminA, null, 404, ct).ConfigureAwait(false);
                await ExpectAuditAsync(h, a.Id, AuditEventTypeEnum.SnapshotDeleted, ct).ConfigureAwait(false);
                await ExpectAuditAsync(h, a.Id, AuditEventTypeEnum.SnapshotRestored, ct).ConfigureAwait(false);
                await ExpectAuditAsync(h, a.Id, AuditEventTypeEnum.ContainerCloned, ct).ConfigureAwait(false);
            }
        }

        private static async Task LifecycleAsync(CancellationToken ct)
        {
            await using (WardenHarness h = await WardenHarness.StartAsync(Options(false), ct).ConfigureAwait(false))
            {
                Tenant a = await h.TenantAsync("snap-a", ct).ConfigureAwait(false);
                Tenant b = await h.TenantAsync("snap-b", ct).ConfigureAwait(false);
                Dictionary<string, string> adminA = WardenHarness.Headers(await h.CredentialAsync(a.Id, "admin@snap-a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false));
                Dictionary<string, string> adminB = WardenHarness.Headers(await h.CredentialAsync(b.Id, "admin@snap-b.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false));

                await CallAsync(h, HttpMethod.Put, "/v1.0/containers", adminA, "{\"Name\":\"orders\"}", 201, ct).ConfigureAwait(false);
                FrontendContainer orders = (await h.Server.Namespace!.ResolveAsync(a.Id, "orders", ct).ConfigureAwait(false))!;
                await WriteAsync(h, adminA, "orders", "k", "v1", ct).ConfigureAwait(false);

                // A snapshot, through the tenant's names only.
                JsonElement first = await CallAsync(h, HttpMethod.Post, "/v1.0/containers/orders/snapshots", adminA, "{\"Name\":\"first\"}", 201, ct).ConfigureAwait(false);
                string firstId = Text(first, "Id");
                Check.Equal("orders", Text(first, "ContainerName"), "the snapshot names the frontend container");
                await WriteAsync(h, adminA, "orders", "k", "v2", ct).ConfigureAwait(false);
                Check.Equal("v1", await ReadAsync(h, adminA, "/v1.0/containers/orders/snapshots/first/object?key=k", ct).ConfigureAwait(false), "the snapshot holds the old value");
                string listed = (await RawAsync(h, HttpMethod.Get, "/v1.0/containers/orders/snapshots", adminA, null, ct).ConfigureAwait(false)).Body;
                Check.True(listed.Contains(firstId, StringComparison.Ordinal) && !listed.Contains("wx-", StringComparison.Ordinal), "listed with frontend names: " + listed);
                await ExpectOwnerAsync(h, OwnershipKindEnum.Snapshot, firstId, a.Id, ct).ConfigureAwait(false);

                // The POST enumerate forms answer as the GET lists do, with frontend names.
                foreach (string path in new string[] { "/v1.0/containers/orders/snapshots/enumerate", "/v1.0/containers/orders/snapshots/first/objects/enumerate", "/v1.0/containers/orders/snapshot-schedules/enumerate" })
                {
                    WardenRestReply page = await RawAsync(h, HttpMethod.Post, path, adminA, "{\"MaxResults\":10}", ct).ConfigureAwait(false);
                    Check.Equal(200, page.Status, "POST " + path + ": " + page);
                    Check.False(page.Body.Contains("wx-", StringComparison.Ordinal), "no backend name from " + path + ": " + page.Body);
                    await CallAsync(h, HttpMethod.Post, path, adminB, "{}", 404, ct).ConfigureAwait(false);
                }
                string enumerated = (await RawAsync(h, HttpMethod.Post, "/v1.0/containers/orders/snapshots/enumerate", adminA, "{}", ct).ConfigureAwait(false)).Body;
                Check.True(enumerated.Contains(firstId, StringComparison.Ordinal), "the snapshot in the POST list: " + enumerated);
                string objects = (await RawAsync(h, HttpMethod.Post, "/v1.0/containers/orders/snapshots/first/objects/enumerate", adminA, "{\"Prefix\":\"k\"}", ct).ConfigureAwait(false)).Body;
                Check.True(objects.Contains("\"k\"", StringComparison.Ordinal), "the object in the POST list: " + objects);
                string allPost = (await RawAsync(h, HttpMethod.Post, "/v1.0/snapshots/enumerate", adminA, "{\"Containers\":[\"orders\"]}", ct).ConfigureAwait(false)).Body;
                Check.True(allPost.Contains(firstId, StringComparison.Ordinal) && allPost.Contains("\"orders\"", StringComparison.Ordinal) && !allPost.Contains("wx-", StringComparison.Ordinal), "A's node-wide POST list: " + allPost);
                string allPostB = (await RawAsync(h, HttpMethod.Post, "/v1.0/snapshots/enumerate", adminB, "{\"Containers\":[\"orders\"]}", ct).ConfigureAwait(false)).Body;
                Check.False(allPostB.Contains(firstId, StringComparison.Ordinal), "B's node-wide POST list naming A's container: " + allPostB);
                await CallAsync(h, HttpMethod.Post, "/v1.0/snapshots/enumerate", adminA, "{\"Containers\":\"orders\"}", 400, ct).ConfigureAwait(false);

                // Tenant B sees none of it.
                await CallAsync(h, HttpMethod.Get, "/v1.0/snapshots/" + firstId, adminB, null, 404, ct).ConfigureAwait(false);
                await CallAsync(h, HttpMethod.Delete, "/v1.0/snapshots/" + firstId, adminB, null, 404, ct).ConfigureAwait(false);
                await CallAsync(h, HttpMethod.Get, "/v1.0/containers/orders/snapshots", adminB, null, 404, ct).ConfigureAwait(false);
                string listedB = (await RawAsync(h, HttpMethod.Get, "/v1.0/snapshots", adminB, null, ct).ConfigureAwait(false)).Body;
                Check.False(listedB.Contains(firstId, StringComparison.Ordinal), "B's list leaves out A's snapshot: " + listedB);
                await using (WardenWsClient ws = await h.WebsocketAsync(adminB, ct).ConfigureAwait(false))
                {
                    string all = await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"SnapshotList\"}", ct).ConfigureAwait(false);
                    Check.False(all.Contains(firstId, StringComparison.Ordinal), "B's WebSocket list leaves out A's snapshot: " + all);
                }

                // A dry run changes nothing and is not audited; a keep-rule preview names the tenant's container.
                string dry = (await RawAsync(h, HttpMethod.Post, "/v1.0/containers/orders/snapshots/first/rollback/preview", adminA, null, ct).ConfigureAwait(false)).Body;
                Check.True(dry.Contains("\"Change\":\"Restore\"", StringComparison.Ordinal) && !dry.Contains("wx-", StringComparison.Ordinal), "dry run: " + dry);
                Check.Equal("v2", await ReadAsync(h, adminA, "/v1.0/containers/orders/object?key=k", ct).ConfigureAwait(false), "nothing rolled back");
                EnumerationResult<AuditRecord> audited = await h.Server.Database!.AuditRecords.EnumerateAsync(null, new EnumerationQuery { MaxResults = 1000 }, ct).ConfigureAwait(false);
                foreach (AuditRecord record in audited.Objects) Check.False(record.EventType == AuditEventTypeEnum.SnapshotRolledBack, "a dry run is not audited as a rollback");
                Check.Equal("1", Text(await CallAsync(h, HttpMethod.Post, "/v1.0/containers/orders/snapshot-schedules/nightly/preview", adminA, "{\"Cron\":\"@daily\",\"KeepDaily\":7}", 200, ct).ConfigureAwait(false), "Kept"), "preview");
                await CallAsync(h, HttpMethod.Post, "/v1.0/containers/orders/snapshot-schedules/nightly/preview", adminB, "{\"Cron\":\"@daily\"}", 404, ct).ConfigureAwait(false);

                await CallAsync(h, HttpMethod.Post, "/v1.0/containers/orders/snapshots/first/rollback/preview", adminB, null, 404, ct).ConfigureAwait(false);

                // A restore the node would refuse leaves no empty target behind.
                await CallAsync(h, HttpMethod.Post, "/v1.0/containers/orders/snapshots/first/restore", adminA, "{\"TargetContainer\":\"orders-empty\"}", 400, ct).ConfigureAwait(false);
                await CallAsync(h, HttpMethod.Post, "/v1.0/containers/orders/snapshots/nope/restore", adminA, "{\"TargetContainer\":\"orders-empty\",\"All\":true}", 404, ct).ConfigureAwait(false);
                Check.True(await h.Server.Namespace!.ResolveAsync(a.Id, "orders-empty", ct).ConfigureAwait(false) == null, "no container for a refused restore");

                // A rollback; its safety snapshot is the tenant's too.
                JsonElement rolled = await CallAsync(h, HttpMethod.Post, "/v1.0/containers/orders/snapshots/first/rollback", adminA, "{}", 200, ct).ConfigureAwait(false);
                Check.Equal("v1", await ReadAsync(h, adminA, "/v1.0/containers/orders/object?key=k", ct).ConfigureAwait(false), "rolled back");
                string safetyId = Text(rolled, "SafetySnapshotId");
                Check.True(safetyId.StartsWith("snp_", StringComparison.Ordinal), "a safety snapshot: " + rolled);
                await ExpectOwnerAsync(h, OwnershipKindEnum.Snapshot, safetyId, a.Id, ct).ConfigureAwait(false);

                // Clones are containers in the tenant's namespace.
                JsonElement clone = await CallAsync(h, HttpMethod.Post, "/v1.0/containers/orders/snapshots/first/clone", adminA, "{\"Name\":\"orders-copy\",\"Wait\":true}", 201, ct).ConfigureAwait(false);
                Check.Equal("orders-copy", Text(clone, "ContainerName"), "the clone record names the new container by its frontend name: " + clone);
                Check.Equal("orders", Text(clone, "SourceContainerName"), "and its source: " + clone);
                Check.Equal(orders.Id, Text(clone, "SourceContainerId"), "by the tenant's ID: " + clone);
                FrontendContainer? copy = await h.Server.Namespace!.ResolveAsync(a.Id, "orders-copy", ct).ConfigureAwait(false);
                Check.True(copy != null && copy.TenantId == a.Id, "the clone is in A's namespace");
                Check.True(await h.Server.Namespace!.ResolveAsync(b.Id, "orders-copy", ct).ConfigureAwait(false) == null, "and not in B's");
                Check.Equal("v1", await ReadAsync(h, adminA, "/v1.0/containers/orders-copy/object?key=k", ct).ConfigureAwait(false), "the clone holds the snapshot's objects");
                Check.Equal("orders", Text(await CallAsync(h, HttpMethod.Get, "/v1.0/containers/orders-copy/clone", adminA, null, 200, ct).ConfigureAwait(false), "SourceContainerName"), "the clone record");
                await CallAsync(h, HttpMethod.Post, "/v1.0/containers/orders/clone", adminA, "{\"Name\":\"orders-live\",\"Wait\":true}", 201, ct).ConfigureAwait(false);
                Check.True(await h.Server.Namespace!.ResolveAsync(a.Id, "orders-live", ct).ConfigureAwait(false) != null, "a clone of the live container too");
                await CallAsync(h, HttpMethod.Post, "/v1.0/containers/orders/clone", adminA, "{\"Name\":\"orders-copy\"}", 409, ct).ConfigureAwait(false);
                await CallAsync(h, HttpMethod.Post, "/v1.0/containers/orders/clone", adminA, "{}", 400, ct).ConfigureAwait(false);
                await CallAsync(h, HttpMethod.Post, "/v1.0/containers/orders/snapshots/first/clone", adminB, "{\"Name\":\"stolen\"}", 404, ct).ConfigureAwait(false);
                Check.True(await h.Server.Namespace!.ResolveAsync(b.Id, "stolen", ct).ConfigureAwait(false) == null, "no clone for B");

                // A backup's owner is written when it is taken.
                WardenRestReply backup = await RawAsync(h, HttpMethod.Post, "/v1.0/backups", adminA, "{\"Name\":\"b1\",\"Container\":\"orders\"}", ct).ConfigureAwait(false);
                Check.True(backup.Status == 201 || backup.Status == 202, "backup: " + backup);
                string backupId;
                using (JsonDocument doc = backup.Json()) backupId = doc.RootElement.GetProperty("Id").GetString() ?? String.Empty;
                await ExpectOwnerAsync(h, OwnershipKindEnum.Backup, backupId, a.Id, ct).ConfigureAwait(false);

                // The container is deleted; its snapshots and backups stay A's, by the old name and by ID.
                WardenRestReply deleted = await RawAsync(h, HttpMethod.Delete, "/v1.0/containers/orders?force=true", adminA, null, ct).ConfigureAwait(false);
                Check.True(deleted.Status == 200 || deleted.Status == 204, "delete: " + deleted);
                Check.True(await h.Server.Namespace!.ResolveAsync(a.Id, "orders", ct).ConfigureAwait(false) == null, "the container is gone");
                OwnershipRecord? kept = await h.Server.Database!.Ownership.ReadAsync(OwnershipKindEnum.Snapshot, firstId, ct).ConfigureAwait(false);
                Check.True(kept != null && kept.ContainerName == "orders" && kept.BackendName == orders.BackendName, "ownership names the old container");
                string afterList = (await RawAsync(h, HttpMethod.Get, "/v1.0/containers/orders/snapshots", adminA, null, ct).ConfigureAwait(false)).Body;
                Check.True(afterList.Contains(firstId, StringComparison.Ordinal) && !afterList.Contains("wx-", StringComparison.Ordinal), "listed by the old name: " + afterList);
                Check.Equal("orders", Text(await CallAsync(h, HttpMethod.Get, "/v1.0/snapshots/" + firstId, adminA, null, 200, ct).ConfigureAwait(false), "ContainerName"), "read by ID with the old name");
                string allA = (await RawAsync(h, HttpMethod.Get, "/v1.0/snapshots", adminA, null, ct).ConfigureAwait(false)).Body;
                Check.True(allA.Contains(firstId, StringComparison.Ordinal) && !allA.Contains("wx-", StringComparison.Ordinal), "in the tenant's list: " + allA);
                await using (WardenWsClient ws = await h.WebsocketAsync(adminA, ct).ConfigureAwait(false))
                {
                    string all = await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"SnapshotList\"}", ct).ConfigureAwait(false);
                    Check.True(all.Contains(firstId, StringComparison.Ordinal) && !all.Contains("wx-", StringComparison.Ordinal), "in the WebSocket list: " + all);
                    string read = await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"SnapshotRead\",\"Container\":\"orders\",\"Snapshot\":\"first\"}", ct).ConfigureAwait(false);
                    Check.True(read.Contains(firstId, StringComparison.Ordinal) && read.Contains("\"StatusCode\":200", StringComparison.Ordinal), "read over WebSockets by the old name: " + read);
                }

                Check.Equal("v1", await ReadAsync(h, adminA, "/v1.0/containers/orders/snapshots/first/object?key=k", ct).ConfigureAwait(false), "objects are still read");
                await CallAsync(h, HttpMethod.Post, "/v1.0/containers/orders/snapshots/first/rollback", adminA, "{}", 404, ct).ConfigureAwait(false);
                await CallAsync(h, HttpMethod.Post, "/v1.0/containers/orders/snapshots/first/restore", adminA, "{}", 400, ct).ConfigureAwait(false);
                await CallAsync(h, HttpMethod.Post, "/v1.0/containers/orders/snapshots/first/restore", adminA, "{\"TargetContainer\":\"orders-restored\",\"All\":true}", 200, ct).ConfigureAwait(false);
                Check.Equal("v1", await ReadAsync(h, adminA, "/v1.0/containers/orders-restored/object?key=k", ct).ConfigureAwait(false), "restored into a new container of the tenant");
                Check.True(await h.Server.Namespace!.ResolveAsync(a.Id, "orders-restored", ct).ConfigureAwait(false) != null, "the restore target is in A's namespace");
                string backups = (await RawAsync(h, HttpMethod.Get, "/v1.0/backups", adminA, null, ct).ConfigureAwait(false)).Body;
                Check.True(backups.Contains(backupId, StringComparison.Ordinal), "the backup is still listed: " + backups);
                await CallAsync(h, HttpMethod.Get, "/v1.0/snapshots/" + firstId, adminB, null, 404, ct).ConfigureAwait(false);
                await CallAsync(h, HttpMethod.Get, "/v1.0/containers/orders/snapshots", adminB, null, 404, ct).ConfigureAwait(false);

                // The name is used again: the earlier container's snapshots stay within reach, beside the new one's.
                await CallAsync(h, HttpMethod.Put, "/v1.0/containers", adminA, "{\"Name\":\"orders\"}", 201, ct).ConfigureAwait(false);
                await WriteAsync(h, adminA, "orders", "k", "new", ct).ConfigureAwait(false);
                string secondId = Text(await CallAsync(h, HttpMethod.Post, "/v1.0/containers/orders/snapshots", adminA, "{\"Name\":\"second\"}", 201, ct).ConfigureAwait(false), "Id");
                foreach (HttpMethod method in new HttpMethod[] { HttpMethod.Get, HttpMethod.Post })
                {
                    string path = "/v1.0/containers/orders/snapshots" + (method == HttpMethod.Post ? "/enumerate" : String.Empty);
                    WardenRestReply both = await RawAsync(h, method, path, adminA, method == HttpMethod.Post ? "{}" : null, ct).ConfigureAwait(false);
                    Check.True(both.Status == 200 && both.Body.Contains(firstId, StringComparison.Ordinal) && both.Body.Contains(secondId, StringComparison.Ordinal) && !both.Body.Contains("wx-", StringComparison.Ordinal), method + " lists both: " + both);
                }

                string oldOwner = Text(await CallAsync(h, HttpMethod.Get, "/v1.0/containers/orders/snapshots/" + firstId, adminA, null, 200, ct).ConfigureAwait(false), "ContainerId");
                string newOwner = Text(await CallAsync(h, HttpMethod.Get, "/v1.0/containers/orders/snapshots/second", adminA, null, 200, ct).ConfigureAwait(false), "ContainerId");
                Check.Equal(orders.Id, oldOwner, "the earlier container's own ID");
                Check.Equal((await h.Server.Namespace!.ResolveAsync(a.Id, "orders", ct).ConfigureAwait(false))!.Id, newOwner, "the new container's ID");
                Check.Equal("v1", await ReadAsync(h, adminA, "/v1.0/containers/orders/snapshots/first/object?key=k", ct).ConfigureAwait(false), "read by the snapshot's name");
                await CallAsync(h, HttpMethod.Get, "/v1.0/containers/orders/snapshots/" + firstId + "/objects", adminA, null, 200, ct).ConfigureAwait(false);
                WardenRestReply absent = await RawAsync(h, HttpMethod.Get, "/v1.0/containers/orders/snapshots/first/object?key=absent", adminA, null, ct).ConfigureAwait(false);
                Check.True(absent.Status == 404 && !absent.Body.Contains("wx-", StringComparison.Ordinal), "no backend name in a read error: " + absent);
                await CallAsync(h, HttpMethod.Post, "/v1.0/containers/orders/snapshots/first/rollback", adminA, "{}", 404, ct).ConfigureAwait(false);
                await CallAsync(h, HttpMethod.Post, "/v1.0/containers/orders/snapshots/first/restore", adminA, "{\"All\":true}", 400, ct).ConfigureAwait(false);
                Check.Equal("new", await ReadAsync(h, adminA, "/v1.0/containers/orders/object?key=k", ct).ConfigureAwait(false), "the new container is untouched");
                await CallAsync(h, HttpMethod.Post, "/v1.0/containers/orders/snapshots/first/clone", adminA, "{\"Name\":\"orders-first\",\"Wait\":true}", 201, ct).ConfigureAwait(false);
                Check.Equal("v1", await ReadAsync(h, adminA, "/v1.0/containers/orders-first/object?key=k", ct).ConfigureAwait(false), "cloned from the earlier container");
                await CallAsync(h, HttpMethod.Post, "/v1.0/containers/orders/snapshots/first/restore", adminA, "{\"All\":true,\"TargetContainer\":\"orders\"}", 200, ct).ConfigureAwait(false);
                Check.Equal("v1", await ReadAsync(h, adminA, "/v1.0/containers/orders/object?key=k", ct).ConfigureAwait(false), "restored into the new container of that name");
                await using (WardenWsClient ws = await h.WebsocketAsync(adminA, ct).ConfigureAwait(false))
                {
                    string named = await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"SnapshotList\",\"Container\":\"orders\"}", ct).ConfigureAwait(false);
                    Check.True(named.Contains(firstId, StringComparison.Ordinal) && named.Contains(secondId, StringComparison.Ordinal), "the WebSocket list has both: " + named);
                    string read = await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"SnapshotRead\",\"Container\":\"orders\",\"Snapshot\":\"" + firstId + "\"}", ct).ConfigureAwait(false);
                    Check.True(read.Contains("\"StatusCode\":200", StringComparison.Ordinal), "read over WebSockets by ID: " + read);
                }

                await CallAsync(h, HttpMethod.Delete, "/v1.0/containers/orders/snapshots/second", adminA, null, 204, ct).ConfigureAwait(false);

                // A delete by name is about the live container: repeated, it leaves an earlier container's snapshot alone.
                string againId = Text(await CallAsync(h, HttpMethod.Post, "/v1.0/containers/orders/snapshots", adminA, "{\"Name\":\"first\"}", 201, ct).ConfigureAwait(false), "Id");
                await CallAsync(h, HttpMethod.Delete, "/v1.0/containers/orders/snapshots/first", adminA, null, 204, ct).ConfigureAwait(false);
                await CallAsync(h, HttpMethod.Delete, "/v1.0/containers/orders/snapshots/first", adminA, null, 404, ct).ConfigureAwait(false);
                await using (WardenWsClient ws = await h.WebsocketAsync(adminA, ct).ConfigureAwait(false))
                {
                    string repeated = await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"SnapshotDelete\",\"Container\":\"orders\",\"Snapshot\":\"first\"}", ct).ConfigureAwait(false);
                    Check.True(repeated.Contains("\"StatusCode\":404", StringComparison.Ordinal), "over WebSockets too: " + repeated);
                }

                Check.Equal(firstId, Text(await CallAsync(h, HttpMethod.Get, "/v1.0/containers/orders/snapshots/first", adminA, null, 200, ct).ConfigureAwait(false), "Id"), "the earlier container's is still there");
                Check.True(againId != firstId, "two snapshots of one name");

                // Two deleted containers with a snapshot of one name: the name is refused, the ID is not.
                string twinId = Text(await CallAsync(h, HttpMethod.Post, "/v1.0/containers/orders/snapshots", adminA, "{\"Name\":\"first\"}", 201, ct).ConfigureAwait(false), "Id");
                WardenRestReply again = await RawAsync(h, HttpMethod.Delete, "/v1.0/containers/orders?force=true", adminA, null, ct).ConfigureAwait(false);
                Check.True(again.Status == 200 || again.Status == 204, "delete again: " + again);
                await CallAsync(h, HttpMethod.Delete, "/v1.0/containers/orders/snapshots/first", adminA, null, 409, ct).ConfigureAwait(false);
                await CallAsync(h, HttpMethod.Delete, "/v1.0/containers/orders/snapshots/" + twinId, adminA, null, 204, ct).ConfigureAwait(false);

                // Deleting by ID forgets the owner.
                await CallAsync(h, HttpMethod.Delete, "/v1.0/snapshots/" + safetyId, adminA, null, 204, ct).ConfigureAwait(false);
                await ExpectOwnerAsync(h, OwnershipKindEnum.Snapshot, safetyId, null, ct).ConfigureAwait(false);

                // Audit.
                await ExpectAuditAsync(h, a.Id, AuditEventTypeEnum.SnapshotCreated, ct).ConfigureAwait(false);
                await ExpectAuditAsync(h, a.Id, AuditEventTypeEnum.SnapshotRolledBack, ct).ConfigureAwait(false);
                await ExpectAuditAsync(h, a.Id, AuditEventTypeEnum.SnapshotRestored, ct).ConfigureAwait(false);
                await ExpectAuditAsync(h, a.Id, AuditEventTypeEnum.SnapshotDeleted, ct).ConfigureAwait(false);
                await ExpectAuditAsync(h, a.Id, AuditEventTypeEnum.ContainerCloned, ct).ConfigureAwait(false);
            }
        }

        private static async Task SeeOnlyAsync(CancellationToken ct)
        {
            WardenHarnessOptions options = Options(true);
            options.McpHttp = true;
            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            {
                Tenant a = await h.TenantAsync("snap-s", ct).ConfigureAwait(false);
                Dictionary<string, string> admin = WardenHarness.Headers(await h.CredentialAsync(a.Id, "admin@snap-s.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false));
                await CallAsync(h, HttpMethod.Put, "/v1.0/containers", admin, "{\"Name\":\"orders\"}", 201, ct).ConfigureAwait(false);
                await WriteAsync(h, admin, "orders", "k", "inside", ct).ConfigureAwait(false);
                JsonElement taken = await CallAsync(h, HttpMethod.Post, "/v1.0/containers/orders/snapshots", admin, "{\"Name\":\"first\"}", 201, ct).ConfigureAwait(false);
                string id = taken.GetProperty("Id").GetString()!;
                await CallAsync(h, HttpMethod.Put, "/v1.0/containers/orders/snapshot-schedules/nightly", admin, "{\"Cron\":\"0 2 * * *\",\"KeepDaily\":7}", 201, ct).ConfigureAwait(false);
                await CallAsync(h, HttpMethod.Post, "/v1.0/containers/orders/snapshots/first/clone", admin, "{\"Name\":\"orders-copy\",\"Wait\":true}", 201, ct).ConfigureAwait(false);
                FrontendContainer orders = (await h.Server.Namespace!.ResolveAsync(a.Id, "orders", ct).ConfigureAwait(false))!;

                foreach (string role in new string[] { BuiltInRoles.Editor, BuiltInRoles.Viewer })
                {
                    foreach (string? scope in new string?[] { null, orders.Id })
                    {
                        string who = role + (scope == null ? " of the tenant" : " of one container");
                        CredentialSecret secret = await h.CredentialAsync(a.Id, (role + (scope == null ? "-all" : "-one")).ToLowerInvariant() + "@snap-s.example", role, scope, ct).ConfigureAwait(false);
                        Dictionary<string, string> caller = WardenHarness.Headers(secret);

                        // They see which snapshots and clones there are.
                        foreach (string path in new string[]
                        {
                            "/v1.0/snapshots", "/v1.0/snapshots/" + id, "/v1.0/containers/orders/snapshots", "/v1.0/containers/orders/snapshots/first",
                            "/v1.0/containers/orders/snapshot-space", "/v1.0/containers/orders/snapshot-schedules", "/v1.0/containers/orders/snapshot-schedules/nightly",
                            "/v1.0/containers/orders/lineage"
                        })
                        {
                            WardenRestReply seen = await RawAsync(h, HttpMethod.Get, path, caller, null, ct).ConfigureAwait(false);
                            Check.Equal(200, seen.Status, who + " sees " + path + ": " + seen);
                        }
                        Check.True((await RawAsync(h, HttpMethod.Get, "/v1.0/snapshots", caller, null, ct).ConfigureAwait(false)).Body.Contains(id, StringComparison.Ordinal), who + " sees the snapshot in the list of all");
                        if (scope == null) await CallAsync(h, HttpMethod.Get, "/v1.0/containers/orders-copy/clone", caller, null, 200, ct).ConfigureAwait(false);

                        // They do nothing with them.
                        const string s = "/v1.0/containers/orders/snapshots";
                        foreach ((HttpMethod method, string path, string? json) in new (HttpMethod, string, string?)[]
                        {
                            (HttpMethod.Get, s + "/first/objects", null), (HttpMethod.Post, s + "/first/objects/enumerate", "{}"),
                            (HttpMethod.Get, s + "/first/object?key=k", null), (HttpMethod.Head, s + "/first/object?key=k", null), (HttpMethod.Get, s + "/first/object/metadata?key=k", null),
                            (HttpMethod.Get, s + "/first/fs/entry?path=k", null), (HttpMethod.Get, s + "/first/fs/entries?path=", null), (HttpMethod.Get, s + "/first/fs/data?path=k", null),
                            (HttpMethod.Post, s, "{\"Name\":\"mine\"}"), (HttpMethod.Delete, s + "/first", null), (HttpMethod.Delete, "/v1.0/snapshots/" + id, null),
                            (HttpMethod.Post, s + "/first/rollback", "{}"), (HttpMethod.Post, s + "/first/rollback/preview", "{}"), (HttpMethod.Post, s + "/first/restore", "{\"All\":true}"),
                            (HttpMethod.Post, s + "/first/clone", "{\"Name\":\"stolen\"}"), (HttpMethod.Post, "/v1.0/containers/orders/clone", "{\"Name\":\"stolen\"}"),
                            (HttpMethod.Put, "/v1.0/containers/orders/snapshot-schedules/mine", "{\"Cron\":\"0 2 * * *\",\"KeepDaily\":7}"),
                            (HttpMethod.Delete, "/v1.0/containers/orders/snapshot-schedules/nightly", null), (HttpMethod.Delete, "/v1.0/containers/orders-copy?force=true", null)
                        })
                        {
                            WardenRestReply refused = await RawAsync(h, method, path, caller, json, ct).ConfigureAwait(false);
                            Check.Equal(403, refused.Status, who + " is refused " + method + " " + path + ": " + refused);
                        }

                        await using (WardenWsClient ws = await h.WebsocketAsync(caller, ct).ConfigureAwait(false))
                        {
                            string seen = await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"SnapshotRead\",\"Container\":\"orders\",\"Snapshot\":\"first\"}", ct).ConfigureAwait(false);
                            Check.True(seen.Contains("\"StatusCode\":200", StringComparison.Ordinal), who + " sees it over WebSocket: " + seen);
                            foreach (string op in new string[]
                            {
                                "\"SnapshotObjectList\",\"Container\":\"orders\",\"Snapshot\":\"first\"", "\"SnapshotObjectRead\",\"Container\":\"orders\",\"Snapshot\":\"first\",\"Key\":\"k\"",
                                "\"SnapshotDelete\",\"Container\":\"orders\",\"Snapshot\":\"first\"", "\"SnapshotRestore\",\"Container\":\"orders\",\"Snapshot\":\"first\",\"Body\":{\"All\":true}",
                                "\"SnapshotCreate\",\"Container\":\"orders\",\"Body\":{\"Name\":\"mine\"}", "\"CloneCreate\",\"Container\":\"orders\",\"Snapshot\":\"first\",\"Body\":{\"Name\":\"stolen\"}",
                                "\"CloneCreate\",\"Container\":\"orders\",\"Body\":{\"Name\":\"stolen\"}"
                            })
                            {
                                string reply = await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":" + op + "}", ct).ConfigureAwait(false);
                                Check.True(reply.Contains("\"StatusCode\":403", StringComparison.Ordinal), who + " is refused over WebSocket: " + op + " -> " + reply);
                            }
                        }

                        using (RespPushClient client = await h.RespAsync(ct).ConfigureAwait(false))
                        {
                            Check.Equal("+OK\r\n", await client.CommandAsync("AUTH", secret.Credential.AccessKey, secret.SecretKey).ConfigureAwait(false), "AUTH");
                            string select = await client.CommandAsync("PEPPERX.SNAPSHOT.SELECT", "orders", "first").ConfigureAwait(false);
                            Check.True(select.StartsWith("-NOPERM", StringComparison.Ordinal), who + " is refused a snapshot over RESP: " + select);
                        }
                    }
                }

                // The map is what S3, MCP, NFS, and SMB ask: opening is another permission than seeing, on each of them.
                foreach (OperationScope open in new OperationScope[]
                {
                    OperationScopeMap.WithSnapshot("GetObject", OperationScopeMap.ClassifyS3("GetObject"), true), OperationScopeMap.WithSnapshot("ListObjectsV2", OperationScopeMap.ClassifyS3("ListObjectsV2"), true),
                    OperationScopeMap.ClassifyMcp("tools/call", "pepperx_snapshot_object_list"), OperationScopeMap.ClassifyMcp("tools/call", "pepperx_snapshot_object_read"), OperationScopeMap.CloneFromSnapshot
                })
                {
                    Check.Equal(ResourceTypeEnum.SnapshotContent, open.ResourceType, open.RequestType + " opens a snapshot");
                    Check.Equal(OperationTypeEnum.Read, open.OperationType, open.RequestType + " reads");
                }
                Check.Equal("inside", await ReadAsync(h, admin, "/v1.0/containers/orders/snapshots/first/object?key=k", ct).ConfigureAwait(false), "the administrator still opens it");
                Check.True(await h.Server.Namespace!.ResolveAsync(a.Id, "stolen", ct).ConfigureAwait(false) == null, "no clone was made");
            }
        }

        private static async Task RespAsync(CancellationToken ct)
        {
            await using (WardenHarness h = await WardenHarness.StartAsync(Options(true), ct).ConfigureAwait(false))
            {
                Tenant a = await h.TenantAsync("snap-r", ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(a.Id, "admin@snap-r.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                Dictionary<string, string> headers = WardenHarness.Headers(admin);
                await CallAsync(h, HttpMethod.Put, "/v1.0/containers", headers, "{\"Name\":\"live\"}", 201, ct).ConfigureAwait(false);
                await WriteAsync(h, headers, "live", "k", "a", ct).ConfigureAwait(false);
                await CallAsync(h, HttpMethod.Post, "/v1.0/containers/live/snapshots", headers, "{\"Name\":\"s\"}", 201, ct).ConfigureAwait(false);
                await WriteAsync(h, headers, "live", "k", "b", ct).ConfigureAwait(false);

                using (RespPushClient client = await h.RespAsync(ct).ConfigureAwait(false))
                {
                    Check.Equal("+OK\r\n", await client.CommandAsync("AUTH", admin.Credential.AccessKey, admin.SecretKey).ConfigureAwait(false), "AUTH");
                    Check.Equal("+OK\r\n", await client.CommandAsync("PEPPERX.SELECT", "live").ConfigureAwait(false), "select live");
                    Check.Equal("+OK\r\n", await client.CommandAsync("PEPPERX.SNAPSHOT.SELECT", "live", "s").ConfigureAwait(false), "select the snapshot");
                    Check.Equal("$1\r\na\r\n", await client.CommandAsync("GET", "k").ConfigureAwait(false), "a read comes from the snapshot");
                    Check.True((await client.CommandAsync("SET", "k", "z").ConfigureAwait(false)).StartsWith("-READONLY", StringComparison.Ordinal), "a write is refused");
                    Check.True((await client.CommandAsync("MULTI").ConfigureAwait(false)).StartsWith("-ERR MULTI", StringComparison.Ordinal), "MULTI is refused");
                    string missing = await client.CommandAsync("PEPPERX.SNAPSHOT.SELECT", "live", "nope").ConfigureAwait(false);
                    Check.True(missing.StartsWith("-", StringComparison.Ordinal) && !missing.Contains("wx-", StringComparison.Ordinal), "a missing snapshot, without the backend name: " + missing);
                    Check.True((await client.CommandAsync("PEPPERX.SNAPSHOT.SELECT", "other-tenant", "s").ConfigureAwait(false)).StartsWith("-NOPERM", StringComparison.Ordinal), "an unknown container is refused and not created");
                    Check.True(await h.Server.Namespace!.ResolveAsync(a.Id, "other-tenant", ct).ConfigureAwait(false) == null, "no container was created");
                    Check.Equal("+OK\r\n", await client.CommandAsync("PEPPERX.SNAPSHOT.SELECT", "NONE").ConfigureAwait(false), "leave the snapshot");
                    Check.Equal("$1\r\nb\r\n", await client.CommandAsync("GET", "k").ConfigureAwait(false), "live data again");
                    Check.Equal("+OK\r\n", await client.CommandAsync("SET", "k", "c").ConfigureAwait(false), "writes again");

                    // The snapshot of a container the tenant deleted, by its old name.
                    WardenRestReply deleted = await RawAsync(h, HttpMethod.Delete, "/v1.0/containers/live?force=true", headers, null, ct).ConfigureAwait(false);
                    Check.True(deleted.Status == 200 || deleted.Status == 204, "delete: " + deleted);
                    Check.Equal("+OK\r\n", await client.CommandAsync("PEPPERX.SNAPSHOT.SELECT", "live", "s").ConfigureAwait(false), "select the deleted container's snapshot");
                    Check.Equal("$1\r\na\r\n", await client.CommandAsync("GET", "k").ConfigureAwait(false), "it still reads");
                }
            }
        }

        private static async Task ExpectOwnerAsync(WardenHarness h, OwnershipKindEnum kind, string id, string? tenantId, CancellationToken ct)
        {
            OwnershipRecord? record = null;
            for (int i = 0; i < 50; i++)
            {
                record = await h.Server.Database!.Ownership.ReadAsync(kind, id, ct).ConfigureAwait(false);
                if ((record?.TenantId) == tenantId) break;
                await Task.Delay(100, ct).ConfigureAwait(false);
            }

            Check.Equal(tenantId, record?.TenantId, kind + " " + id + " owner");
        }

        private static async Task ExpectAuditAsync(WardenHarness h, string tenantId, AuditEventTypeEnum type, CancellationToken ct)
        {
            int found = 0;
            for (int i = 0; i < 50 && found == 0; i++)
            {
                EnumerationResult<AuditRecord> page = await h.Server.Database!.AuditRecords.EnumerateAsync(null, new EnumerationQuery { MaxResults = 1000 }, ct).ConfigureAwait(false);
                foreach (AuditRecord record in page.Objects)
                {
                    if (record.EventType == type && record.TenantId == tenantId) found++;
                }

                if (found == 0) await Task.Delay(100, ct).ConfigureAwait(false);
            }

            Check.True(found > 0, type + " audited for the tenant");
        }

        private static async Task WriteAsync(WardenHarness h, Dictionary<string, string> headers, string container, string key, string text, CancellationToken ct)
        {
            WardenRestReply reply = await h.HttpAsync(HttpMethod.Put, h.RestUrl + "/v1.0/containers/" + container + "/object?key=" + key, headers, new StringContent(text, Encoding.UTF8, "text/plain"), ct).ConfigureAwait(false);
            Check.True(reply.Status == 200 || reply.Status == 201, "write " + container + "/" + key + ": " + reply);
        }

        private static async Task<string> ReadAsync(WardenHarness h, Dictionary<string, string> headers, string path, CancellationToken ct)
        {
            WardenRestReply reply = await RawAsync(h, HttpMethod.Get, path, headers, null, ct).ConfigureAwait(false);
            Check.Equal(200, reply.Status, "GET " + path + ": " + reply);
            return reply.Body;
        }

        private static async Task<WardenRestReply> RawAsync(WardenHarness h, HttpMethod method, string path, Dictionary<string, string> headers, string? json, CancellationToken ct)
        {
            HttpContent? content = json == null ? null : new StringContent(json, Encoding.UTF8, "application/json");
            return await h.HttpAsync(method, h.RestUrl + path, headers, content, ct).ConfigureAwait(false);
        }

        private static async Task<JsonElement> CallAsync(WardenHarness h, HttpMethod method, string path, Dictionary<string, string> headers, string? json, int status, CancellationToken ct)
        {
            WardenRestReply reply = await RawAsync(h, method, path, headers, json, ct).ConfigureAwait(false);
            Check.Equal(status, reply.Status, method + " " + path + ": " + reply);
            using (JsonDocument document = JsonDocument.Parse(String.IsNullOrEmpty(reply.Body) ? "{}" : reply.Body)) return document.RootElement.Clone();
        }

        private static string Text(JsonElement element, string name)
        {
            if (element.ValueKind != JsonValueKind.Object) return String.Empty;
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (String.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) return property.Value.ToString();
            }

            return String.Empty;
        }
    }
}
