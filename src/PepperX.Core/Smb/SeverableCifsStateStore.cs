namespace PepperX.Core.Smb
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Protocol;
    using OpenCIFS.Server;

    /// <summary>
    /// The cluster SMB state store (FP5) as one SMB server instance sees it, with a switch that cuts the instance off as a
    /// crash would: after <see cref="Sever"/> every call fails and break requests for the instance go unanswered, so its
    /// opens, locks, and leases stay in the store until its instance lease lapses and another controller releases them.
    /// <see cref="SmbFrontend.AbortAsync"/> uses it; nothing else does.
    /// </summary>
    public sealed class SeverableCifsStateStore : IOpenCifsSharedStateStore
    {
        #region Public-Members

        /// <summary>
        /// Whether the instance is cut off.
        /// </summary>
        public bool Severed
        {
            get
            {
                return Volatile.Read(ref _Severed) != 0;
            }
        }

        /// <summary>
        /// Called after a change of a file's byte-range locks alone, which is a LOCK request, with the volume, the start in
        /// <see cref="Stopwatch"/> ticks, and whether the store took it; or null.
        /// </summary>
        public Action<string, long, bool>? LockRecorded { get; set; } = null;

        /// <summary>
        /// Called with an object whose writes a client of this server cached, when it gave that up and before whoever asked goes on, so
        /// that what it wrote is there for every node.
        /// </summary>
        public Func<long, Task>? WritesReturned { get; set; } = null;

        #endregion

        #region Private-Members

        private readonly IOpenCifsSharedStateStore _Inner;
        // What this server's clients cache of each object, and the version of the state that said so.
        private readonly ConcurrentDictionary<long, KeyValuePair<long, Smb2LeaseState>> _Caching = new ConcurrentDictionary<long, KeyValuePair<long, Smb2LeaseState>>();
        private string? _InstanceId = null;
        private int _Severed = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="inner">The store.</param>
        public SeverableCifsStateStore(IOpenCifsSharedStateStore inner)
        {
            _Inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Cut the instance off.
        /// </summary>
        public void Sever()
        {
            Interlocked.Exchange(ref _Severed, 1);
        }

        /// <inheritdoc />
        public Task RegisterInstanceAsync(string instanceId, TimeSpan leaseDuration, IOpenCifsSharedStateBreakHandler breakHandler, CancellationToken cancellationToken)
        {
            ThrowIfSevered();
            if (!String.Equals(_InstanceId, instanceId, StringComparison.Ordinal))
            {
                _InstanceId = instanceId;
                _Caching.Clear();
            }
            return _Inner.RegisterInstanceAsync(instanceId, leaseDuration, new SeverableBreakHandler(this, breakHandler), cancellationToken);
        }

        /// <inheritdoc />
        public Task<bool> RenewInstanceAsync(string instanceId, CancellationToken cancellationToken)
        {
            ThrowIfSevered();
            return _Inner.RenewInstanceAsync(instanceId, cancellationToken);
        }

        /// <inheritdoc />
        public Task UnregisterInstanceAsync(string instanceId, CancellationToken cancellationToken)
        {
            ThrowIfSevered();
            return _Inner.UnregisterInstanceAsync(instanceId, cancellationToken);
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<string>> ExpireInstancesAsync(CancellationToken cancellationToken)
        {
            ThrowIfSevered();
            return _Inner.ExpireInstancesAsync(cancellationToken);
        }

        /// <inheritdoc />
        public Task<OpenCifsSharedFileState> GetFileStateAsync(OpenCifsSharedFileKey file, CancellationToken cancellationToken)
        {
            ThrowIfSevered();
            return _Inner.GetFileStateAsync(SmbPreviousVersions.StateKeyOf(file), cancellationToken);
        }

        /// <inheritdoc />
        public Task<bool> TryReplaceFileStateAsync(OpenCifsSharedFileState expected, OpenCifsSharedFileState replacement, CancellationToken cancellationToken)
        {
            ThrowIfSevered();
            Action<string, long, bool>? recorded = LockRecorded;
            if (recorded == null || !IsLockChange(expected, replacement)) return ReplaceAsync(expected, replacement, cancellationToken);
            return ReplaceLocksAsync(recorded, expected, replacement, cancellationToken);
        }

        /// <inheritdoc />
        public Task WaitForFileStateChangeAsync(OpenCifsSharedFileKey file, long version, TimeSpan maximumWait, CancellationToken cancellationToken)
        {
            ThrowIfSevered();
            return _Inner.WaitForFileStateChangeAsync(SmbPreviousVersions.StateKeyOf(file), version, maximumWait, cancellationToken);
        }

        /// <inheritdoc />
        public Task<OpenCifsSharedBreakResult> SendBreakAsync(OpenCifsSharedBreakRequest request, CancellationToken cancellationToken)
        {
            ThrowIfSevered();
            return _Inner.SendBreakAsync(request, cancellationToken);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// What the clients of this server cache of an object (FP13). Known here before the client is told that it may.
        /// </summary>
        /// <param name="objectId">Object.</param>
        /// <returns>Caching rights of all its opens together.</returns>
        internal Smb2LeaseState CachingOf(long objectId)
        {
            return _Caching.TryGetValue(objectId, out KeyValuePair<long, Smb2LeaseState> held) ? held.Value : Smb2LeaseState.None;
        }

        #endregion

        #region Private-Methods

        private async Task<bool> ReplaceAsync(OpenCifsSharedFileState expected, OpenCifsSharedFileState replacement, CancellationToken cancellationToken)
        {
            Smb2LeaseState caching = Smb2LeaseState.None;
            foreach (OpenCifsSharedOpen open in replacement.Opens)
                if (String.Equals(open.InstanceId, _InstanceId, StringComparison.Ordinal)) caching |= open.EffectiveCaching;
            bool replaced = await _Inner.TryReplaceFileStateAsync(expected, replacement, cancellationToken).ConfigureAwait(false);
            if (!replaced) return false;
            long objectId = unchecked((long)replacement.Key.FileId);
            KeyValuePair<long, Smb2LeaseState> now = new KeyValuePair<long, Smb2LeaseState>(expected.Version, caching);
            if (caching == Smb2LeaseState.None && !_Caching.ContainsKey(objectId)) return true;
            // Two changes of one file can end here in either order; the later version is right.
            now = _Caching.AddOrUpdate(objectId, now, (_, held) => held.Key > now.Key ? held : now);
            if (now.Value == Smb2LeaseState.None) _Caching.TryRemove(new KeyValuePair<long, KeyValuePair<long, Smb2LeaseState>>(objectId, now));
            return true;
        }

        // CLOSE takes an open's locks with it, so a change of the locks is a LOCK request only when the opens stay.
        private static bool IsLockChange(OpenCifsSharedFileState expected, OpenCifsSharedFileState replacement)
        {
            return expected.Locks.Count != replacement.Locks.Count && expected.Opens.Count == replacement.Opens.Count;
        }

        private async Task<bool> ReplaceLocksAsync(Action<string, long, bool> recorded, OpenCifsSharedFileState expected, OpenCifsSharedFileState replacement, CancellationToken cancellationToken)
        {
            long start = Stopwatch.GetTimestamp();
            bool replaced = await ReplaceAsync(expected, replacement, cancellationToken).ConfigureAwait(false);
            recorded(replacement.Key.VolumeId, start, replaced);
            return replaced;
        }

        internal void ThrowIfSevered()
        {
            if (Severed) throw new OpenCifsServerStateException("This SMB server instance was stopped as a crash and no longer reaches the shared state store.");
        }

        #endregion
    }
}
