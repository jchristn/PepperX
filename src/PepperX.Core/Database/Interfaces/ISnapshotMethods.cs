namespace PepperX.Core.Database.Interfaces
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// Container snapshots, their schedules, and clone lineage in the metadata database (archive/SNAPSHOTS_AND_CLONES_PLAN.md SN2).
    /// A snapshot's entries hold its extents by reference, as a backup's do, so the reclaimer keeps them.
    /// </summary>
    public interface ISnapshotMethods : ISnapshotTreeMethods
    {
        /// <summary>
        /// Insert a snapshot (state <see cref="SnapshotStateEnum.Capturing"/>).
        /// </summary>
        /// <param name="snapshot">Snapshot.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when inserted; false when the container already has a snapshot with that name.</returns>
        Task<bool> CreateAsync(Snapshot snapshot, CancellationToken token = default);

        /// <summary>
        /// Read a snapshot by identifier, or null.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Snapshot or null.</returns>
        Task<Snapshot?> ReadAsync(string id, CancellationToken token = default);

        /// <summary>
        /// Read a container's snapshot by name, or null.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="name">Name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Snapshot or null.</returns>
        Task<Snapshot?> ReadByNameAsync(string containerId, string name, CancellationToken token = default);

        /// <summary>
        /// Read a snapshot of a deleted container by the container's name and the snapshot's name or identifier, newest first, or null.
        /// </summary>
        /// <param name="containerName">Name the container had.</param>
        /// <param name="nameOrId">Snapshot name or identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Snapshot or null.</returns>
        Task<Snapshot?> ReadByContainerNameAsync(string containerName, string nameOrId, CancellationToken token = default);

        /// <summary>
        /// How many snapshots have this name among all containers that have or had this container name.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="name">Snapshot name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The number of snapshots.</returns>
        Task<long> CountByContainerNameAsync(string containerName, string name, CancellationToken token = default);

        /// <summary>
        /// A page of snapshots, newest first.
        /// </summary>
        /// <param name="containerId">Only this container's, or null.</param>
        /// <param name="containerName">Only those of containers with this name (including deleted ones), or null.</param>
        /// <param name="containerNames">Only those of these container names, or null.</param>
        /// <param name="kind">Only this kind, or null.</param>
        /// <param name="maxResults">Page size, 1 to 1000.</param>
        /// <param name="continuationToken">Token from the previous page, or null.</param>
        /// <param name="skip">Records to skip.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Page.</returns>
        Task<EnumerationResult<Snapshot>> EnumerateAsync(string? containerId, string? containerName, IReadOnlyCollection<string>? containerNames, SnapshotKindEnum? kind, int maxResults, string? continuationToken, int skip, CancellationToken token = default);

        /// <summary>
        /// Count a container's manual and scheduled snapshots (those <c>Snapshots.MaxPerContainer</c> limits).
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Count.</returns>
        Task<long> CountLimitedAsync(string containerId, CancellationToken token = default);

        /// <summary>
        /// Capture a container at one instant: fence its writers for at most <paramref name="maxStallMs"/>, fix a
        /// <c>REPEATABLE READ</c> snapshot, release the fence, and enter every current object, noncurrent version, and delete marker.
        /// Structured values whose current snapshot file is stale are read in the same transaction and written to a new file through
        /// <paramref name="sink"/>.
        /// </summary>
        /// <param name="snapshot">The snapshot (Capturing).</param>
        /// <param name="sink">Writes structured snapshot files and receives progress.</param>
        /// <param name="maxStallMs">Longest writers may wait.</param>
        /// <param name="attempts">Attempts before failing.</param>
        /// <param name="pageSize">Rows per page.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What was captured.</returns>
        Task<SnapshotCaptureResult> CaptureAsync(Snapshot snapshot, IBackupCaptureSink sink, int maxStallMs, int attempts, int pageSize, CancellationToken token = default);

        /// <summary>
        /// Mark a captured snapshot ready.
        /// </summary>
        /// <param name="snapshot">The snapshot with its counts, instant, and stall filled in.</param>
        /// <param name="manifestLocation">Where its manifest is, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The updated snapshot, or null when it was deleted meanwhile.</returns>
        Task<Snapshot?> CompleteAsync(Snapshot snapshot, string? manifestLocation, CancellationToken token = default);

        /// <summary>
        /// Keep a snapshot's Query Engine catalog (a serialized <see cref="SearchCatalogExport"/>), taken when it was
        /// captured, so a clone or a restore into a new container can recreate the indexes (SN10).
        /// </summary>
        /// <param name="id">Snapshot identifier.</param>
        /// <param name="catalogJson">The catalog as JSON, or null for none.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task WriteSearchCatalogAsync(string id, string? catalogJson, CancellationToken token = default);

        /// <summary>
        /// Read a snapshot's Query Engine catalog, or null when it has none (taken before SN10, or of a container with
        /// no indexes or dictionaries).
        /// </summary>
        /// <param name="id">Snapshot identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The catalog as JSON, or null.</returns>
        Task<string?> ReadSearchCatalogAsync(string id, CancellationToken token = default);

        /// <summary>
        /// Hold a snapshot against deletion, by any node, until the result is disposed (or this node stops). The snapshot may
        /// have been deleted just before: read it again once held.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The hold; dispose it.</returns>
        Task<IAsyncDisposable> HoldAsync(string id, CancellationToken token = default);

        /// <summary>
        /// Mark a snapshot that is being captured failed and drop its entries. On one already failed, drops entries its capture
        /// made since. A ready snapshot is left alone.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="error">Reason.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Extents to reclaim.</returns>
        Task<IReadOnlyList<Extent>> FailAsync(string id, string error, CancellationToken token = default);

        /// <summary>
        /// Delete a snapshot and its entries.
        /// </summary>
        /// <exception cref="PepperX.Core.Exceptions.SnapshotInUseException">A node holds it (<see cref="HoldAsync"/>).</exception>
        /// <param name="id">Identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Extents to reclaim, or null when there was no such snapshot.</returns>
        Task<IReadOnlyList<Extent>?> DeleteAsync(string id, CancellationToken token = default);

        /// <summary>
        /// A page of a snapshot's entries in key order (and newest version first within a key).
        /// </summary>
        /// <param name="snapshotId">Snapshot.</param>
        /// <param name="prefix">Only keys with this prefix (raw key bytes as a string), or null.</param>
        /// <param name="includeVersions">Noncurrent versions and delete markers too.</param>
        /// <param name="maxResults">Page size, 1 to 1000.</param>
        /// <param name="continuationToken">Token from the previous page, or null.</param>
        /// <param name="skip">Records to skip.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Page of records.</returns>
        Task<EnumerationResult<BackupObjectRecord>> EnumerateEntriesAsync(string snapshotId, string? prefix, bool includeVersions, int maxResults, string? continuationToken, int skip, CancellationToken token = default);

        /// <summary>
        /// Read the current entry of a key, or with <paramref name="versionId"/> that version (a noncurrent one or a delete marker), or null.
        /// </summary>
        /// <param name="snapshotId">Snapshot.</param>
        /// <param name="key">Key.</param>
        /// <param name="versionId">Version ID, or null for the current object.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Record or null.</returns>
        Task<BackupObjectRecord?> ReadEntryAsync(string snapshotId, string key, string? versionId, CancellationToken token = default);

        /// <summary>
        /// Every entry of the given keys (all versions), in key order and oldest version first within a key.
        /// </summary>
        /// <param name="snapshotId">Snapshot.</param>
        /// <param name="keys">Keys, at most 1000.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Records.</returns>
        Task<List<BackupObjectRecord>> ReadEntriesOfKeysAsync(string snapshotId, IReadOnlyCollection<string> keys, CancellationToken token = default);

        /// <summary>
        /// A batch of entries after a position, in key order and oldest version first within a key, for jobs that read them all.
        /// </summary>
        /// <param name="snapshotId">Snapshot.</param>
        /// <param name="prefix">Only keys with this prefix, or null.</param>
        /// <param name="afterKey">Key of the last entry of the previous batch, or null.</param>
        /// <param name="afterSequence">Version sequence of that entry.</param>
        /// <param name="limit">Batch size.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Records.</returns>
        Task<List<BackupObjectRecord>> ReadEntriesBatchAsync(string snapshotId, string? prefix, string? afterKey, long afterSequence, int limit, CancellationToken token = default);

        /// <summary>
        /// Count a snapshot's entries.
        /// </summary>
        /// <param name="snapshotId">Snapshot.</param>
        /// <param name="prefix">Only keys with this prefix, or null.</param>
        /// <param name="currentOnly">Only current objects.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Count.</returns>
        Task<long> CountEntriesAsync(string snapshotId, string? prefix, bool currentOnly, CancellationToken token = default);

        /// <summary>
        /// Recreate a snapshot from its manifest after the database was rebuilt: the record, extent rows that no longer exist (as
        /// <c>Retained</c>), and every entry.
        /// </summary>
        /// <param name="snapshot">The snapshot (Ready).</param>
        /// <param name="extents">Extent rows to insert when missing.</param>
        /// <param name="entries">Entries.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Extent rows inserted.</returns>
        Task<int> RegisterAsync(Snapshot snapshot, IReadOnlyList<Extent> extents, IReadOnlyList<BackupObjectRecord> entries, CancellationToken token = default);

        /// <summary>
        /// Add entries to a snapshot that an earlier rebuild registered without them, and the extent rows they need. Entries the
        /// snapshot has are kept as they are. The default does nothing (Memory mode registers no snapshots).
        /// </summary>
        /// <param name="snapshot">The registered snapshot.</param>
        /// <param name="extents">Extent rows to insert when missing.</param>
        /// <param name="entries">Entries.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True, or false when the snapshot is gone.</returns>
        Task<bool> AddEntriesAsync(Snapshot snapshot, IReadOnlyList<Extent> extents, IReadOnlyList<BackupObjectRecord> entries, CancellationToken token = default)
        {
            return Task.FromResult(false);
        }

        /// <summary>
        /// Put the pieces and the inline content of versions in their records, read from the version rows the records name. A record
        /// whose content is one extent, or whose row is gone, stays as it is. The default does nothing.
        /// </summary>
        /// <param name="records">Records.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task AddContentAsync(IReadOnlyList<BackupObjectRecord> records, CancellationToken token = default)
        {
            return Task.CompletedTask;
        }

        /// <summary>
        /// Ready snapshots whose manifest in storage is missing or does not have the pieces of piece-list objects, in the order of
        /// their identifiers. The default finds none.
        /// </summary>
        /// <param name="after">Only identifiers after this one, or null.</param>
        /// <param name="limit">Most to return.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Identifiers.</returns>
        Task<IReadOnlyList<string>> ListOldManifestsAsync(string? after, int limit, CancellationToken token = default)
        {
            return Task.FromResult<IReadOnlyList<string>>(new List<string>());
        }

        /// <summary>
        /// Whether a manifest of the first format already says everything about a snapshot: it was written, and no entry is a piece
        /// list or inline content. The default says yes.
        /// </summary>
        /// <param name="id">Snapshot.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the manifest needs no rewrite.</returns>
        Task<bool> IsOldManifestCompleteAsync(string id, CancellationToken token = default)
        {
            return Task.FromResult(true);
        }

        /// <summary>
        /// Record that a snapshot's manifest in storage has the current format. The default does nothing.
        /// </summary>
        /// <param name="id">Snapshot.</param>
        /// <param name="location">Where the manifest is, or null to keep what is recorded.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task MarkManifestAsync(string id, string? location, CancellationToken token = default)
        {
            return Task.CompletedTask;
        }

        /// <summary>
        /// Ready snapshots past their expiry.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Identifiers.</returns>
        Task<IReadOnlyList<string>> ListExpiredAsync(CancellationToken token = default);

        /// <summary>
        /// A schedule's ready snapshots, newest first.
        /// </summary>
        /// <param name="scheduleId">Schedule.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Snapshots.</returns>
        Task<IReadOnlyList<Snapshot>> ListByScheduleAsync(string scheduleId, CancellationToken token = default);

        /// <summary>
        /// Capturing snapshots unchanged for <paramref name="unchangedFor"/> (their node stopped).
        /// </summary>
        /// <param name="unchangedFor">Age.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Identifiers.</returns>
        Task<IReadOnlyList<string>> ListStaleCapturingAsync(TimeSpan unchangedFor, CancellationToken token = default);

        /// <summary>
        /// Record progress on a capturing snapshot (keeps it from looking stale).
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task TouchAsync(string id, CancellationToken token = default);

        /// <summary>
        /// Compute the exclusive bytes of up to <paramref name="limit"/> ready snapshots whose figure is older than
        /// <paramref name="olderThan"/>, oldest first.
        /// </summary>
        /// <param name="olderThan">Age of a figure that is computed again.</param>
        /// <param name="limit">Snapshots per pass.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Snapshots computed.</returns>
        Task<int> ComputeExclusiveBytesAsync(TimeSpan olderThan, int limit, CancellationToken token = default);

        /// <summary>
        /// Counts for statistics and telemetry.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Summary.</returns>
        Task<SnapshotSummary> ReadSummaryAsync(CancellationToken token = default);

        /// <summary>
        /// Bytes of a container's snapshots that its live objects do not hold (what deleting all its snapshots would free), and bytes
        /// shared between the live container and its snapshots.
        /// </summary>
        /// <param name="containerId">Container.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>(snapshot-only bytes, shared bytes).</returns>
        Task<(long SnapshotOnlyBytes, long SharedBytes)> ReadContainerSpaceAsync(string containerId, CancellationToken token = default);

        /// <summary>
        /// Insert or replace a schedule.
        /// </summary>
        /// <param name="schedule">Schedule.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when written; false when another schedule of the container has the name.</returns>
        Task<bool> UpsertScheduleAsync(SnapshotSchedule schedule, CancellationToken token = default);

        /// <summary>
        /// Read a schedule by identifier, or null.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Schedule or null.</returns>
        Task<SnapshotSchedule?> ReadScheduleAsync(string id, CancellationToken token = default);

        /// <summary>
        /// Read a container's schedule by name, or null.
        /// </summary>
        /// <param name="containerId">Container.</param>
        /// <param name="name">Name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Schedule or null.</returns>
        Task<SnapshotSchedule?> ReadScheduleByNameAsync(string containerId, string name, CancellationToken token = default);

        /// <summary>
        /// A page of a container's schedules by name.
        /// </summary>
        /// <param name="containerId">Container.</param>
        /// <param name="maxResults">Page size.</param>
        /// <param name="continuationToken">Token, or null.</param>
        /// <param name="skip">Records to skip.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Page.</returns>
        Task<EnumerationResult<SnapshotSchedule>> EnumerateSchedulesAsync(string containerId, int maxResults, string? continuationToken, int skip, CancellationToken token = default);

        /// <summary>
        /// Delete a schedule (its snapshots stay, as manual ones).
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when deleted.</returns>
        Task<bool> DeleteScheduleAsync(string id, CancellationToken token = default);

        /// <summary>
        /// Enabled schedules due at <paramref name="nowUtc"/>.
        /// </summary>
        /// <param name="nowUtc">Now.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Schedules.</returns>
        Task<IReadOnlyList<SnapshotSchedule>> ListDueSchedulesAsync(DateTime nowUtc, CancellationToken token = default);

        /// <summary>
        /// Claim a due run: move the schedule's next run on, if it is still the one read. Exactly one node wins a run.
        /// </summary>
        /// <param name="id">Schedule.</param>
        /// <param name="expectedNextRunUtc">The next run that was read.</param>
        /// <param name="nextRunUtc">The run after it.</param>
        /// <param name="job">The job that does the run. PostgreSQL creates it in the transaction that moves the next run on, so a
        /// run is never lost; in Memory mode the caller creates it.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Null when another node claimed the run, otherwise the claim, with the job where this call created it.</returns>
        Task<ReleasedDelete?> ClaimScheduleRunAsync(string id, DateTime expectedNextRunUtc, DateTime? nextRunUtc, JobCreate job, CancellationToken token = default);

        /// <summary>
        /// Record a run's outcome.
        /// </summary>
        /// <param name="id">Schedule.</param>
        /// <param name="snapshotId">Snapshot taken, or null.</param>
        /// <param name="error">Why it failed, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task RecordScheduleRunAsync(string id, string? snapshotId, string? error, CancellationToken token = default);

        /// <summary>
        /// Insert a clone's lineage record.
        /// </summary>
        /// <param name="clone">Record.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task CreateCloneAsync(CloneRecord clone, CancellationToken token = default);

        /// <summary>
        /// Insert a clone's record and the job that fills it, in one transaction.
        /// </summary>
        /// <param name="clone">Clone.</param>
        /// <param name="job">Its job.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The job, or null when the store cannot create it (Memory mode: the caller creates it).</returns>
        Task<JobCreateResult?> CreateCloneAsync(CloneRecord clone, JobCreate job, CancellationToken token = default);

        /// <summary>
        /// Delete a snapshot and enqueue the job that frees what it held, in one transaction. A snapshot that an open clone still
        /// reads is refused, whichever controller copies it and even while none does.
        /// </summary>
        /// <param name="id">Snapshot identifier.</param>
        /// <param name="job">The clean-up job.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The extents released and the job (null in Memory mode), or null when there is no such snapshot.</returns>
        Task<ReleasedDelete?> DeleteAsync(string id, JobCreate job, CancellationToken token = default);

        /// <summary>
        /// Read a clone's record by the clone's container identifier, or null.
        /// </summary>
        /// <param name="containerId">Clone container.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Record or null.</returns>
        Task<CloneRecord?> ReadCloneAsync(string containerId, CancellationToken token = default);

        /// <summary>
        /// Update a clone's progress and state.
        /// </summary>
        /// <param name="clone">Record.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task UpdateCloneAsync(CloneRecord clone, CancellationToken token = default);

        /// <summary>
        /// Clones made from a container, newest first, at most 1000.
        /// </summary>
        /// <param name="sourceContainerId">Source container.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Records.</returns>
        Task<IReadOnlyList<CloneRecord>> ListClonesOfAsync(string sourceContainerId, CancellationToken token = default);

        /// <summary>
        /// Copying clones unchanged for <paramref name="unchangedFor"/> (their node stopped).
        /// </summary>
        /// <param name="unchangedFor">Age.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Records.</returns>
        Task<IReadOnlyList<CloneRecord>> ListStaleClonesAsync(TimeSpan unchangedFor, CancellationToken token = default);

        /// <summary>
        /// Drop the lineage record of a deleted clone, and the schedules of a deleted container.
        /// </summary>
        /// <param name="containerId">Container.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task ForgetContainerAsync(string containerId, CancellationToken token = default);
    }
}
