namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Server;
    using OpenNFS.Server.Delegations;
    using OpenNFS.Server.State;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.FileState;
    using PepperX.Core.Models;
    using PepperX.Core.Nfs;
    using PepperX.Core.Telemetry;

    /// <summary>
    /// The filesystem API: the protocol state routes (<c>.../fs/state/...</c>, design/files/DX.md "Protocol state routes"). Warden
    /// hosts NFS and SMB itself, so its client records, opens, byte-range locks, and caching grants go into the same cluster-wide
    /// state (FP5, F11) as a controller's: a grant is made only when no conflicting state exists on any node. Internal: Warden's
    /// scope map refuses these routes to every tenant principal, and the SDKs do not offer them.
    /// </summary>
    public sealed partial class FileSystemApiService
    {
        #region Public-Members

        /// <summary>
        /// Most grants one <see cref="ListGrantsAsync"/> returns.
        /// </summary>
        public const int MaxGrantsListed = 1000;

        /// <summary>
        /// What follows the node ID in the name of the instance that keeps the state these routes record.
        /// </summary>
        public const string ApiInstanceSuffix = "-api";

        #endregion

        #region Private-Members

        private const string _IdentityScheme = "pepperx";
        private const int _MaxClientIdLength = 256;
        private const char _IdSeparator = '\u001f';
        private readonly SemaphoreSlim _InstanceGate = new SemaphoreSlim(1, 1);
        private bool _InstanceRegistered = false;

        #endregion

        #region Public-Methods

        /// <summary>
        /// The NFS state file key of an object, shared by every frontend that records state for it (the NFS frontend of FP7 builds
        /// the same key), so state taken through the API and over NFS conflicts as it should.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="objectId">Object ID.</param>
        /// <returns>The file key.</returns>
        public static string StateFileKey(string containerId, long objectId)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            return NfsStateFileKeys.Create(new NfsFileHandleIdentity(_IdentityScheme, containerId + "/" + objectId.ToString(CultureInfo.InvariantCulture)));
        }

        /// <summary>
        /// Register or replace a client record (<c>POST .../fs/state/clients</c>).
        /// </summary>
        /// <param name="containerName">Container name (the record is cluster-wide; the container must exist).</param>
        /// <param name="request">Client.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record.</returns>
        public async Task<FileStateClient> RegisterClientAsync(string containerName, FileStateClientRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            await ContainerAsync(containerName, token).ConfigureAwait(false);
            RequireClientId(request.ClientId);
            if (request.Owner != null && request.Owner.StartsWith(RemoteIdentityPrefix, StringComparison.Ordinal)) throw new ArgumentException("Owner cannot start with '" + RemoteIdentityPrefix + "'.");
            if (String.IsNullOrWhiteSpace(request.Protocol)) throw new ArgumentException("Protocol is required, for example Nfs or Smb.");
            int seconds = request.LeaseSeconds ?? _Settings.Files.LockLeaseSeconds;
            if (seconds < Settings.FilesSettings.MinLockLeaseSeconds || seconds > Settings.FilesSettings.MaxLockLeaseSeconds)
                throw new ArgumentException("LeaseSeconds must be " + Settings.FilesSettings.MinLockLeaseSeconds + " to " + Settings.FilesSettings.MaxLockLeaseSeconds + ".");
            string instance = await InstanceAsync(token).ConfigureAwait(false);
            DateTimeOffset expires = DateTimeOffset.UtcNow.AddSeconds(seconds);
            NfsStateClient client = new NfsStateClient(request.ClientId, String.IsNullOrEmpty(request.Owner) ? request.ClientId : request.Owner, instance, request.Protocol, expires);
            await StateStore.UpsertClientAsync(client, token).ConfigureAwait(false);
            return ClientOf(client);
        }

        /// <summary>
        /// Renew a client's lease (<c>POST .../fs/state/clients/{clientId}/renew</c>).
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="clientId">Client identifier.</param>
        /// <param name="owner">The client's identity when it registered with one, else null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The renewed record.</returns>
        public async Task<FileStateClient> RenewClientAsync(string containerName, string clientId, string? owner, CancellationToken token = default)
        {
            await ContainerAsync(containerName, token).ConfigureAwait(false);
            RequireClientId(clientId);
            IReadOnlyList<NfsStateClient> found = await StateStore.FindClientsAsync(String.IsNullOrEmpty(owner) ? clientId : owner, token).ConfigureAwait(false);
            foreach (NfsStateClient client in found)
            {
                if (!String.Equals(client.ClientKey, clientId, StringComparison.Ordinal)) continue;
                NfsStateClient renewed = new NfsStateClient(client.ClientKey, client.Identity, client.InstanceId, client.Protocol, DateTimeOffset.UtcNow.AddSeconds(_Settings.Files.LockLeaseSeconds));
                await StateStore.UpsertClientAsync(renewed, token).ConfigureAwait(false);
                return ClientOf(renewed);
            }
            throw new FileSystemException(ApiErrorEnum.NotFound, 404, "Client '" + clientId + "' is not registered. Register it with POST .../fs/state/clients.", Context("ClientId", clientId));
        }

        /// <summary>
        /// Take a byte-range lock (<c>POST .../fs/state/locks</c>).
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="request">Lock.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The lock.</returns>
        /// <exception cref="FileSystemException">LockConflict with <c>Holder</c> when another client holds an overlapping lock.</exception>
        public async Task<FileLock> AcquireLockAsync(string containerName, FileLockRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            Container container = await ContainerAsync(containerName, token).ConfigureAwait(false);
            FsEntry entry = await LocateFileAsync(container, request.ObjectId, token).ConfigureAwait(false);
            RequireFile(entry, container);
            RequireClientId(request.ClientId);
            if (String.IsNullOrEmpty(request.Owner)) throw new ArgumentException("Owner is required.");
            if (request.Offset < 0 || request.Length < 0) throw new ArgumentException("Offset and Length must be zero or greater.");
            string instance = await InstanceAsync(token).ConfigureAwait(false);
            NfsStateLock wanted = LockOf(container.Id, entry.ObjectId, request.ClientId, request.Owner, request.Offset, request.Length, request.Type, instance);
            NfsStateLockResult result = await StateStore.TryAcquireLockAsync(wanted, NfsStateConflictScope.AllInstances, DateTimeOffset.UtcNow, token).ConfigureAwait(false);
            if (result.LimitExceeded) throw new PepperXException(ApiErrorEnum.TooLarge, 409, "The client holds the most locks it may hold. Release some first.");
            if (result.Conflict != null)
            {
                FileStateTelemetry.RecordConflict(FileOperationTelemetry.Rest, FileStateTelemetry.KindLock);
                NfsStateLock holder = result.Conflict;
                Dictionary<string, object> held = new Dictionary<string, object>
                {
                    { "ClientId", holder.ClientKey },
                    { "Owner", Encoding.UTF8.GetString(holder.Owner.OwnerHandle.Span) },
                    { "Offset", (long)holder.Range.Offset },
                    { "Length", (long)Math.Min(holder.Range.Length, (ulong)Int64.MaxValue) },
                    { "InstanceId", holder.InstanceId }
                };
                long end = request.Length == 0 ? Int64.MaxValue : request.Offset + request.Length - 1;
                throw new FileSystemException(ApiErrorEnum.LockConflict, 409,
                    "Bytes " + request.Offset.ToString(CultureInfo.InvariantCulture) + " to " + (request.Length == 0 ? "the end" : end.ToString(CultureInfo.InvariantCulture))
                    + " of '" + Display(entry.Path) + "' are locked by client " + holder.ClientKey + ". Retry after the lock is released.",
                    new Dictionary<string, object> { { "Holder", held } });
            }
            return new FileLock
            {
                LockId = EncodeId(entry.ObjectId.ToString(CultureInfo.InvariantCulture), request.ClientId, request.Owner, request.Offset.ToString(CultureInfo.InvariantCulture),
                    request.Length.ToString(CultureInfo.InvariantCulture), request.Type.ToString()),
                ObjectId = entry.ObjectId,
                ClientId = request.ClientId,
                Owner = request.Owner,
                Offset = request.Offset,
                Length = request.Length,
                Type = request.Type,
                InstanceId = instance
            };
        }

        /// <summary>
        /// Release a byte-range lock (<c>DELETE .../fs/state/locks/{lockId}</c>).
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="lockId">Lock identifier from <see cref="AcquireLockAsync"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task ReleaseLockAsync(string containerName, string lockId, CancellationToken token = default)
        {
            Container container = await ContainerAsync(containerName, token).ConfigureAwait(false);
            string[] parts = DecodeId(lockId, 6, "lock");
            RequireClientId(parts[1]);
            long objectId = ParseLong(parts[0], "lock");
            FsEntry entry = await LocateFileAsync(container, objectId, token).ConfigureAwait(false);
            FileLockTypeEnum type;
            if (!Enum.TryParse(parts[5], false, out type)) throw new ArgumentException("The lock ID is not one this node issued.");
            string instance = await InstanceAsync(token).ConfigureAwait(false);
            NfsStateLock held = LockOf(container.Id, entry.ObjectId, parts[1], parts[2], ParseLong(parts[3], "lock"), ParseLong(parts[4], "lock"), type, instance);
            await StateStore.ReleaseLockAsync(held, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Record an open with share modes (<c>POST .../fs/state/opens</c>).
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="request">Open.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The open.</returns>
        /// <exception cref="FileSystemException">ShareModeConflict when another open, or a grant, does not allow it.</exception>
        public async Task<FileOpen> OpenAsync(string containerName, FileOpenRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            Container container = await ContainerAsync(containerName, token).ConfigureAwait(false);
            FsEntry entry = await LocateFileAsync(container, request.ObjectId, token).ConfigureAwait(false);
            RequireFile(entry, container);
            RequireClientId(request.ClientId);
            if (request.Access == FileShareModeEnum.None) throw new ArgumentException("Access must be Read, Write, or Both.");
            string instance = await InstanceAsync(token).ConfigureAwait(false);
            string owner = String.IsNullOrEmpty(request.Owner) ? request.ClientId : request.Owner;
            string openKey = Guid.NewGuid().ToString("N");
            NfsStateOpen open = new NfsStateOpen(openKey, StateFileKey(container.Id, entry.ObjectId), request.ClientId, owner, instance, (uint)request.Access, (uint)request.Deny);
            NfsStateOpenResult result = await StateStore.TryAddOpenAsync(open, NfsStateConflictScope.AllInstances, DateTimeOffset.UtcNow, token).ConfigureAwait(false);
            if (!result.Succeeded)
            {
                FileStateTelemetry.RecordConflict(FileOperationTelemetry.Rest, result.ConflictingDelegation != null ? FileStateTelemetry.KindDelegation : FileStateTelemetry.KindShare);
                string holder = result.ConflictingOpen?.ClientKey ?? result.ConflictingDelegation?.ClientKey ?? "another client";
                throw new FileSystemException(ApiErrorEnum.ShareModeConflict, 409,
                    "'" + Display(entry.Path) + "' is open by client " + holder + ", which does not allow " + request.Access + ". Retry after it is closed.",
                    Context("Holder", holder));
            }
            return new FileOpen
            {
                OpenId = EncodeId(entry.ObjectId.ToString(CultureInfo.InvariantCulture), openKey),
                ObjectId = entry.ObjectId,
                ClientId = request.ClientId,
                Owner = owner,
                Access = request.Access,
                Deny = request.Deny
            };
        }

        /// <summary>
        /// Close an open (<c>DELETE .../fs/state/opens/{openId}</c>).
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="openId">Open identifier from <see cref="OpenAsync"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task CloseAsync(string containerName, string openId, CancellationToken token = default)
        {
            Container container = await ContainerAsync(containerName, token).ConfigureAwait(false);
            string[] parts = DecodeId(openId, 2, "open");
            await LocateFileAsync(container, ParseLong(parts[0], "open"), token).ConfigureAwait(false);
            await StateStore.RemoveOpenAsync(RequireIssued(parts[1], "open"), token).ConfigureAwait(false);
        }

        /// <summary>
        /// Ask for a caching grant (<c>POST .../fs/state/grants</c>).
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="request">Grant.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The grant.</returns>
        /// <exception cref="FileSystemException">ShareModeConflict when any node holds conflicting state.</exception>
        public async Task<FileGrant> GrantAsync(string containerName, FileGrantRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            Container container = await ContainerAsync(containerName, token).ConfigureAwait(false);
            FsEntry entry = await LocateFileAsync(container, request.ObjectId, token).ConfigureAwait(false);
            RequireFile(entry, container);
            RequireClientId(request.ClientId);
            string instance = await InstanceAsync(token).ConfigureAwait(false);
            string key = Guid.NewGuid().ToString("N");
            NfsDelegationKind kind = request.Kind == FileGrantKindEnum.WriteDelegation ? NfsDelegationKind.Write : NfsDelegationKind.Read;
            NfsStateDelegation delegation = new NfsStateDelegation(key, StateFileKey(container.Id, entry.ObjectId), request.ClientId, instance, kind);
            if (!await StateStore.TryAddDelegationAsync(delegation, DateTimeOffset.UtcNow, token).ConfigureAwait(false))
            {
                throw new FileSystemException(ApiErrorEnum.ShareModeConflict, 409,
                    "'" + Display(entry.Path) + "' has state on another client that conflicts with a " + request.Kind + ". Use the file without the grant.", Context("Kind", request.Kind.ToString()));
            }
            return new FileGrant
            {
                GrantId = EncodeId(entry.ObjectId.ToString(CultureInfo.InvariantCulture), key),
                ObjectId = entry.ObjectId,
                ClientId = request.ClientId,
                Kind = request.Kind
            };
        }

        /// <summary>
        /// The caching grants held on this container's files, on any node (<c>GET .../fs/state/grants</c>), oldest first.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="clientId">Only this client's grants, or null for every client's.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The grants, at most <see cref="MaxGrantsListed"/>.</returns>
        public async Task<List<FileGrant>> ListGrantsAsync(string containerName, string? clientId, CancellationToken token = default)
        {
            Container container = await ContainerAsync(containerName, token).ConfigureAwait(false);
            if (!String.IsNullOrEmpty(clientId)) RequireClientId(clientId);
            List<FileGrant> grants = new List<FileGrant>();
            foreach (NfsStateDelegation held in await StateStore.ListDelegationsAsync(container.Id, String.IsNullOrEmpty(clientId) ? null : clientId, MaxGrantsListed, token).ConfigureAwait(false))
            {
                FileStateObjectReference? target = NfsFrontend.ResolveStateFileKey(held.FileKey);
                if (target == null) continue;
                grants.Add(new FileGrant
                {
                    GrantId = EncodeId(target.ObjectId.ToString(CultureInfo.InvariantCulture), held.DelegationKey),
                    ObjectId = target.ObjectId,
                    ClientId = held.ClientKey,
                    Kind = held.Kind == NfsDelegationKind.Write ? FileGrantKindEnum.WriteDelegation : FileGrantKindEnum.ReadDelegation
                });
            }
            return grants;
        }

        /// <summary>
        /// Return a caching grant (<c>DELETE .../fs/state/grants/{grantId}</c>).
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="grantId">Grant identifier from <see cref="GrantAsync"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task ReturnGrantAsync(string containerName, string grantId, CancellationToken token = default)
        {
            Container container = await ContainerAsync(containerName, token).ConfigureAwait(false);
            string[] parts = DecodeId(grantId, 2, "grant");
            await LocateFileAsync(container, ParseLong(parts[0], "grant"), token).ConfigureAwait(false);
            await StateStore.RemoveDelegationAsync(RequireIssued(parts[1], "grant"), token).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        // Refuse what an open of the file by another client, over NFS, SMB, or the state routes, does not allow. The client is null
        // for the file frontends of this controller and for Warden's, which check share modes when they open; empty for a caller that
        // opened nothing; else the client whose own opens do not count.
        private async Task RequireShareAsync(Container container, FsEntry entry, FileShareAccessEnum access, string? shareClient, CancellationToken token)
        {
            if (shareClient == null || _State == null || entry.Kind != FsEntryKindEnum.File || entry.ObjectId <= 0) return;
            if (shareClient.Length > 0) RequireClientId(shareClient);
            FileShareHolder? holder = await _State.FindShareHolderAsync(container.Id, entry.ObjectId, StateFileKey(container.Id, entry.ObjectId), access, shareClient, token).ConfigureAwait(false);
            if (holder == null) return;
            throw new ShareModeConflictException(entry.IsUnlinked ? "object " + entry.ObjectId.ToString(CultureInfo.InvariantCulture) : entry.Path, holder, access);
        }

        private IClusterNfsStateStore StateStore
        {
            get
            {
                return _State?.Nfs ?? throw new PepperXException(ApiErrorEnum.NotImplemented, 501, "This controller keeps no file protocol state.");
            }
        }

        // The state the API records belongs to an instance of its own on this controller, renewed with the controller's others.
        private async Task<string> InstanceAsync(CancellationToken token)
        {
            string instance = _NodeId + ApiInstanceSuffix;
            if (_InstanceRegistered) return instance;
            await _InstanceGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (!_InstanceRegistered)
                {
                    await StateStore.RegisterInstanceAsync(instance, TimeSpan.FromSeconds(_Settings.Files.LockLeaseSeconds), token).ConfigureAwait(false);
                    _InstanceRegistered = true;
                }
            }
            finally
            {
                _InstanceGate.Release();
            }
            return instance;
        }

        private static NfsStateLock LockOf(string containerId, long objectId, string clientId, string owner, long offset, long length, FileLockTypeEnum type, string instance)
        {
            NfsLockOwner lockOwner = new NfsLockOwner(clientId, Encoding.UTF8.GetBytes(owner), 0);
            return new NfsStateLock(StateFileKey(containerId, objectId), clientId, instance, lockOwner, new NfsLockRange((ulong)offset, (ulong)length), type == FileLockTypeEnum.Write);
        }

        private static FileStateClient ClientOf(NfsStateClient client)
        {
            return new FileStateClient
            {
                ClientId = client.ClientKey,
                Owner = client.Identity,
                Protocol = client.Protocol,
                InstanceId = client.InstanceId,
                ExpiresUtc = client.ExpiresUtc?.UtcDateTime
            };
        }

        private static void RequireClientId(string? clientId)
        {
            if (String.IsNullOrWhiteSpace(clientId) || clientId.Length > _MaxClientIdLength)
                throw new ArgumentException("ClientId is required, 1 to " + _MaxClientIdLength + " characters.");
            if (clientId.IndexOf(_IdSeparator) >= 0) throw new ArgumentException("ClientId cannot hold control characters.");
            // Clients of the NFS servers are named instance|client; these routes never speak for one.
            if (clientId.Contains('|')) throw new ArgumentException("ClientId cannot hold '|'.");
        }

        // Opens and grants made here have a key of their own; the NFS servers' keys look different and are not theirs to end.
        private static string RequireIssued(string key, string what)
        {
            return Guid.TryParseExact(key, "N", out _) ? key : throw new ArgumentException("The " + what + " ID is not one this node issued.");
        }

        private static string EncodeId(params string[] parts)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(String.Join(_IdSeparator, parts));
            return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        private static string[] DecodeId(string id, int count, string what)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentException("The " + what + " ID is required.");
            try
            {
                string base64 = id.Replace('-', '+').Replace('_', '/');
                base64 = base64.PadRight(base64.Length + ((4 - (base64.Length % 4)) % 4), '=');
                string[] parts = Encoding.UTF8.GetString(Convert.FromBase64String(base64)).Split(_IdSeparator);
                if (parts.Length != count) throw new FormatException();
                return parts;
            }
            catch (FormatException)
            {
                throw new ArgumentException("The " + what + " ID is not one this node issued.");
            }
        }

        private static long ParseLong(string text, string what)
        {
            if (!Int64.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long value)) throw new ArgumentException("The " + what + " ID is not one this node issued.");
            return value;
        }

        #endregion
    }
}
