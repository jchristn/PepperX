namespace Test.Shared.FileProtocols
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Client;
    using OpenCIFS.Protocol;
    using OpenCIFS.Server;
    using PepperX.Core.FileState;
    using PepperX.Core.Models;
    using PepperX.Server;
    using FileAttributes = OpenCIFS.Protocol.FileAttributes;

    /// <summary>
    /// An SMB client that caches: it takes a lease or an oplock on a file, and says whether a change took the lease away before the
    /// change was answered. The node's shared state is asked for that, and the client for the break it was sent.
    /// </summary>
    public sealed class SmbLeaseHolder : IAsyncDisposable
    {
        #region Public-Members

        /// <summary>
        /// The client.
        /// </summary>
        public SmbTestClient Client { get; }

        /// <summary>
        /// The container's ID.
        /// </summary>
        public string ContainerId { get; }

        #endregion

        #region Private-Members

        private static readonly TimeSpan _GrantWait = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan _Heard = TimeSpan.FromSeconds(10);
        private readonly PepperXServer _Server;
        private readonly string _Container;

        #endregion

        #region Constructors-and-Factories

        private SmbLeaseHolder(PepperXServer server, SmbTestClient client, string container, string containerId)
        {
            _Server = server;
            Client = client;
            _Container = container;
            ContainerId = containerId;
        }

        /// <summary>
        /// Connect.
        /// </summary>
        /// <param name="server">The node the client connects to.</param>
        /// <param name="port">Its SMB port.</param>
        /// <param name="container">The container, and its share.</param>
        /// <param name="user">Account.</param>
        /// <param name="password">Password.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Holder.</returns>
        public static async Task<SmbLeaseHolder> ConnectAsync(PepperXServer server, int port, string container, string user, string password, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(server);
            string? containerId = null;
            foreach (SmbShare share in await server.SmbShares!.ListAsync(token).ConfigureAwait(false))
            {
                if (String.Equals(share.ContainerName, container, StringComparison.Ordinal)) containerId = share.ContainerId;
            }
            if (containerId == null) throw new InvalidOperationException("Container " + container + " has no share.");
            SmbTestClient client = await SmbTestClient.ConnectAsync(port, container, user, password, token).ConfigureAwait(false);
            return new SmbLeaseHolder(server, client, container, containerId);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The object at a path.
        /// </summary>
        /// <param name="path">Path; empty for the root.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Object ID.</returns>
        public async Task<long> ObjectIdAsync(string path, CancellationToken token)
        {
            FsEntry entry = await _Server.Namespace!.LookupAsync(_Container, path, token).ConfigureAwait(false) ?? throw new InvalidOperationException(path + " does not exist.");
            return entry.ObjectId;
        }

        /// <summary>
        /// What SMB clients may cache of an object, from the shared state.
        /// </summary>
        /// <param name="objectId">Object.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The caching of every open together.</returns>
        public async Task<Smb2LeaseState> CachingAsync(long objectId, CancellationToken token)
        {
            CifsFileView view = await _Server.FileState!.Smb.ReadAsync(new OpenCifsSharedFileKey(ContainerId, (ulong)objectId), token).ConfigureAwait(false);
            Smb2LeaseState caching = Smb2LeaseState.None;
            foreach (OpenCifsSharedOpen open in view.State.Opens) caching |= open.EffectiveCaching;
            return caching;
        }

        /// <summary>
        /// Open a file with a lease. A share made a moment ago grants none yet, so it is asked for again.
        /// </summary>
        /// <param name="path">Path.</param>
        /// <param name="lease">Lease.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Open.</returns>
        public Task<OpenCifsClientOpenHandle> OpenAsync(string path, Smb2LeaseState lease, CancellationToken token)
        {
            uint access = (lease & Smb2LeaseState.WriteCaching) != 0 ? SmbTestClient.ReadWrite : SmbTestClient.ReadOnly;
            return GrantedAsync(
                () => Client.Connection.OpenAsync(Client.Tree, SmbTestClient.Native(path), access, FileAttributes.Normal, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, Smb2CreateOptions.NonDirectoryFile, token, Smb2OplockLevel.Lease, false, lease),
                open => open.LeaseState == lease,
                path + ": " + lease,
                token);
        }

        /// <summary>
        /// Open a file with an oplock.
        /// </summary>
        /// <param name="path">Path.</param>
        /// <param name="level">Oplock.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Open.</returns>
        public Task<OpenCifsClientOpenHandle> OpenOplockAsync(string path, Smb2OplockLevel level, CancellationToken token)
        {
            return GrantedAsync(() => Client.OpenAsync(path, SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, token, level), open => open.OplockLevel == level, path + ": " + level, token);
        }

        /// <summary>
        /// Close an open.
        /// </summary>
        /// <param name="open">Open.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public Task CloseAsync(OpenCifsClientOpenHandle open, CancellationToken token)
        {
            return Client.Connection.CloseAsync(open, false, token);
        }

        /// <summary>
        /// Hold a lease on a file while something changes, and require that the lease was gone when the change was answered.
        /// </summary>
        /// <param name="what">The change, for the message.</param>
        /// <param name="path">File.</param>
        /// <param name="lease">Lease.</param>
        /// <param name="change">The change.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="left">What may be left of the lease.</param>
        /// <returns>Task.</returns>
        public async Task BrokenByAsync(string what, string path, Smb2LeaseState lease, Func<Task> change, CancellationToken token, Smb2LeaseState left = Smb2LeaseState.None)
        {
            string? failure = await TryAsync(what, path, lease, change, token, left).ConfigureAwait(false);
            if (failure != null) throw new InvalidOperationException(failure);
        }

        /// <summary>
        /// As <see cref="BrokenByAsync"/>, but the failure is returned.
        /// </summary>
        /// <param name="what">The change, for the message.</param>
        /// <param name="path">File.</param>
        /// <param name="lease">Lease.</param>
        /// <param name="change">The change.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="left">What may be left of the lease.</param>
        /// <param name="breaks">Breaks to expect: 1, or 0 for a change that breaks nothing.</param>
        /// <returns>What went wrong, or null.</returns>
        public async Task<string?> TryAsync(string what, string path, Smb2LeaseState lease, Func<Task> change, CancellationToken token, Smb2LeaseState left = Smb2LeaseState.None, int breaks = 1)
        {
            OpenCifsClientOpenHandle open = await OpenAsync(path, lease, token).ConfigureAwait(false);
            return await WatchAsync(what, open, await ObjectIdAsync(path, token).ConfigureAwait(false), change, left, breaks, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Disconnect.
        /// </summary>
        /// <returns>Task.</returns>
        public ValueTask DisposeAsync()
        {
            return Client.DisposeAsync();
        }

        #endregion

        #region Private-Methods

        private async Task<OpenCifsClientOpenHandle> GrantedAsync(Func<Task<OpenCifsClientOpenHandle>> open, Func<OpenCifsClientOpenHandle, bool> granted, string what, CancellationToken token)
        {
            OpenCifsClientOpenHandle? held = null;
            bool done = await TestWait.UntilAsync(async () =>
            {
                held = await open().ConfigureAwait(false);
                if (granted(held)) return true;
                await CloseAsync(held, token).ConfigureAwait(false);
                return false;
            }, token, _GrantWait).ConfigureAwait(false);
            if (!done) throw new InvalidOperationException("No grant of " + what + "; the last open got " + held?.OplockLevel + " " + held?.LeaseState);
            return held!;
        }

        private async Task<string?> WatchAsync(string what, OpenCifsClientOpenHandle open, long objectId, Func<Task> change, Smb2LeaseState left, int breaks, CancellationToken token)
        {
            using (CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                Task<OpenCifsClientLeaseBreakNotification>? notice = breaks == 0 ? null : Client.Connection.WaitForLeaseBreakAsync(stop.Token);
                string? failure = null;
                await change().ConfigureAwait(false);
                Smb2LeaseState now = await CachingAsync(objectId, token).ConfigureAwait(false);
                if (now != left) failure = what + " left " + now;
                if (notice != null)
                {
                    try
                    {
                        OpenCifsClientLeaseBreakNotification told = await notice.WaitAsync(failure == null ? _Heard : TimeSpan.FromMilliseconds(200), token).ConfigureAwait(false);
                        if (failure == null && told.NewLeaseState != left) failure = what + " told the client " + told.NewLeaseState;
                    }
                    catch (TimeoutException)
                    {
                        failure ??= what + ": the client heard of no break";
                        // The connection reads one thing at a time: end the wait, or the close below never gets its answer.
                        stop.Cancel();
                        await notice.ContinueWith(_ => { }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).ConfigureAwait(false);
                    }
                }
                try
                {
                    await CloseAsync(open, token).ConfigureAwait(false);
                }
                catch (OpenCifsClientException) when (failure != null)
                {
                }
                return failure;
            }
        }

        #endregion
    }
}
