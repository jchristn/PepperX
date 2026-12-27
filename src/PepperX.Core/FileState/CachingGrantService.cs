namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;

    /// <summary>
    /// Takes back what file protocol clients cache when a change over any protocol, on any node, is in its way
    /// (archive/FILE_PROTOCOLS_PLAN.md FP13). It is not tied to one file protocol: each that grants caching adds an
    /// <see cref="ICachingGrantHolder"/>.
    /// <para>
    /// Every change is wrapped in a <see cref="CachingChange"/>, which looks for grants before the change and again after it commits.
    /// A grant is stored before the client that asked for it reads, so a client either reads after the commit or is found by the second
    /// look; no lock is needed between the two. A container that no client can cache costs a lookup in memory.
    /// </para>
    /// </summary>
    public sealed class CachingGrantService
    {
        #region Private-Members

        private readonly ICachingGrantIndex _Index;
        private readonly INamespaceMethods? _Names;
        private readonly PepperXSettings _Settings;
        private ICachingGrantHolder[] _Holders = Array.Empty<ICachingGrantHolder>();
        // When a file was last found to have no writes that only a client has: reads come in runs, and need not each ask.
        private readonly System.Collections.Concurrent.ConcurrentDictionary<long, long> _ReadChecks = new System.Collections.Concurrent.ConcurrentDictionary<long, long>();
        private const int _MaxReadChecks = 10000;
        private const int _ReadCheckMs = 1000;
        private const FileStateProtocolEnum _CachesWrites = FileStateProtocolEnum.Smb;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="index">Finds the objects with grants.</param>
        /// <param name="names">The namespace; null without one.</param>
        /// <param name="settings">Settings; <c>Files.RecallTimeoutSeconds</c> is read for each recall.</param>
        /// <exception cref="ArgumentNullException">Index or settings is null.</exception>
        public CachingGrantService(ICachingGrantIndex index, INamespaceMethods? names, PepperXSettings settings)
        {
            _Index = index ?? throw new ArgumentNullException(nameof(index));
            _Names = names;
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Add a protocol that grants caching. Done before the node serves requests.
        /// </summary>
        /// <param name="holder">Holder.</param>
        /// <exception cref="ArgumentNullException">Holder is null.</exception>
        public void Add(ICachingGrantHolder holder)
        {
            ArgumentNullException.ThrowIfNull(holder);
            List<ICachingGrantHolder> holders = new List<ICachingGrantHolder>(_Holders) { holder };
            _Holders = holders.ToArray();
        }

        /// <summary>
        /// Begin a change of a key: its content, its attributes, or the key itself.
        /// </summary>
        /// <param name="containerId">Container.</param>
        /// <param name="key">Key; a folder's ends with a slash.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The change, to dispose after it commits; null when nothing in the container can be cached.</returns>
        public ValueTask<CachingChange?> BeginAsync(string containerId, string key, CancellationToken token)
        {
            return BeginAsync(containerId, new string[] { key }, null, false, token);
        }

        /// <summary>
        /// Begin a change of several keys.
        /// </summary>
        /// <param name="containerId">Container.</param>
        /// <param name="keys">Keys; a folder's ends with a slash.</param>
        /// <param name="folders">Folders that everything in changes its path with, without a closing slash; null for none.</param>
        /// <param name="wholeContainer">Everything in the container changes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="later">Take nothing back now, only when the change is disposed: the caller holds what a client would wait for.</param>
        /// <returns>The change, to dispose after it commits; null when nothing in the container can be cached.</returns>
        public async ValueTask<CachingChange?> BeginAsync(string containerId, IReadOnlyCollection<string> keys, IReadOnlyCollection<string>? folders, bool wholeContainer, CancellationToken token, bool later = false)
        {
            FileStateProtocolEnum? origin = Origin();
            if (!await ConcernsAsync(containerId, origin, false, token).ConfigureAwait(false)) return null;
            CachingChange change = new CachingChange(this, containerId, origin) { WholeContainer = wholeContainer };
            foreach (string key in keys) change.Keys.Add(key);
            if (folders != null) change.Folders.AddRange(folders);
            if (!later) await RecallAsync(change, token).ConfigureAwait(false);
            return change;
        }

        /// <summary>
        /// Take back what clients of every protocol cache of everything in a folder, whoever asks: a client that only keeps a file or
        /// folder open in its cache closes it, so that it is not in the way of a rename.
        /// </summary>
        /// <param name="containerId">Container.</param>
        /// <param name="folderId">Object ID of the folder.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task RecallFolderAsync(string containerId, long folderId, CancellationToken token)
        {
            if (_Names == null || !await ConcernsAsync(containerId, null, true, token).ConfigureAwait(false)) return;
            string? path = await _Names.PathOfAsync(containerId, folderId, token).ConfigureAwait(false);
            if (String.IsNullOrEmpty(path)) return;
            CachingChange change = new CachingChange(this, containerId, null);
            change.Folders.Add(path);
            await RecallAsync(change, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Take back what clients cache of objects that are gone already: expiry removes them, and nobody waits for that.
        /// </summary>
        /// <param name="removed">Their rows.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task RemovedAsync(IReadOnlyList<Extent> removed, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(removed);
            Dictionary<string, CachingChange> changes = new Dictionary<string, CachingChange>(StringComparer.Ordinal);
            foreach (Extent row in removed)
            {
                if (!changes.TryGetValue(row.ContainerId, out CachingChange? change))
                {
                    if (!await ConcernsAsync(row.ContainerId, null, false, token).ConfigureAwait(false)) continue;
                    change = new CachingChange(this, row.ContainerId, null) { IsGone = true };
                    changes[row.ContainerId] = change;
                }
                change.Keys.Add(row.Key);
                if (row.ObjectId > 0) change.ObjectIds.Add(row.ObjectId);
            }
            foreach (CachingChange change in changes.Values) await RecallAsync(change, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Begin the commit of data written over a file protocol, which this node held back until now.
        /// </summary>
        /// <param name="containerId">Container.</param>
        /// <param name="objectId">Object.</param>
        /// <param name="writtenBy">See <see cref="CachingRecall.WrittenBy"/>.</param>
        /// <param name="isBuffered">See <see cref="CachingRecall.IsBuffered"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The change, to dispose after it commits; null when nothing in the container can be cached.</returns>
        public async ValueTask<CachingChange?> BeginCommitAsync(string containerId, long objectId, FileStateProtocolEnum? writtenBy, bool isBuffered, CancellationToken token)
        {
            if (!await ConcernsAsync(containerId, null, true, token).ConfigureAwait(false)) return null;
            CachingChange change = new CachingChange(this, containerId, null, true, writtenBy, isBuffered);
            change.ObjectIds.Add(objectId);
            await RecallAsync(change, token).ConfigureAwait(false);
            return change;
        }

        /// <summary>
        /// Whether a client of this node caches a file in a way that an access of the current request conflicts with. Answers from memory.
        /// </summary>
        /// <param name="objectId">Object.</param>
        /// <param name="conflict">The access.</param>
        /// <returns>True if so.</returns>
        public bool IsHeldHere(long objectId, CachingConflictEnum conflict)
        {
            FileStateProtocolEnum? origin = null;
            bool known = false;
            foreach (ICachingGrantHolder holder in _Holders)
            {
                if (!holder.HoldsHere(objectId, conflict)) continue;
                if (!known) origin = Origin();
                known = true;
                if (holder.Protocol != origin) return true;
            }
            return false;
        }

        /// <summary>
        /// Take back the grants of one object that an access of the current request conflicts with.
        /// </summary>
        /// <param name="containerId">Container.</param>
        /// <param name="objectId">Object.</param>
        /// <param name="conflict">The access.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public Task RecallAsync(string containerId, long objectId, CachingConflictEnum conflict, CancellationToken token)
        {
            FileStateProtocolEnum? origin = Origin();
            return RecallAsync(new CachingRecall(containerId, objectId, conflict, Timeout(), origin), origin, false, token);
        }

        /// <summary>
        /// Have the writes to a key that only a client has sent in. Clients may go on caching reads.
        /// </summary>
        /// <param name="containerId">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async ValueTask RecallWritesAsync(string containerId, string key, CancellationToken token)
        {
            if (!await MayHoldWritesAsync(containerId, token).ConfigureAwait(false)) return;
            foreach (CachingTarget target in await _Index.FindAsync(containerId, new string[] { key }, Array.Empty<long>(), token).ConfigureAwait(false))
            {
                if (!target.IsListing && target.MayBeHeld) await RecallAsync(containerId, target.ObjectId, CachingConflictEnum.Read, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Before a file is read over a file protocol: have the writes that only a client of some node has sent in. Within a second of
        /// the last time it does nothing, so a long read asks once a second.
        /// </summary>
        /// <param name="containerId">Container.</param>
        /// <param name="objectId">Object.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if there may have been some, so the file must be looked at again.</returns>
        public async ValueTask<bool> RecallForReadAsync(string containerId, long objectId, CancellationToken token)
        {
            if (Origin() == _CachesWrites) return false;
            bool here = IsHeldHere(objectId, CachingConflictEnum.Read);
            if (!here)
            {
                if (_ReadChecks.TryGetValue(objectId, out long last) && Environment.TickCount64 - last < _ReadCheckMs) return false;
                if (!await MayHoldWritesAsync(containerId, token).ConfigureAwait(false)) return false;
            }
            bool held = here;
            foreach (CachingTarget target in await _Index.FindAsync(containerId, Array.Empty<string>(), new long[] { objectId }, token).ConfigureAwait(false))
                if (!target.IsListing && target.MayBeHeld) held = true;
            if (held) await RecallAsync(containerId, objectId, CachingConflictEnum.Read, token).ConfigureAwait(false);
            if (_ReadChecks.Count >= _MaxReadChecks) _ReadChecks.Clear();
            _ReadChecks[objectId] = Environment.TickCount64;
            return held;
        }

        /// <summary>
        /// The file protocol whose server the current request came to, if it deals with its own clients' grants; null for any other,
        /// NFSv3 among them, which knows nothing of the delegations of NFSv4 clients.
        /// </summary>
        /// <returns>Protocol, or null.</returns>
        public static FileStateProtocolEnum? Origin()
        {
            if (ChangeOrigin.SmbShareId != null) return FileStateProtocolEnum.Smb;
            return ChangeOrigin.IsNfsV4 ? FileStateProtocolEnum.Nfs : null;
        }

        #endregion

        #region Internal-Methods

        // A Memory-mode value expired. The caller holds its container's gate, so clients are told in the background.
        internal void ExpiredInMemory(string containerId, string key, long objectId)
        {
            ValueTask<bool> held = _Index.MayHoldAsync(containerId, null, CancellationToken.None);
            if (held.IsCompletedSuccessfully && !held.Result) return;
            using (ExecutionContext.SuppressFlow())
            {
                _ = Task.Run(() => RemovedAsync(new Extent[] { new Extent { ContainerId = containerId, Key = key, ObjectId = objectId } }, CancellationToken.None));
            }
        }

        internal async Task RecallAsync(CachingChange change, CancellationToken token)
        {
            Dictionary<long, CachingConflictEnum> held = new Dictionary<long, CachingConflictEnum>();
            if (change.Keys.Count > 0 || change.ObjectIds.Count > 0)
            {
                foreach (CachingTarget target in await _Index.FindAsync(change.ContainerId, change.Keys, change.ObjectIds, token).ConfigureAwait(false))
                {
                    // A key may name another object after the change, or none: what it named before is looked at again too.
                    if (!target.IsListing) change.ObjectIds.Add(target.ObjectId);
                    if (!target.MayBeHeld) continue;
                    if (!target.IsListing) held[target.ObjectId] = CachingConflictEnum.Write;
                    else held.TryAdd(target.ObjectId, CachingConflictEnum.Listing);
                }
            }
            if (change.WholeContainer || change.Folders.Count > 0)
            {
                foreach (long objectId in await _Index.ListAsync(change.ContainerId, token).ConfigureAwait(false))
                {
                    if (!change.WholeContainer && !IsIn(change.Folders, _Names == null ? null : await _Names.PathOfAsync(change.ContainerId, objectId, token).ConfigureAwait(false))) continue;
                    held[objectId] = CachingConflictEnum.Write;
                }
            }
            if (held.Count == 0) return;

            TimeSpan timeout = Timeout();
            List<Task> recalls = new List<Task>(held.Count);
            foreach (KeyValuePair<long, CachingConflictEnum> target in held)
                recalls.Add(RecallAsync(new CachingRecall(change.ContainerId, target.Key, target.Value, timeout, change.WrittenBy ?? change.Origin, change.IsBuffered) { IsGone = change.IsGone }, change.Origin, change.IsCommit, token));
            await Task.WhenAll(recalls).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        private async Task RecallAsync(CachingRecall recall, FileStateProtocolEnum? origin, bool commit, CancellationToken token)
        {
            foreach (ICachingGrantHolder holder in _Holders)
            {
                if (commit || holder.Protocol != origin || !holder.CoversOtherNodes) await holder.RecallAsync(recall, token).ConfigureAwait(false);
            }
        }

        // Whether a change can be in the way of a grant in the container.
        private ValueTask<bool> ConcernsAsync(string containerId, FileStateProtocolEnum? origin, bool commit, CancellationToken token)
        {
            FileStateProtocolEnum? except = null;
            foreach (ICachingGrantHolder holder in _Holders)
            {
                if (!commit && holder.Protocol == origin && holder.CoversOtherNodes) except = origin;
            }
            return _Index.MayHoldAsync(containerId, except, token);
        }

        // Whether clients may hold writes back: SMB clients do. NFS clients are given read delegations only.
        private ValueTask<bool> MayHoldWritesAsync(string containerId, CancellationToken token)
        {
            return Origin() == _CachesWrites ? new ValueTask<bool>(false) : _Index.MayHoldAsync(containerId, FileStateProtocolEnum.Nfs, token);
        }

        private TimeSpan Timeout()
        {
            return TimeSpan.FromSeconds(_Settings.Files.RecallTimeoutSeconds);
        }

        private static bool IsIn(List<string> folders, string? path)
        {
            if (path == null) return false;
            foreach (string folder in folders)
            {
                if (path.StartsWith(folder, StringComparison.Ordinal) && (path.Length == folder.Length || path[folder.Length] == '/')) return true;
            }
            return false;
        }

        #endregion
    }
}
