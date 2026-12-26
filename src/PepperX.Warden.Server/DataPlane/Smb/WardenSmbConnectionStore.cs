namespace PepperX.Warden.Server.DataPlane.Smb
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Protocol;
    using OpenCIFS.Server;

    /// <summary>
    /// The state store as one SMB connection sees it: <see cref="WardenSmbStateStore"/> with the rule that a caller who may only
    /// read cannot hold up writers. Such a caller's opens are not recorded, and its byte-range locks are refused; it still
    /// respects the share modes and locks of others. A lock needs <c>Object:Update</c> at the time it is taken.
    /// </summary>
    internal sealed class WardenSmbConnectionStore : IOpenCifsSharedStateStore
    {
        private readonly WardenSmbStateStore _Store;
        private readonly WardenSmbConnection _Connection;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="store">Store of all connections.</param>
        /// <param name="connection">Connection.</param>
        public WardenSmbConnectionStore(WardenSmbStateStore store, WardenSmbConnection connection)
        {
            _Store = store ?? throw new ArgumentNullException(nameof(store));
            _Connection = connection ?? throw new ArgumentNullException(nameof(connection));
        }

        /// <inheritdoc />
        public Task RegisterInstanceAsync(string instanceId, TimeSpan leaseDuration, IOpenCifsSharedStateBreakHandler breakHandler, CancellationToken cancellationToken)
        {
            // No oplock or lease is ever granted, so there is nothing to break and the handler is not kept.
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task<bool> RenewInstanceAsync(string instanceId, CancellationToken cancellationToken)
        {
            return Task.FromResult(true);
        }

        /// <inheritdoc />
        public Task UnregisterInstanceAsync(string instanceId, CancellationToken cancellationToken)
        {
            return _Store.ReleaseAsync(instanceId);
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<string>> ExpireInstancesAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        }

        /// <inheritdoc />
        public Task<OpenCifsSharedFileState> GetFileStateAsync(OpenCifsSharedFileKey file, CancellationToken cancellationToken)
        {
            return _Store.GetAsync(file, _Connection.Generation, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<bool> TryReplaceFileStateAsync(OpenCifsSharedFileState expected, OpenCifsSharedFileState replacement, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(expected);
            ArgumentNullException.ThrowIfNull(replacement);
            WardenSmbOperation? operation = _Connection.Current;
            WardenSmbSession? deleteBy = operation?.Session;
            foreach (OpenCifsSharedOpen open in replacement.Opens)
            {
                if (expected.FindOpen(open.OpenId) != null) continue;
                if (operation == null) throw new InvalidOperationException("An open reached the state store outside a CREATE request.");
                _Connection.NoteOpen(open.OpenId, expected.Key.VolumeId, operation);
                if (!operation.Recorded) return true;
            }

            foreach (OpenCifsSharedOpen open in expected.Opens)
            {
                if (replacement.FindOpen(open.OpenId) != null) continue;
                // Delete-on-close marks the file as its open goes.
                WardenSmbOpen? closing = _Connection.ForgetOpen(open.OpenId);
                if (closing != null) deleteBy = closing.Session;
            }

            if (replacement.Locks.Count > expected.Locks.Count)
            {
                string owner = replacement.Locks[replacement.Locks.Count - 1].OwnerOpenId;
                if (!await _Connection.MayLockAsync(owner, cancellationToken).ConfigureAwait(false))
                {
                    // The one refusal OpenCIFS turns into an answer here (STATUS_INVALID_PARAMETER); others end the connection.
                    throw new ProtocolEncodingException("The session may not lock files in this container.");
                }
            }

            return await _Store.TryReplaceAsync(expected, replacement, replacement.IsDeletePending && !expected.IsDeletePending ? deleteBy : null, _Connection.Generation).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public Task WaitForFileStateChangeAsync(OpenCifsSharedFileKey file, long version, TimeSpan maximumWait, CancellationToken cancellationToken)
        {
            return _Store.WaitAsync(file, version, maximumWait, cancellationToken);
        }

        /// <inheritdoc />
        public Task<OpenCifsSharedBreakResult> SendBreakAsync(OpenCifsSharedBreakRequest request, CancellationToken cancellationToken)
        {
            throw new NotSupportedException("Warden grants no oplocks or leases, so none can be broken.");
        }
    }
}
