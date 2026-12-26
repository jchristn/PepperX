namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Generic;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// <see cref="IFileStateOwnerStore"/> in process memory. It lasts as long as the state it guards.
    /// </summary>
    public sealed class MemoryFileStateOwnerStore : IFileStateOwnerStore
    {
        #region Private-Members

        private readonly TimeProvider _Clock;
        private readonly MemoryNfsStateStore _Nfs;
        private readonly MemoryCifsSharedStateStore _Smb;
        private readonly object _Lock = new object();
        private readonly Dictionary<string, MemoryFileStateOwner> _Owners = new Dictionary<string, MemoryFileStateOwner>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="nfs">NFS state.</param>
        /// <param name="smb">SMB state.</param>
        /// <param name="clock">Clock; null uses the system clock.</param>
        /// <exception cref="ArgumentNullException">When a store is null.</exception>
        public MemoryFileStateOwnerStore(MemoryNfsStateStore nfs, MemoryCifsSharedStateStore smb, TimeProvider? clock = null)
        {
            _Nfs = nfs ?? throw new ArgumentNullException(nameof(nfs));
            _Smb = smb ?? throw new ArgumentNullException(nameof(smb));
            _Clock = clock ?? TimeProvider.System;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public Task<FileStateRegistration> TakeAsync(string protocol, string instanceId, byte[] secretHash, byte[] tokenHash, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(secretHash);
            ArgumentNullException.ThrowIfNull(tokenHash);
            lock (_Lock)
            {
                MemoryFileStateOwner? owner;
                bool known = _Owners.TryGetValue(Key(protocol, instanceId), out owner);
                if (known && !CryptographicOperations.FixedTimeEquals(owner!.SecretHash, secretHash)) return Task.FromResult(new FileStateRegistration(false, true));
                _Owners[Key(protocol, instanceId)] = new MemoryFileStateOwner(secretHash, tokenHash);
                return Task.FromResult(new FileStateRegistration(true, known));
            }
        }

        /// <inheritdoc />
        public async Task<bool> LeaseAsync(string protocol, FileStateGuard guard, TimeSpan lease, bool start, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(guard);
            lock (_Lock)
            {
                MemoryFileStateOwner? owner = Find(protocol, guard);
                if (owner == null || (!start && owner.ExpiresUtc <= _Clock.GetUtcNow())) return false;
                owner.ExpiresUtc = _Clock.GetUtcNow().Add(lease);
            }
            if (String.Equals(protocol, FileStateSql.Smb, StringComparison.Ordinal)) return await _Smb.LeaseRemoteAsync(guard.InstanceId, lease, start, token).ConfigureAwait(false);
            _Nfs.LeaseRemote(guard.InstanceId, lease);
            return true;
        }

        /// <inheritdoc />
        public Task<bool> IsLiveAsync(string protocol, FileStateGuard guard, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(guard);
            lock (_Lock)
            {
                MemoryFileStateOwner? owner = Find(protocol, guard);
                return Task.FromResult(owner != null && owner.ExpiresUtc > _Clock.GetUtcNow());
            }
        }

        /// <inheritdoc />
        public Task<bool> ForgetAsync(string protocol, FileStateGuard guard, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(guard);
            lock (_Lock)
            {
                if (Find(protocol, guard) == null) return Task.FromResult(false);
                return Task.FromResult(_Owners.Remove(Key(protocol, guard.InstanceId)));
            }
        }

        /// <inheritdoc />
        public Task<int> PurgeAsync(DateTimeOffset itemsBefore, DateTimeOffset instancesBefore, CancellationToken token)
        {
            int removed = 0;
            lock (_Lock)
            {
                List<string> old = new List<string>();
                foreach (KeyValuePair<string, MemoryFileStateOwner> entry in _Owners)
                {
                    removed += entry.Value.Purge(itemsBefore);
                    if (entry.Value.ExpiresUtc < instancesBefore) old.Add(entry.Key);
                }
                foreach (string key in old) _Owners.Remove(key);
                removed += old.Count;
            }
            return Task.FromResult(removed);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Check a guard and move its item's sequence on. The caller holds the gate both stores change state under.
        /// </summary>
        /// <param name="protocol">Nfs or Smb.</param>
        /// <param name="guard">Guard.</param>
        /// <param name="graceGeneration">The active grace period, or 0.</param>
        /// <exception cref="FileStateRefusedException">When the guard does not hold.</exception>
        internal void Enter(string protocol, FileStateGuard guard, long graceGeneration)
        {
            lock (_Lock)
            {
                DateTimeOffset now = _Clock.GetUtcNow();
                MemoryFileStateOwner? owner = Find(protocol, guard);
                if (owner == null || owner.ExpiresUtc <= now) throw new FileStateRefusedException(FileStateRefusalEnum.Fenced);
                if (guard.GraceGeneration.HasValue && guard.GraceGeneration.Value != graceGeneration) throw new FileStateRefusedException(FileStateRefusalEnum.Grace);
                if (guard.Item != null && !owner.Advance(guard.Item, guard.Sequence, now)) throw new FileStateRefusedException(FileStateRefusalEnum.Stale);
            }
        }

        /// <summary>
        /// End every lease now, as when the servers stood still for too long.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Leases ended.</returns>
        internal async Task<int> EndLeasesAsync(CancellationToken token)
        {
            List<string> ended = new List<string>();
            lock (_Lock)
            {
                foreach (KeyValuePair<string, MemoryFileStateOwner> entry in _Owners)
                {
                    entry.Value.ExpiresUtc = _Clock.GetUtcNow();
                    ended.Add(entry.Key);
                }
            }
            foreach (string key in ended)
            {
                int split = key.IndexOf('|');
                string instanceId = key.Substring(split + 1);
                if (String.Equals(key.Substring(0, split), FileStateSql.Smb, StringComparison.Ordinal)) await _Smb.ReleaseAsync(instanceId, token).ConfigureAwait(false);
                else _Nfs.LeaseRemote(instanceId, TimeSpan.Zero);
            }
            return ended.Count;
        }

        #endregion

        #region Private-Methods

        private static string Key(string protocol, string instanceId)
        {
            return protocol + "|" + instanceId;
        }

        private MemoryFileStateOwner? Find(string protocol, FileStateGuard guard)
        {
            MemoryFileStateOwner? owner;
            if (!_Owners.TryGetValue(Key(protocol, guard.InstanceId), out owner)) return null;
            return CryptographicOperations.FixedTimeEquals(owner.TokenHash, guard.TokenHash) ? owner : null;
        }

        #endregion
    }
}
