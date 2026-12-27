namespace Test.Shared.FileProtocols
{
    using System;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Client;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Nfs;
    using PepperX.Core.Requests;
    using PepperX.Core.Settings;
    using PepperX.Server;

    /// <summary>
    /// Writes file trees over NFSv3 (FP7), for the suites that check what every protocol sees after a file protocol wrote
    /// (the S3 client matrix, the object view, protocol parity). It starts its own NFS frontend in the test process over the
    /// server's services, on loopback ports, exports each container it writes to (root squash off, loopback only), and
    /// removes the exports and stops the frontend when disposed. Registered with <see cref="FileTreeWriters"/> as "nfs".
    /// </summary>
    public sealed class NfsFileTreeWriter : IFileTreeWriter
    {
        #region Public-Members

        /// <summary>
        /// Writer name.
        /// </summary>
        public string Name
        {
            get
            {
                return "nfs";
            }
        }

        /// <summary>
        /// Hard links need Durable mode.
        /// </summary>
        public bool SupportsHardLinks
        {
            get
            {
                return _Server.Target == TestTargetEnum.Durable;
            }
        }

        #endregion

        #region Private-Members

        private const string _Loopback = "127.0.0.1";
        private const int _ChunkBytes = 524288;
        private static readonly object _RegisterLock = new object();
        private static bool _Registered;
        private readonly RestTestServer _Server;
        private readonly SemaphoreSlim _Gate = new SemaphoreSlim(1, 1);
        private readonly Dictionary<string, NfsTestMount> _Mounts = new Dictionary<string, NfsTestMount>(StringComparer.Ordinal);
        private readonly List<string> _ExportIds = new List<string>();
        private NfsFrontend? _Frontend;
        private PepperXSettings? _Settings;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate for a started test server.
        /// </summary>
        /// <param name="server">Test server.</param>
        public NfsFileTreeWriter(RestTestServer server)
        {
            _Server = server ?? throw new ArgumentNullException(nameof(server));
        }

        /// <summary>
        /// Register the writer with <see cref="FileTreeWriters"/> once per process.
        /// </summary>
        public static void EnsureRegistered()
        {
            lock (_RegisterLock)
            {
                if (_Registered) return;
                FileTreeWriters.Register("nfs", server => server.Server.FileSystem != null && server.Server.NfsExports != null ? new NfsFileTreeWriter(server) : null);
                _Registered = true;
            }
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task MakeDirectoryAsync(string container, string path, CancellationToken token)
        {
            NfsTestMount mount = await MountAsync(container, token).ConfigureAwait(false);
            await MakeParentsAsync(mount, path + "/x", token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task WriteAsync(string container, string path, long offset, byte[] data, CancellationToken token)
        {
            NfsTestMount mount = await MountAsync(container, token).ConfigureAwait(false);
            if (!(await mount.HandleAsync(path, token).ConfigureAwait(false)).Ok)
            {
                await MakeParentsAsync(mount, path, token).ConfigureAwait(false);
                Ok(await mount.CreateFileAsync(path, token).ConfigureAwait(false), "create " + path);
            }
            for (int done = 0; done < data.Length || (data.Length == 0 && done == 0); done += _ChunkBytes)
            {
                int count = Math.Min(_ChunkBytes, data.Length - done);
                byte[] chunk = new byte[count];
                Array.Copy(data, done, chunk, 0, count);
                Ok(await mount.WriteAsync(path, offset + done, chunk, OpenNfsWriteStability.Unstable, token).ConfigureAwait(false), "write " + path);
                if (data.Length == 0) break;
            }
            Ok(await mount.CommitAsync(path, token).ConfigureAwait(false), "commit " + path);
        }

        /// <inheritdoc />
        public async Task TruncateAsync(string container, string path, long size, CancellationToken token)
        {
            NfsTestMount mount = await MountAsync(container, token).ConfigureAwait(false);
            Ok(await mount.SetAttributesAsync(path, new OpenNfsV3SetAttributes(sizeBytes: (ulong)size), token).ConfigureAwait(false), "truncate " + path);
        }

        /// <inheritdoc />
        public async Task SetModeAsync(string container, string path, string mode, CancellationToken token)
        {
            NfsTestMount mount = await MountAsync(container, token).ConfigureAwait(false);
            uint bits = Convert.ToUInt32(mode, 8);
            Ok(await mount.SetAttributesAsync(path, new OpenNfsV3SetAttributes(mode: bits), token).ConfigureAwait(false), "chmod " + path);
        }

        /// <inheritdoc />
        public async Task SymlinkAsync(string container, string path, string target, CancellationToken token)
        {
            NfsTestMount mount = await MountAsync(container, token).ConfigureAwait(false);
            await MakeParentsAsync(mount, path, token).ConfigureAwait(false);
            Ok(await mount.SymlinkAsync(path, target, token).ConfigureAwait(false), "symlink " + path);
        }

        /// <inheritdoc />
        public async Task LinkAsync(string container, string sourcePath, string targetPath, CancellationToken token)
        {
            if (!SupportsHardLinks) throw new NotSupportedException("Memory mode keeps no hard links.");
            NfsTestMount mount = await MountAsync(container, token).ConfigureAwait(false);
            await MakeParentsAsync(mount, targetPath, token).ConfigureAwait(false);
            Ok(await mount.LinkAsync(sourcePath, targetPath, token).ConfigureAwait(false), "link " + targetPath);
        }

        /// <inheritdoc />
        public async Task RemoveAsync(string container, string path, CancellationToken token)
        {
            NfsTestMount mount = await MountAsync(container, token).ConfigureAwait(false);
            NfsTestResult attributes = await mount.GetAttributesAsync(path, token).ConfigureAwait(false);
            Ok(attributes, "stat " + path);
            bool folder = attributes.Attributes != null && attributes.Attributes.FileType == OpenNfsV3FileType.Directory;
            Ok(folder ? await mount.RemoveDirectoryAsync(path, token).ConfigureAwait(false) : await mount.RemoveAsync(path, token).ConfigureAwait(false), "remove " + path);
        }

        /// <summary>
        /// Unmount, delete the exports this writer made, and stop its frontend.
        /// </summary>
        /// <returns>Task.</returns>
        public async ValueTask DisposeAsync()
        {
            foreach (NfsTestMount mount in _Mounts.Values) await mount.DisposeAsync().ConfigureAwait(false);
            _Mounts.Clear();
            if (_Server.Server.NfsExports != null)
            {
                foreach (string id in _ExportIds)
                {
                    try
                    {
                        await _Server.Server.NfsExports.DeleteAsync(id).ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        // The container may be gone already, taking its exports with it.
                    }
                }
            }
            _ExportIds.Clear();
            if (_Frontend != null) await _Frontend.DisposeAsync().ConfigureAwait(false);
            _Frontend = null;
            _Gate.Dispose();
        }

        #endregion

        #region Private-Methods

        private async Task<NfsTestMount> MountAsync(string container, CancellationToken token)
        {
            await _Gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (_Mounts.TryGetValue(container, out NfsTestMount? existing)) return existing;
                PepperXServer server = _Server.Server;
                if (_Frontend == null)
                {
                    _Settings = new PepperXSettings { Files = _Server.Settings?.Files ?? new FilesSettings() };
                    _Settings.Nfs.Enabled = true;
                    _Settings.Nfs.Hostname = _Loopback;
                    _Settings.Nfs.Port = FreePort();
                    _Settings.Nfs.MountPort = FreePort();
                    _Settings.Nfs.LockManagerPort = FreePort();
                    _Settings.Nfs.RpcBindPort = 0;
                    _Frontend = await NfsFrontend.StartAsync(_Settings, null, server.FileSystem!, server.FileData!, server.NfsExports!, server.FileState!,
                        "nfs-writer-" + Guid.NewGuid().ToString("N"), null, null, server.FileHandles, token).ConfigureAwait(false);
                }
                string name = "w" + Guid.NewGuid().ToString("N").Substring(0, 12);
                NfsExport export = await server.NfsExports!.CreateAsync(new NfsExportRequest
                {
                    Name = name,
                    ContainerName = container,
                    ClientNetworks = new List<string> { _Loopback },
                    Squash = NfsSquashEnum.None
                }, token).ConfigureAwait(false);
                _ExportIds.Add(export.Id);
                NfsTestMount mount = await NfsTestMount.MountAsync(_Loopback, _Settings!.Nfs.Port, _Settings.Nfs.MountPort, "/" + name, 0, 0, token).ConfigureAwait(false);
                _Mounts[container] = mount;
                return mount;
            }
            finally
            {
                _Gate.Release();
            }
        }

        // Create the folders above a path that do not exist yet (mkdir -p of the parent).
        private static async Task MakeParentsAsync(NfsTestMount mount, string path, CancellationToken token)
        {
            string[] parts = path.Trim('/').Split('/');
            string current = String.Empty;
            for (int i = 0; i < parts.Length - 1; i++)
            {
                current = current.Length == 0 ? parts[i] : current + "/" + parts[i];
                if ((await mount.HandleAsync(current, token).ConfigureAwait(false)).Ok) continue;
                NfsTestResult made = await mount.MakeDirectoryAsync(current, token).ConfigureAwait(false);
                if (!made.Ok && made.Status != OpenNfsV3Status.AlreadyExists) Ok(made, "mkdir " + current);
            }
        }

        private static void Ok(NfsTestResult result, string what)
        {
            if (!result.Ok) throw new InvalidOperationException("NFS " + what + " answered " + result.Status.ToString() + ".");
        }

        private static int FreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        #endregion
    }
}
