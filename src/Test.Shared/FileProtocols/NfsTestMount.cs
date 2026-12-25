namespace Test.Shared.FileProtocols
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Client;
    using OpenNFS.Rpc.Transport.Tls;

    /// <summary>
    /// An NFSv3 mount of a PepperX export through the OpenNFS client, by path, for tests (FP7): every call answers the NFS
    /// status rather than throwing for one, so a test can check refusals. AUTH_SYS identity is fixed per mount.
    /// </summary>
    public sealed class NfsTestMount : IAsyncDisposable
    {
        #region Public-Members

        /// <summary>
        /// The export's root file handle.
        /// </summary>
        public byte[] RootHandle { get; }

        /// <summary>
        /// The OpenNFS client.
        /// </summary>
        public OpenNfsClient Client { get; }

        /// <summary>
        /// The export path mounted.
        /// </summary>
        public string ExportPath { get; }

        #endregion

        #region Private-Members

        private const uint _ReadChunk = 1048576;
        private const uint _DirectoryCount = 65536;

        #endregion

        #region Constructors-and-Factories

        private NfsTestMount(OpenNfsClient client, string exportPath, byte[] rootHandle)
        {
            Client = client;
            ExportPath = exportPath;
            RootHandle = rootHandle;
        }

        /// <summary>
        /// Mount an export. Throws <see cref="OpenNfsMountV3StatusException"/> when MOUNT refuses it.
        /// </summary>
        /// <param name="host">Server address.</param>
        /// <param name="nfsPort">NFS port.</param>
        /// <param name="mountPort">MOUNT port.</param>
        /// <param name="exportPath">Export path, for example /shop.</param>
        /// <param name="uid">AUTH_SYS user ID.</param>
        /// <param name="gid">AUTH_SYS group ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The mount.</returns>
        public static Task<NfsTestMount> MountAsync(string host, int nfsPort, int mountPort, string exportPath, uint uid, uint gid, CancellationToken token)
        {
            return MountAsync(host, nfsPort, mountPort, exportPath, uid, gid, null, token);
        }

        /// <summary>
        /// Mount an export, over RPC-with-TLS when <paramref name="tls"/> is given (with its client certificate, if any). Throws
        /// <see cref="OpenNfsMountV3StatusException"/> when MOUNT refuses it.
        /// </summary>
        /// <param name="host">Server address.</param>
        /// <param name="nfsPort">NFS port.</param>
        /// <param name="mountPort">MOUNT port.</param>
        /// <param name="exportPath">Export path, for example /shop.</param>
        /// <param name="uid">AUTH_SYS user ID.</param>
        /// <param name="gid">AUTH_SYS group ID.</param>
        /// <param name="tls">TLS options, or null for cleartext.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The mount.</returns>
        public static async Task<NfsTestMount> MountAsync(string host, int nfsPort, int mountPort, string exportPath, uint uid, uint gid, RpcTlsClientOptions? tls, CancellationToken token)
        {
            OpenNfsClient client = Connect(host, nfsPort, mountPort, uid, gid, tls);
            try
            {
                await client.ConnectAsync(token).ConfigureAwait(false);
                OpenNfsMountV3Result mounted = await client.Exports.MountV3Async(exportPath, token).ConfigureAwait(false);
                if (!mounted.IsSuccess) throw new OpenNfsMountV3StatusException(exportPath, mounted.Status);
                return new NfsTestMount(client, exportPath, mounted.RootFileHandle.ToArray());
            }
            catch
            {
                await client.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        /// <summary>
        /// The MOUNT status for an export, without keeping a mount.
        /// </summary>
        /// <param name="host">Server address.</param>
        /// <param name="nfsPort">NFS port.</param>
        /// <param name="mountPort">MOUNT port.</param>
        /// <param name="exportPath">Export path.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Status.</returns>
        public static Task<OpenNfsMountV3Status> TryMountAsync(string host, int nfsPort, int mountPort, string exportPath, CancellationToken token)
        {
            return TryMountAsync(host, nfsPort, mountPort, exportPath, null, token);
        }

        /// <summary>
        /// The MOUNT status for an export, without keeping a mount, over RPC-with-TLS when <paramref name="tls"/> is given.
        /// </summary>
        /// <param name="host">Server address.</param>
        /// <param name="nfsPort">NFS port.</param>
        /// <param name="mountPort">MOUNT port.</param>
        /// <param name="exportPath">Export path.</param>
        /// <param name="tls">TLS options, or null for cleartext.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Status.</returns>
        public static async Task<OpenNfsMountV3Status> TryMountAsync(string host, int nfsPort, int mountPort, string exportPath, RpcTlsClientOptions? tls, CancellationToken token)
        {
            await using (OpenNfsClient client = Connect(host, nfsPort, mountPort, 0, 0, tls))
            {
                await client.ConnectAsync(token).ConfigureAwait(false);
                try
                {
                    return (await client.Exports.MountV3Async(exportPath, token).ConfigureAwait(false)).Status;
                }
                catch (OpenNfsMountV3StatusException ex)
                {
                    return ex.Status;
                }
            }
        }

        /// <summary>
        /// The export paths MOUNT's EXPORT procedure lists, over RPC-with-TLS when <paramref name="tls"/> is given.
        /// </summary>
        /// <param name="host">Server address.</param>
        /// <param name="nfsPort">NFS port.</param>
        /// <param name="mountPort">MOUNT port.</param>
        /// <param name="tls">TLS options, or null for cleartext.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Export paths, in the server's order.</returns>
        public static async Task<List<string>> ListExportsAsync(string host, int nfsPort, int mountPort, RpcTlsClientOptions? tls, CancellationToken token)
        {
            await using (OpenNfsClient client = Connect(host, nfsPort, mountPort, 0, 0, tls))
            {
                await client.ConnectAsync(token).ConfigureAwait(false);
                List<string> paths = new List<string>();
                foreach (OpenNfsExportV3Entry entry in await client.Exports.ListExportsV3Async(token).ConfigureAwait(false)) paths.Add(entry.ExportPath);
                return paths;
            }
        }

        /// <summary>
        /// Another identity on the same export, reusing the root handle (as a second user on one client machine).
        /// </summary>
        /// <param name="host">Server address.</param>
        /// <param name="nfsPort">NFS port.</param>
        /// <param name="mountPort">MOUNT port.</param>
        /// <param name="uid">AUTH_SYS user ID.</param>
        /// <param name="gid">AUTH_SYS group ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The mount.</returns>
        public async Task<NfsTestMount> AsUserAsync(string host, int nfsPort, int mountPort, uint uid, uint gid, CancellationToken token)
        {
            OpenNfsClient client = Connect(host, nfsPort, mountPort, uid, gid);
            await client.ConnectAsync(token).ConfigureAwait(false);
            return new NfsTestMount(client, ExportPath, RootHandle);
        }

        /// <summary>
        /// A mount that starts from a root handle obtained elsewhere (for example another tenant's), without MOUNT, as a
        /// client replaying a stolen handle would.
        /// </summary>
        /// <param name="host">Server address.</param>
        /// <param name="nfsPort">NFS port.</param>
        /// <param name="mountPort">MOUNT port.</param>
        /// <param name="exportPath">The export path the handle came from (for messages).</param>
        /// <param name="rootHandle">The handle.</param>
        /// <param name="tls">TLS options, or null for cleartext.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The mount.</returns>
        public static async Task<NfsTestMount> AttachAsync(string host, int nfsPort, int mountPort, string exportPath, byte[] rootHandle, RpcTlsClientOptions? tls, CancellationToken token)
        {
            OpenNfsClient client = Connect(host, nfsPort, mountPort, 0, 0, tls);
            await client.ConnectAsync(token).ConfigureAwait(false);
            return new NfsTestMount(client, exportPath, rootHandle);
        }

        /// <summary>
        /// The handle of a path ("" is the root), or the status that stopped the walk.
        /// </summary>
        /// <param name="path">Path below the export root, with '/' separators.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Handle and status.</returns>
        public async Task<NfsTestResult> HandleAsync(string path, CancellationToken token)
        {
            byte[] current = RootHandle;
            foreach (string part in Parts(path))
            {
                OpenNfsV3LookupResult found;
                try
                {
                    found = await Client.Directories.LookupV3Async(current, part, token).ConfigureAwait(false);
                }
                catch (OpenNfsV3StatusException ex)
                {
                    return new NfsTestResult(ex.Status);
                }
                if (!found.IsSuccess) return new NfsTestResult(found.Status);
                current = found.ObjectFileHandle.ToArray();
            }
            return new NfsTestResult(OpenNfsV3Status.Ok, current);
        }

        /// <summary>
        /// Attributes of a path.
        /// </summary>
        /// <param name="path">Path.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Status and attributes.</returns>
        public async Task<NfsTestResult> GetAttributesAsync(string path, CancellationToken token)
        {
            NfsTestResult handle = await HandleAsync(path, token).ConfigureAwait(false);
            if (!handle.Ok) return handle;
            return await RunAsync(async () =>
            {
                OpenNfsV3GetAttributesResult r = await Client.Files.GetAttributesV3Async(handle.Handle!, token).ConfigureAwait(false);
                return new NfsTestResult(r.Status, handle.Handle, r.Attributes);
            }).ConfigureAwait(false);
        }

        /// <summary>
        /// Create a file (unchecked: an existing file is answered as is).
        /// </summary>
        /// <param name="path">Path.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Status and handle.</returns>
        public Task<NfsTestResult> CreateFileAsync(string path, CancellationToken token)
        {
            return InParentAsync(path, token, async (dir, name) =>
            {
                OpenNfsV3CreatePathResult r = await Client.Directories.CreateFileV3Async(dir, name, false, token).ConfigureAwait(false);
                return new NfsTestResult(r.Status, r.IsSuccess ? r.ObjectFileHandle.ToArray() : null, r.ObjectAttributes);
            });
        }

        /// <summary>
        /// Create a folder.
        /// </summary>
        /// <param name="path">Path.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Status and handle.</returns>
        public Task<NfsTestResult> MakeDirectoryAsync(string path, CancellationToken token)
        {
            return InParentAsync(path, token, async (dir, name) =>
            {
                OpenNfsV3CreatePathResult r = await Client.Directories.CreateDirectoryV3Async(dir, name, token).ConfigureAwait(false);
                return new NfsTestResult(r.Status, r.IsSuccess ? r.ObjectFileHandle.ToArray() : null, r.ObjectAttributes);
            });
        }

        /// <summary>
        /// Create a symbolic link.
        /// </summary>
        /// <param name="path">Path of the link.</param>
        /// <param name="target">Link target.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Status.</returns>
        public Task<NfsTestResult> SymlinkAsync(string path, string target, CancellationToken token)
        {
            return InParentAsync(path, token, async (dir, name) =>
            {
                OpenNfsV3CreatePathResult r = await Client.Directories.CreateSymbolicLinkV3Async(dir, name, target, token).ConfigureAwait(false);
                return new NfsTestResult(r.Status, r.IsSuccess ? r.ObjectFileHandle.ToArray() : null, r.ObjectAttributes);
            });
        }

        /// <summary>
        /// Give a file another name.
        /// </summary>
        /// <param name="sourcePath">Existing file.</param>
        /// <param name="targetPath">New name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Status.</returns>
        public async Task<NfsTestResult> LinkAsync(string sourcePath, string targetPath, CancellationToken token)
        {
            NfsTestResult source = await HandleAsync(sourcePath, token).ConfigureAwait(false);
            if (!source.Ok) return source;
            return await InParentAsync(targetPath, token, async (dir, name) =>
            {
                OpenNfsV3LinkResult r = await Client.Directories.CreateHardLinkV3Async(source.Handle!, dir, name, token).ConfigureAwait(false);
                return new NfsTestResult(r.Status);
            }).ConfigureAwait(false);
        }

        /// <summary>
        /// Remove a file or link.
        /// </summary>
        /// <param name="path">Path.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Status.</returns>
        public Task<NfsTestResult> RemoveAsync(string path, CancellationToken token)
        {
            return InParentAsync(path, token, async (dir, name) =>
                new NfsTestResult((await Client.Directories.RemoveFileV3Async(dir, name, token).ConfigureAwait(false)).Status));
        }

        /// <summary>
        /// Remove an empty folder.
        /// </summary>
        /// <param name="path">Path.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Status.</returns>
        public Task<NfsTestResult> RemoveDirectoryAsync(string path, CancellationToken token)
        {
            return InParentAsync(path, token, async (dir, name) =>
                new NfsTestResult((await Client.Directories.RemoveDirectoryV3Async(dir, name, token).ConfigureAwait(false)).Status));
        }

        /// <summary>
        /// Rename.
        /// </summary>
        /// <param name="fromPath">Source.</param>
        /// <param name="toPath">Destination.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Status.</returns>
        public async Task<NfsTestResult> RenameAsync(string fromPath, string toPath, CancellationToken token)
        {
            NfsTestResult from = await HandleAsync(ParentOf(fromPath), token).ConfigureAwait(false);
            if (!from.Ok) return from;
            NfsTestResult to = await HandleAsync(ParentOf(toPath), token).ConfigureAwait(false);
            if (!to.Ok) return to;
            return await RunAsync(async () =>
                new NfsTestResult((await Client.Directories.RenameV3Async(from.Handle!, NameOf(fromPath), to.Handle!, NameOf(toPath), token).ConfigureAwait(false)).Status)).ConfigureAwait(false);
        }

        /// <summary>
        /// Write at an offset.
        /// </summary>
        /// <param name="path">File.</param>
        /// <param name="offset">Offset.</param>
        /// <param name="data">Bytes.</param>
        /// <param name="stability">Stability asked for.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Status; <see cref="NfsTestResult.Committed"/> is the stability the server answered.</returns>
        public async Task<NfsTestResult> WriteAsync(string path, long offset, byte[] data, OpenNfsWriteStability stability, CancellationToken token)
        {
            NfsTestResult file = await HandleAsync(path, token).ConfigureAwait(false);
            if (!file.Ok) return file;
            return await RunAsync(async () =>
            {
                OpenNfsV3WriteResult r = await Client.Files.WriteV3Async(file.Handle!, (ulong)offset, stability, data, token).ConfigureAwait(false);
                return new NfsTestResult(r.Status, file.Handle) { Committed = r.CommittedStability };
            }).ConfigureAwait(false);
        }

        /// <summary>
        /// Commit a file's unstable writes.
        /// </summary>
        /// <param name="path">File.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Status.</returns>
        public async Task<NfsTestResult> CommitAsync(string path, CancellationToken token)
        {
            NfsTestResult file = await HandleAsync(path, token).ConfigureAwait(false);
            if (!file.Ok) return file;
            return await RunAsync(async () =>
                new NfsTestResult((await Client.Files.CommitV3Async(file.Handle!, 0, 0, token).ConfigureAwait(false)).Status, file.Handle)).ConfigureAwait(false);
        }

        /// <summary>
        /// Read a whole file.
        /// </summary>
        /// <param name="path">File.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Status and <see cref="NfsTestResult.Data"/>.</returns>
        public async Task<NfsTestResult> ReadAllAsync(string path, CancellationToken token)
        {
            NfsTestResult file = await HandleAsync(path, token).ConfigureAwait(false);
            if (!file.Ok) return file;
            return await RunAsync(async () =>
            {
                List<byte> all = new List<byte>();
                ulong offset = 0;
                while (true)
                {
                    OpenNfsV3ReadResult r = await Client.Files.ReadV3Async(file.Handle!, offset, _ReadChunk, token).ConfigureAwait(false);
                    if (r.Status != OpenNfsV3Status.Ok) return new NfsTestResult(r.Status, file.Handle);
                    all.AddRange(r.Data.ToArray());
                    offset += (ulong)r.Data.Length;
                    if (r.EndOfFile || r.Data.Length == 0) break;
                }
                return new NfsTestResult(OpenNfsV3Status.Ok, file.Handle) { Data = all.ToArray() };
            }).ConfigureAwait(false);
        }

        /// <summary>
        /// Set attributes.
        /// </summary>
        /// <param name="path">Path.</param>
        /// <param name="attributes">Attributes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Status.</returns>
        public async Task<NfsTestResult> SetAttributesAsync(string path, OpenNfsV3SetAttributes attributes, CancellationToken token)
        {
            NfsTestResult target = await HandleAsync(path, token).ConfigureAwait(false);
            if (!target.Ok) return target;
            return await RunAsync(async () =>
                new NfsTestResult((await Client.Files.SetAttributesV3Async(target.Handle!, attributes, null, token).ConfigureAwait(false)).Status, target.Handle)).ConfigureAwait(false);
        }

        /// <summary>
        /// Names in a folder.
        /// </summary>
        /// <param name="path">Folder.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Status and <see cref="NfsTestResult.Names"/>.</returns>
        public async Task<NfsTestResult> ListAsync(string path, CancellationToken token)
        {
            NfsTestResult dir = await HandleAsync(path, token).ConfigureAwait(false);
            if (!dir.Ok) return dir;
            return await RunAsync(async () =>
            {
                List<string> names = new List<string>();
                ulong cookie = 0;
                byte[] verifier = new byte[8];
                while (true)
                {
                    OpenNfsV3ReadDirectoryResult r = await Client.Directories.ReadDirectoryV3Async(dir.Handle!, cookie, verifier, _DirectoryCount, token).ConfigureAwait(false);
                    if (!r.IsSuccess) return new NfsTestResult(r.Status, dir.Handle);
                    foreach (OpenNfsV3DirectoryEntry e in r.Entries)
                    {
                        if (e.Name != "." && e.Name != "..") names.Add(e.Name);
                        cookie = e.Cookie;
                    }
                    verifier = r.CookieVerifier.ToArray();
                    if (r.EndOfFile || r.Entries.Count == 0) break;
                }
                names.Sort(StringComparer.Ordinal);
                return new NfsTestResult(OpenNfsV3Status.Ok, dir.Handle) { Names = names };
            }).ConfigureAwait(false);
        }

        /// <summary>
        /// Close the client.
        /// </summary>
        /// <returns>Task.</returns>
        public async ValueTask DisposeAsync()
        {
            await Client.DisposeAsync().ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        private static OpenNfsClient Connect(string host, int nfsPort, int mountPort, uint uid, uint gid, RpcTlsClientOptions? tls = null)
        {
            OpenNfsClientBuilder builder = new OpenNfsClientBuilder()
                .WithServer(host, nfsPort)
                .WithMountPort(mountPort)
                .WithAuthSysCredentials(new OpenNfsAuthSysCredentials("pepperx-test", uid, gid))
                .WithResponseTimeout(TimeSpan.FromSeconds(30));
            if (tls != null) builder.WithTls(tls);
            return builder.Build();
        }

        private async Task<NfsTestResult> InParentAsync(string path, CancellationToken token, Func<byte[], string, Task<NfsTestResult>> body)
        {
            NfsTestResult parent = await HandleAsync(ParentOf(path), token).ConfigureAwait(false);
            if (!parent.Ok) return parent;
            return await RunAsync(() => body(parent.Handle!, NameOf(path))).ConfigureAwait(false);
        }

        private static async Task<NfsTestResult> RunAsync(Func<Task<NfsTestResult>> body)
        {
            try
            {
                return await body().ConfigureAwait(false);
            }
            catch (OpenNfsV3StatusException ex)
            {
                return new NfsTestResult(ex.Status);
            }
        }

        private static string[] Parts(string path)
        {
            return path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        }

        private static string ParentOf(string path)
        {
            string trimmed = path.Trim('/');
            int slash = trimmed.LastIndexOf('/');
            return slash < 0 ? String.Empty : trimmed.Substring(0, slash);
        }

        private static string NameOf(string path)
        {
            string trimmed = path.Trim('/');
            int slash = trimmed.LastIndexOf('/');
            return slash < 0 ? trimmed : trimmed.Substring(slash + 1);
        }

        #endregion
    }
}
