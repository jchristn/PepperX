namespace PepperX.Core.Database.Memory.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.FileState;
    using PepperX.Core.Memory.Engine;
    using PepperX.Core.Memory;
    using PepperX.Core.Models;

    /// <summary>
    /// Memory-mode extent data access over a <see cref="MemoryStore"/>: the full active and deleting state
    /// machine with the PostgreSQL implementation's semantics and counter maintenance. Every change to a key
    /// holds the key's stripe, which plays the role of the PostgreSQL advisory lock. Expiry follows Redis: an
    /// expired entry met on any access path is removed on the spot (lazy expiry) and reported once through
    /// <see cref="MemoryStore.EntryRemoved"/>.
    /// </summary>
    public sealed partial class MemoryExtentMethods : IExtentMethods
    {
        #region Private-Members

        private readonly MemoryStore _Store;
        private const int _AnyAccess = (int)(FileShareAccessEnum.Read | FileShareAccessEnum.Write | FileShareAccessEnum.Delete);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate over a store.
        /// </summary>
        /// <param name="store">Store.</param>
        public MemoryExtentMethods(MemoryStore store)
        {
            _Store = store ?? throw new ArgumentNullException(nameof(store));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Create an extent and increment the container counters. An expired entry under the key is removed
        /// first (lazy expiry); a live one is a conflict.
        /// </summary>
        /// <param name="extent">Extent to create, with labels and tags populated.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The created extent.</returns>
        /// <exception cref="ObjectAlreadyExistsException">A live extent exists for the key.</exception>
        /// <exception cref="InsufficientStorageException">The entry does not fit under the memory limit.</exception>
        public async Task<Extent> CreateAsync(Extent extent, CancellationToken token = default)
        {
            if (extent == null) throw new ArgumentNullException(nameof(extent));
            MemoryContainer container = RequireContainer(extent.ContainerId);
            using (MemoryKeyLock held = await _Store.LockKeyAsync(container, extent.Key, token).ConfigureAwait(false))
            {
                RequirePresent(container);
                if (_Store.GetEntryForWrite(container, extent.Key) != null) throw new ObjectAlreadyExistsException(extent.ContainerId, extent.Key);
                AssignIdentity(container, extent, _Store.GetEntryIncludingExpired(container, extent.Key));
                MemoryEntry entry = Insert(container, extent, null);
                CopyBack(entry, extent);
            }

            return extent;
        }

        /// <summary>
        /// Read the live extent for a container and key, with labels and tags. An expired entry is removed and
        /// null returned.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Object key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The active extent, or null if none.</returns>
        public async Task<Extent?> ReadActiveAsync(string containerId, string key, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (key == null) throw new ArgumentNullException(nameof(key));
            MemoryContainer? container = _Store.GetContainer(containerId);
            if (container == null) return null;
            Extent? extent = await _Store.ReadLiveExtentAsync(container, key, true, token).ConfigureAwait(false);
            // FP6.8: with a file open somewhere, any access may be denied; RequireShareAsync looks.
            if (extent != null && ShareModeScope.Client != null && _Store.ShareModes?.Any == true) extent.ShareDenied = _AnyAccess;
            return extent;
        }

        /// <inheritdoc />
        public Task RequireShareAsync(Extent extent, FileShareAccessEnum access, string client, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(extent);
            _Store.ShareModes?.Require(extent.ContainerId, extent.ObjectId, extent.Key, access, client);
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public async Task<IReadOnlyDictionary<long, Extent>> ReadCurrentRowsAsync(string containerId, IReadOnlyCollection<long> objectIds, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(objectIds);
            Dictionary<long, Extent> rows = new Dictionary<long, Extent>();
            foreach (long objectId in objectIds)
            {
                Extent? row = await ReadCurrentByObjectIdAsync(objectId, token).ConfigureAwait(false);
                if (row != null && row.State == ExtentStateEnum.Active && String.Equals(row.ContainerId, containerId, StringComparison.Ordinal)) rows[objectId] = row;
            }
            return rows;
        }

        /// <inheritdoc />
        public async Task<Extent?> ReadCurrentByObjectIdAsync(long objectId, CancellationToken token = default)
        {
            if (objectId <= 0) return null;
            MemoryObjectLocation? hint = _Store.LocateObject(objectId);
            if (hint != null)
            {
                Extent? hinted = await ReadActiveAsync(hint.ContainerId, hint.Key, token).ConfigureAwait(false);
                if (hinted != null && hinted.ObjectId == objectId) return hinted;
            }
            // F26: an object unlinked while open has no name and is read through its unlinked row.
            Extent? unlinked = _Store.Unlinked.GetRow(objectId);
            if (unlinked != null) return unlinked;
            // Renamed since its place was read: read once more.
            MemoryObjectLocation? moved = hint == null ? null : _Store.LocateObject(objectId);
            if (moved == null || ReferenceEquals(moved, hint)) return null;
            Extent? found = await ReadActiveAsync(moved.ContainerId, moved.Key, token).ConfigureAwait(false);
            return found != null && found.ObjectId == objectId ? found : null;
        }

        /// <summary>
        /// Read an extent by identifier regardless of state.
        /// </summary>
        /// <param name="id">Extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The extent, or null if not found.</returns>
        public async Task<Extent?> ReadByIdAsync(string id, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            Extent? known = _Store.GetEntryById(id)?.Metadata ?? _Store.GetVersionById(id)?.Metadata;
            MemoryContainer? container = known == null ? null : _Store.GetContainer(known.ContainerId);
            if (container == null) return ReadById(id);
            using (MemoryKeyLock held = await _Store.LockKeyReadAsync(container, known!.Key, token).ConfigureAwait(false))
            {
                return ReadById(id);
            }
        }

        /// <summary>
        /// Determine whether a live extent exists for a container and key.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Object key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if a live extent exists.</returns>
        public async Task<bool> ExistsActiveAsync(string containerId, string key, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (key == null) throw new ArgumentNullException(nameof(key));
            MemoryContainer? container = _Store.GetContainer(containerId);
            if (container == null) return false;
            MemoryEntry? entry = await _Store.GetLiveEntryAsync(container, key, token).ConfigureAwait(false);
            return entry != null;
        }

        /// <summary>
        /// Tombstone the active extent for a key and decrement the container counters.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Object key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The tombstoned extent, or null if there was no active extent.</returns>
        public Task<Extent?> MarkDeletingAsync(string containerId, string key, CancellationToken token = default)
        {
            return MarkDeletingAsync(containerId, key, false, token);
        }

        /// <summary>
        /// Tombstone the active extent for a key and decrement the container counters. With
        /// <paramref name="liveOnly"/>, an expired entry is expired instead (removed and reported as expired) and
        /// the call returns null, so a client delete of an expired key reports that it did not exist.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Object key.</param>
        /// <param name="liveOnly">When true, only an unexpired extent is tombstoned.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The tombstoned extent, or null if there was none.</returns>
        public async Task<Extent?> MarkDeletingAsync(string containerId, string key, bool liveOnly, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (key == null) throw new ArgumentNullException(nameof(key));
            MemoryContainer? container = _Store.GetContainer(containerId);
            if (container == null) return null;

            using (MemoryKeyLock held = await _Store.LockKeyAsync(container, key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry = _Store.GetEntryIncludingExpired(container, key);
                if (entry == null) return null;
                if (liveOnly && _Store.ExpireIfDue(container, entry)) return null;
                return _Store.TombstoneEntry(container, entry);
            }
        }

        /// <summary>
        /// Create a new active extent and tombstone any active extent under the key (expired or not), adjusting
        /// the counters by the byte delta. The new entry is admitted before the old one is touched, so a refused
        /// replacement changes nothing.
        /// </summary>
        /// <param name="newExtent">New extent, with labels and tags populated.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The identifier of the tombstoned prior extent, or null if there was none.</returns>
        public async Task<string?> ReplaceAsync(Extent newExtent, CancellationToken token = default)
        {
            ExtentReplaceResult result = await ReplaceWithResultAsync(newExtent, token).ConfigureAwait(false);
            return result.ReclaimedIds.Count > 0 ? result.ReclaimedIds[0] : null;
        }

        /// <summary>
        /// Physically remove an extent. Container counters are not changed.
        /// </summary>
        /// <param name="id">Extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task PurgeAsync(string id, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            _Store.RemoveTombstone(id);

            MemoryEntry? entry = _Store.GetEntryById(id);
            if (entry == null) return;
            MemoryContainer? container = _Store.GetContainer(entry.ContainerId);
            if (container == null) return;

            using (MemoryKeyLock held = await _Store.LockKeyAsync(container, entry.Key, token).ConfigureAwait(false))
            {
                _Store.RemoveEntry(container, entry, MemoryRemovalReasonEnum.Deleted, false, false);
            }
        }

        /// <summary>
        /// Enumerate live extents with every <see cref="EnumerationQuery"/> filter, ordering, and paging.
        /// </summary>
        /// <param name="containerId">Container identifier to scope to, or null for cross-container.</param>
        /// <param name="query">Enumeration query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page of extents.</returns>
        public Task<EnumerationResult<Extent>> EnumerateAsync(string? containerId, EnumerationQuery query, CancellationToken token = default)
        {
            return EnumerateAsync(containerId, query, false, token);
        }

        /// <summary>
        /// Enumerate active extents, optionally including expired entries not yet removed.
        /// </summary>
        /// <param name="containerId">Container identifier to scope to, or null for cross-container.</param>
        /// <param name="query">Enumeration query.</param>
        /// <param name="includeExpired">When true, expired entries still present are included.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page of extents.</returns>
        public async Task<EnumerationResult<Extent>> EnumerateAsync(string? containerId, EnumerationQuery query, bool includeExpired, CancellationToken token = default)
        {
            if (query == null) throw new ArgumentNullException(nameof(query));
            DateTime start = DateTime.UtcNow;
            DateTime now = _Store.Clock.UtcNow;

            List<MemoryContainer> scope = ResolveScope(containerId, query);
            bool keyOrdered = query.Ordering == EnumerationOrderEnum.KeyAscending || query.Ordering == EnumerationOrderEnum.KeyDescending;
            QueryFilter filter = new QueryFilter(query);

            List<MemoryEntry> matched = new List<MemoryEntry>();
            MemoryPage<MemoryEntry> page;
            List<Extent> extents;
            if (scope.Count == 1)
            {
                // Read as a whole, so that no script is seen halfway.
                using (MemorySnapshotHold held = await _Store.EnterSnapshotAsync(scope[0], token).ConfigureAwait(false))
                {
                    bool presorted;
                    AddMatches(scope[0], query, filter, keyOrdered, includeExpired ? null : now, matched, out presorted);
                    if (!presorted || query.Ordering != EnumerationOrderEnum.KeyAscending) matched.Sort(Comparer(query.Ordering));
                    page = MemoryPage<MemoryEntry>.Build(matched, query, e => e.ExtentId);
                    extents = new List<Extent>(page.Items.Count);
                    foreach (MemoryEntry entry in page.Items) extents.Add(entry.ToExtent());
                }
            }
            else
            {
                // One container after the other: holding several while one of them waits for a script would stop them all.
                foreach (MemoryContainer container in scope)
                {
                    token.ThrowIfCancellationRequested();
                    using (MemorySnapshotHold held = await _Store.EnterSnapshotAsync(container, token).ConfigureAwait(false))
                    {
                        AddMatches(container, query, filter, false, includeExpired ? null : now, matched, out bool _);
                    }
                }

                matched.Sort(Comparer(query.Ordering));
                page = MemoryPage<MemoryEntry>.Build(matched, query, e => e.ExtentId);
                extents = new List<Extent>(page.Items.Count);
                foreach (MemoryEntry entry in page.Items) extents.Add(await CopyAsync(entry, token).ConfigureAwait(false));
            }

            EnumerationResult<Extent> result = new EnumerationResult<Extent>
            {
                MaxResults = query.MaxResults,
                TotalRecords = page.Total,
                Objects = extents,
                StartUtc = start
            };
            long remaining = page.Available - extents.Count;
            result.RecordsRemaining = remaining > 0 ? remaining : 0;
            result.EndOfResults = extents.Count < query.MaxResults || remaining <= 0;
            if (!result.EndOfResults && MemoryPage<MemoryEntry>.IsCreatedOrdered(query.Ordering) && extents.Count > 0)
                result.ContinuationToken = extents[extents.Count - 1].Id;
            result.EndUtc = DateTime.UtcNow;
            return result;
        }

        /// <summary>
        /// Set, change, or clear the expiry of the live extent for a key, in place, serialized with overwrites of
        /// the key by its stripe. <paramref name="beforeCommit"/> runs after the change and before it is final;
        /// if it throws, the change is undone and the exception propagates.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Object key.</param>
        /// <param name="expiresUtc">New absolute UTC expiry, or null to clear it.</param>
        /// <param name="condition">Condition under which the change applies.</param>
        /// <param name="beforeCommit">Optional callback run before the change is final.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Whether a live extent was found and whether the change was applied.</returns>
        public async Task<ExpiryUpdateResult> UpdateExpiryAsync(string containerId, string key, DateTime? expiresUtc, ExpiryConditionEnum condition, Func<Extent, DateTime?, CancellationToken, Task>? beforeCommit, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (key == null) throw new ArgumentNullException(nameof(key));
            ExpiryUpdateResult result = new ExpiryUpdateResult();
            MemoryContainer? container = _Store.GetContainer(containerId);
            if (container == null) return result;

            using (MemoryKeyLock held = await _Store.LockKeyAsync(container, key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry = _Store.GetEntryForWrite(container, key);
                if (entry == null) return result;

                Extent extent = entry.ToExtent();
                result.Found = true;
                result.Extent = extent;
                result.PreviousExpiresUtc = extent.ExpiresUtc;
                result.ExpiresUtc = extent.ExpiresUtc;
                if (!ConditionMet(condition, extent.ExpiresUtc, expiresUtc)) return result;

                DateTime? previous = entry.ExpiresUtc;
                DateTime previousUpdate = entry.Metadata.LastUpdateUtc;
                _Store.SetEntryExpiry(entry, expiresUtc);
                if (beforeCommit != null)
                {
                    try
                    {
                        await beforeCommit(extent, expiresUtc, token).ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        _Store.SetEntryExpiry(entry, previous);
                        entry.Metadata.LastUpdateUtc = previousUpdate;
                        throw;
                    }
                }

                result.Applied = true;
                result.ExpiresUtc = expiresUtc;
                extent.ExpiresUtc = expiresUtc;
                extent.Version = entry.Version;
                return result;
            }
        }

        /// <inheritdoc />
        public async Task<Extent?> SetPosixAsync(string containerId, string key, PosixAttributes posix, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (posix == null) throw new ArgumentNullException(nameof(posix));
            MemoryContainer? container = _Store.GetContainer(containerId);
            if (container == null) return null;
            while (!_Store.IsLinkedName(container, key))
            {
                using (MemoryKeyLock held = await _Store.LockKeyAsync(container, key, token).ConfigureAwait(false))
                {
                    if (_Store.IsLinkedName(container, key)) continue;
                    return SetPosixLocked(container, key, posix);
                }
            }

            // One name of a linked object (FP3.12): the attributes are the object's, so every name changes in the same step.
            await container.Gate.EnterWriteAsync(token).ConfigureAwait(false);
            try
            {
                Extent? changed = SetPosixLocked(container, key, posix);
                MemoryEntry? entry = _Store.GetEntryForWrite(container, key);
                if (changed != null && entry != null) _Store.MirrorAttributes(container, entry);
                return changed;
            }
            finally
            {
                container.Gate.ExitWrite();
            }
        }

        // The body of SetPosixAsync, with the key's stripe or the container's gate (write side) held.
        private Extent? SetPosixLocked(MemoryContainer container, string key, PosixAttributes posix)
        {
            MemoryEntry? entry = _Store.GetEntryForWrite(container, key);
            if (entry == null || entry.Metadata.ValueType != ValueTypeEnum.String) return null;
            DateTime now = _Store.Clock.UtcNow;
            PosixAttributes updated = (entry.Metadata.Posix ?? PosixAttributes.Defaults).Clone();
            updated.Mode = posix.Mode;
            updated.Uid = posix.Uid;
            updated.Gid = posix.Gid;
            updated.DosAttributes = posix.DosAttributes;
            if (posix.AccessedUtc.HasValue) updated.AccessedUtc = posix.AccessedUtc;
            if (posix.ModifiedUtc.HasValue) updated.ModifiedUtc = posix.ModifiedUtc;
            updated.ChangedUtc = now;
            if (!updated.BirthUtc.HasValue) updated.BirthUtc = entry.Metadata.CreatedUtc;
            entry.Metadata.Posix = PosixAttributes.NullIfDefault(updated);
            entry.Metadata.LastUpdateUtc = now;
            // The version is the change counter file clients revalidate against (FP1.6), as in Durable mode.
            entry.SetVersion(_Store.NextVersion());
            return entry.ToExtent();
        }

        /// <summary>
        /// Claim up to <paramref name="limit"/> expired entries for reclamation, earliest expiry first: tombstone
        /// them and release their counters. An entry whose stripe is busy is skipped (the equivalent of
        /// <c>SKIP LOCKED</c>), so concurrent claimers never claim the same entry.
        /// </summary>
        /// <param name="limit">Maximum extents to claim.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The claimed extents.</returns>
        public Task<IReadOnlyList<Extent>> ClaimExpiredAsync(int limit, CancellationToken token = default)
        {
            if (limit < 1) limit = 1;
            List<MemoryEntry> due = ExpiredEntries(null);
            due.Sort((a, b) => a.ExpiresAtMs.CompareTo(b.ExpiresAtMs));

            List<Extent> claimed = new List<Extent>();
            DateTime now = _Store.Clock.UtcNow;
            foreach (MemoryEntry entry in due)
            {
                if (claimed.Count >= limit) break;
                token.ThrowIfCancellationRequested();
                MemoryContainer? container = _Store.GetContainer(entry.ContainerId);
                if (container == null) continue;
                if (!_Store.TryLockKey(container, entry.Key, out MemoryKeyLock held)) continue;
                using (held)
                {
                    if (entry.Removed || !entry.IsExpiredAt(now)) continue;
                    if (container.IsVersioned())
                    {
                        // Expiry is a delete without a version ID (D2): the string stays as a noncurrent version under a
                        // delete marker, and a structured value is removed. Report it so the sweeper publishes the event.
                        Extent snapshot = entry.ToExtent();
                        if (_Store.DeleteEntry(container, entry, MemoryRemovalReasonEnum.Deleted))
                        {
                            snapshot.State = entry.Metadata.State == ExtentStateEnum.Noncurrent ? ExtentStateEnum.Noncurrent : ExtentStateEnum.Deleting;
                            claimed.Add(snapshot);
                        }
                        continue;
                    }
                    Extent? tomb = _Store.TombstoneEntry(container, entry);
                    if (tomb != null) claimed.Add(tomb);
                }
            }

            IReadOnlyList<Extent> list = claimed;
            return Task.FromResult(list);
        }

        /// <summary>
        /// Count entries whose expiry has passed but which have not been removed yet.
        /// </summary>
        /// <param name="containerId">Container identifier, or null for all containers.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Count.</returns>
        public Task<long> CountExpiredAsync(string? containerId, CancellationToken token = default)
        {
            return Task.FromResult((long)ExpiredEntries(containerId).Count);
        }

        /// <summary>
        /// List tombstoned extents, in identifier order.
        /// </summary>
        /// <param name="limit">Maximum rows to return.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Extents in the Deleting state.</returns>
        public Task<IReadOnlyList<Extent>> ListDeletingAsync(int limit, CancellationToken token = default)
        {
            if (limit < 1) limit = 1;
            IReadOnlyList<Extent> list = _Store.ListTombstones(limit);
            return Task.FromResult(list);
        }

        /// <summary>
        /// Count live (unexpired) extents, optionally within one container.
        /// </summary>
        /// <param name="containerId">Container identifier, or null for all containers.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Count.</returns>
        public async Task<long> CountActiveAsync(string? containerId, CancellationToken token = default)
        {
            List<MemoryContainer> containers = new List<MemoryContainer>();
            MemoryContainer? named = String.IsNullOrEmpty(containerId) ? null : _Store.GetContainer(containerId);
            if (named != null) containers.Add(named);
            else if (String.IsNullOrEmpty(containerId)) containers = _Store.GetContainers();

            long total = 0;
            foreach (MemoryContainer container in containers)
            {
                using (MemorySnapshotHold held = await _Store.EnterSnapshotAsync(container, token).ConfigureAwait(false))
                {
                    total += container.EntryCount;
                }
            }

            total -= ExpiredEntries(containerId).Count;
            return total < 0 ? 0 : total;
        }

        /// <inheritdoc />
        public Task<ExtentReplaceResult> ReplaceWithResultAsync(Extent newExtent, CancellationToken token = default)
        {
            return ReplaceWithResultAsync(newExtent, null, token);
        }

        /// <inheritdoc />
        public async Task<ExtentReplaceResult> ReplaceWithResultAsync(Extent newExtent, ObjectWriteCondition? condition, CancellationToken token)
        {
            if (newExtent == null) throw new ArgumentNullException(nameof(newExtent));
            MemoryContainer container = RequireContainer(newExtent.ContainerId);
            while (!_Store.IsLinkedName(container, newExtent.Key))
            {
                using (MemoryKeyLock held = await _Store.LockKeyAsync(container, newExtent.Key, token).ConfigureAwait(false))
                {
                    // A link made before the stripe was taken: the write goes through the gate below instead.
                    if (_Store.IsLinkedName(container, newExtent.Key)) continue;
                    RequirePresent(container);
                    return ReplaceLocked(container, newExtent, condition);
                }
            }

            // One name of a linked object (FP3.12): every name gets the new content in the same step, under the gate.
            await container.Gate.EnterWriteAsync(token).ConfigureAwait(false);
            try
            {
                RequirePresent(container);
                ExtentReplaceResult result = ReplaceLocked(container, newExtent, condition);
                MemoryEntry? written = _Store.GetEntryIncludingExpired(container, newExtent.Key);
                // The other names leave the old content in this same step, so it is reclaimed as for a single name.
                if (written != null) _Store.MirrorLinks(container, written);
                return result;
            }
            finally
            {
                container.Gate.ExitWrite();
            }
        }

        /// <inheritdoc />
        public Task<ExtentCurrentDeleteResult> DeleteCurrentAsync(string containerId, string key, bool liveOnly, bool alwaysMarker, CancellationToken token = default)
        {
            return DeleteCurrentAsync(containerId, key, liveOnly, alwaysMarker, null, token);
        }

        /// <inheritdoc />
        public async Task<ExtentCurrentDeleteResult> DeleteCurrentAsync(string containerId, string key, bool liveOnly, bool alwaysMarker, ObjectWriteCondition? condition, CancellationToken token)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (key == null) throw new ArgumentNullException(nameof(key));
            _Store.ShareModes?.Require(containerId, key, FileShareAccessEnum.Delete, ShareModeScope.Client);
            ExtentCurrentDeleteResult result = new ExtentCurrentDeleteResult();
            MemoryContainer? container = _Store.GetContainer(containerId);
            if (container == null)
            {
                if (condition != null && !condition.IsSatisfiedBy(null, 0)) throw new ConditionalWriteConflictException(key);
                return result;
            }

            while (true)
            {
                // One name of a linked object (FP3.12): only that name goes, under the gate; the content stays the other names'.
                if (_Store.IsLinkedName(container, key))
                {
                    await container.Gate.EnterWriteAsync(token).ConfigureAwait(false);
                    try
                    {
                        MemoryEntry? entry = _Store.GetEntryIncludingExpired(container, key);
                        RequireCondition(entry, key, condition);
                        if (entry != null && _Store.RemoveName(container, key))
                        {
                            result.Found = true;
                            result.Marker = NewestMarker(container, key);
                            return result;
                        }
                    }
                    finally
                    {
                        container.Gate.ExitWrite();
                    }
                }

                using (MemoryKeyLock held = await _Store.LockKeyAsync(container, key, token).ConfigureAwait(false))
                {
                    // A link made before the key was locked: the object has another name now, so it must not go with this one.
                    if (_Store.IsLinkedName(container, key)) continue;
                    return DeleteCurrentLocked(container, key, liveOnly, alwaysMarker, condition, result);
                }
            }
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<Extent>> PurgeVersionsAsync(string containerId, int limit, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (limit < 1) limit = 1;
            List<Extent> removed = new List<Extent>();
            MemoryContainer? container = _Store.GetContainer(containerId);
            if (container == null) return removed;
            foreach (MemoryVersion version in container.SnapshotAllVersions())
            {
                if (removed.Count >= limit) break;
                using (MemoryKeyLock held = await _Store.LockKeyAsync(container, version.Metadata.Key, token).ConfigureAwait(false))
                {
                    Extent? dropped = _Store.DropVersion(container, version, true);
                    if (dropped != null) removed.Add(dropped);
                }
            }

            return removed;
        }

        /// <inheritdoc />
        public async Task<Extent?> ReadVersionAsync(string containerId, string key, string versionId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (versionId == null) throw new ArgumentNullException(nameof(versionId));
            MemoryContainer? container = _Store.GetContainer(containerId);
            if (container == null) return null;

            using MemoryKeyLock held = await _Store.LockKeyReadAsync(container, key, token).ConfigureAwait(false);
            DateTime now = _Store.Clock.UtcNow;
            MemoryEntry live;
            bool hasLive = container.TryGetEntry(key, out live) && !live.Removed;
            if (hasLive && String.Equals(live.Metadata.VersionId, versionId, StringComparison.Ordinal))
            {
                if (live.IsExpiredAt(now)) return null;
                Extent current = live.ToExtent();
                current.IsLatest = true;
                return current;
            }

            List<MemoryVersion> chain = container.SnapshotVersions(key);
            for (int i = chain.Count - 1; i >= 0; i--)
            {
                MemoryVersion version = chain[i];
                if (!String.Equals(version.Metadata.VersionId, versionId, StringComparison.Ordinal)) continue;
                Extent found = VersionExtent(version);
                found.IsLatest = !hasLive && i == chain.Count - 1;
                return found;
            }

            return null;
        }

        /// <inheritdoc />
        public async Task<ObjectVersionEnumerationResult> EnumerateVersionsAsync(string containerId, ObjectVersionEnumerationQuery query, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (query == null) throw new ArgumentNullException(nameof(query));

            string prefix = query.Prefix ?? String.Empty;
            string delimiter = query.Delimiter ?? String.Empty;
            ObjectVersionEnumerationResult result = new ObjectVersionEnumerationResult
            {
                Prefix = query.Prefix,
                Delimiter = query.Delimiter,
                KeyMarker = query.KeyMarker,
                VersionIdMarker = query.VersionIdMarker,
                MaxResults = query.MaxResults
            };

            MemoryContainer? container = _Store.GetContainer(containerId);
            if (container == null) return result;

            string? skipUnder = null;
            if (delimiter.Length > 0 && !String.IsNullOrEmpty(query.KeyMarker)
                && query.KeyMarker.StartsWith(prefix, StringComparison.Ordinal)
                && query.KeyMarker.EndsWith(delimiter, StringComparison.Ordinal))
            {
                skipUnder = query.KeyMarker;
            }

            using MemorySnapshotHold held = await _Store.EnterSnapshotAsync(container, token).ConfigureAwait(false);
            DateTime now = _Store.Clock.UtcNow;
            string? lastPrefix = null;
            string? lastKey = null;
            string? lastVersionId = null;
            bool lastWasPrefix = false;
            int count = 0;

            foreach (string key in container.SnapshotVersionedKeys())
            {
                token.ThrowIfCancellationRequested();
                if (prefix.Length > 0 && !key.StartsWith(prefix, StringComparison.Ordinal)) continue;
                if (skipUnder != null && key.StartsWith(skipUnder, StringComparison.Ordinal)) continue;
                bool markerKey = false;
                if (!String.IsNullOrEmpty(query.KeyMarker))
                {
                    int cmp = PepperX.Core.DataTypes.RedisKeyComparer.Instance.Compare(key, query.KeyMarker);
                    if (cmp < 0) continue;
                    if (cmp == 0)
                    {
                        if (String.IsNullOrEmpty(query.VersionIdMarker)) continue;
                        markerKey = true;
                    }
                }

                string? common = null;
                if (delimiter.Length > 0)
                {
                    int at = key.IndexOf(delimiter, prefix.Length, StringComparison.Ordinal);
                    if (at >= 0) common = key.Substring(0, at + delimiter.Length);
                }

                if (common != null)
                {
                    if (String.Equals(common, lastPrefix, StringComparison.Ordinal)) continue;
                    if (count >= query.MaxResults)
                    {
                        Truncate(result, lastWasPrefix, lastPrefix, lastKey, lastVersionId);
                        return result;
                    }

                    result.CommonPrefixes.Add(common);
                    lastPrefix = common;
                    lastWasPrefix = true;
                    count++;
                    continue;
                }

                List<Extent> versions = KeyVersions(container, key, now);
                int start = 0;
                if (markerKey)
                {
                    // Start after the version ID marker; an unknown marker starts after the whole key.
                    start = versions.Count;
                    for (int i = 0; i < versions.Count; i++)
                    {
                        if (String.Equals(versions[i].VersionId, query.VersionIdMarker, StringComparison.Ordinal))
                        {
                            start = i + 1;
                            break;
                        }
                    }
                }

                for (int i = start; i < versions.Count; i++)
                {
                    if (count >= query.MaxResults)
                    {
                        Truncate(result, lastWasPrefix, lastPrefix, lastKey, lastVersionId);
                        return result;
                    }

                    Extent v = versions[i];
                    result.Versions.Add(ObjectVersion.FromExtent(v, v.IsLatest));
                    lastKey = v.Key;
                    lastVersionId = v.VersionId;
                    lastWasPrefix = false;
                    count++;
                }
            }

            return result;
        }

        /// <inheritdoc />
        public async Task<ExtentVersionDeleteResult> DeleteVersionAsync(string containerId, string key, string versionId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (versionId == null) throw new ArgumentNullException(nameof(versionId));
            ExtentVersionDeleteResult result = new ExtentVersionDeleteResult();
            MemoryContainer? container = _Store.GetContainer(containerId);
            if (container == null) return result;

            using (MemoryKeyLock held = await _Store.LockKeyAsync(container, key, token).ConfigureAwait(false))
            {
                DateTime now = _Store.Clock.UtcNow;
                MemoryEntry? live = _Store.GetEntryIncludingExpired(container, key);
                bool liveVisible = live != null && !live.IsExpiredAt(now);
                if (live != null && liveVisible && String.Equals(live.Metadata.VersionId, versionId, StringComparison.Ordinal))
                {
                    Extent? tomb = _Store.TombstoneEntry(container, live);
                    if (tomb == null) return result;
                    result.Found = true;
                    result.WasLatest = true;
                    result.Removed = tomb;
                    result.Promoted = _Store.PromoteNewestVersion(container, key);
                    return result;
                }

                List<MemoryVersion> chain = container.SnapshotVersions(key);
                for (int i = chain.Count - 1; i >= 0; i--)
                {
                    MemoryVersion version = chain[i];
                    if (!String.Equals(version.Metadata.VersionId, versionId, StringComparison.Ordinal)) continue;
                    bool latest = live == null && i == chain.Count - 1;
                    Extent? dropped = _Store.DropVersion(container, version, true);
                    if (dropped == null) return result;
                    result.Found = true;
                    result.WasLatest = latest;
                    result.Removed = dropped;
                    if (latest && version.IsDeleteMarker) result.Promoted = _Store.PromoteNewestVersion(container, key);
                    return result;
                }

                return result;
            }
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<Extent>> ClaimNoncurrentForRetentionAsync(string containerId, ContainerRetentionSettings retention, DateTime nowUtc, int limit, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (retention == null) throw new ArgumentNullException(nameof(retention));
            if (limit < 1) limit = 1;
            List<Extent> claimed = new List<Extent>();
            if (!retention.NoncurrentVersionExpirationDays.HasValue && !retention.NewerNoncurrentVersions.HasValue) return claimed;
            MemoryContainer? container = _Store.GetContainer(containerId);
            if (container == null) return claimed;

            DateTime? cutoff = retention.NoncurrentVersionExpirationDays.HasValue ? nowUtc.AddDays(-retention.NoncurrentVersionExpirationDays.Value) : (DateTime?)null;
            List<MemoryVersion> candidates = new List<MemoryVersion>();
            string? currentKey = null;
            List<MemoryVersion> keyVersions = new List<MemoryVersion>();
            List<MemoryVersion> all = container.SnapshotAllVersions();
            all.Add(null!);
            foreach (MemoryVersion? version in all)
            {
                if (version == null || !String.Equals(version.Metadata.Key, currentKey, StringComparison.Ordinal))
                {
                    // Rank one key's noncurrent versions newest first; both rules must agree when both are set (D4).
                    int rank = 0;
                    for (int i = keyVersions.Count - 1; i >= 0; i--)
                    {
                        MemoryVersion v = keyVersions[i];
                        rank++;
                        bool old = !cutoff.HasValue || (v.Metadata.NoncurrentSinceUtc.HasValue && v.Metadata.NoncurrentSinceUtc.Value <= cutoff.Value);
                        bool extra = !retention.NewerNoncurrentVersions.HasValue || rank > retention.NewerNoncurrentVersions.Value;
                        if (old && extra) candidates.Add(v);
                    }

                    keyVersions.Clear();
                    if (version == null) break;
                    currentKey = version.Metadata.Key;
                }

                if (!version.IsDeleteMarker) keyVersions.Add(version);
            }

            candidates.Sort((a, b) => Nullable.Compare(a.Metadata.NoncurrentSinceUtc, b.Metadata.NoncurrentSinceUtc));
            foreach (MemoryVersion version in candidates)
            {
                if (claimed.Count >= limit) break;
                token.ThrowIfCancellationRequested();
                if (!_Store.TryLockKey(container, version.Metadata.Key, out MemoryKeyLock held)) continue;
                using (held)
                {
                    Extent? dropped = _Store.DropVersion(container, version, true);
                    if (dropped != null) claimed.Add(dropped);
                }
            }

            await Task.CompletedTask.ConfigureAwait(false);
            return claimed;
        }

        /// <inheritdoc />
        public async Task<Extent?> UpdateNoncurrentLabelsAndTagsAsync(string containerId, string key, string versionId, List<string>? labels, Dictionary<string, string>? tags, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (versionId == null) throw new ArgumentNullException(nameof(versionId));
            MemoryContainer? container = _Store.GetContainer(containerId);
            if (container == null) return null;

            using (MemoryKeyLock held = await _Store.LockKeyAsync(container, key, token).ConfigureAwait(false))
            {
                foreach (MemoryVersion version in container.SnapshotVersions(key))
                {
                    if (version.Entry == null || version.Dropped) continue;
                    if (!String.Equals(version.Metadata.VersionId, versionId, StringComparison.Ordinal)) continue;
                    // A noncurrent entry is in no label or tag index, so its metadata changes in place.
                    if (labels != null) version.Metadata.Labels = new List<string>(labels);
                    if (tags != null) version.Metadata.Tags = new Dictionary<string, string>(tags);
                    version.Metadata.LastUpdateUtc = _Store.Clock.UtcNow;
                    return VersionExtent(version);
                }

                return null;
            }
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<Extent>> ClaimOrphanDeleteMarkersAsync(string containerId, int limit, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (limit < 1) limit = 1;
            List<Extent> removed = new List<Extent>();
            MemoryContainer? container = _Store.GetContainer(containerId);
            if (container == null) return removed;

            foreach (string key in container.SnapshotVersionedKeys())
            {
                if (removed.Count >= limit) break;
                token.ThrowIfCancellationRequested();
                if (!_Store.TryLockKey(container, key, out MemoryKeyLock held)) continue;
                using (held)
                {
                    MemoryEntry live;
                    if (container.TryGetEntry(key, out live)) continue;
                    List<MemoryVersion> chain = container.SnapshotVersions(key);
                    bool onlyMarkers = chain.Count > 0;
                    foreach (MemoryVersion v in chain) if (!v.IsDeleteMarker) onlyMarkers = false;
                    if (!onlyMarkers) continue;
                    foreach (MemoryVersion v in chain)
                    {
                        if (removed.Count >= limit) break;
                        Extent? dropped = _Store.DropVersion(container, v, false);
                        if (dropped != null) removed.Add(dropped);
                    }
                }
            }

            await Task.CompletedTask.ConfigureAwait(false);
            return removed;
        }

        #endregion

        #region Private-Methods

        // The body of a delete of a key that is its object's only name, with the key's stripe held.
        private ExtentCurrentDeleteResult DeleteCurrentLocked(MemoryContainer container, string key, bool liveOnly, bool alwaysMarker, ObjectWriteCondition? condition, ExtentCurrentDeleteResult result)
        {
            MemoryEntry? entry = _Store.GetEntryIncludingExpired(container, key);
            RequireCondition(entry, key, condition);
            if (!container.IsVersioned())
            {
                if (entry == null) return result;
                if (liveOnly && _Store.ExpireIfDue(container, entry)) return result;
                return RemoveOrUnlink(container, entry, result);
            }

            bool markerAdded = false;
            if (entry != null && liveOnly && _Store.ExpireIfDue(container, entry))
            {
                // Expiry is itself a delete without a version ID: it already left a marker (D2).
                markerAdded = true;
                entry = null;
            }

            if (entry != null && _Store.DeleteEntry(container, entry, MemoryRemovalReasonEnum.Deleted))
            {
                result.Found = true;
                markerAdded = true;
                if (entry.Metadata.State == ExtentStateEnum.Noncurrent) result.Noncurrent = entry.ToExtent();
            }

            if (markerAdded)
            {
                result.Marker = NewestMarker(container, key);
            }
            else if (alwaysMarker)
            {
                result.Marker = _Store.AddDeleteMarker(container, key);
            }

            return result;
        }

        // The body of a replace, with the key's stripe or the container's gate (write side) held.
        private ExtentReplaceResult ReplaceLocked(MemoryContainer container, Extent newExtent, ObjectWriteCondition? condition)
        {
            // FP6.8: new content is a write. A metadata update rewrites the row with the content it has.
            if (!newExtent.RewritesCurrentVersion) _Store.ShareModes?.Require(container.Id, newExtent.Key, FileShareAccessEnum.Write, ShareModeScope.Client);
            ExtentReplaceResult result = new ExtentReplaceResult();
            MemoryEntry? old = _Store.GetEntryIncludingExpired(container, newExtent.Key);

            // S13.1: a conditional write commits only if the key's live current entry is still the one its condition
            // was evaluated against (or there still is none), checked under the key's stripe lock.
            RequireCondition(old, newExtent.Key, condition);
            result.Replaced = old != null;
            AssignIdentity(container, newExtent, old);
            ResolveMemoryPieces(newExtent);

            // A new extent marked RewritesCurrentVersion with the current version's ID rewrites that version in place (a metadata update
            // keeps the version ID): the old entry is replaced outright, nothing becomes noncurrent.
            bool sameVersion = container.IsVersioned()
                && old != null
                && !old.IsExpiredAt(_Store.Clock.UtcNow)
                && newExtent.RewritesCurrentVersion
                && String.Equals(old.Metadata.VersionId, newExtent.VersionId, StringComparison.Ordinal);
            if (!container.IsVersioned() || sameVersion)
            {
                MemoryEntry entry = Insert(container, newExtent, old, sameVersion);
                CopyBack(entry, newExtent);
                ReleaseDataRecords(newExtent);
                if (old != null) result.ReclaimedIds.Add(old.ExtentId);
                return result;
            }

            // Versioned (V2, D10): the old value, string or structured, stays as a noncurrent version; a suspended
            // container's null version is replaced outright.
            MemoryEntry prepared = Prepare(newExtent);
            if (old != null)
            {
                _Store.SupersedeEntry(container, old, true);
                if (old.Metadata.State == ExtentStateEnum.Noncurrent) result.Noncurrent = old.ToExtent();
            }

            _Store.CommitEntry(container, prepared);
            CopyBack(prepared, newExtent);
            ReleaseDataRecords(newExtent);
            return result;
        }

        private Extent? ReadById(string id)
        {
            MemoryEntry? entry = _Store.GetEntryById(id);
            if (entry != null && !entry.Removed) return entry.ToExtent();
            MemoryVersion? version = _Store.GetVersionById(id);
            if (version != null && !version.Dropped) return VersionExtent(version);
            return _Store.GetTombstone(id) ?? _Store.Unlinked.GetRowById(id);
        }

        /// <summary>
        /// S13.1: throw <see cref="ConditionalWriteConflictException"/> unless the key's live current entry (an expired one
        /// counts as none) satisfies the condition. The caller holds the key's stripe lock.
        /// </summary>
        private void RequireCondition(MemoryEntry? entry, string key, ObjectWriteCondition? condition)
        {
            if (condition == null) return;
            bool live = entry != null && !entry.Removed && !entry.IsExpiredAt(_Store.Clock.UtcNow);
            if (!condition.IsSatisfiedBy(live ? entry!.ExtentId : null, live ? entry!.Version : 0)) throw new ConditionalWriteConflictException(key);
        }

        private MemoryEntry Prepare(Extent extent)
        {
            Extent metadata = MemoryStore.CopyExtent(extent);
            metadata.State = ExtentStateEnum.Active;
            long objectBytes = metadata.MetadataObjectJson?.LongLength ?? 0;
            MemoryValue value;
            MemoryPayloadRecord record;
            if (extent.ValueType == ValueTypeEnum.String)
            {
                if (_Store.TryGetPayloadRecord(extent.StorageLocation, out record) && record.Header != null)
                {
                    value = new MemoryStringValue(record);
                    objectBytes = record.ObjectBytes;
                }
                else if (metadata.ContentForm == ContentFormEnum.Inline)
                {
                    // FP4.1: content written through the file data path reads the same over RESP as over any protocol.
                    byte[] inline = metadata.InlineContent ?? Array.Empty<byte>();
                    MemoryPayload held = MemoryPayload.Adopt(inline);
                    value = new MemoryStringValue(inline.LongLength, 0, inline.Length > 0 ? new MemoryPayload[] { held } : null, () => held);
                }
                else if (metadata.ContentForm == ContentFormEnum.Pieces)
                {
                    Extent pieces = metadata;
                    // A hole takes no memory, and a piece keeps the whole payload it reads from: each payload is charged once, in full,
                    // among the versions, links, and copies that hold it.
                    value = new MemoryStringValue(extent.SizeBytes, pieces.StoredPieces?.Count ?? 0, MemoryStore.PayloadsOf(pieces.StoredPieces), () => Materialize(pieces));
                }
                else
                {
                    value = new MemoryStringValue(extent.SizeBytes);
                }
            }
            else
            {
                value = EmptyValue(extent.ValueType);
            }

            MemoryEntry entry = _Store.PrepareEntry(metadata, value, objectBytes, 0);

            // A piece list has no whole-object digest: its entity tag is its object ID and change counter (FP1.3), unless its
            // writer set one to keep (FP2.5, FP2.6, FP2.7).
            if (metadata.ContentForm == ContentFormEnum.Pieces && !extent.ExplicitEtag) metadata.Etag = Helpers.ContentEtag.For(metadata.ObjectId, entry.Version);
            return entry;
        }

        // FP4.1: the bytes of a piece list, holes as zeros, for the engine's commands (RESP GET, GETRANGE, APPEND and the rest),
        // which read a payload. Built on each use from the pieces' immutable payloads.
        private static MemoryPayload Materialize(Extent extent)
        {
            if (extent.SizeBytes > Array.MaxLength) throw new InsufficientStorageException("Key '" + PepperX.Core.DataTypes.RedisKeyCodec.Display(extent.Key) + "' is too large to read as one value.");
            byte[] bytes = new byte[extent.SizeBytes];
            if (extent.StoredPieces != null)
            {
                foreach (ContentPiece piece in extent.StoredPieces)
                {
                    if (piece.MemorySource == null || piece.ObjectOffset >= bytes.LongLength) continue;
                    long take = Math.Min(piece.Length, bytes.LongLength - piece.ObjectOffset);
                    piece.MemorySource.Read(piece.ExtentOffset, bytes.AsSpan((int)piece.ObjectOffset, (int)take));
                }
            }
            return MemoryPayload.Adopt(bytes);
        }

        // FP1.8: in memory a piece holds the immutable payload it reads, so no file needs keeping for it. The payload of a
        // data extent written for the commit, or of the version a piece reads from, is taken before that record can go.
        private void ResolveMemoryPieces(Extent extent)
        {
            if (extent.ContentForm != ContentFormEnum.Pieces || extent.CommitPieces == null) return;
            List<ContentPiece> pieces = new List<ContentPiece>(extent.CommitPieces.Count);
            foreach (ContentPiece piece in extent.CommitPieces)
            {
                ContentPiece resolved = piece.Clone();
                if (resolved.MemorySource == null)
                {
                    MemoryPayload? payload = _Store.TryGetPayloadRecord(resolved.StorageLocation, out MemoryPayloadRecord record) ? record.Payload : EntryPayload(resolved.StorageLocation);
                    if (payload == null)
                        throw new ConcurrentModificationException("The bytes of a piece of key '" + PepperX.Core.DataTypes.RedisKeyCodec.Display(extent.Key) + "' are gone; retry the operation.");
                    resolved.MemorySource = payload;
                }
                pieces.Add(resolved);
            }
            extent.StoredPieces = pieces;
        }

        // The payload of a value that has no record of its own: one a data type command wrote, or a hard link's other name. It
        // lives in its entry, found by the extent ID in the location. The caller has checked, under the key's lock, that the
        // version its pieces were made from is still current.
        private MemoryPayload? EntryPayload(string location)
        {
            MemoryEntry? entry = _Store.GetReadableEntryById(location.Substring(location.LastIndexOf('/') + 1));
            if (entry == null || !String.Equals(entry.Metadata.StorageLocation, location, StringComparison.Ordinal)) return null;
            MemoryStringValue? text = entry.Value as MemoryStringValue;
            return text == null || text.ContentBacked ? null : text.Payload;
        }

        // The data extents' bytes now belong to the version that holds them: their staged records go.
        private void ReleaseDataRecords(Extent extent)
        {
            if (extent.CommitDataExtents == null) return;
            foreach (Extent data in extent.CommitDataExtents) _Store.RemovePayloadRecord(data.StorageLocation);
        }

        // A new value of a key keeps the key's object ID and, unless its writer set them, the object's attributes and birth
        // time (archive/FILE_PROTOCOLS_PLAN.md, "Identity", "Attributes"). Caller holds the key's stripe.
        private void AssignIdentity(MemoryContainer container, Extent extent, MemoryEntry? old)
        {
            // As in Durable mode, the replaced value's attributes and birth time carry over even when the writer already knows the
            // object ID (a content commit names it), so a range write keeps a chmod and the birth time.
            if (old != null) extent.InheritFrom(old.Metadata);
            if (extent.ObjectId > 0) return;
            extent.ObjectId = _Store.ResolveObjectId(container, extent.Key);
        }

        private static void CopyBack(MemoryEntry entry, Extent extent)
        {
            extent.Version = entry.Version;
            extent.ObjectId = entry.Metadata.ObjectId;
            extent.VersionId = entry.Metadata.VersionId;
            extent.VersionSequence = entry.Metadata.VersionSequence;
        }

        private static Extent? NewestMarker(MemoryContainer container, string key)
        {
            List<MemoryVersion> chain = container.SnapshotVersions(key);
            if (chain.Count == 0) return null;
            MemoryVersion newest = chain[chain.Count - 1];
            return newest.IsDeleteMarker ? MemoryStore.CopyExtent(newest.Metadata) : null;
        }

        private static Extent VersionExtent(MemoryVersion version)
        {
            if (version.Entry != null)
            {
                Extent noncurrent = version.Entry.ToExtent();
                noncurrent.State = ExtentStateEnum.Noncurrent;
                return noncurrent;
            }

            return MemoryStore.CopyExtent(version.Metadata);
        }

        private static List<Extent> KeyVersions(MemoryContainer container, string key, DateTime now)
        {
            List<Extent> versions = new List<Extent>();
            MemoryEntry live;
            bool hasLive = container.TryGetEntry(key, out live) && !live.Removed && !live.IsExpiredAt(now);
            if (hasLive)
            {
                Extent current = live.ToExtent();
                current.IsLatest = true;
                versions.Add(current);
            }

            List<MemoryVersion> chain = container.SnapshotVersions(key);
            for (int i = chain.Count - 1; i >= 0; i--)
            {
                Extent v = VersionExtent(chain[i]);
                v.IsLatest = !hasLive && i == chain.Count - 1;
                versions.Add(v);
            }

            return versions;
        }

        private static void Truncate(ObjectVersionEnumerationResult result, bool lastWasPrefix, string? lastPrefix, string? lastKey, string? lastVersionId)
        {
            result.IsTruncated = true;
            result.NextKeyMarker = lastWasPrefix ? lastPrefix : lastKey;
            result.NextVersionIdMarker = lastWasPrefix ? null : lastVersionId;
        }

        private MemoryContainer RequireContainer(string containerId)
        {
            MemoryContainer? container = _Store.GetContainer(containerId);
            if (container == null) throw NoSuchContainer(containerId);
            return container;
        }

        // The wait for a script or EXEC can be long enough for the container to be deleted ahead of this caller.
        private static void RequirePresent(MemoryContainer container)
        {
            if (container.Removed) throw NoSuchContainer(container.Id);
        }

        private static PepperXException NoSuchContainer(string containerId)
        {
            return new PepperXException(ApiErrorEnum.NotFound, 404, "Container '" + containerId + "' does not exist.");
        }

        private MemoryEntry Insert(MemoryContainer container, Extent extent, MemoryEntry? replacing, bool keepVersionId = false)
        {
            MemoryEntry entry = Prepare(extent);
            if (replacing != null)
            {
                MemoryRemovalReasonEnum reason = replacing.IsExpiredAt(_Store.Clock.UtcNow) ? MemoryRemovalReasonEnum.Expired : MemoryRemovalReasonEnum.Deleted;
                _Store.TombstoneEntry(container, replacing, reason, true);
            }

            _Store.CommitEntry(container, entry, keepVersionId);
            return entry;
        }

        private static MemoryValue EmptyValue(ValueTypeEnum valueType)
        {
            switch (valueType)
            {
                case ValueTypeEnum.Hash:
                    return new MemoryHashValue();
                case ValueTypeEnum.List:
                    return new MemoryListValue();
                case ValueTypeEnum.Set:
                    return new MemorySetValue();
                case ValueTypeEnum.SortedSet:
                    return new MemorySortedSetValue();
                case ValueTypeEnum.Stream:
                    return new MemoryStreamValue();
                case ValueTypeEnum.Json:
                    return new MemoryJsonValue();
                case ValueTypeEnum.TimeSeries:
                    return new MemoryTimeSeriesValue();
                case ValueTypeEnum.VectorSet:
                    return new MemoryVectorSetValue();
                case ValueTypeEnum.BloomFilter:
                case ValueTypeEnum.CuckooFilter:
                case ValueTypeEnum.CountMinSketch:
                case ValueTypeEnum.TopK:
                case ValueTypeEnum.TDigest:
                    return new MemorySketchValue(valueType);
                default:
                    return new MemoryStringValue(0);
            }
        }

        private List<MemoryContainer> ResolveScope(string? containerId, EnumerationQuery query)
        {
            List<MemoryContainer> scope = new List<MemoryContainer>();
            if (!String.IsNullOrEmpty(containerId))
            {
                MemoryContainer? one = _Store.GetContainer(containerId);
                if (one != null) scope.Add(one);
                return scope;
            }

            if (query.Containers != null && query.Containers.Count > 0)
            {
                HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (string name in query.Containers)
                {
                    MemoryContainer? named = name == null ? null : _Store.GetContainerByName(name);
                    if (named != null && seen.Add(named.Id)) scope.Add(named);
                }
                return scope;
            }

            return _Store.GetContainers();
        }

        private static List<MemoryEntry> Candidates(MemoryContainer container, EnumerationQuery query, bool wantKeyOrder, out bool presorted)
        {
            presorted = false;
            if (!query.CaseInsensitive && query.Labels != null && query.Labels.Count > 0)
            {
                string rarest = query.Labels[0];
                int best = Int32.MaxValue;
                foreach (string label in query.Labels)
                {
                    if (label == null) continue;
                    int count = container.CountByLabel(label);
                    if (count < best)
                    {
                        best = count;
                        rarest = label;
                    }
                }
                return rarest == null ? new List<MemoryEntry>() : container.SnapshotByLabel(rarest);
            }

            if (!query.CaseInsensitive && query.Tags != null && query.Tags.Count > 0)
            {
                string? rarest = null;
                int best = Int32.MaxValue;
                foreach (string tagKey in query.Tags.Keys)
                {
                    int count = container.CountByTagKey(tagKey);
                    if (count < best)
                    {
                        best = count;
                        rarest = tagKey;
                    }
                }
                return rarest == null ? new List<MemoryEntry>() : container.SnapshotByTagKey(rarest);
            }

            if (wantKeyOrder)
            {
                presorted = true;
                return container.SnapshotByKey();
            }

            return container.SnapshotEntries();
        }

        private static void AddMatches(MemoryContainer container, EnumerationQuery query, QueryFilter filter, bool keyOrdered, DateTime? liveAt, List<MemoryEntry> matched, out bool presorted)
        {
            foreach (MemoryEntry entry in Candidates(container, query, keyOrdered, out presorted))
            {
                // A key that a write is replacing at this moment is listed: its entry leaves the index only with the new one in place.
                if (entry.Removed && !entry.Superseded) continue;
                if (liveAt.HasValue && entry.IsExpiredAt(liveAt.Value)) continue;
                if (filter.Matches(entry)) matched.Add(entry);
            }
        }

        private async Task<Extent> CopyAsync(MemoryEntry entry, CancellationToken token)
        {
            MemoryContainer? container = _Store.GetContainer(entry.ContainerId);
            if (container == null) return entry.ToExtent();
            using (MemoryKeyLock held = await _Store.LockKeyReadAsync(container, entry.Key, token).ConfigureAwait(false))
            {
                return entry.ToExtent();
            }
        }

        private static Comparison<MemoryEntry> Comparer(EnumerationOrderEnum ordering)
        {
            switch (ordering)
            {
                case EnumerationOrderEnum.CreatedAscending:
                    return (a, b) => String.CompareOrdinal(a.ExtentId, b.ExtentId);
                case EnumerationOrderEnum.KeyAscending:
                    return (a, b) =>
                    {
                        int c = RedisKeyComparer.Instance.Compare(a.Key, b.Key);
                        return c != 0 ? c : String.CompareOrdinal(a.ExtentId, b.ExtentId);
                    };
                case EnumerationOrderEnum.KeyDescending:
                    return (a, b) =>
                    {
                        int c = RedisKeyComparer.Instance.Compare(b.Key, a.Key);
                        return c != 0 ? c : String.CompareOrdinal(b.ExtentId, a.ExtentId);
                    };
                default:
                    return (a, b) => String.CompareOrdinal(b.ExtentId, a.ExtentId);
            }
        }

        private List<MemoryEntry> ExpiredEntries(string? containerId)
        {
            List<MemoryEntry> all = new List<MemoryEntry>();
            _Store.Expiring.CopyTo(all);
            DateTime now = _Store.Clock.UtcNow;
            List<MemoryEntry> due = new List<MemoryEntry>();
            foreach (MemoryEntry entry in all)
            {
                if (entry.Removed || !entry.IsExpiredAt(now)) continue;
                if (!String.IsNullOrEmpty(containerId) && !String.Equals(entry.ContainerId, containerId, StringComparison.Ordinal)) continue;
                due.Add(entry);
            }

            return due;
        }

        private static bool ConditionMet(ExpiryConditionEnum condition, DateTime? current, DateTime? requested)
        {
            switch (condition)
            {
                case ExpiryConditionEnum.IfNoExpiry:
                    return !current.HasValue;
                case ExpiryConditionEnum.IfHasExpiry:
                    return current.HasValue;
                case ExpiryConditionEnum.IfGreater:
                    // No current expiry is an infinite TTL: nothing is greater, so GT never applies to it.
                    if (!current.HasValue) return false;
                    if (!requested.HasValue) return true;
                    return requested.Value > current.Value;
                case ExpiryConditionEnum.IfLess:
                    // No current expiry is an infinite TTL: any finite expiry is less.
                    if (!requested.HasValue) return false;
                    if (!current.HasValue) return true;
                    return requested.Value < current.Value;
                default:
                    return true;
            }
        }

        #endregion

        #region Private-Classes

        private sealed class QueryFilter
        {
            private readonly EnumerationQuery _Query;
            private readonly List<string>? _Labels;
            private readonly List<KeyValuePair<string, string>>? _Tags;
            private readonly HashSet<ValueTypeEnum>? _Types;

            public QueryFilter(EnumerationQuery query)
            {
                _Query = query;
                bool ci = query.CaseInsensitive;
                if (query.Labels != null && query.Labels.Count > 0)
                {
                    _Labels = new List<string>();
                    foreach (string label in query.Labels) _Labels.Add(ci ? (label ?? String.Empty).ToLowerInvariant() : (label ?? String.Empty));
                }

                if (query.Tags != null && query.Tags.Count > 0)
                {
                    _Tags = new List<KeyValuePair<string, string>>();
                    foreach (KeyValuePair<string, string> tag in query.Tags)
                        _Tags.Add(new KeyValuePair<string, string>(ci ? tag.Key.ToLowerInvariant() : tag.Key, ci ? (tag.Value ?? String.Empty).ToLowerInvariant() : (tag.Value ?? String.Empty)));
                }

                if (query.ValueTypes != null && query.ValueTypes.Count > 0) _Types = new HashSet<ValueTypeEnum>(query.ValueTypes);
            }

            public bool Matches(MemoryEntry entry)
            {
                Extent m = entry.Metadata;
                if (!String.IsNullOrEmpty(_Query.Prefix) && !entry.Key.StartsWith(_Query.Prefix, StringComparison.Ordinal)) return false;
                if (!String.IsNullOrEmpty(_Query.Suffix) && !entry.Key.EndsWith(_Query.Suffix, StringComparison.Ordinal)) return false;
                if (_Query.KeyAfter != null && RedisKeyComparer.Instance.Compare(entry.Key, _Query.KeyAfter) <= 0) return false;
                if (_Query.KeyAtOrAfter != null && RedisKeyComparer.Instance.Compare(entry.Key, _Query.KeyAtOrAfter) < 0) return false;
                if (_Query.CreatedAfterUtc.HasValue && !(m.CreatedUtc > _Query.CreatedAfterUtc.Value)) return false;
                if (_Query.CreatedBeforeUtc.HasValue && !(m.CreatedUtc < _Query.CreatedBeforeUtc.Value)) return false;
                if (_Types != null && !_Types.Contains(entry.ValueType)) return false;
                if (_Labels != null && !LabelsMatch(m.Labels)) return false;
                if (_Tags != null && !TagsMatch(m.Tags)) return false;
                return true;
            }

            private bool LabelsMatch(List<string> labels)
            {
                // PostgreSQL: COUNT(DISTINCT label) over labels in the requested set must equal the number of
                // requested labels (duplicates in the request therefore never match).
                bool ci = _Query.CaseInsensitive;
                HashSet<string> wanted = new HashSet<string>(_Labels!, StringComparer.Ordinal);
                HashSet<string> found = new HashSet<string>(StringComparer.Ordinal);
                foreach (string label in labels)
                {
                    string candidate = ci ? label.ToLowerInvariant() : label;
                    if (wanted.Contains(candidate)) found.Add(candidate);
                }

                return found.Count == _Labels!.Count;
            }

            private bool TagsMatch(Dictionary<string, string> tags)
            {
                // PostgreSQL: COUNT(DISTINCT tag_key) over tags matching any requested (key, value) pair must equal
                // the number of requested tags.
                bool ci = _Query.CaseInsensitive;
                HashSet<string> found = new HashSet<string>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, string> tag in tags)
                {
                    string k = ci ? tag.Key.ToLowerInvariant() : tag.Key;
                    string v = ci ? (tag.Value ?? String.Empty).ToLowerInvariant() : (tag.Value ?? String.Empty);
                    foreach (KeyValuePair<string, string> want in _Tags!)
                    {
                        if (String.Equals(want.Key, k, StringComparison.Ordinal) && String.Equals(want.Value, v, StringComparison.Ordinal))
                        {
                            found.Add(k);
                            break;
                        }
                    }
                }

                return found.Count == _Tags!.Count;
            }
        }

        #endregion
    }
}
