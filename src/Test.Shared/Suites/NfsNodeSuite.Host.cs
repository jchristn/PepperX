namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Net;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Client;
    using PepperX.Core.Settings;
    using Test.Shared.FileProtocols;

    /// <summary>
    /// What <see cref="NfsNodeSuite"/> tests of the hooks and listeners of OpenNFS: ACCESS and OPEN, owners, space, PROXY protocol, and
    /// rpcbind.
    /// </summary>
    public static partial class NfsNodeSuite
    {
        #region Private-Methods

        // Linux counts a READ or WRITE as a renewal of its NFSv4.0 lease (RFC 7530 9.5) and sends no RENEW meanwhile. OpenNFS 0.4.0 does not
        // count it, so a lease as short as Files.LockLeaseSeconds took the locks of a client that was busy writing.
        private static async Task LongWriteV40Async(NfsNode shared, CancellationToken ct)
        {
            await using (NfsNode n = await NfsNode.StartAsync(settings =>
            {
                EnableNfs(settings);
                settings.Files.LockLeaseSeconds = FilesSettings.MinLockLeaseSeconds;
            }, ct))
            await using (NfsTestMount m = await n.MountAsync(0, 0, ct))
            {
                NfsV40TestClient writer = await NfsV40TestClient.StartAsync(m.Client, "long-writer", n.ExportName, ct);
                (OpenNfsV40Status status, OpenNfsV40StateId? open) = await writer.OpenAsync("long.bin", OpenNfsV40ShareAccess.Both, OpenNfsV40ShareDeny.None, ct, true);
                Check.Equal(OpenNfsV40Status.Ok, status, "open");
                byte[] file = (await m.Client.Directories.LookupV40Async(writer.Folder, "long.bin", ct)).ObjectFileHandle.ToArray();
                OpenNfsV40LockResult held = await writer.LockAsync(file, open!, 0, 10, ct);
                Check.Equal(OpenNfsV40Status.Ok, held.Status, "lock");
                Stopwatch busy = Stopwatch.StartNew();
                while (busy.Elapsed < TimeSpan.FromSeconds(FilesSettings.MinLockLeaseSeconds * 2))
                {
                    OpenNfsV40WriteResult wrote = await m.Client.Files.WriteV40Async(file, held.StateId!, 0, OpenNfsWriteStability.Unstable, new byte[10], ct);
                    Check.Equal(OpenNfsV40Status.Ok, wrote.Status, "a write under the lock after " + (int)busy.Elapsed.TotalSeconds + " s");
                    await Task.Delay(1000, ct);
                }
            }
        }

        private static async Task AccessAsync(NfsNode n, CancellationToken ct)
        {
            const OpenNfsV3AccessMask all = OpenNfsV3AccessMask.Read | OpenNfsV3AccessMask.Lookup | OpenNfsV3AccessMask.Modify | OpenNfsV3AccessMask.Extend | OpenNfsV3AccessMask.Delete | OpenNfsV3AccessMask.Execute;
            const OpenNfsV3AccessMask write = OpenNfsV3AccessMask.Modify | OpenNfsV3AccessMask.Extend;
            const int mode0751 = 489;
            const int mode0640 = 416;
            const int mode0400 = 256;
            const int mode0111 = 73;
            string folder = "access" + Guid.NewGuid().ToString("N").Substring(0, 6);
            await using (NfsTestMount root = await n.MountAsync(0, 0, ct))
            await using (NfsTestMount user = await root.AsUserAsync(_Loopback, n.NfsPort, n.MountPort, _User, _Group, ct))
            await using (NfsTestMount peer = await root.AsUserAsync(_Loopback, n.NfsPort, n.MountPort, _Other, _Group, ct))
            await using (NfsTestMount other = await root.AsUserAsync(_Loopback, n.NfsPort, n.MountPort, _Other, _Other, ct))
            {
                async Task<OpenNfsV3AccessMask> RightsAsync(NfsTestMount who, string path)
                {
                    byte[] handle = (await root.HandleAsync(path, ct)).Handle!;
                    return (await who.Client.Files.AccessV3Async(handle, all, ct)).AccessMask;
                }
                Ok(await root.MakeDirectoryAsync(folder, ct), "mkdir");
                Ok(await root.SetAttributesAsync(folder, new OpenNfsV3SetAttributes(mode: mode0751, userId: _User, groupId: _Group), ct), "chown and chmod 0751");
                Ok(await user.CreateFileAsync(folder + "/file", ct), "create");
                Ok(await user.SetAttributesAsync(folder + "/file", new OpenNfsV3SetAttributes(mode: mode0640), ct), "chmod 0640");

                Check.Equal(OpenNfsV3AccessMask.Read | write, await RightsAsync(user, folder + "/file"), "the owner of a 0640 file");
                Check.Equal(OpenNfsV3AccessMask.Read, await RightsAsync(peer, folder + "/file"), "its group");
                Check.Equal(OpenNfsV3AccessMask.None, await RightsAsync(other, folder + "/file"), "everybody else");
                Check.Equal(OpenNfsV3AccessMask.Read | OpenNfsV3AccessMask.Lookup | write | OpenNfsV3AccessMask.Delete, await RightsAsync(user, folder), "the owner of a 0751 folder");
                Check.Equal(OpenNfsV3AccessMask.Read | OpenNfsV3AccessMask.Lookup, await RightsAsync(peer, folder), "its group");
                Check.Equal(OpenNfsV3AccessMask.Lookup, await RightsAsync(other, folder), "everybody else may only pass through");

                OpenNfsV3Attributes shown = (await root.GetAttributesAsync(folder + "/file", ct)).Attributes!;
                Check.True(shown.UserId == _User && shown.GroupId == _Group, "NFSv3 attributes carry the owner and the group");

                // NFSv4: what an OPEN may be refused at once is no longer found out by the first READ or WRITE.
                string v4 = n.ExportName + "/" + folder;
                NfsV40TestClient owner40 = await NfsV40TestClient.StartAsync(user.Client, "access-user", v4, ct);
                NfsV40TestClient other40 = await NfsV40TestClient.StartAsync(other.Client, "access-other", v4, ct);
                NfsV40TestClient peer40 = await NfsV40TestClient.StartAsync(peer.Client, "access-peer", v4, ct);
                Check.Equal(OpenNfsV40Status.AccessDenied, (await other40.OpenAsync("file", OpenNfsV40ShareAccess.Read, OpenNfsV40ShareDeny.None, ct)).Status, "others may not open 0640");
                Check.Equal(OpenNfsV40Status.Ok, (await peer40.OpenAsync("file", OpenNfsV40ShareAccess.Read, OpenNfsV40ShareDeny.None, ct)).Status, "the group may read it");
                Check.Equal(OpenNfsV40Status.AccessDenied, (await peer40.OpenAsync("file", OpenNfsV40ShareAccess.Both, OpenNfsV40ShareDeny.None, ct)).Status, "and not write it");
                Ok(await user.SetAttributesAsync(folder + "/file", new OpenNfsV3SetAttributes(mode: mode0400), ct), "chmod 0400");
                Check.Equal(OpenNfsV40Status.AccessDenied, (await owner40.OpenAsync("file", OpenNfsV40ShareAccess.Both, OpenNfsV40ShareDeny.None, ct)).Status, "the owner may not open for writing what it made read-only");
                Ok(await user.SetAttributesAsync(folder + "/file", new OpenNfsV3SetAttributes(mode: mode0111), ct), "chmod 0111");
                Check.Equal(OpenNfsV40Status.Ok, (await other40.OpenAsync("file", OpenNfsV40ShareAccess.Read, OpenNfsV40ShareDeny.None, ct)).Status, "who may run a file may open it");

                OpenNfsV3FileSystemStatusResult space = await user.Client.Files.GetFileSystemStatusV3Async(user.RootHandle, ct);
                Check.True(space.TotalBytes > 0 && space.FreeBytes <= space.TotalBytes && space.AvailableBytes == space.FreeBytes, "FSSTAT reports the storage: " + space.FreeBytes + " of " + space.TotalBytes);
            }
        }

        // The client a load balancer names in a PROXY header is the one the export's networks are about.
        private static async Task ProxyAsync(NfsNode shared, CancellationToken ct)
        {
            const string client = "198.51.100.7";
            foreach (bool trusted in new bool[] { true, false })
            {
                await using (NfsNode n = await NfsNode.StartAsync(settings =>
                {
                    EnableNfs(settings);
                    settings.Nfs.ProxyProtocol.Enabled = true;
                    settings.Nfs.ProxyProtocol.TrustedProxies = new List<string> { trusted ? _Loopback : "192.0.2.1" };
                }, ct))
                {
                    await n.CreateExportAsync("far", new List<string> { "198.51.100.0/24" }, PepperX.Core.Enums.NfsSquashEnum.None, false, String.Empty, ct);
                    foreach (int version in new int[] { 1, 2 })
                    {
                        await using (ProxyHeaderRelay nfs = new ProxyHeaderRelay(n.NfsPort, client, version))
                        await using (ProxyHeaderRelay mount = new ProxyHeaderRelay(n.MountPort, client, version))
                        {
                            OpenNfsMountV3Status? status = null;
                            try
                            {
                                status = await NfsTestMount.TryMountAsync(_Loopback, nfs.Port, mount.Port, "/far", ct);
                            }
                            catch (Exception ex) when (!trusted && ex is not OperationCanceledException)
                            {
                                // Closed: a header from anyone else is not an RPC record.
                            }
                            Check.Equal(trusted ? OpenNfsMountV3Status.Ok : null, status, "version " + version + (trusted ? ": the client named by the load balancer mounts" : ": nobody else can claim an address"));
                            if (!trusted) continue;
                            await using (NfsTestMount m = await NfsTestMount.MountAsync(_Loopback, nfs.Port, mount.Port, "/far", 0, 0, ct))
                            {
                                Ok(await m.CreateFileAsync("v" + version, ct), "and creates a file");
                            }
                        }
                    }
                    Check.Equal(OpenNfsMountV3Status.AccessDenied, await NfsTestMount.TryMountAsync(_Loopback, n.NfsPort, n.MountPort, "/far", ct), "without a header the connection's own address counts");
                }
            }
        }

        private static async Task RpcBindAsync(NfsNode shared, CancellationToken ct)
        {
            const uint nfs = 100003;
            const uint mount = 100005;
            const uint nlm = 100021;
            const uint nsm = 100024;
            int port = FreePort();
            await using (NfsNode n = await NfsNode.StartAsync(settings =>
            {
                EnableNfs(settings);
                settings.Nfs.RpcBindPort = port;
                settings.Nfs.NsmPort = FreePort();
            }, ct))
            {
                Check.Equal(port, n.Server.Server.Nfs!.RpcBindPort, "rpcbind listens");
                Check.Equal(n.NfsPort, await FakeStatusMonitor.LookupAsync(port, nfs, 3, ct), "NFSv3");
                Check.Equal(n.NfsPort, await FakeStatusMonitor.LookupAsync(port, nfs, 4, ct), "NFSv4");
                Check.Equal(n.MountPort, await FakeStatusMonitor.LookupAsync(port, mount, 3, ct), "MOUNT");
                Check.Equal(n.LockPort, await FakeStatusMonitor.LookupAsync(port, nlm, 4, ct), "NLM");
                Check.Equal(n.Server.Settings!.Nfs.NsmPort, await FakeStatusMonitor.LookupAsync(port, nsm, 1, ct), "NSM");
                Check.Equal(0, await FakeStatusMonitor.LookupAsync(port, 100099, 1, ct), "nothing else");
            }

            // The host's own rpcbind has the port, or the process may not take it: NFS is served without.
            TcpListener taken = new TcpListener(IPAddress.Loopback, 0);
            taken.Start();
            try
            {
                await using (NfsNode n = await NfsNode.StartAsync(settings =>
                {
                    EnableNfs(settings);
                    settings.Nfs.RpcBindPort = ((IPEndPoint)taken.LocalEndpoint).Port;
                }, ct))
                {
                    Check.Equal(0, n.Server.Server.Nfs!.RpcBindPort, "no rpcbind");
                    await using (NfsTestMount m = await n.MountAsync(0, 0, ct))
                        Check.Equal("readme", Encoding.ASCII.GetString((await m.ReadAllAsync("docs/readme.txt", ct)).Data!), "and NFS works");
                }
            }
            finally
            {
                taken.Stop();
            }
        }

        #endregion
    }
}
