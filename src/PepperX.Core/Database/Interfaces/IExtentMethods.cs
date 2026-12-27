namespace PepperX.Core.Database.Interfaces
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;

    /// <summary>
    /// Data access for extents. Implementations maintain container counters transactionally: creation
    /// increments them, tombstoning decrements them, replacement adjusts the byte delta, and purging (pure
    /// cleanup) does not change them.
    /// </summary>
    public interface IExtentMethods
    {
        /// <summary>
        /// Create an extent together with its labels and tags, and increment the container counters, in a
        /// single transaction. Fails if a live extent already exists for the same container and key; an
        /// expired-but-unswept extent under the key is tombstoned in the same transaction instead.
        /// </summary>
        /// <param name="extent">Extent to create, with labels and tags populated.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The created extent.</returns>
        Task<Extent> CreateAsync(Extent extent, CancellationToken token = default);

        /// <summary>
        /// Read the live extent for a container and key, with labels and tags hydrated. An active extent whose
        /// expiry has passed (by the database clock) is not live and is not returned.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Object key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The active extent, or null if none.</returns>
        Task<Extent?> ReadActiveAsync(string containerId, string key, CancellationToken token = default);

        /// <summary>
        /// Read the live extent for a container and key as <see cref="ReadActiveAsync"/> does, but without its labels,
        /// tags, user metadata, or parts, which a driver may leave empty (S31.4: a conditional write needs only the row's
        /// identity, change counter, and entity tag). The default implementation is <see cref="ReadActiveAsync"/>.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Object key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The active extent, or null if none.</returns>
        Task<Extent?> ReadActiveRowAsync(string containerId, string key, CancellationToken token = default)
        {
            return ReadActiveAsync(containerId, key, token);
        }

        /// <summary>
        /// Refuse an access to an object that another client has open over NFS or SMB without sharing it (archive/FILE_PROTOCOLS_PLAN.md FP6.8). Costs
        /// nothing when <see cref="Extent.ShareDenied"/>, which the read of the row filled in, says that no open denies it.
        /// </summary>
        /// <param name="extent">Row, as it was read.</param>
        /// <param name="access">The access.</param>
        /// <param name="client">The client whose own opens do not count, or empty.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ShareModeConflictException">An open does not share it.</exception>
        Task RequireShareAsync(Extent extent, FileShareAccessEnum access, string client, CancellationToken token = default);

        /// <summary>
        /// Read an extent by identifier, with labels and tags hydrated, regardless of state.
        /// </summary>
        /// <param name="id">Extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The extent, or null if not found.</returns>
        Task<Extent?> ReadByIdAsync(string id, CancellationToken token = default);

        /// <summary>
        /// Determine whether a live (active, unexpired) extent exists for a container and key.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Object key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if an active extent exists.</returns>
        Task<bool> ExistsActiveAsync(string containerId, string key, CancellationToken token = default);

        /// <summary>
        /// Transition the active extent for a container and key to the Deleting state and decrement container
        /// counters, in a single transaction.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Object key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The tombstoned extent, or null if there was no active extent.</returns>
        Task<Extent?> MarkDeletingAsync(string containerId, string key, CancellationToken token = default);

        /// <summary>
        /// Transition the active extent for a container and key to the Deleting state and decrement container
        /// counters, in a single transaction. With <paramref name="liveOnly"/>, an expired-but-unswept extent is
        /// left for the sweeper and the call returns null, so a client delete of an expired key reports that
        /// the key did not exist.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Object key.</param>
        /// <param name="liveOnly">When true, only an unexpired extent is tombstoned.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The tombstoned extent, or null if there was none.</returns>
        Task<Extent?> MarkDeletingAsync(string containerId, string key, bool liveOnly, CancellationToken token = default);

        /// <summary>
        /// Create a new active extent, tombstone any existing active extent for the same container and key,
        /// and adjust the container byte counter, in a single transaction (atomic replace).
        /// </summary>
        /// <param name="newExtent">New extent, with labels and tags populated.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The identifier of the tombstoned prior extent, or null if there was none.</returns>
        Task<string?> ReplaceAsync(Extent newExtent, CancellationToken token = default);

        /// <summary>
        /// Create a new current extent for a key and supersede the key's prior rows in one transaction, honoring the
        /// container's versioning state (S3_VERSIONING_PLAN.md Model): unversioned, the prior current row is
        /// tombstoned exactly as <see cref="ReplaceAsync"/> does; enabled, a prior current string becomes
        /// <c>Noncurrent</c> and the new row gets a generated version ID; suspended, the new row is the <c>null</c>
        /// version and any existing <c>null</c> version of the key (current, noncurrent, or marker) is replaced. The
        /// new extent's <see cref="Extent.VersionId"/> and <see cref="Extent.VersionSequence"/> are set on return. The
        /// default implementation wraps <see cref="ReplaceAsync"/>, which is correct for a driver without versioning.
        /// </summary>
        /// <param name="newExtent">New extent, with labels and tags populated.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What happened to the prior rows. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="newExtent"/> is null.</exception>
        async Task<ExtentReplaceResult> ReplaceWithResultAsync(Extent newExtent, CancellationToken token = default)
        {
            if (newExtent == null) throw new ArgumentNullException(nameof(newExtent));
            string? oldId = await ReplaceAsync(newExtent, token).ConfigureAwait(false);
            ExtentReplaceResult result = new ExtentReplaceResult { Replaced = oldId != null };
            if (oldId != null) result.ReclaimedIds.Add(oldId);
            return result;
        }

        /// <summary>
        /// <see cref="ReplaceWithResultAsync(Extent, CancellationToken)"/> with a compare-and-write condition
        /// (S3_IMPROVEMENTS_PLAN.md S13.1), checked under the key lock in the same transaction as the replace: when the
        /// key's live current object no longer satisfies <paramref name="condition"/>, nothing changes and
        /// <see cref="PepperX.Core.Exceptions.ConditionalWriteConflictException"/> is thrown. With a null condition this
        /// is the unconditional replace. The default implementation supports only a null condition.
        /// </summary>
        /// <param name="newExtent">New extent, with labels and tags populated.</param>
        /// <param name="condition">Condition, or null for none.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What happened to the prior rows. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="newExtent"/> is null.</exception>
        /// <exception cref="PepperX.Core.Exceptions.ConditionalWriteConflictException">The condition does not hold.</exception>
        /// <exception cref="NotSupportedException">A condition was given to a driver without conditional writes.</exception>
        Task<ExtentReplaceResult> ReplaceWithResultAsync(Extent newExtent, ObjectWriteCondition? condition, CancellationToken token)
        {
            if (condition != null) throw new NotSupportedException("Conditional writes are not supported by this metadata driver.");
            return ReplaceWithResultAsync(newExtent, token);
        }

        /// <summary>
        /// <see cref="DeleteCurrentAsync(string, string, bool, bool, CancellationToken)"/> with a compare-and-delete
        /// condition (S3_IMPROVEMENTS_PLAN.md S13.3, <c>DeleteObject</c> with <c>If-Match</c>), checked under the key lock
        /// in the same transaction as the delete: when the key's live current object no longer satisfies
        /// <paramref name="condition"/>, nothing changes (no delete marker either) and
        /// <see cref="PepperX.Core.Exceptions.ConditionalWriteConflictException"/> is thrown. With a null condition this is
        /// the unconditional delete. The default implementation supports only a null condition.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Object key.</param>
        /// <param name="liveOnly">As for the unconditional delete.</param>
        /// <param name="alwaysMarker">As for the unconditional delete.</param>
        /// <param name="condition">Condition, or null for none.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What the delete did. Never null.</returns>
        /// <exception cref="PepperX.Core.Exceptions.ConditionalWriteConflictException">The condition does not hold.</exception>
        /// <exception cref="NotSupportedException">A condition was given to a driver without conditional deletes.</exception>
        Task<ExtentCurrentDeleteResult> DeleteCurrentAsync(string containerId, string key, bool liveOnly, bool alwaysMarker, ObjectWriteCondition? condition, CancellationToken token)
        {
            if (condition != null) throw new NotSupportedException("Conditional deletes are not supported by this metadata driver.");
            return DeleteCurrentAsync(containerId, key, liveOnly, alwaysMarker, token);
        }

        /// <summary>
        /// Delete a key without a version ID, honoring the container's versioning state (D2): unversioned, the current
        /// row is tombstoned exactly as <see cref="MarkDeletingAsync(string, string, bool, CancellationToken)"/>
        /// does; versioned, a current string becomes <c>Noncurrent</c>, a current structured value is tombstoned, and
        /// a delete marker is added (version ID generated when enabled, <c>null</c> replacing any existing <c>null</c>
        /// version when suspended). The default implementation wraps <c>MarkDeletingAsync</c>, which is correct for a
        /// driver without versioning.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Object key.</param>
        /// <param name="liveOnly">When true, an expired-but-unswept current row is left for the sweeper and does not count
        /// as found.</param>
        /// <param name="alwaysMarker">Versioned containers only: add a delete marker even when the key has no current
        /// object (Amazon S3 <c>DeleteObject</c>); otherwise a marker is added only when a current object was
        /// removed (RESP <c>DEL</c>).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What the delete did. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="containerId"/> or <paramref name="key"/> is null.</exception>
        async Task<ExtentCurrentDeleteResult> DeleteCurrentAsync(string containerId, string key, bool liveOnly, bool alwaysMarker, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (key == null) throw new ArgumentNullException(nameof(key));
            ExtentCurrentDeleteResult result = new ExtentCurrentDeleteResult();
            Extent? tomb = await MarkDeletingAsync(containerId, key, liveOnly, token).ConfigureAwait(false);
            if (tomb == null) return result;
            result.Found = true;
            result.Reclaimed.Add(tomb);
            return result;
        }

        /// <summary>
        /// Remove up to <paramref name="limit"/> noncurrent versions and delete markers of a container (container
        /// deletion): noncurrent rows move to <c>Deleting</c> and are returned for the caller to reclaim; markers are
        /// removed outright; the versioning counters are released. The default implementation removes nothing, which is
        /// correct for a driver without versioning.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="limit">Maximum rows to remove. At least 1.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows removed (noncurrent rows in <c>Deleting</c> state, markers in <c>DeleteMarker</c> state). Never
        /// null; empty when nothing is left.</returns>
        Task<IReadOnlyList<Extent>> PurgeVersionsAsync(string containerId, int limit, CancellationToken token = default)
        {
            IReadOnlyList<Extent> none = Array.Empty<Extent>();
            return Task.FromResult(none);
        }

        /// <summary>
        /// Tombstone an active extent, by row identifier, whose container no longer exists. Such a row has no name to reach
        /// it by: a write that committed just before its container was deleted leaves it, and the container's entries went
        /// with the container. Container counters are not changed. The default returns null, which is correct for a driver
        /// that removes a container's rows with the container.
        /// </summary>
        /// <param name="id">Extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The tombstoned extent, or null when the row is not active or its container still exists.</returns>
        Task<Extent?> MarkOrphanDeletingAsync(string id, CancellationToken token = default)
        {
            return Task.FromResult<Extent?>(null);
        }

        /// <summary>
        /// Physically remove an extent row and its labels, tags, and leases. Container counters are not
        /// changed (they were already adjusted at tombstone time).
        /// </summary>
        /// <param name="id">Extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task PurgeAsync(string id, CancellationToken token = default);

        /// <summary>
        /// Enumerate active extents, optionally within one container, with label/tag/prefix/suffix/date
        /// filters, ordering, and pagination.
        /// </summary>
        /// <param name="containerId">Container identifier to scope to, or null for cross-container.</param>
        /// <param name="query">Enumeration query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page of extents with labels and tags hydrated.</returns>
        Task<EnumerationResult<Extent>> EnumerateAsync(string? containerId, EnumerationQuery query, CancellationToken token = default);

        /// <summary>
        /// Enumerate active extents, optionally including those whose expiry has passed but which the sweeper
        /// has not yet reclaimed. Internal maintenance (container deletion, rehydration) uses
        /// <paramref name="includeExpired"/> so it sees every row that still holds storage.
        /// </summary>
        /// <param name="containerId">Container identifier to scope to, or null for cross-container.</param>
        /// <param name="query">Enumeration query.</param>
        /// <param name="includeExpired">When true, expired-but-unswept extents are included.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page of extents with labels and tags hydrated.</returns>
        Task<EnumerationResult<Extent>> EnumerateAsync(string? containerId, EnumerationQuery query, bool includeExpired, CancellationToken token = default);

        /// <summary>
        /// Set, change, or clear the expiry of the live extent for a container and key, in place (the extent
        /// itself is immutable and is not rewritten). Serialized with overwrites of the same key cluster-wide.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Object key.</param>
        /// <param name="expiresUtc">New absolute UTC expiry, or null to clear it. A value at or before now
        /// expires the object immediately.</param>
        /// <param name="condition">Condition under which the change applies.</param>
        /// <param name="beforeCommit">Optional callback run inside the transaction after the row is updated and
        /// before commit (used to persist the expiry sidecar). If it throws, the change is rolled back.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Whether a live extent was found and whether the change was applied.</returns>
        Task<ExpiryUpdateResult> UpdateExpiryAsync(string containerId, string key, DateTime? expiresUtc, ExpiryConditionEnum condition, Func<Extent, DateTime?, CancellationToken, Task>? beforeCommit, CancellationToken token = default);

        /// <summary>
        /// Claim up to <paramref name="limit"/> expired active extents for reclamation: move them to the
        /// Deleting state and release their container counters, atomically. Safe to call from several nodes at
        /// once; no extent is claimed twice.
        /// </summary>
        /// <param name="limit">Maximum extents to claim.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The claimed extents (labels and tags not hydrated).</returns>
        Task<IReadOnlyList<Extent>> ClaimExpiredAsync(int limit, CancellationToken token = default);

        /// <summary>
        /// Count active extents whose expiry has passed but which have not yet been reclaimed.
        /// </summary>
        /// <param name="containerId">Container identifier, or null for all containers.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Count of expired-but-unswept extents.</returns>
        Task<long> CountExpiredAsync(string? containerId, CancellationToken token = default);

        /// <summary>
        /// List extents currently in the Deleting state (for the janitor to finish).
        /// </summary>
        /// <param name="limit">Maximum rows to return.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Extents in the Deleting state.</returns>
        Task<IReadOnlyList<Extent>> ListDeletingAsync(int limit, CancellationToken token = default);

        /// <summary>
        /// Count live (active, unexpired) extents, optionally within one container.
        /// </summary>
        /// <param name="containerId">Container identifier, or null for all containers.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Count of active extents.</returns>
        Task<long> CountActiveAsync(string? containerId, CancellationToken token = default);

        /// <summary>
        /// Record an intent row (state <see cref="ExtentStateEnum.Pending"/>) before an extent file is written, so
        /// no file ever exists without a row naming it (D37). The row carries the extent id, container, key, and
        /// the file's location. A caller that gets true sets <see cref="Extent.State"/> to Pending on the extent it
        /// later creates or replaces with, and the committing transaction consumes the intent. Drivers that keep
        /// no extent files (Memory mode) return false. Added in v0.2.0 with a default implementation. Since 0.7.0 the
        /// intent takes the object ID the write will have (the key's prior object, or a new one) and sets it on
        /// <paramref name="pending"/> (<see cref="Extent.ObjectId"/>), so the extent's header can carry it.
        /// </summary>
        /// <param name="pending">The intent: id, container, key, storage location, value type, version, and source extent id.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when an intent row was recorded.</returns>
        Task<bool> RecordPendingAsync(Extent pending, CancellationToken token = default)
        {
            return Task.FromResult(false);
        }

        /// <summary>
        /// Read the piece list of an object version whose content form is <see cref="ContentFormEnum.Pieces"/>, ordered by
        /// object offset, each piece with the driver and location of the file that holds its bytes. Empty for any other
        /// version. Added in 0.7.0 with a default implementation (no pieces).
        /// </summary>
        /// <param name="versionRowId">The version row's extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Pieces, possibly empty.</returns>
        Task<List<ContentPiece>> ReadPiecesAsync(string versionRowId, CancellationToken token = default)
        {
            return Task.FromResult(new List<ContentPiece>());
        }

        /// <summary>
        /// List current objects stored as pieces that nothing has written for a while, by object ID, for the scheduled compaction.
        /// </summary>
        /// <param name="afterObjectId">List object IDs above this one.</param>
        /// <param name="quiet">How long nothing has written them.</param>
        /// <param name="limit">Most to list.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Object IDs, ascending. Always empty in Memory mode, where no controller takes over another's work.</returns>
        Task<IReadOnlyList<long>> ListPiecedObjectsAsync(long afterObjectId, TimeSpan quiet, int limit, CancellationToken token = default)
        {
            return Task.FromResult<IReadOnlyList<long>>(Array.Empty<long>());
        }

        /// <summary>
        /// The current versions of objects of a container by their object IDs, in one round trip: what the row holds, POSIX attributes
        /// included, without labels, tags, user metadata, and parts. The key is the stored one, which can be older than a rename.
        /// Objects without a live current version are left out.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="objectIds">Object IDs.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows by object ID.</returns>
        Task<IReadOnlyDictionary<long, Extent>> ReadCurrentRowsAsync(string containerId, IReadOnlyCollection<long> objectIds, CancellationToken token = default);

        /// <summary>
        /// Read the current live string version of an object by its object ID (archive/FILE_PROTOCOLS_PLAN.md FP2.1), wherever its key
        /// is, with its labels, tags, and attributes, or null when no live current version has the ID. Added in 0.7.0 with a
        /// default implementation that returns null.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The current version, or null.</returns>
        Task<Extent?> ReadCurrentByObjectIdAsync(long objectId, CancellationToken token = default)
        {
            return Task.FromResult<Extent?>(null);
        }

        /// <summary>
        /// Commit a new version of an object that has no name because its last name went while a file client held it open
        /// (archive/FILE_PROTOCOLS_PLAN.md F26): the object's <see cref="ExtentStateEnum.Unlinked"/> row is replaced by
        /// <paramref name="newExtent"/>, also unlinked, and the old row is tombstoned for the caller to finish. No name, event,
        /// counter, or version history changes. Added in 0.7.0 with a default implementation that refuses.
        /// </summary>
        /// <param name="newExtent">The new row, in state <see cref="ExtentStateEnum.Unlinked"/>, of the same object.</param>
        /// <param name="currentId">Row ID of the unlinked version the change was made over.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The tombstoned old row's ID in <see cref="ExtentReplaceResult.ReclaimedIds"/>.</returns>
        /// <exception cref="PepperX.Core.Exceptions.ConcurrentModificationException">The unlinked row is no longer <paramref name="currentId"/> (another commit, or the object was freed).</exception>
        Task<ExtentReplaceResult> ReplaceUnlinkedAsync(Extent newExtent, string currentId, CancellationToken token = default)
        {
            throw new NotSupportedException("This metadata driver cannot commit to an unlinked object.");
        }

        /// <summary>
        /// Allocate an object ID from the cluster-wide sequence (archive/FILE_PROTOCOLS_PLAN.md, "Identity"). Added in 0.7.0 with a
        /// default implementation that returns 0 (the row allocates one when it is inserted).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A new object ID, or 0.</returns>
        Task<long> AllocateObjectIdAsync(CancellationToken token = default)
        {
            return Task.FromResult(0L);
        }

        /// <summary>
        /// Change the POSIX attributes of a key's current string in place (archive/FILE_PROTOCOLS_PLAN.md FP1.6): mode, owner, group,
        /// and DOS attributes as given, the change time now; content, ETag, and version ID are unchanged. In Durable mode the
        /// row becomes manifested and a manifest record is queued in the same transaction, so a rebuild keeps the change.
        /// Added in 0.7.0 with a default implementation that refuses.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Key.</param>
        /// <param name="posix">The new attributes (times other than the change time are kept from the row).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The updated row, or null when the key has no current string.</returns>
        Task<Extent?> SetPosixAsync(string containerId, string key, PosixAttributes posix, CancellationToken token = default)
        {
            throw new NotSupportedException("This metadata driver cannot change object attributes.");
        }

        /// <summary>
        /// Drop the intent row of a write whose file has already been removed (a failed or abandoned write). Added
        /// in v0.2.0 with a default implementation.
        /// </summary>
        /// <param name="id">Extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task DiscardPendingAsync(string id, CancellationToken token = default)
        {
            return Task.CompletedTask;
        }

        /// <summary>
        /// Settle a write that failed, possibly while its transaction was committing: when the write did not commit, remove
        /// its file and its intent row; when it did commit, touch nothing, because the file now belongs to a live
        /// object. Waits for a transaction whose outcome is still being decided. The default implementation, for a
        /// driver without intent rows, removes the file.
        /// </summary>
        /// <param name="id">Extent identifier.</param>
        /// <param name="destroyFile">Removes the write's file; called only when the write did not commit.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the write was abandoned; false when it had committed (or was already cleaned up).</returns>
        async Task<bool> AbandonPendingAsync(string id, Func<CancellationToken, Task> destroyFile, CancellationToken token = default)
        {
            if (destroyFile == null) throw new ArgumentNullException(nameof(destroyFile));
            await destroyFile(token).ConfigureAwait(false);
            await DiscardPendingAsync(id, token).ConfigureAwait(false);
            return true;
        }

        /// <summary>
        /// Of the given extent identifiers, return those that have a row in any state. Used by the janitor to
        /// find orphan extent files. The default reads each id; drivers may override it with one query.
        /// </summary>
        /// <param name="ids">Extent identifiers.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The identifiers that exist.</returns>
        async Task<HashSet<string>> ReadExistingIdsAsync(IReadOnlyCollection<string> ids, CancellationToken token = default)
        {
            if (ids == null) throw new ArgumentNullException(nameof(ids));
            HashSet<string> found = new HashSet<string>(StringComparer.Ordinal);
            foreach (string id in ids)
            {
                if (String.IsNullOrEmpty(id)) continue;
                if (await ReadByIdAsync(id, token).ConfigureAwait(false) != null) found.Add(id);
            }
            return found;
        }

        /// <summary>
        /// Read one version of a key by version ID, with labels and tags hydrated: the <c>Active</c> row, a
        /// <c>Noncurrent</c> row, or a <c>DeleteMarker</c> row (the caller answers a marker as S3 does). The returned
        /// extent's <see cref="Extent.IsLatest"/> says whether it is the key's newest version. An expired current
        /// version is not returned. Added for object versioning (V0); the default implementation is correct for an
        /// unversioned container, where the only version is the current object with version ID <c>"null"</c>.
        /// Drivers that implement versioning override it (V1, V2).
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Object key.</param>
        /// <param name="versionId">Version ID, or <c>"null"</c> for the null version.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The version's row, or null when the key has no version with that ID.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="containerId"/>, <paramref name="key"/>, or <paramref name="versionId"/> is null.</exception>
        async Task<Extent?> ReadVersionAsync(string containerId, string key, string versionId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (versionId == null) throw new ArgumentNullException(nameof(versionId));

            Extent? active = await ReadActiveAsync(containerId, key, token).ConfigureAwait(false);
            if (active == null) return null;
            if (!String.Equals(active.VersionId, versionId, StringComparison.Ordinal)) return null;
            active.IsLatest = true;
            return active;
        }

        /// <summary>
        /// Enumerate one page of a container's versions and delete markers (<c>ListObjectVersions</c>): keys in byte
        /// order, newest version first within a key, with prefix, delimiter, key marker, and version ID marker, at most
        /// <see cref="ObjectVersionEnumerationQuery.MaxResults"/> entries (versions and common prefixes together).
        /// Added for object versioning (V0); the default implementation is correct for an unversioned container,
        /// where every current object is its key's only version (<c>"null"</c>, latest). Drivers that implement
        /// versioning override it with one query (V1, V2).
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="query">The page request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The page. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="containerId"/> or <paramref name="query"/> is null.</exception>
        async Task<ObjectVersionEnumerationResult> EnumerateVersionsAsync(string containerId, ObjectVersionEnumerationQuery query, CancellationToken token = default)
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

            // A key marker that is itself a common prefix ends a page on that prefix: the keys under it were rolled up
            // already and must not start a duplicate one.
            string? skipUnder = null;
            if (delimiter.Length > 0 && !String.IsNullOrEmpty(query.KeyMarker)
                && query.KeyMarker.StartsWith(prefix, StringComparison.Ordinal)
                && query.KeyMarker.EndsWith(delimiter, StringComparison.Ordinal))
            {
                skipUnder = query.KeyMarker;
            }

            string? lastPrefix = null;
            string? lastKey = null;
            string? lastVersionId = null;
            bool lastWasPrefix = false;
            int count = 0;
            string? after = String.IsNullOrEmpty(query.KeyMarker) ? null : query.KeyMarker;

            while (true)
            {
                token.ThrowIfCancellationRequested();
                EnumerationQuery page = new EnumerationQuery
                {
                    Ordering = EnumerationOrderEnum.KeyAscending,
                    Prefix = String.IsNullOrEmpty(prefix) ? null : prefix,
                    KeyAfter = after,
                    MaxResults = 1000
                };
                EnumerationResult<Extent> rows = await EnumerateAsync(containerId, page, token).ConfigureAwait(false);
                if (rows.Objects == null || rows.Objects.Count == 0) break;

                foreach (Extent extent in rows.Objects)
                {
                    after = extent.Key;
                    if (skipUnder != null && extent.Key.StartsWith(skipUnder, StringComparison.Ordinal)) continue;

                    string? common = null;
                    if (delimiter.Length > 0)
                    {
                        int at = extent.Key.IndexOf(delimiter, prefix.Length, StringComparison.Ordinal);
                        if (at >= 0) common = extent.Key.Substring(0, at + delimiter.Length);
                    }

                    if (common != null && String.Equals(common, lastPrefix, StringComparison.Ordinal)) continue;

                    if (count >= query.MaxResults)
                    {
                        result.IsTruncated = true;
                        result.NextKeyMarker = lastWasPrefix ? lastPrefix : lastKey;
                        result.NextVersionIdMarker = lastWasPrefix ? null : lastVersionId;
                        return result;
                    }

                    if (common != null)
                    {
                        result.CommonPrefixes.Add(common);
                        lastPrefix = common;
                        lastWasPrefix = true;
                    }
                    else
                    {
                        extent.IsLatest = true;
                        result.Versions.Add(ObjectVersion.FromExtent(extent, true));
                        lastKey = extent.Key;
                        lastVersionId = extent.VersionId;
                        lastWasPrefix = false;
                    }
                    count++;
                }

                if (rows.EndOfResults) break;
            }

            return result;
        }

        /// <summary>
        /// Permanently delete one version or delete marker of a key, in one transaction: the row becomes
        /// <c>Deleting</c> (a marker row is removed outright), the container counters are adjusted, and when it was
        /// the latest version the next newest row becomes latest (a noncurrent version is promoted to <c>Active</c>;
        /// a marker stays a marker). The caller reclaims a removed row that has a file (see
        /// <see cref="ExtentVersionDeleteResult.Removed"/>). Added for object versioning (V0); the default
        /// implementation is correct for an unversioned container: version <c>"null"</c> tombstones the live object
        /// exactly as <see cref="MarkDeletingAsync(string, string, bool, CancellationToken)"/> with
        /// <c>liveOnly</c>, and any other ID finds nothing. Drivers that implement versioning override it (V1, V2).
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Object key.</param>
        /// <param name="versionId">Version ID, or <c>"null"</c>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What was removed and promoted. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="containerId"/>, <paramref name="key"/>, or <paramref name="versionId"/> is null.</exception>
        async Task<ExtentVersionDeleteResult> DeleteVersionAsync(string containerId, string key, string versionId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (versionId == null) throw new ArgumentNullException(nameof(versionId));

            ExtentVersionDeleteResult result = new ExtentVersionDeleteResult();
            if (!String.Equals(versionId, Constants.NullVersionId, StringComparison.Ordinal)) return result;

            Extent? removed = await MarkDeletingAsync(containerId, key, true, token).ConfigureAwait(false);
            if (removed == null) return result;

            result.Found = true;
            result.Removed = removed;
            result.WasLatest = true;
            return result;
        }

        /// <summary>
        /// Retention (D4, V4): claim up to <paramref name="limit"/> noncurrent versions of a container that its
        /// retention settings expire: versions noncurrent for longer than
        /// <see cref="ContainerRetentionSettings.NoncurrentVersionExpirationDays"/> at <paramref name="nowUtc"/> and
        /// not among the newest <see cref="ContainerRetentionSettings.NewerNoncurrentVersions"/> noncurrent versions of
        /// their key. Claimed rows move to <c>Deleting</c> and release the noncurrent counters atomically; the caller
        /// reclaims them. Safe to call from several nodes at once; no row is claimed twice. The default implementation
        /// claims nothing, which is correct for a driver without versioning. Drivers that implement versioning
        /// override it (V1, V2).
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="retention">The container's retention settings.</param>
        /// <param name="nowUtc">The time retention is evaluated at (a controllable clock in tests).</param>
        /// <param name="limit">Maximum rows to claim. At least 1.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The claimed rows (labels and tags not hydrated). Never null.</returns>
        Task<IReadOnlyList<Extent>> ClaimNoncurrentForRetentionAsync(string containerId, ContainerRetentionSettings retention, DateTime nowUtc, int limit, CancellationToken token = default)
        {
            IReadOnlyList<Extent> none = Array.Empty<Extent>();
            return Task.FromResult(none);
        }

        /// <summary>
        /// Retention (D4, V4, <see cref="ContainerRetentionSettings.ExpiredObjectDeleteMarkerCleanup"/>): claim up to
        /// <paramref name="limit"/> delete markers of a container that are the only remaining version of their key,
        /// remove them, and release the delete marker counter, atomically. Markers have no file, so nothing is left to
        /// reclaim. Safe to call from several nodes at once. The default implementation claims nothing, which is
        /// correct for a driver without versioning. Drivers that implement versioning override it (V1, V2).
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="limit">Maximum markers to claim. At least 1.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The removed marker rows. Never null.</returns>
        Task<IReadOnlyList<Extent>> ClaimOrphanDeleteMarkersAsync(string containerId, int limit, CancellationToken token = default)
        {
            IReadOnlyList<Extent> none = Array.Empty<Extent>();
            return Task.FromResult(none);
        }

        /// <summary>
        /// Rehydration (V5.4): insert rebuilt noncurrent versions of one key (rows lost from the database whose files
        /// remain), raise the noncurrent counters, and re-order the key's versions so the current version stays
        /// newest and the others follow their creation times. The default implementation inserts nothing, which is
        /// correct for a driver without versioning or rehydration.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Object key.</param>
        /// <param name="versions">Rebuilt versions (state is set to Noncurrent).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows inserted.</returns>
        Task<int> RestoreNoncurrentVersionsAsync(string containerId, string key, IReadOnlyList<Extent> versions, CancellationToken token = default)
        {
            return Task.FromResult(0);
        }

        /// <summary>
        /// Replace the labels and/or tags of one noncurrent object version in place (S3 <c>PutObjectTagging</c> with a
        /// version ID). The version keeps its ID, payload, and metadata object; delete markers have no tags. The default
        /// implementation finds nothing, which is correct for a driver without versioning.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Object key.</param>
        /// <param name="versionId">Version ID of a noncurrent version.</param>
        /// <param name="labels">New labels, or null to keep them.</param>
        /// <param name="tags">New tags, or null to keep them.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The updated version, or null when the key has no noncurrent version with that ID.</returns>
        Task<Extent?> UpdateNoncurrentLabelsAndTagsAsync(string containerId, string key, string versionId, List<string>? labels, Dictionary<string, string>? tags, CancellationToken token = default)
        {
            return Task.FromResult<Extent?>(null);
        }

        /// <summary>
        /// Record the content MD5 of an extent written before MD5 was recorded (S02.3). Only an extent whose MD5 is
        /// still unset changes; an extent's bytes never change under its ID, so the value cannot go stale. The default
        /// implementation records nothing, which is correct for a driver whose extents always carry an MD5.
        /// </summary>
        /// <param name="id">Extent identifier.</param>
        /// <param name="md5">Lowercase hex MD5 of the extent's payload.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the MD5 was recorded; false when the extent is gone or already has one.</returns>
        Task<bool> RecordMd5Async(string id, string md5, CancellationToken token = default)
        {
            return Task.FromResult(false);
        }
    }
}
