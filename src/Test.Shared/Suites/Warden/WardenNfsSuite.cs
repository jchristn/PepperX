namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Security.Cryptography;
    using System.Security.Cryptography.X509Certificates;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Client;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Models;
    using PepperX.Warden.Core.Backend;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server.DataPlane;
    using PepperX.Warden.Server.DataPlane.Nfs;
    using Test.Shared.FileProtocols;
    using Touchstone.Core;

    /// <summary>
    /// FP9.6: NFS through Warden. Handles, the NFS rows of the scope map, refusal of callers without an identity (AUTH_SYS is
    /// never authentication), and, over RPC-with-TLS with client certificates, a tenant's view of its own containers, file
    /// operations through to the node, role-based refusals with their audit records, and each tenant policy. The TLS cases
    /// skip on macOS (no TLS 1.3 in SslStream); tests/files/warden-nfs/run-suite-in-linux.sh runs them in a Linux container.
    /// </summary>
    public static class WardenNfsSuite
    {
        #region Private-Members

        private const string _SuiteId = "WardenNfs";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>The suite.</returns>
        public static TestSuiteDescriptor Build()
        {
            string? tls = WardenNfsFixture.TlsSkip;
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden NFS data plane (FP9)",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "Handles", "File handles are sealed with a key only Warden holds: they round-trip, and a changed byte, another key, a truncated handle, or an oversized container ID is refused", _ => HandlesAsync()),
                    new TestCaseDescriptor(_SuiteId, "ScopeMap", "Every NFS operation classifies to its RBAC row (MOUNT Container:Read; reads Object:Read; creates Object:Create; writes Object:Update; removes Object:Delete); unknown operations are unmapped", _ => ScopeMapAsync()),
                    new TestCaseDescriptor(_SuiteId, "NoIdentity", "AUTH_SYS alone is not authentication: a cleartext caller sees no exports, cannot mount a container, and each refusal is audited", NoIdentityAsync),
                    new TestCaseDescriptor(_SuiteId, "RequireTls", "With DataPlane.Nfs.RequireTls every cleartext call is refused before it reaches a file system", RequireTlsAsync),
                    new TestCaseDescriptor(_SuiteId, "MutualTls", "A registered client certificate mounts its tenant's containers over RPC-with-TLS, lists only those, and creates, writes, commits, reads, renames, links, lists, and removes through to the node", MutualTlsAsync, null, tls),
                    new TestCaseDescriptor(_SuiteId, "Roles", "Roles decide: a viewer mounts and reads but its writes are refused and audited; a credential scoped to one container lists and mounts only that one", RolesAsync, null, tls),
                    new TestCaseDescriptor(_SuiteId, "TenantPolicy", "A tenant without NFS, with certificates off, or requiring Kerberos refuses a certificate caller; an unregistered or disabled certificate is refused; each refusal is audited", TenantPolicyAsync, null, tls),
                    new TestCaseDescriptor(_SuiteId, "CrossTenant", "Another tenant's export is not listed and cannot be mounted by name, backend name, or ID, and its file handles answer STALE", CrossTenantAsync, null, tls),
                    new TestCaseDescriptor(_SuiteId, "Locks", "NLM locks need an identity and Object:Update: two editors conflict and release; a viewer, another tenant, and a caller without a certificate are refused and leave no lock behind", LocksAsync, null, tls),
                    new TestCaseDescriptor(_SuiteId, "ObjectCache", "The attribute cache drops an object by ID and by path when an event names it, its folders once their times have moved, everything after a folder rename, and does not keep a read that began before the event", ObjectCacheAsync),
                    new TestCaseDescriptor(_SuiteId, "EventFeed", "The node event feed reports changes, says when some may have been missed, and connects again after the node restarts its listener", EventFeedAsync),
                    new TestCaseDescriptor(_SuiteId, "EventFeedAcrossNodes", "The feed of one node reports changes made on another", EventFeedAcrossNodesAsync, null, PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable"),
                    new TestCaseDescriptor(_SuiteId, "SizesDuringCommit", "A client sees the size its unstable writes gave the file before, during, and after the commit, by handle, by name, and in listings, with and without the attribute cache", SizesDuringCommitAsync, null, tls),
                    new TestCaseDescriptor(_SuiteId, "CacheEvents", "With the longest attribute cache, a change made at the node reaches an NFS client of Warden through the node's events: a file's size and a folder's change time", CacheEventsAsync, null, tls)
                });
        }

        #endregion

        #region Private-Methods

        private static Task HandlesAsync()
        {
            byte[] key = RandomNumberGenerator.GetBytes(32);
            WardenNfsHandleCodec codec = new WardenNfsHandleCodec(key);
            byte[] handle = codec.EncodeObject("ctr_0123456789abcdef", 42);
            Check.True(codec.TryDecode(handle, out byte kind, out string containerId, out long objectId), "a handle decodes");
            Check.Equal(WardenNfsHandleCodec.ObjectKind, kind, "kind");
            Check.Equal("ctr_0123456789abcdef", containerId, "container");
            Check.Equal(42L, objectId, "object");
            Check.True(codec.TryDecode(codec.EncodePseudo(), out byte rootKind, out _, out _) && rootKind == WardenNfsHandleCodec.PseudoKind, "the pseudo root decodes");

            for (int i = 0; i < handle.Length; i++)
            {
                byte[] changed = (byte[])handle.Clone();
                changed[i] ^= 0x01;
                Check.False(codec.TryDecode(changed, out _, out _, out _), "a handle with byte " + i + " changed is refused");
            }

            Check.False(new WardenNfsHandleCodec(RandomNumberGenerator.GetBytes(32)).TryDecode(handle, out _, out _, out _), "another Warden key refuses the handle");
            Check.False(codec.TryDecode(handle.AsSpan(0, handle.Length - 1).ToArray(), out _, out _, out _), "a truncated handle is refused");
            Check.False(codec.TryDecode(Array.Empty<byte>(), out _, out _, out _), "an empty handle is refused");
            Check.Throws<ArgumentException>(() => codec.EncodeObject(new string('c', WardenNfsHandleCodec.MaxContainerIdBytes + 1), 1), "a container ID longer than a handle can carry");
            Check.True(handle.Length <= 64, "handles fit NFSv3's 64 bytes (" + handle.Length + ")");
            return Task.CompletedTask;
        }

        private static Task ScopeMapAsync()
        {
            Expect("MOUNT", ResourceTypeEnum.Container, OperationTypeEnum.Read);
            Expect("SNAPSHOT", ResourceTypeEnum.SnapshotContent, OperationTypeEnum.Read);
            foreach (string op in new[] { "GETATTR", "LOOKUP", "LOOKUPP", "READDIR", "READ", "READLINK", "GETOWNER", "LOCKT", "LOCKU" }) Expect(op, ResourceTypeEnum.Object, OperationTypeEnum.Read);
            foreach (string op in new[] { "CREATE", "MKDIR", "SYMLINK", "LINK" }) Expect(op, ResourceTypeEnum.Object, OperationTypeEnum.Create);
            foreach (string op in new[] { "WRITE", "COMMIT", "SETATTR", "SETOWNER", "RENAME", "LOCK" }) Expect(op, ResourceTypeEnum.Object, OperationTypeEnum.Update);
            foreach (string op in new[] { "REMOVE", "RMDIR" }) Expect(op, ResourceTypeEnum.Object, OperationTypeEnum.Delete);
            Check.False(OperationScopeMap.ClassifyNfs("CHMOD").IsMapped, "an unknown operation is unmapped (denied)");
            Check.False(OperationScopeMap.ClassifyNfs(null).IsMapped, "no operation is unmapped");
            Check.Equal(OperationTypeEnum.Delete, OperationScopeMap.NfsRenameReplace.OperationType, "a rename onto an existing name also needs Object:Delete");
            return Task.CompletedTask;
        }

        private static void Expect(string op, ResourceTypeEnum resource, OperationTypeEnum operation)
        {
            OperationScope scope = OperationScopeMap.ClassifyNfs(op);
            Check.True(scope.IsMapped, op + " is mapped");
            Check.Equal(resource, scope.ResourceType, op + " resource");
            Check.Equal(operation, scope.OperationType, op + " operation");
            Check.Equal("Nfs:" + op, scope.RequestType, op + " request type");
        }

        private static async Task NoIdentityAsync(CancellationToken ct)
        {
            await using (WardenNfsFixture f = await WardenNfsFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                WardenHarness h = f.Harness;
                Tenant a = await h.TenantAsync("nfs-a", ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(a.Id, "admin@nfs-a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                await CreateContainerAsync(h, admin, "open", ct).ConfigureAwait(false);
                await f.NfsAsync(a.Id, true, FileAuthModeEnum.Allowed, FileAuthModeEnum.Off, ct).ConfigureAwait(false);

                long before = await h.FailuresAsync(null, ct).ConfigureAwait(false);
                OpenNFS.Server.NfsCallerContext authSys = new OpenNFS.Server.NfsCallerContext(OpenNFS.Server.NfsTransportKind.Tcp, new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 1000), null, OpenNFS.Server.NfsAuthFlavor.Sys, 3, 0);
                OpenNFS.Server.Responses.NfsGetExportsResponse direct = await h.Server.Nfs!.FileSystem.GetExportsAsync(new OpenNFS.Server.Requests.NfsGetExportsRequest(ct, authSys)).ConfigureAwait(false);
                Check.Equal(1, direct.Exports.Count, "the file system offers an AUTH_SYS caller only the root that joins containers");
                List<string> exports = await NfsTestMount.ListExportsAsync(WardenNfsFixture.Host, f.Port, f.MountPort, null, ct).ConfigureAwait(false);
                Check.Equal(0, exports.Count, "a cleartext AUTH_SYS caller is shown no exports: " + String.Join(",", exports));
                OpenNfsMountV3Status status = await NfsTestMount.TryMountAsync(WardenNfsFixture.Host, f.Port, f.MountPort, "/open", null, ct).ConfigureAwait(false);
                Check.True(status != OpenNfsMountV3Status.Ok, "AUTH_SYS cannot mount a container (" + status + ")");
                status = await NfsTestMount.TryMountAsync(WardenNfsFixture.Host, f.Port, f.MountPort, "/", null, ct).ConfigureAwait(false);
                Check.True(status != OpenNfsMountV3Status.Ok, "nor the root that joins containers (" + status + ")");
                await h.ExpectAuditedAsync(null, before, "a caller with no identity", ct).ConfigureAwait(false);
            }
        }

        private static async Task RequireTlsAsync(CancellationToken ct)
        {
            await using (WardenNfsFixture f = await WardenNfsFixture.StartAsync(n => n.RequireTls = true, ct).ConfigureAwait(false))
            {
                bool refused;
                try
                {
                    OpenNfsMountV3Status status = await NfsTestMount.TryMountAsync(WardenNfsFixture.Host, f.Port, f.MountPort, "/open", null, ct).ConfigureAwait(false);
                    refused = status != OpenNfsMountV3Status.Ok;
                }
                catch (Exception ex) when (ex is OpenNfsClientException || ex is System.IO.IOException || ex is InvalidOperationException)
                {
                    refused = true;
                }

                Check.True(refused, "a cleartext MOUNT is refused when TLS is required");
            }
        }

        private static async Task MutualTlsAsync(CancellationToken ct)
        {
            await using (WardenNfsFixture f = await WardenNfsFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                WardenHarness h = f.Harness;
                Tenant a = await h.TenantAsync("nfs-a", ct).ConfigureAwait(false);
                Tenant b = await h.TenantAsync("nfs-b", ct).ConfigureAwait(false);
                CredentialSecret adminA = await h.CredentialAsync(a.Id, "admin@nfs-a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                CredentialSecret adminB = await h.CredentialAsync(b.Id, "admin@nfs-b.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                CredentialSecret editor = await h.CredentialAsync(a.Id, "editor@nfs-a.example", BuiltInRoles.Editor, null, ct).ConfigureAwait(false);
                await CreateContainerAsync(h, adminA, "shop", ct).ConfigureAwait(false);
                await CreateContainerAsync(h, adminA, "plans", ct).ConfigureAwait(false);
                await CreateContainerAsync(h, adminB, "vault", ct).ConfigureAwait(false);
                await f.NfsAsync(a.Id, true, FileAuthModeEnum.Allowed, FileAuthModeEnum.Off, ct).ConfigureAwait(false);
                X509Certificate2 cert = (await f.RegisterAsync(editor.Credential, "editor-laptop", ct).ConfigureAwait(false)).Key;

                List<string> exports = await f.ExportsAsync(cert, ct).ConfigureAwait(false);
                exports.Sort(StringComparer.Ordinal);
                Check.Equal("/plans,/shop", String.Join(",", exports), "the editor is shown its tenant's containers and nothing else");

                await using (NfsTestMount m = await f.MountAsync("/shop", cert, ct).ConfigureAwait(false))
                {
                    Ok(await m.MakeDirectoryAsync("work", ct).ConfigureAwait(false), "mkdir");
                    Ok(await m.CreateFileAsync("work/a.txt", ct).ConfigureAwait(false), "create");
                    Ok(await m.WriteAsync("work/a.txt", 0, Encoding.UTF8.GetBytes("through warden"), OpenNfsWriteStability.Unstable, ct).ConfigureAwait(false), "unstable write");
                    Ok(await m.CommitAsync("work/a.txt", ct).ConfigureAwait(false), "commit");
                    NfsTestResult read = await m.ReadAllAsync("work/a.txt", ct).ConfigureAwait(false);
                    Ok(read, "read");
                    Check.Equal("through warden", Encoding.UTF8.GetString(read.Data!), "NFS reads its write back");

                    WardenRestReply viaRest = await h.RestAsync(HttpMethod.Get, "/v1.0/containers/shop/object?key=work/a.txt", WardenHarness.Headers(adminA), null, ct).ConfigureAwait(false);
                    Check.Equal(200, viaRest.Status, "REST through Warden reads the NFS write: " + viaRest);
                    Check.Equal("through warden", viaRest.Body, "the same bytes");

                    NfsTestResult attributes = await m.GetAttributesAsync("work/a.txt", ct).ConfigureAwait(false);
                    Ok(attributes, "getattr");
                    Check.Equal((ulong)"through warden".Length, attributes.Attributes!.SizeBytes, "size");
                    Ok(await m.RenameAsync("work/a.txt", "work/b.txt", ct).ConfigureAwait(false), "rename");
                    Ok(await m.SymlinkAsync("work/link", "b.txt", ct).ConfigureAwait(false), "symlink");
                    Check.Equal("b.txt,link", String.Join(",", Sorted((await m.ListAsync("work", ct).ConfigureAwait(false)).Names!)), "listing");
                    Ok(await m.RemoveAsync("work/link", ct).ConfigureAwait(false), "remove link");
                    Ok(await m.RemoveAsync("work/b.txt", ct).ConfigureAwait(false), "remove");
                    Ok(await m.RemoveDirectoryAsync("work", ct).ConfigureAwait(false), "rmdir");
                    Check.Equal(OpenNfsV3Status.NoEntry, (await m.HandleAsync("work", ct).ConfigureAwait(false)).Status, "gone");
                }

                // Over TLS without a certificate there is still no identity.
                Check.Equal(0, (await f.ExportsAsync(null, ct).ConfigureAwait(false)).Count, "TLS without a client certificate shows nothing");
            }
        }

        private static async Task ObjectCacheAsync(CancellationToken ct)
        {
            const int age = 600000;
            using (WardenNfsObjectCache cache = new WardenNfsObjectCache())
            {
                Put(cache, 0, String.Empty);
                Put(cache, 5, "docs");
                Put(cache, 6, "docs/a.txt");
                Put(cache, 7, "docs/b.txt");
                await Task.Delay(30, ct).ConfigureAwait(false);

                cache.Apply(Event(ObjectEventTypeEnum.Written, "other", "docs/a.txt", 6));
                Check.True(cache.Get("ctr_1", 6, age) != null, "another container's event drops nothing");
                cache.Apply(Event(ObjectEventTypeEnum.Written, "backend-1", "docs/a.txt", 6));
                Check.True(cache.Get("ctr_1", 6, age) == null, "a write drops the object by its ID");
                Check.True(cache.Get("ctr_1", 7, age) != null, "and only that object");
                cache.Apply(Event(ObjectEventTypeEnum.MetadataUpdated, "backend-1", "docs/b.txt", null));
                Check.True(cache.Get("ctr_1", 7, age) == null, "an event without an ID drops the object by its path");
                await Task.Delay(WardenNfsObjectCache.FolderDelayMs * 2, ct).ConfigureAwait(false);
                Check.True(cache.Get("ctr_1", 5, age) != null, "a replaced object leaves its folder cached");

                // A read that began before the event is not kept; one that began after it is.
                long before = cache.Begin("ctr_1", "backend-1");
                cache.Apply(Event(ObjectEventTypeEnum.Written, "backend-1", "docs/a.txt", 6));
                cache.Put("ctr_1", 6, new FileObject { ObjectId = 6, Path = "docs/a.txt" }, before);
                Check.True(cache.Get("ctr_1", 6, age) == null, "a read on its way at the event is not kept");
                await Task.Delay(30, ct).ConfigureAwait(false);
                Put(cache, 6, "docs/a.txt");
                Check.True(cache.Get("ctr_1", 6, age) != null, "a later read is kept");

                // Writes through this Warden: the node sends no event for one it only buffers.
                long read = cache.Begin("ctr_1", "backend-1");
                cache.PutWritten("ctr_1", 7, new FileObject { ObjectId = 7, Path = "docs/b.txt", SizeBytes = 100 }, cache.Begin("ctr_1", "backend-1"));
                cache.Put("ctr_1", 7, new FileObject { ObjectId = 7, Path = "docs/b.txt", SizeBytes = 0 }, read);
                Check.Equal(100L, cache.Get("ctr_1", 7, age)!.SizeBytes, "a read that began before a write ended does not bring the old size back");
                long first = cache.Begin("ctr_1", "backend-1");
                long second = cache.Begin("ctr_1", "backend-1");
                cache.PutWritten("ctr_1", 7, new FileObject { ObjectId = 7, Path = "docs/b.txt", SizeBytes = 300 }, second);
                cache.PutWritten("ctr_1", 7, new FileObject { ObjectId = 7, Path = "docs/b.txt", SizeBytes = 200 }, first);
                Check.Equal(300L, cache.Get("ctr_1", 7, age)!.SizeBytes, "of two writes at once the larger size counts");
                long writing = cache.Begin("ctr_1", "backend-1");
                cache.Forget("ctr_1", 7);
                cache.PutWritten("ctr_1", 7, new FileObject { ObjectId = 7, Path = "docs/b.txt", SizeBytes = 300 }, writing);
                Check.True(cache.Get("ctr_1", 7, age) == null, "a write that was on its way at a truncation is not kept");

                ObjectEvent created = Event(ObjectEventTypeEnum.Written, "backend-1", "docs/new/c.txt", 8);
                created.Created = true;
                cache.Apply(created);
                bool dropped = await TestWait.UntilAsync(() => cache.Get("ctr_1", 5, age) == null && cache.Get("ctr_1", 0, age) == null, ct, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                Check.True(dropped, "a new name drops the folders above it");

                await Task.Delay(WardenNfsObjectCache.FolderDelayMs * 2, ct).ConfigureAwait(false);
                Put(cache, 5, "docs");
                Put(cache, 6, "docs/a.txt");
                ObjectEvent renamed = Event(ObjectEventTypeEnum.Renamed, "backend-1", "papers/", 5);
                renamed.PreviousKey = "docs/";
                cache.Apply(renamed);
                Check.True(cache.Get("ctr_1", 6, age) == null, "a folder rename drops what is under it");
            }
        }

        private static void Put(WardenNfsObjectCache cache, long id, string path)
        {
            cache.Put("ctr_1", id, new FileObject { ObjectId = id, Path = path }, cache.Begin("ctr_1", "backend-1"));
        }

        private static ObjectEvent Event(ObjectEventTypeEnum type, string container, string key, long? objectId)
        {
            return new ObjectEvent { EventType = type, ContainerName = container, Key = key, ObjectId = objectId };
        }

        private static async Task EventFeedAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Memory, false, false, true, false, null, ct).ConfigureAwait(false))
            using (CuttableRelay relay = new CuttableRelay(server.WsPort))
            await using (NodeEventFeed feed = new NodeEventFeed(NodeEndpointList.Single("127.0.0.1", relay.Port)))
            {
                List<ObjectEvent> seen = new List<ObjectEvent>();
                int interrupted = 0;
                feed.Changed += (sender, evt) => { lock (seen) seen.Add(evt); };
                feed.Interrupted += (sender, args) => Interlocked.Increment(ref interrupted);
                feed.Start();
                Check.True(await TestWait.UntilAsync(() => Volatile.Read(ref interrupted) == 1, ct).ConfigureAwait(false), "the first connection counts as an interruption");
                Check.True(feed.IsConnected, "connected");

                await NfsNode.CreateContainerAsync(server.Client, "feed", ct).ConfigureAwait(false);
                await PutAtNodeAsync(server.Client, "feed", "docs/a.txt", "1", ct).ConfigureAwait(false);
                await ExpectEventAsync(seen, evt => evt.Key == "docs/a.txt" && evt.Created && evt.ObjectId > 0, "a new object, with its ID", ct).ConfigureAwait(false);
                await PutAtNodeAsync(server.Client, "feed", "docs/a.txt", "2", ct).ConfigureAwait(false);
                await ExpectEventAsync(seen, evt => evt.Key == "docs/a.txt" && !evt.Created && evt.ObjectId > 0, "a replaced object, with its ID", ct).ConfigureAwait(false);

                relay.Cut();
                Check.True(await TestWait.UntilAsync(() => Volatile.Read(ref interrupted) == 2 && feed.IsConnected, ct, TimeSpan.FromSeconds(60)).ConfigureAwait(false), "the feed connects again and says that changes may be missing");
                await PutAtNodeAsync(server.Client, "feed", "docs/b.txt", "1", ct).ConfigureAwait(false);
                await ExpectEventAsync(seen, evt => evt.Key == "docs/b.txt", "changes after the new connection", ct).ConfigureAwait(false);
            }
        }

        private static async Task EventFeedAcrossNodesAsync(CancellationToken ct)
        {
            await using (TwoNodeCluster cluster = await TwoNodeCluster.StartAsync(settings =>
            {
                settings.Websocket.Enabled = true;
                settings.Websocket.Hostname = "127.0.0.1";
                settings.Websocket.Port = WardenTestPorts.Free();
            }, ct).ConfigureAwait(false))
            await using (NodeEventFeed feed = new NodeEventFeed(NodeEndpointList.Single("127.0.0.1", cluster.SettingsB.Websocket.Port)))
            using (HttpClient http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + cluster.SettingsA.Rest.Port) })
            {
                List<ObjectEvent> seen = new List<ObjectEvent>();
                feed.Changed += (sender, evt) => { lock (seen) seen.Add(evt); };
                feed.Start();
                Check.True(await TestWait.UntilAsync(() => feed.IsConnected, ct).ConfigureAwait(false), "connected to node B");
                await NfsNode.CreateContainerAsync(http, "feed", ct).ConfigureAwait(false);
                await PutAtNodeAsync(http, "feed", "docs/a.txt", "1", ct).ConfigureAwait(false);
                await ExpectEventAsync(seen, evt => evt.Key == "docs/a.txt" && evt.Created && evt.ObjectId > 0 && evt.NodeId == cluster.SettingsA.Cluster.NodeId, "node A's change through node B", ct).ConfigureAwait(false);
            }
        }

        private static async Task ExpectEventAsync(List<ObjectEvent> seen, Predicate<ObjectEvent> wanted, string what, CancellationToken ct)
        {
            bool found = await TestWait.UntilAsync(() =>
            {
                lock (seen) return seen.Exists(wanted);
            }, ct, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
            Check.True(found, what);
        }

        private static async Task PutAtNodeAsync(HttpClient http, string container, string key, string text, CancellationToken ct)
        {
            using (HttpContent content = new StringContent(text, Encoding.UTF8, "text/plain"))
            {
                HttpResponseMessage response = await http.PutAsync("/v1.0/containers/" + container + "/object?key=" + Uri.EscapeDataString(key), content, ct).ConfigureAwait(false);
                Check.True((int)response.StatusCode < 300, "PUT " + key + " at the node answered " + (int)response.StatusCode);
            }
        }

        private static async Task SizesDuringCommitAsync(CancellationToken ct)
        {
            foreach (int cacheMs in new[] { 0, 1000 })
            {
                await using (WardenNfsFixture f = await WardenNfsFixture.StartAsync(nfs => nfs.AttributeCacheMs = cacheMs, ct).ConfigureAwait(false))
                {
                    WardenHarness h = f.Harness;
                    Tenant tenant = await h.TenantAsync("nfs-a", ct).ConfigureAwait(false);
                    CredentialSecret admin = await h.CredentialAsync(tenant.Id, "admin@nfs-a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                    await CreateContainerAsync(h, admin, "shop", ct).ConfigureAwait(false);
                    await f.NfsAsync(tenant.Id, true, FileAuthModeEnum.Allowed, FileAuthModeEnum.Off, ct).ConfigureAwait(false);
                    X509Certificate2 cert = (await f.RegisterAsync(admin.Credential, "admin", ct).ConfigureAwait(false)).Key;
                    byte[] content = Encoding.ASCII.GetBytes("content");
                    const int files = 16;
                    List<NfsTestMount> readers = new List<NfsTestMount>();
                    await using (NfsTestMount writer = await f.MountAsync("/shop", cert, ct).ConfigureAwait(false))
                    {
                        try
                        {
                            for (int i = 0; i < 4; i++) readers.Add(await f.MountAsync("/shop", cert, ct).ConfigureAwait(false));
                            for (int round = 0; round < 6; round++)
                            {
                                string folder = "round" + round;
                                Ok(await writer.MakeDirectoryAsync(folder, ct).ConfigureAwait(false), "mkdir");
                                for (int i = 0; i < files; i++)
                                {
                                    Ok(await writer.CreateFileAsync(folder + "/f" + i, ct).ConfigureAwait(false), "create");
                                    Ok(await writer.WriteAsync(folder + "/f" + i, 0, content, OpenNfsWriteStability.Unstable, ct).ConfigureAwait(false), "write");
                                }

                                // Older than the cache: the node answers.
                                if (round == 0) await Task.Delay(cacheMs + 100, ct).ConfigureAwait(false);
                                int file = 0;
                                Task committing = Task.Run(async () =>
                                {
                                    for (int i = 0; i < files; i++)
                                    {
                                        Volatile.Write(ref file, i);
                                        Ok(await writer.CommitAsync(folder + "/f" + i, ct).ConfigureAwait(false), "commit");
                                    }
                                }, ct);
                                await Task.WhenAll(readers.Select(reader => Task.Run(async () =>
                                {
                                    do
                                    {
                                        string path = folder + "/f" + Volatile.Read(ref file);
                                        NfsTestResult asked = await reader.GetAttributesAsync(path, ct).ConfigureAwait(false);
                                        Ok(asked, "getattr");
                                        Check.Equal((ulong)content.Length, asked.Attributes!.SizeBytes, "the size of " + path + " with " + cacheMs + " ms of cache");
                                    }
                                    while (!committing.IsCompleted);
                                }, ct))).ConfigureAwait(false);
                                await committing.ConfigureAwait(false);
                            }
                        }
                        finally
                        {
                            foreach (NfsTestMount reader in readers) await reader.DisposeAsync().ConfigureAwait(false);
                        }
                    }
                }
            }
        }

        private static async Task CacheEventsAsync(CancellationToken ct)
        {
            await using (WardenNfsFixture f = await WardenNfsFixture.StartAsync(nfs => nfs.AttributeCacheMs = 10000, ct).ConfigureAwait(false))
            {
                WardenHarness h = f.Harness;
                Tenant tenant = await h.TenantAsync("nfs-a", ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(tenant.Id, "admin@nfs-a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                await CreateContainerAsync(h, admin, "shop", ct).ConfigureAwait(false);
                await WriteAsync(h, admin, "shop", "docs/ledger.txt", "ledger", ct).ConfigureAwait(false);
                await f.NfsAsync(tenant.Id, true, FileAuthModeEnum.Allowed, FileAuthModeEnum.Off, ct).ConfigureAwait(false);
                X509Certificate2 cert = (await f.RegisterAsync(admin.Credential, "admin", ct).ConfigureAwait(false)).Key;
                await using (NfsTestMount m = await f.MountAsync("/shop", cert, ct).ConfigureAwait(false))
                {
                    byte[] file = (await m.HandleAsync("docs/ledger.txt", ct).ConfigureAwait(false)).Handle!;
                    byte[] folder = (await m.HandleAsync("docs", ct).ConfigureAwait(false)).Handle!;
                    // By handle, so that no lookup reads the node: only the cache answers.
                    OpenNfsV3Attributes fileBefore = (await m.Client.Files.GetAttributesV3Async(file, ct).ConfigureAwait(false)).Attributes!;
                    OpenNfsV3Attributes folderBefore = (await m.Client.Files.GetAttributesV3Async(folder, ct).ConfigureAwait(false)).Attributes!;
                    Check.Equal(6UL, fileBefore.SizeBytes, "size before");

                    await WriteAsync(h, admin, "shop", "docs/ledger.txt", "a longer ledger", ct).ConfigureAwait(false);
                    await SoonAsync(async () => (await m.Client.Files.GetAttributesV3Async(file, ct).ConfigureAwait(false)).Attributes!.SizeBytes == 15UL, "the new size shows long before the cache is too old", ct).ConfigureAwait(false);

                    await WriteAsync(h, admin, "shop", "docs/second.txt", "2", ct).ConfigureAwait(false);
                    await SoonAsync(async () => ChangedAfter((await m.Client.Files.GetAttributesV3Async(folder, ct).ConfigureAwait(false)).Attributes!, folderBefore), "a new object moves its folder's change time", ct).ConfigureAwait(false);
                }
            }
        }

        // Well before the cached attributes are too old (10 seconds).
        private static async Task SoonAsync(Func<Task<bool>> condition, string what, CancellationToken ct)
        {
            Check.True(await TestWait.UntilAsync(condition, ct, TimeSpan.FromSeconds(5)).ConfigureAwait(false), what);
        }

        private static bool ChangedAfter(OpenNfsV3Attributes after, OpenNfsV3Attributes before)
        {
            return after.ChangeTime.Seconds > before.ChangeTime.Seconds
                || (after.ChangeTime.Seconds == before.ChangeTime.Seconds && after.ChangeTime.Nanoseconds > before.ChangeTime.Nanoseconds);
        }

        private static async Task LocksAsync(CancellationToken ct)
        {
            await using (WardenNfsFixture f = await WardenNfsFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                WardenHarness h = f.Harness;
                Tenant a = await h.TenantAsync("nfs-a", ct).ConfigureAwait(false);
                Tenant b = await h.TenantAsync("nfs-b", ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(a.Id, "admin@nfs-a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                CredentialSecret editor = await h.CredentialAsync(a.Id, "editor@nfs-a.example", BuiltInRoles.Editor, null, ct).ConfigureAwait(false);
                CredentialSecret viewer = await h.CredentialAsync(a.Id, "viewer@nfs-a.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false);
                CredentialSecret other = await h.CredentialAsync(b.Id, "admin@nfs-b.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                await CreateContainerAsync(h, admin, "shop", ct).ConfigureAwait(false);
                await WriteAsync(h, admin, "shop", "ledger.txt", "ledger", ct).ConfigureAwait(false);
                await f.NfsAsync(a.Id, true, FileAuthModeEnum.Allowed, FileAuthModeEnum.Off, ct).ConfigureAwait(false);
                await f.NfsAsync(b.Id, true, FileAuthModeEnum.Allowed, FileAuthModeEnum.Off, ct).ConfigureAwait(false);
                X509Certificate2 editorCert = (await f.RegisterAsync(editor.Credential, "editor", ct).ConfigureAwait(false)).Key;
                X509Certificate2 viewerCert = (await f.RegisterAsync(viewer.Credential, "viewer", ct).ConfigureAwait(false)).Key;
                X509Certificate2 otherCert = (await f.RegisterAsync(other.Credential, "other", ct).ConfigureAwait(false)).Key;
                byte[] handle;
                await using (NfsTestMount m = await f.MountAsync("/shop", editorCert, ct).ConfigureAwait(false))
                {
                    NfsTestResult file = await m.HandleAsync("ledger.txt", ct).ConfigureAwait(false);
                    Ok(file, "lookup");
                    handle = file.Handle!;
                }

                await using (NfsLockClient locks = await f.LockClientAsync(editorCert, ct).ConfigureAwait(false))
                await using (NfsLockClient viewing = await f.LockClientAsync(viewerCert, ct).ConfigureAwait(false))
                await using (NfsLockClient foreign = await f.LockClientAsync(otherCert, ct).ConfigureAwait(false))
                await using (NfsLockClient anonymous = await f.LockClientAsync(null, ct).ConfigureAwait(false))
                {
                    long before = await h.FailuresAsync(viewer.Credential.Id, ct).ConfigureAwait(false);
                    Check.Equal(OpenNfsNlmV4Status.Failed, await viewing.LockAsync(handle, "viewer", 1, 0, 100, true, false, ct).ConfigureAwait(false), "a viewer cannot lock");
                    await h.ExpectAuditedAsync(viewer.Credential.Id, before, "a viewer's lock", ct).ConfigureAwait(false);
                    Check.Equal(OpenNfsNlmV4Status.StaleFileHandle, await foreign.LockAsync(handle, "foreign", 1, 0, 100, true, false, ct).ConfigureAwait(false), "another tenant's handle is stale");
                    await RefusedAsync(() => anonymous.LockAsync(handle, "nobody", 1, 0, 100, true, false, ct), "a caller without a certificate cannot lock").ConfigureAwait(false);

                    Check.Equal(OpenNfsNlmV4Status.Granted, await locks.LockAsync(handle, "host-a", 1, 0, 100, true, false, ct).ConfigureAwait(false), "an editor locks; the refused callers left nothing");
                    Check.Equal(OpenNfsNlmV4Status.Denied, await locks.LockAsync(handle, "host-b", 2, 50, 100, true, false, ct).ConfigureAwait(false), "an overlapping lock of another owner is denied");
                    await RefusedAsync(() => anonymous.UnlockAsync(handle, "host-a", 1, 0, 100, ct), "a caller without a certificate cannot release it").ConfigureAwait(false);
                    Check.Equal(OpenNfsNlmV4Status.Denied, await locks.LockAsync(handle, "host-b", 2, 50, 100, true, false, ct).ConfigureAwait(false), "still held");
                    Check.Equal(OpenNfsNlmV4Status.Granted, await locks.UnlockAsync(handle, "host-a", 1, 0, 100, ct).ConfigureAwait(false), "unlock");
                    Check.Equal(OpenNfsNlmV4Status.Granted, await locks.LockAsync(handle, "host-b", 2, 50, 100, true, false, ct).ConfigureAwait(false), "granted once released");
                }
            }
        }

        // Refused by the lock host (NLM4_FAILED) or already where the library reads the file's attributes; never granted.
        private static async Task RefusedAsync(Func<Task<OpenNfsNlmV4Status>> call, string what)
        {
            Check.Equal(OpenNfsNlmV4Status.Failed, await call().ConfigureAwait(false), what);
        }

        private static async Task RolesAsync(CancellationToken ct)
        {
            await using (WardenNfsFixture f = await WardenNfsFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                WardenHarness h = f.Harness;
                Tenant a = await h.TenantAsync("nfs-a", ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(a.Id, "admin@nfs-a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                await CreateContainerAsync(h, admin, "open", ct).ConfigureAwait(false);
                await CreateContainerAsync(h, admin, "closed", ct).ConfigureAwait(false);
                await WriteAsync(h, admin, "open", "readme.txt", "read me", ct).ConfigureAwait(false);
                await f.NfsAsync(a.Id, true, FileAuthModeEnum.Allowed, FileAuthModeEnum.Off, ct).ConfigureAwait(false);
                string openId = (await h.Server.Namespace!.ResolveAsync(a.Id, "open", ct).ConfigureAwait(false))!.Id;

                CredentialSecret viewer = await h.CredentialAsync(a.Id, "viewer@nfs-a.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false);
                X509Certificate2 viewerCert = (await f.RegisterAsync(viewer.Credential, "viewer", ct).ConfigureAwait(false)).Key;
                await using (NfsTestMount m = await f.MountAsync("/open", viewerCert, ct).ConfigureAwait(false))
                {
                    NfsTestResult read = await m.ReadAllAsync("readme.txt", ct).ConfigureAwait(false);
                    Ok(read, "the viewer reads");
                    Check.Equal("read me", Encoding.UTF8.GetString(read.Data!), "content");
                    long before = await h.FailuresAsync(viewer.Credential.Id, ct).ConfigureAwait(false);
                    Check.Equal(OpenNfsV3Status.AccessDenied, (await m.CreateFileAsync("planted.txt", ct).ConfigureAwait(false)).Status, "the viewer cannot create");
                    await h.ExpectAuditedAsync(viewer.Credential.Id, before, "a viewer's create", ct).ConfigureAwait(false);
                    before = await h.FailuresAsync(viewer.Credential.Id, ct).ConfigureAwait(false);
                    Check.Equal(OpenNfsV3Status.AccessDenied, (await m.WriteAsync("readme.txt", 0, Encoding.UTF8.GetBytes("X"), OpenNfsWriteStability.FileSync, ct).ConfigureAwait(false)).Status, "nor write");
                    await h.ExpectAuditedAsync(viewer.Credential.Id, before, "a viewer's write", ct).ConfigureAwait(false);
                    Check.Equal(OpenNfsV3Status.AccessDenied, (await m.RemoveAsync("readme.txt", ct).ConfigureAwait(false)).Status, "nor remove");

                    // ACCESS says so beforehand, and asking is not an attempt.
                    const OpenNfsV3AccessMask change = OpenNfsV3AccessMask.Modify | OpenNfsV3AccessMask.Extend | OpenNfsV3AccessMask.Delete;
                    byte[] file = (await m.HandleAsync("readme.txt", ct).ConfigureAwait(false)).Handle!;
                    before = await h.FailuresAsync(viewer.Credential.Id, ct).ConfigureAwait(false);
                    Check.Equal(OpenNfsV3AccessMask.Read, (await m.Client.Files.AccessV3Async(file, OpenNfsV3AccessMask.Read | change, ct).ConfigureAwait(false)).AccessMask, "ACCESS of a file");
                    Check.Equal(OpenNfsV3AccessMask.Read | OpenNfsV3AccessMask.Lookup, (await m.Client.Files.AccessV3Async(m.RootHandle, OpenNfsV3AccessMask.Read | OpenNfsV3AccessMask.Lookup | change, ct).ConfigureAwait(false)).AccessMask, "ACCESS of a folder");
                    await Task.Delay(500, ct).ConfigureAwait(false);
                    Check.Equal(before, await h.FailuresAsync(viewer.Credential.Id, ct).ConfigureAwait(false), "ACCESS is not audited as a refusal");

                    NfsV40TestClient four = await NfsV40TestClient.StartAsync(m.Client, "viewer-four", "open", ct).ConfigureAwait(false);
                    Check.Equal(OpenNfsV40Status.Ok, (await four.OpenAsync("readme.txt", OpenNfsV40ShareAccess.Read, OpenNfsV40ShareDeny.None, ct).ConfigureAwait(false)).Status, "an NFSv4 open to read");
                    before = await h.FailuresAsync(viewer.Credential.Id, ct).ConfigureAwait(false);
                    Check.Equal(OpenNfsV40Status.AccessDenied, (await four.OpenAsync("readme.txt", OpenNfsV40ShareAccess.Both, OpenNfsV40ShareDeny.None, ct).ConfigureAwait(false)).Status, "an NFSv4 open to write is refused at once");
                    await h.ExpectAuditedAsync(viewer.Credential.Id, before, "a viewer's open to write", ct).ConfigureAwait(false);

                    // How full the cluster is is not a tenant's to see.
                    OpenNfsV3FileSystemStatusResult space = await m.Client.Files.GetFileSystemStatusV3Async(m.RootHandle, ct).ConfigureAwait(false);
                    Check.True(space.TotalBytes == PepperX.Core.Smb.SmbFrontend.UnknownCapacityBytes && space.FreeBytes == space.TotalBytes, "FSSTAT is a constant: " + space.FreeBytes + " of " + space.TotalBytes);
                }

                CredentialSecret scoped = await h.CredentialAsync(a.Id, "scoped@nfs-a.example", BuiltInRoles.Editor, openId, ct).ConfigureAwait(false);
                X509Certificate2 scopedCert = (await f.RegisterAsync(scoped.Credential, "scoped", ct).ConfigureAwait(false)).Key;
                Check.Equal("/open", String.Join(",", await f.ExportsAsync(scopedCert, ct).ConfigureAwait(false)), "a credential scoped to one container lists only it");
                Check.True(await f.TryMountAsync("/closed", scopedCert, ct).ConfigureAwait(false) != OpenNfsMountV3Status.Ok, "and cannot mount another");
                await using (NfsTestMount m = await f.MountAsync("/open", scopedCert, ct).ConfigureAwait(false))
                {
                    Ok(await m.CreateFileAsync("scoped.txt", ct).ConfigureAwait(false), "an editor on the container creates");
                }
            }
        }

        private static async Task TenantPolicyAsync(CancellationToken ct)
        {
            await using (WardenNfsFixture f = await WardenNfsFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                WardenHarness h = f.Harness;
                Tenant a = await h.TenantAsync("nfs-a", ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(a.Id, "admin@nfs-a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                await CreateContainerAsync(h, admin, "open", ct).ConfigureAwait(false);
                KeyValuePair<X509Certificate2, ClientCertificate> registered = await f.RegisterAsync(admin.Credential, "admin", ct).ConfigureAwait(false);
                X509Certificate2 cert = registered.Key;

                long before = await h.FailuresAsync(admin.Credential.Id, ct).ConfigureAwait(false);
                Check.Equal(0, (await f.ExportsAsync(cert, ct).ConfigureAwait(false)).Count, "a tenant that has not turned NFS on shows nothing");
                Check.True(await f.TryMountAsync("/open", cert, ct).ConfigureAwait(false) != OpenNfsMountV3Status.Ok, "and mounts nothing");
                await h.ExpectAuditedAsync(admin.Credential.Id, before, "NFS off for the tenant", ct).ConfigureAwait(false);

                await f.NfsAsync(a.Id, true, FileAuthModeEnum.Allowed, FileAuthModeEnum.Off, ct).ConfigureAwait(false);
                await WardenNfsFixture.EventuallyAsync(async () => (await f.TryMountAsync("/open", cert, ct).ConfigureAwait(false)) == OpenNfsMountV3Status.Ok, "turning NFS on reaches the data plane", ct).ConfigureAwait(false);

                await f.NfsAsync(a.Id, true, FileAuthModeEnum.Off, FileAuthModeEnum.Required, ct).ConfigureAwait(false);
                await WardenNfsFixture.EventuallyAsync(async () => (await f.TryMountAsync("/open", cert, ct).ConfigureAwait(false)) != OpenNfsMountV3Status.Ok, "a tenant requiring Kerberos refuses a certificate", ct).ConfigureAwait(false);

                await f.NfsAsync(a.Id, true, FileAuthModeEnum.Required, FileAuthModeEnum.Off, ct).ConfigureAwait(false);
                await WardenNfsFixture.EventuallyAsync(async () => (await f.TryMountAsync("/open", cert, ct).ConfigureAwait(false)) == OpenNfsMountV3Status.Ok, "requiring certificates admits one", ct).ConfigureAwait(false);

                X509Certificate2 stranger = f.NewCertificate("stranger");
                before = await h.FailuresAsync(null, ct).ConfigureAwait(false);
                Check.True(await f.TryMountAsync("/open", stranger, ct).ConfigureAwait(false) != OpenNfsMountV3Status.Ok, "an unregistered certificate is refused");
                await h.ExpectAuditedAsync(null, before, "an unregistered certificate", ct).ConfigureAwait(false);

                ClientCertificateService certificates = new ClientCertificateService(h.Server.Database!);
                await certificates.UpdateAsync(a.Id, admin.Credential.Id, registered.Value.Id, new PepperX.Warden.Core.Requests.ClientCertificateRequest { Active = false }, ct).ConfigureAwait(false);
                await WardenNfsFixture.EventuallyAsync(async () => (await f.TryMountAsync("/open", cert, ct).ConfigureAwait(false)) != OpenNfsMountV3Status.Ok, "a disabled certificate is refused", ct).ConfigureAwait(false);
            }
        }

        private static async Task CrossTenantAsync(CancellationToken ct)
        {
            await using (WardenNfsFixture f = await WardenNfsFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                WardenHarness h = f.Harness;
                WardenBreachScenario s = await WardenBreachScenario.CreateAsync(h, ct).ConfigureAwait(false);
                await f.NfsAsync(s.A.Id, true, FileAuthModeEnum.Allowed, FileAuthModeEnum.Off, ct).ConfigureAwait(false);
                await f.NfsAsync(s.B.Id, true, FileAuthModeEnum.Allowed, FileAuthModeEnum.Off, ct).ConfigureAwait(false);
                X509Certificate2 certA = (await f.RegisterAsync(s.AdminA.Credential, "admin-a", ct).ConfigureAwait(false)).Key;
                X509Certificate2 certB = (await f.RegisterAsync(s.AdminB.Credential, "admin-b", ct).ConfigureAwait(false)).Key;

                List<string> exports = await f.ExportsAsync(certA, ct).ConfigureAwait(false);
                foreach (string name in s.ForeignNames())
                {
                    Check.False(exports.Contains("/" + name), "BREACH: tenant B's container is listed to A as " + name);
                    Check.True(await f.TryMountAsync("/" + name, certA, ct).ConfigureAwait(false) != OpenNfsMountV3Status.Ok, "BREACH: A mounted B's container as " + name);
                }

                byte[] stolenRoot;
                byte[] stolenFile;
                await using (NfsTestMount b = await f.MountAsync("/secret", certB, ct).ConfigureAwait(false))
                {
                    stolenRoot = b.RootHandle;
                    stolenFile = (await b.HandleAsync("plans", ct).ConfigureAwait(false)).Handle!;
                    NfsTestResult own = await b.ReadAllAsync("plans", ct).ConfigureAwait(false);
                    Check.Equal(WardenBreachScenario.SecretText, Encoding.UTF8.GetString(own.Data!), "B reads its own file");
                }

                await using (NfsTestMount a = await NfsTestMount.AttachAsync(WardenNfsFixture.Host, f.Port, f.MountPort, "/secret", stolenRoot, WardenNfsFixture.Tls(certA), ct).ConfigureAwait(false))
                {
                    NfsTestResult listed = await a.ListAsync("", ct).ConfigureAwait(false);
                    Check.False(listed.Ok, "BREACH: A listed B's container with B's root handle");
                    Check.Equal(OpenNfsV3Status.Stale, listed.Status, "B's root handle is stale to A");
                    NfsTestResult read = await a.ReadAllAsync("plans", ct).ConfigureAwait(false);
                    Check.False(read.Ok, "BREACH: A read B's file through B's root handle");
                }

                await using (NfsTestMount a = await NfsTestMount.AttachAsync(WardenNfsFixture.Host, f.Port, f.MountPort, "/secret", stolenFile, WardenNfsFixture.Tls(certA), ct).ConfigureAwait(false))
                {
                    NfsTestResult read = await a.ReadAllAsync("", ct).ConfigureAwait(false);
                    Check.False(read.Ok, "BREACH: A read B's file with B's file handle");
                    Check.Equal(OpenNfsV3Status.Stale, read.Status, "B's file handle is stale to A");
                    if (read.Data != null) WardenBreachScenario.NoLeak(Encoding.UTF8.GetString(read.Data), "B's file handle");
                }
            }
        }

        private static async Task CreateContainerAsync(WardenHarness h, CredentialSecret who, string name, CancellationToken ct)
        {
            WardenRestReply reply = await h.RestAsync(HttpMethod.Put, "/v1.0/containers", WardenHarness.Headers(who), "{\"Name\":\"" + name + "\"}", ct).ConfigureAwait(false);
            Check.Equal(201, reply.Status, "create " + name + ": " + reply);
        }

        private static async Task WriteAsync(WardenHarness h, CredentialSecret who, string container, string key, string text, CancellationToken ct)
        {
            WardenRestReply reply = await h.HttpAsync(HttpMethod.Put, h.RestUrl + "/v1.0/containers/" + container + "/object?key=" + key, WardenHarness.Headers(who), new StringContent(text, Encoding.UTF8, "text/plain"), ct).ConfigureAwait(false);
            Check.True(reply.Status == 200 || reply.Status == 201, "write " + container + "/" + key + ": " + reply);
        }

        private static void Ok(NfsTestResult result, string what)
        {
            Check.True(result.Ok, what + ": " + result.Status);
        }

        private static List<string> Sorted(List<string> names)
        {
            List<string> copy = new List<string>(names);
            copy.Sort(StringComparer.Ordinal);
            return copy;
        }

        #endregion
    }
}
