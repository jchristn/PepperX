namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Net.Http;
    using System.Security.Cryptography.X509Certificates;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Protocol;
    using OpenNFS.Client;
    using PepperX.Warden.Core.Backend;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Core.Telemetry;
    using PepperX.Warden.Server.DataPlane;
    using PepperX.Warden.Server.DataPlane.Nfs;
    using Test.Shared.FileProtocols;
    using Touchstone.Core;

    /// <summary>
    /// What Warden records for NFS and SMB (archive/FILE_PROTOCOLS_PLAN.md FP14): requests, stages, operation durations, spans, connections,
    /// and request history, with bounded labels.
    /// </summary>
    public static class WardenFileTelemetrySuite
    {
        private const string _SuiteId = "WardenFileTelemetry";
        private const string _Requests = WardenTelemetry.RequestsTotal;
        private const string _Operations = WardenTelemetry.FileOperationDurationSeconds;
        private const string _Stages = WardenTelemetry.RequestDurationSeconds;

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>The suite.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden NFS and SMB telemetry (FP14)",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "Outcomes", "A failure is a denial, a client error, a backend error when the node failed or did not answer, or Warden's own error", _ => OutcomesAsync()),
                    new TestCaseDescriptor(_SuiteId, "Smb", "SMB operations count as requests by outcome, time their stages and operations, and make spans that name no file and hold the node call", SmbAsync),
                    new TestCaseDescriptor(_SuiteId, "NfsRefused", "An NFS caller without an identity counts as unauthenticated, and its connection leaves one history entry", NfsRefusedAsync),
                    new TestCaseDescriptor(_SuiteId, "Nfs", "NFS operations count as requests by outcome and time their stages and operations; the connection leaves one history entry with who called, its calls, and its refusals", NfsAsync, null, WardenNfsFixture.TlsSkip)
                });
        }

        private static async Task OutcomesAsync()
        {
            Check.Equal(RequestOutcomeEnum.Denied, WardenFileCall.OutcomeOf(new UnauthorizedAccessException()), "no permission");
            Check.Equal(RequestOutcomeEnum.ClientError, WardenFileCall.OutcomeOf(new System.IO.FileNotFoundException()), "a missing file");
            Check.Equal(RequestOutcomeEnum.ClientError, WardenFileCall.OutcomeOf(new NodeRefusedException(409, "exists")), "a conflict at the node");
            Check.Equal(RequestOutcomeEnum.BackendError, WardenFileCall.OutcomeOf(new NodeRefusedException(500, "failed")), "a node that failed");
            Check.Equal(RequestOutcomeEnum.ServerError, WardenFileCall.OutcomeOf(new InvalidOperationException()), "Warden's own error");
            using (NfsNodeClient node = new NfsNodeClient(NodeEndpointList.Single("127.0.0.1", WardenTestPorts.Free()), 1, TimeSpan.FromSeconds(5)))
            {
                try
                {
                    await node.ReadObjectAsync("nothing", 1, CancellationToken.None).ConfigureAwait(false);
                    Check.True(false, "a node that is not there answered");
                }
                catch (System.IO.IOException ex)
                {
                    Check.Equal(RequestOutcomeEnum.BackendError, WardenFileCall.OutcomeOf(ex), "no node answered");
                }
            }
        }

        private static async Task SmbAsync(CancellationToken ct)
        {
            await using (WardenSmbFixture f = await WardenSmbFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                WardenHarness h = f.Harness;
                Tenant a = await h.TenantAsync("smb-t", ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(a.Id, "admin@smb-t.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                CredentialSecret viewer = await h.CredentialAsync(a.Id, "viewer@smb-t.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false);
                await f.ContainerAsync(admin, "measured", ct).ConfigureAwait(false);
                await f.SmbAsync(a.Id, true, true, false, SmbEncryptionEnum.Required, ct).ConfigureAwait(false);
                List<Activity> spans = new List<Activity>();
                using (WardenMetricCapture metrics = new WardenMetricCapture())
                using (ActivityListener listener = Listen(spans))
                {
                    await using (SmbTestClient c = await f.ConnectAsync(admin, "measured", ct).ConfigureAwait(false))
                    {
                        await c.Share.Files.WriteAllBytesAsync("secret-name.txt", Encoding.UTF8.GetBytes("hello"), ct).ConfigureAwait(false);
                        Check.Equal("hello", Encoding.UTF8.GetString(await c.Share.Files.ReadAllBytesAsync("secret-name.txt", ct).ConfigureAwait(false)), "content");
                    }

                    await using (SmbTestClient c = await f.ConnectAsync(viewer, "measured", ct).ConfigureAwait(false))
                    {
                        await WardenSmbFixture.RefusedAsync(() => c.Share.Directories.CreateAsync("dir", ct), NtStatus.AccessDenied, "a viewer makes a folder").ConfigureAwait(false);
                    }

                    Check.True(metrics.Sum(_Requests, "protocol=smb", "outcome=success") >= 4, "SMB requests that worked are counted");
                    Check.True(metrics.Sum(_Requests, "protocol=smb", "outcome=denied") >= 1, "and one that was refused");
                    foreach (string operation in new[] { "TREE_CONNECT", "READ", "WRITE" }) Check.True(metrics.Sum(_Operations, "protocol=smb", "operation=" + operation, "outcome=success") >= 1, operation + " is timed");
                    Check.Equal(metrics.Sum(_Requests, "protocol=smb"), metrics.Sum(_Operations, "protocol=smb"), "each request has one duration");
                    Check.True(metrics.Sum(_Stages, "protocol=smb", "stage=authorize") >= 1, "authorization is timed");
                    Check.True(metrics.Sum(_Stages, "protocol=smb", "stage=backend") >= 1, "node calls are timed");
                    Check.Equal(0L, metrics.Sum(WardenTelemetry.BackendCallsTotal, "surface=smb_frontend"), "an operation is not a node call");
                }

                CheckSpans(spans, "smb WRITE", "smb.");
            }
        }

        private static async Task NfsRefusedAsync(CancellationToken ct)
        {
            await using (WardenNfsFixture f = await WardenNfsFixture.StartAsync(null, ct).ConfigureAwait(false))
            using (WardenMetricCapture metrics = new WardenMetricCapture())
            {
                WardenHarness h = f.Harness;
                WardenNfsConnections connections = h.Server.Nfs!.FileSystem.Connections!;
                OpenNfsMountV3Status status = await NfsTestMount.TryMountAsync(WardenNfsFixture.Host, f.Port, f.MountPort, "/nothing", null, ct).ConfigureAwait(false);
                Check.True(status != OpenNfsMountV3Status.Ok, "AUTH_SYS mounts nothing");
                OpenNFS.Server.NfsCallerContext caller = new OpenNFS.Server.NfsCallerContext(OpenNFS.Server.NfsTransportKind.Tcp, new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 1000), null, OpenNFS.Server.NfsAuthFlavor.Sys, 3, 0);
                for (int i = 0; i < 3; i++)
                {
                    try
                    {
                        await h.Server.Nfs!.FileSystem.GetPathInfoAsync(new OpenNFS.Server.Requests.NfsGetPathInfoRequest(WardenNfsSourceId.ForObject("ctr_none", 1), ct, caller)).ConfigureAwait(false);
                        Check.True(false, "a caller without an identity read attributes");
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }
                }

                Check.Equal(3L, metrics.Sum(_Requests, "protocol=nfs", "outcome=unauthenticated"), "refusals count as unauthenticated");
                Check.Equal(3L, metrics.Sum(_Operations, "protocol=nfs", "operation=GETATTR", "outcome=unauthenticated"), "with their operation");
                Check.Equal(1L, metrics.Sum(WardenTelemetry.Connections, "protocol=nfs"), "one connection");
                connections.End(WardenNfsConnections.IdleAfter);
                Check.Equal(1, connections.Count, "a connection that just called is kept");
                connections.End(TimeSpan.Zero);
                Check.Equal(0L, metrics.Sum(WardenTelemetry.Connections, "protocol=nfs"), "none is left");
                RequestHistoryEntry entry = await EntryAsync(h, null, ct).ConfigureAwait(false);
                Check.Equal(401, entry.StatusCode, "of a connection that never had an identity");
                Check.Equal(3L, entry.SessionDenials, "with its refusals");
            }
        }

        private static async Task NfsAsync(CancellationToken ct)
        {
            await using (WardenNfsFixture f = await WardenNfsFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                WardenHarness h = f.Harness;
                Tenant a = await h.TenantAsync("nfs-t", ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(a.Id, "admin@nfs-t.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                CredentialSecret viewer = await h.CredentialAsync(a.Id, "viewer@nfs-t.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false);
                WardenRestReply created = await h.RestAsync(HttpMethod.Put, "/v1.0/containers", WardenHarness.Headers(admin), "{\"Name\":\"measured\"}", ct).ConfigureAwait(false);
                Check.Equal(201, created.Status, "create: " + created);
                await f.NfsAsync(a.Id, true, FileAuthModeEnum.Allowed, FileAuthModeEnum.Off, ct).ConfigureAwait(false);
                X509Certificate2 adminCert = (await f.RegisterAsync(admin.Credential, "admin", ct).ConfigureAwait(false)).Key;
                X509Certificate2 viewerCert = (await f.RegisterAsync(viewer.Credential, "viewer", ct).ConfigureAwait(false)).Key;
                List<Activity> spans = new List<Activity>();
                using (WardenMetricCapture metrics = new WardenMetricCapture())
                using (ActivityListener listener = Listen(spans))
                {
                    await using (NfsTestMount m = await f.MountAsync("/measured", adminCert, ct).ConfigureAwait(false))
                    {
                        Check.Equal(OpenNfsV3Status.Ok, (await m.CreateFileAsync("secret-name.txt", ct).ConfigureAwait(false)).Status, "create");
                        Check.Equal(OpenNfsV3Status.Ok, (await m.WriteAsync("secret-name.txt", 0, Encoding.UTF8.GetBytes("hello"), OpenNfsWriteStability.FileSync, ct).ConfigureAwait(false)).Status, "write");
                        Check.Equal(OpenNfsV3Status.Ok, (await m.ReadAllAsync("secret-name.txt", ct).ConfigureAwait(false)).Status, "read");
                    }

                    await using (NfsTestMount m = await f.MountAsync("/measured", viewerCert, ct).ConfigureAwait(false))
                    {
                        Check.Equal(OpenNfsV3Status.AccessDenied, (await m.CreateFileAsync("planted.txt", ct).ConfigureAwait(false)).Status, "a viewer cannot create");
                    }

                    foreach (string operation in new[] { "MOUNT", "CREATE", "WRITE", "READ" }) Check.True(metrics.Sum(_Operations, "protocol=nfs", "operation=" + operation, "outcome=success") >= 1, operation + " is timed");
                    Check.True(metrics.Sum(_Requests, "protocol=nfs", "outcome=denied") >= 1, "a refusal is counted");
                    Check.Equal(metrics.Sum(_Requests, "protocol=nfs"), metrics.Sum(_Operations, "protocol=nfs"), "each request has one duration");
                    foreach (string stage in new[] { "authenticate", "authorize", "backend" }) Check.True(metrics.Sum(_Stages, "protocol=nfs", "stage=" + stage) >= 1, stage + " is timed");
                }

                CheckSpans(spans, "nfs WRITE", "nfs.");
                h.Server.Nfs!.FileSystem.Connections!.End(TimeSpan.Zero);
                RequestHistoryEntry entry = await EntryAsync(h, viewer.Credential.AccessKey, ct).ConfigureAwait(false);
                Check.Equal(200, entry.StatusCode, "of a connection with an identity");
                Check.Equal(a.Id, entry.TenantId, "in its tenant");
                Check.True(entry.SessionCommands > 0 && entry.SessionDenials > 0, "with its calls and refusals");
            }
        }

        // The operation's span holds the node call, and no span names the file, its container, or who asked.
        private static void CheckSpans(List<Activity> spans, string name, string node)
        {
            lock (spans)
            {
                Activity? operation = spans.Find(s => s.OperationName == name);
                Check.NotNull(operation, "a span " + name);
                Check.True(spans.Exists(s => s.OperationName.StartsWith("pepperx " + node, StringComparison.Ordinal) && spans.Exists(p => p.SpanId == s.ParentSpanId && p.OperationName.StartsWith(name.Substring(0, 4), StringComparison.Ordinal))), "node calls are inside operations");
                foreach (Activity span in spans)
                {
                    foreach (KeyValuePair<string, object?> tag in span.TagObjects)
                    {
                        string value = tag.Value?.ToString() ?? String.Empty;
                        Check.False(value.Contains("secret-name", StringComparison.Ordinal) || value.Contains("measured", StringComparison.Ordinal) || value.Contains("example", StringComparison.Ordinal), span.OperationName + " says " + tag.Key + "=" + value);
                    }
                }
            }
        }

        private static ActivityListener Listen(List<Activity> into)
        {
            ActivityListener listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == WardenTelemetry.SourceName,
                Sample = (ref ActivityCreationOptions<ActivityContext> options) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = activity =>
                {
                    lock (into)
                    {
                        if (activity.OperationName.StartsWith("nfs ", StringComparison.Ordinal) || activity.OperationName.StartsWith("smb ", StringComparison.Ordinal) || activity.OperationName.StartsWith("pepperx ", StringComparison.Ordinal)) into.Add(activity);
                    }
                }
            };
            ActivitySource.AddActivityListener(listener);
            return listener;
        }

        private static async Task<RequestHistoryEntry> EntryAsync(WardenHarness h, string? principal, CancellationToken ct)
        {
            RequestHistoryEntry? found = null;
            await TestWait.UntilAsync(async () =>
            {
                EnumerationResult<RequestHistoryEntry> page = await h.Server.Database!.RequestHistory.EnumerateAsync(new RequestHistoryFilter(), new EnumerationQuery { MaxResults = 1000 }, ct).ConfigureAwait(false);
                found = page.Objects.Find(e => e.Protocol == ProtocolEnum.Nfs && (principal == null || String.Equals(e.PrincipalName, principal, StringComparison.Ordinal)));
                return found != null;
            }, ct, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
            Check.NotNull(found, "the connection has a history entry");
            Check.Equal(RequestHistoryEntry.SessionMethod, found!.Method, "of a session");
            return (await h.Server.Database!.RequestHistory.ReadAsync(found.Id, ct).ConfigureAwait(false))!;
        }
    }
}
