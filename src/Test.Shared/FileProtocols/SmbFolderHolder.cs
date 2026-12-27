namespace Test.Shared.FileProtocols
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Protocol;
    using OpenCIFS.Server;
    using PepperX.Core.FileState;
    using PepperX.Core.Models;
    using PepperX.Server;

    /// <summary>
    /// A client with a directory lease, as the nodes see one: an SMB server instance of its own in a node's shared state, with an open
    /// folder and a read and handle lease on it. The OpenCIFS client does not offer the directory leasing capability, so no server
    /// gives it such a lease; the Docker harness has clients that do (smbtorture, the Linux kernel).
    /// </summary>
    public sealed class SmbFolderHolder : IOpenCifsSharedStateBreakHandler, IAsyncDisposable
    {
        #region Private-Members

        private const uint _ListAccess = 0x00100081U;
        private const uint _ShareAll = 7U;
        private const Smb2LeaseState _Lease = Smb2LeaseState.ReadCaching | Smb2LeaseState.HandleCaching;
        private readonly PepperXServer _Server;
        private readonly string _Container;
        private readonly string _ContainerId;
        private readonly string _InstanceId = "folder-holder-" + Guid.NewGuid().ToString("N");
        private readonly Guid _Client = Guid.NewGuid();
        private int _Breaks = 0;

        #endregion

        #region Constructors-and-Factories

        private SmbFolderHolder(PepperXServer server, string container, string containerId)
        {
            _Server = server;
            _Container = container;
            _ContainerId = containerId;
        }

        /// <summary>
        /// Connect.
        /// </summary>
        /// <param name="server">The node the client is connected to.</param>
        /// <param name="container">Container.</param>
        /// <param name="containerId">Its ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Holder.</returns>
        public static async Task<SmbFolderHolder> ConnectAsync(PepperXServer server, string container, string containerId, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(server);
            SmbFolderHolder holder = new SmbFolderHolder(server, container, containerId);
            await server.FileState!.Smb.RegisterInstanceAsync(holder._InstanceId, TimeSpan.FromMinutes(5), holder, token).ConfigureAwait(false);
            return holder;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Hold a folder's lease while something changes, and look whether it was broken when the change was answered.
        /// </summary>
        /// <param name="what">The change, for the message.</param>
        /// <param name="folder">Folder; empty for the share's root.</param>
        /// <param name="change">The change.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="kept">The lease must still be held.</param>
        /// <param name="overSmb">Another SMB client makes the change: OpenCIFS breaks a directory lease just after it answers.</param>
        /// <returns>What went wrong, or null.</returns>
        public async Task<string?> TryAsync(string what, string folder, Func<Task> change, CancellationToken token, bool kept = false, bool overSmb = false)
        {
            FsEntry entry = await _Server.Namespace!.LookupAsync(_Container, folder, token).ConfigureAwait(false) ?? throw new InvalidOperationException("No folder " + folder);
            OpenCifsSharedFileKey file = new OpenCifsSharedFileKey(_ContainerId, (ulong)entry.ObjectId);
            string open = Guid.NewGuid().ToString("N");
            await ChangeAsync(file, state => state.WithOpen(new OpenCifsSharedOpen(open, _InstanceId, _ListAccess, _ShareAll, true, Smb2OplockLevel.Lease, _Client, Guid.NewGuid(), _Lease, false, false)), token).ConfigureAwait(false);
            int before = Volatile.Read(ref _Breaks);
            await change().ConfigureAwait(false);
            if (overSmb) await TestWait.UntilAsync(() => Task.FromResult(Volatile.Read(ref _Breaks) > before), token, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            int breaks = Volatile.Read(ref _Breaks) - before;
            OpenCifsSharedFileState now = (await _Server.FileState!.Smb.ReadAsync(file, token).ConfigureAwait(false)).State;
            Smb2LeaseState left = now.FindOpen(open)?.EffectiveCaching ?? Smb2LeaseState.None;
            await ChangeAsync(file, state => state.WithoutOpen(open), token).ConfigureAwait(false);
            if (kept) return left == _Lease && breaks == 0 ? null : what + " broke the lease of '" + folder + "'";
            if (left != Smb2LeaseState.None) return what + " left " + left + " on '" + folder + "'";
            return breaks > 0 ? null : what + ": the client of '" + folder + "' was not told";
        }

        /// <inheritdoc/>
        public async Task<OpenCifsSharedBreakResult> HandleBreakAsync(OpenCifsSharedBreakRequest request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            Interlocked.Increment(ref _Breaks);
            await ChangeAsync(request.File, state =>
            {
                OpenCifsSharedOpen? held = state.FindOpen(request.TargetOpenId);
                return held == null ? state : state.WithOpen(held.WithCaching(Smb2OplockLevel.Lease, Smb2LeaseState.None, false));
            }, cancellationToken).ConfigureAwait(false);
            return new OpenCifsSharedBreakResult(request.TargetOpenId, OpenCifsSharedBreakOutcome.Notified, Smb2LeaseState.None);
        }

        /// <summary>
        /// Disconnect.
        /// </summary>
        /// <returns>Task.</returns>
        public async ValueTask DisposeAsync()
        {
            await _Server.FileState!.Smb.UnregisterInstanceAsync(_InstanceId, CancellationToken.None).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        private async Task ChangeAsync(OpenCifsSharedFileKey file, Func<OpenCifsSharedFileState, OpenCifsSharedFileState> change, CancellationToken token)
        {
            IClusterCifsStateStore store = _Server.FileState!.Smb;
            while (true)
            {
                OpenCifsSharedFileState state = await store.GetFileStateAsync(file, token).ConfigureAwait(false);
                if (await store.TryReplaceFileStateAsync(state, change(state), token).ConfigureAwait(false)) return;
            }
        }

        #endregion
    }
}
