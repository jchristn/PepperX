namespace Test.Shared.FileProtocols
{
    using System;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Sockets;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using PepperX.Core.Smb;
    using FileAttributes = PepperX.Core.Models.FileAttributes;

    /// <summary>
    /// Writes a container over SMB (archive/FILE_PROTOCOLS_PLAN.md FP4.8 and FP8.5): folders, files written at offsets and flushed,
    /// and truncation go through a real SMB client and the controller's SMB listener. When the server runs no listener the
    /// writer starts its own on a free loopback port. Each container is reached through a share the writer makes and an
    /// account it makes, both removed on dispose. SMB has no permission bits and no symbolic links, so
    /// <see cref="SetModeAsync"/> and <see cref="SymlinkAsync"/> go through the namespace service, as an NFS client sharing
    /// the container would; hard links are not offered over SMB.
    /// </summary>
    public sealed class SmbFileTreeWriter : IFileTreeWriter
    {
        #region Public-Members

        /// <summary>
        /// Writer name.
        /// </summary>
        public string Name
        {
            get
            {
                return "smb";
            }
        }

        /// <summary>
        /// SMB here makes no hard links.
        /// </summary>
        public bool SupportsHardLinks
        {
            get
            {
                return false;
            }
        }

        #endregion

        #region Private-Members

        private const string _Loopback = "127.0.0.0/8";
        private readonly RestTestServer _Server;
        private readonly SmbShareService _Shares;
        private readonly SmbAccountService _Accounts;
        private readonly FsNamespaceService _Namespace;
        private readonly Dictionary<string, SmbTestClient> _Clients = new Dictionary<string, SmbTestClient>(StringComparer.Ordinal);
        private readonly List<string> _ShareIds = new List<string>();
        private readonly SemaphoreSlim _Gate = new SemaphoreSlim(1, 1);
        private SmbFrontend? _OwnFrontend = null;
        private int _Port = 0;
        private string? _Account = null;
        private string? _Password = null;

        #endregion

        #region Constructors-and-Factories

        private SmbFileTreeWriter(RestTestServer server, SmbShareService shares, SmbAccountService accounts, FsNamespaceService names)
        {
            _Server = server;
            _Shares = shares;
            _Accounts = accounts;
            _Namespace = names;
        }

        /// <summary>
        /// The writer for a server, or null when the server keeps no SMB records.
        /// </summary>
        /// <param name="server">Server.</param>
        /// <returns>Writer or null.</returns>
        public static IFileTreeWriter? Create(RestTestServer server)
        {
            ArgumentNullException.ThrowIfNull(server);
            if (server.Server.SmbShares == null || server.Server.SmbAccounts == null || server.Server.Namespace == null) return null;
            return new SmbFileTreeWriter(server, server.Server.SmbShares, server.Server.SmbAccounts, server.Server.Namespace);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Create a folder.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="path">Folder path.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task MakeDirectoryAsync(string container, string path, CancellationToken token)
        {
            SmbTestClient client = await ClientAsync(container, token).ConfigureAwait(false);
            await client.Share.Directories.CreateAsync(SmbTestClient.Native(path), token).ConfigureAwait(false);
        }

        /// <summary>
        /// Write bytes at an offset, flush, and close.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="path">File path.</param>
        /// <param name="offset">Offset.</param>
        /// <param name="data">Bytes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task WriteAsync(string container, string path, long offset, byte[] data, CancellationToken token)
        {
            SmbTestClient client = await ClientAsync(container, token).ConfigureAwait(false);
            await client.WriteAtAsync(path, offset, data, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Set a file's size.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="path">File path.</param>
        /// <param name="size">Size.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task TruncateAsync(string container, string path, long size, CancellationToken token)
        {
            SmbTestClient client = await ClientAsync(container, token).ConfigureAwait(false);
            await client.Share.Files.SetLengthAsync(SmbTestClient.Native(path), (ulong)size, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Change permission bits through the namespace service (SMB has none).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="path">Path.</param>
        /// <param name="mode">Octal mode.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task SetModeAsync(string container, string path, string mode, CancellationToken token)
        {
            await _Namespace.SetAttributesAsync(container, path, new FileAttributes { Mode = mode }, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Create a symbolic link through the namespace service (SMB here makes none).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="path">Link path.</param>
        /// <param name="target">Target.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task SymlinkAsync(string container, string path, string target, CancellationToken token)
        {
            await _Namespace.CreateAsync(container, path, new FsCreateRequest { Kind = FsEntryKindEnum.Symlink, SymlinkTarget = target }, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Not offered.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="sourcePath">Existing file.</param>
        /// <param name="targetPath">New name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Never.</returns>
        /// <exception cref="NotSupportedException">Always.</exception>
        public Task LinkAsync(string container, string sourcePath, string targetPath, CancellationToken token)
        {
            throw new NotSupportedException("The SMB writer makes no hard links.");
        }

        /// <summary>
        /// Delete a file over SMB.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="path">Path.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task RemoveAsync(string container, string path, CancellationToken token)
        {
            SmbTestClient client = await ClientAsync(container, token).ConfigureAwait(false);
            await client.Share.Files.DeleteAsync(SmbTestClient.Native(path), token).ConfigureAwait(false);
        }

        /// <summary>
        /// Disconnect, remove the shares and the account, and stop the writer's own listener.
        /// </summary>
        /// <returns>Task.</returns>
        public async ValueTask DisposeAsync()
        {
            foreach (SmbTestClient client in _Clients.Values) await client.DisposeAsync().ConfigureAwait(false);
            _Clients.Clear();
            foreach (string id in _ShareIds)
            {
                try { await _Shares.DeleteAsync(id, CancellationToken.None).ConfigureAwait(false); } catch (Exception) { }
            }
            _ShareIds.Clear();
            if (_Account != null)
            {
                try { await _Accounts.DeleteAsync(_Account, CancellationToken.None).ConfigureAwait(false); } catch (Exception) { }
            }
            if (_OwnFrontend != null) await _OwnFrontend.DisposeAsync().ConfigureAwait(false);
            _Gate.Dispose();
        }

        #endregion

        #region Private-Methods

        private async Task<SmbTestClient> ClientAsync(string container, CancellationToken token)
        {
            await _Gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (_Clients.TryGetValue(container, out SmbTestClient? existing)) return existing;
                await EnsureListenerAsync(token).ConfigureAwait(false);
                if (_Account == null)
                {
                    string name = "tw-" + Guid.NewGuid().ToString("N").Substring(0, 12);
                    string password = Guid.NewGuid().ToString("N");
                    await _Accounts.CreateAsync(new SmbAccountRequest { Name = name, Password = password }, token).ConfigureAwait(false);
                    _Account = name;
                    _Password = password;
                }
                string shareName = "tw-" + Guid.NewGuid().ToString("N").Substring(0, 12);
                SmbShare share = await _Shares.CreateAsync(new SmbShareRequest
                {
                    Name = shareName,
                    ContainerName = container,
                    ClientNetworks = new List<string> { _Loopback },
                    Accounts = new List<string> { _Account }
                }, token).ConfigureAwait(false);
                _ShareIds.Add(share.Id);
                await Frontend().RefreshAsync(token).ConfigureAwait(false);
                SmbTestClient client = await SmbTestClient.ConnectAsync(_Port, shareName, _Account, _Password, token).ConfigureAwait(false);
                _Clients[container] = client;
                return client;
            }
            finally
            {
                _Gate.Release();
            }
        }

        private SmbFrontend Frontend()
        {
            return _OwnFrontend ?? _Server.Server.Smb ?? throw new InvalidOperationException("No SMB listener.");
        }

        private async Task EnsureListenerAsync(CancellationToken token)
        {
            if (_Port != 0) return;
            SmbFrontend? running = _Server.Server.Smb;
            if (running != null && running.IsRunning && _Server.Settings != null)
            {
                _Port = _Server.Settings.Smb.Port;
                return;
            }
            PepperXSettings settings = JsonSerializer.Deserialize<PepperXSettings>(JsonSerializer.Serialize(_Server.Settings ?? new PepperXSettings()))!;
            settings.Smb.Enabled = true;
            settings.Smb.Hostname = "127.0.0.1";
            settings.Smb.Port = FreePort();
            _OwnFrontend = _Server.Server.CreateSmbFrontend(settings);
            await _OwnFrontend.StartAsync(token).ConfigureAwait(false);
            _Port = settings.Smb.Port;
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
