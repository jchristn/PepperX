namespace Test.Shared.FileProtocols
{
    using System;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Client;
    using Touchstone.Core;

    /// <summary>
    /// An NFSv4.0 client with one open owner, for tests of opens and locks. It does not own its connection.
    /// </summary>
    public sealed class NfsV40TestClient
    {
        /// <summary>
        /// NFS4ERR_ADMIN_REVOKED, which the client library has no name for.
        /// </summary>
        public const OpenNfsV40Status AdminRevoked = (OpenNfsV40Status)10047;

        /// <summary>
        /// Folder the files are in.
        /// </summary>
        public byte[] Folder { get; }

        /// <summary>
        /// The delegation the last open came with, or null.
        /// </summary>
        public OpenNfsV40Delegation? Delegation { get; private set; } = null;

        private readonly OpenNfsClient _Client;
        private readonly ulong _Id;
        private readonly string _Owner;
        private uint _Sequence = 1;
        private int _LockOwners = 0;

        private NfsV40TestClient(OpenNfsClient client, ulong id, string owner, byte[] folder)
        {
            _Client = client;
            _Id = id;
            _Owner = owner;
            Folder = folder;
        }

        /// <summary>
        /// Introduce a client and find a top-level folder.
        /// </summary>
        /// <param name="client">Connection.</param>
        /// <param name="name">What the client calls itself. The same name after a restart is the same client.</param>
        /// <param name="folder">Folder in the root.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="callbackAddress">Universal address of its callback service (<see cref="NfsV40CallbackListener"/>); null for none.</param>
        /// <returns>The client.</returns>
        public static async Task<NfsV40TestClient> StartAsync(OpenNfsClient client, string name, string folder, CancellationToken token, string? callbackAddress = null)
        {
            ArgumentNullException.ThrowIfNull(client);
            OpenNfsV40SetClientIdResult id = callbackAddress == null
                ? await client.Sessions.SetClientIdV40Async(name, RandomNumberGenerator.GetBytes(8), token).ConfigureAwait(false)
                : await client.Sessions.SetClientIdV40Async(name, RandomNumberGenerator.GetBytes(8), NfsV40CallbackListener.Program, "tcp", callbackAddress, 1, token).ConfigureAwait(false);
            Check.True(id.IsSuccess, "SETCLIENTID " + id.Status);
            Check.True((await client.Sessions.ConfirmClientIdV40Async(id.ClientId, id.ConfirmationVerifier.ToArray(), token).ConfigureAwait(false)).IsSuccess, "SETCLIENTID_CONFIRM");
            byte[] root = (await client.Directories.GetRootV40Async(token).ConfigureAwait(false)).ObjectFileHandle.ToArray();
            byte[] found = root;
            foreach (string part in folder.Split('/')) found = (await client.Directories.LookupV40Async(found, part, token).ConfigureAwait(false)).ObjectFileHandle.ToArray();
            return new NfsV40TestClient(client, id.ClientId, name + "-open", found);
        }

        /// <summary>
        /// Open a file of the folder.
        /// </summary>
        /// <param name="name">File.</param>
        /// <param name="access">Access.</param>
        /// <param name="deny">Deny.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="create">Create the file when there is none.</param>
        /// <returns>Status, and the open's state when it is one.</returns>
        public async Task<(OpenNfsV40Status Status, OpenNfsV40StateId? State)> OpenAsync(string name, OpenNfsV40ShareAccess access, OpenNfsV40ShareDeny deny, CancellationToken token, bool create = false)
        {
            OpenNfsV40OpenResult opened = create
                ? await _Client.Files.CreateAndOpenV40Async(Folder, _Id, _Owner, name, access, deny, _Sequence++, false, token).ConfigureAwait(false)
                : await _Client.Files.OpenExistingV40Async(Folder, _Id, _Owner, name, access, deny, _Sequence++, token).ConfigureAwait(false);
            Delegation = opened.Delegation;
            if (!opened.IsSuccess) return (opened.Status, null);
            if (!opened.RequiresConfirmation) return (opened.Status, opened.StateId);
            byte[] file = (await _Client.Directories.LookupV40Async(Folder, name, token).ConfigureAwait(false)).ObjectFileHandle.ToArray();
            OpenNfsV40StateIdResult confirmed = await _Client.Files.ConfirmOpenV40Async(file, opened.StateId!, _Sequence++, token).ConfigureAwait(false);
            Check.True(confirmed.IsSuccess, "OPEN_CONFIRM " + confirmed.Status);
            return (opened.Status, confirmed.StateId);
        }

        /// <summary>
        /// Reclaim an open after a restart of the server.
        /// </summary>
        /// <param name="file">File handle.</param>
        /// <param name="access">Access.</param>
        /// <param name="deny">Deny.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Status, and the open's state when it is one.</returns>
        public async Task<(OpenNfsV40Status Status, OpenNfsV40StateId? State)> ReclaimAsync(byte[] file, OpenNfsV40ShareAccess access, OpenNfsV40ShareDeny deny, CancellationToken token)
        {
            OpenNfsV40OpenResult opened = await _Client.Files.ReclaimOpenV40Async(file, _Id, _Owner, access, deny, _Sequence++, token).ConfigureAwait(false);
            if (!opened.IsSuccess || !opened.RequiresConfirmation) return (opened.Status, opened.StateId);
            OpenNfsV40StateIdResult confirmed = await _Client.Files.ConfirmOpenV40Async(file, opened.StateId!, _Sequence++, token).ConfigureAwait(false);
            Check.True(confirmed.IsSuccess, "OPEN_CONFIRM " + confirmed.Status);
            return (opened.Status, confirmed.StateId);
        }

        /// <summary>
        /// Lock a range for writing.
        /// </summary>
        /// <param name="file">File handle.</param>
        /// <param name="open">Open.</param>
        /// <param name="offset">Range start.</param>
        /// <param name="length">Range length.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="owner">Lock owner, or null for a new one.</param>
        /// <param name="reclaim">A reclaim in a grace period.</param>
        /// <returns>The answer.</returns>
        public Task<OpenNfsV40LockResult> LockAsync(byte[] file, OpenNfsV40StateId open, ulong offset, ulong length, CancellationToken token, string? owner = null, bool reclaim = false)
        {
            return _Client.Locks.LockFromOpenV40Async(file, open, _Sequence++, _Id, owner ?? "lock-" + Interlocked.Increment(ref _LockOwners), 1, OpenNfsV40LockType.Write, offset, length, reclaim, token);
        }

        /// <summary>
        /// Release a range of a lock owner that has locked once.
        /// </summary>
        /// <param name="file">File handle.</param>
        /// <param name="held">The lock's state.</param>
        /// <param name="offset">Range start.</param>
        /// <param name="length">Range length.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The answer.</returns>
        public Task<OpenNfsV40LockResult> UnlockAsync(byte[] file, OpenNfsV40StateId held, ulong offset, ulong length, CancellationToken token)
        {
            return _Client.Locks.UnlockV40Async(file, held, 2, OpenNfsV40LockType.Write, offset, length, token);
        }

        /// <summary>
        /// Close an open.
        /// </summary>
        /// <param name="file">File handle.</param>
        /// <param name="open">Open.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Status.</returns>
        public async Task<OpenNfsV40Status> CloseAsync(byte[] file, OpenNfsV40StateId open, CancellationToken token)
        {
            return (await _Client.Files.CloseV40Async(file, open, _Sequence++, token).ConfigureAwait(false)).Status;
        }
    }
}
