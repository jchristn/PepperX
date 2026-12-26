namespace PepperX.Core.Database.Interfaces
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Models;
    using PepperX.Core.Storage;

    /// <summary>
    /// Backups and extent references (D37). An extent is referenced when it is the live version of an object, when
    /// a backup lists it, or when a restored object shares its file; a file is destroyed only when its extent is
    /// referenced by none of these, decided under the extent's row lock. Durable mode only: a driver that keeps no
    /// extent files (Memory mode) has no backup methods.
    /// </summary>
    public interface IBackupMethods
    {
        #region References

        /// <summary>
        /// Reclaim an extent that is no longer live. Under the row's lock: when a backup or a restored object
        /// references it, the row becomes Retained and the file is kept; otherwise <paramref name="destroyFiles"/>
        /// deletes its files and the row is dropped in the same transaction (member rows cascade). A structured
        /// value's current snapshot, and a retained extent whose last sharing row this was, are released (moved to
        /// Deleting) and returned for the caller to reclaim in turn.
        /// </summary>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="destroyFiles">Deletes the files the locked row owns; called with the row as locked.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What happened.</returns>
        Task<ExtentReclaimResult> ReclaimAsync(string extentId, Func<Extent, CancellationToken, Task> destroyFiles, CancellationToken token = default);

        /// <summary>
        /// Reclaim several extents in one transaction, under their rows' locks, when nothing about them needs more than
        /// that: dead extents that share no file and that nothing references.
        /// </summary>
        /// <param name="extentIds">Extent identifiers.</param>
        /// <param name="destroyFiles">Deletes the files a locked row owns. Called for several rows at once.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What became of them. Extents that are not mentioned are gone already, live, or held by another session.</returns>
        Task<ExtentReclaimBatch> ReclaimSimpleAsync(IReadOnlyCollection<string> extentIds, Func<Extent, CancellationToken, Task> destroyFiles, CancellationToken token = default);

        /// <summary>
        /// The containers with extents that wait to be destroyed.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Container identifiers.</returns>
        Task<IReadOnlyList<string>> ListTombstoneContainersAsync(CancellationToken token = default);

        /// <summary>
        /// Extents of a container that wait to be destroyed, by key and then identifier, from a position on.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="after">The last extent of the page before, or null for the first page.</param>
        /// <param name="limit">Most rows to return.</param>
        /// <param name="leased">Whether to return extents that somebody reads at the moment.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows.</returns>
        Task<IReadOnlyList<Extent>> ListTombstonesAsync(string containerId, Extent? after, int limit, bool leased, CancellationToken token = default);

        /// <summary>
        /// Whether a backup or a restored object references an extent.
        /// </summary>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when referenced.</returns>
        Task<bool> IsReferencedAsync(string extentId, CancellationToken token = default);

        /// <summary>
        /// Mark the files of retained extents that only backups need, so that a rebuild from storage alone leaves their values deleted.
        /// An extent whose file a row shares is left alone. Its row is locked meanwhile, and a row that begins to share the file needs
        /// that lock: such a row is either seen here, or inserted after the mark was written.
        /// </summary>
        /// <param name="extentIds">Extent identifiers.</param>
        /// <param name="markFile">Marks the file of an extent.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task MarkForBackupsOnlyAsync(IReadOnlyCollection<string> extentIds, Func<Extent, CancellationToken, Task> markFile, CancellationToken token = default);

        /// <summary>
        /// List the retained extents of objects.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="objectIds">Object IDs.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Extent identifiers.</returns>
        Task<List<string>> ListRetainedOfObjectsAsync(string containerId, IReadOnlyCollection<long> objectIds, CancellationToken token = default)
        {
            return Task.FromResult(new List<string>());
        }

        /// <summary>
        /// Whether an object that is restored may share the file of an extent, so that a rebuild from storage alone finds the object in
        /// that file: at the same key, with no row of another key on the file, and in a versioned container with no version that was
        /// written later or is that extent itself.
        /// </summary>
        /// <param name="extentId">The extent that owns the file.</param>
        /// <param name="containerId">Container of the restored object.</param>
        /// <param name="key">Key of the restored object.</param>
        /// <param name="versioned">Whether the container keeps versions.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the file can be shared.</returns>
        Task<bool> CanShareFileAsync(string extentId, string containerId, string key, bool versioned, CancellationToken token = default);

        /// <summary>
        /// Intent rows older than a timeout: writes that never committed.
        /// </summary>
        /// <param name="olderThan">Age.</param>
        /// <param name="limit">Most rows to return.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows.</returns>
        Task<IReadOnlyList<Extent>> ListStalePendingAsync(TimeSpan olderThan, int limit, CancellationToken token = default);

        /// <summary>
        /// Move retained extents whose last reference went away to Deleting, and return them for reclaiming.
        /// </summary>
        /// <param name="limit">Most rows to release.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Released rows.</returns>
        Task<IReadOnlyList<Extent>> ReleaseUnreferencedRetainedAsync(int limit, CancellationToken token = default);

        /// <summary>
        /// Move those of the given retained extents that nothing references to Deleting, and return them for reclaiming.
        /// </summary>
        /// <param name="extentIds">Extent identifiers.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Released rows.</returns>
        Task<IReadOnlyList<Extent>> ReleaseRetainedAsync(IReadOnlyCollection<string> extentIds, CancellationToken token = default)
        {
            return Task.FromResult<IReadOnlyList<Extent>>(Array.Empty<Extent>());
        }

        /// <summary>
        /// Counts of retained extents, intents, snapshots, and backups.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Summary.</returns>
        Task<ExtentReferenceSummary> ReadSummaryAsync(CancellationToken token = default);

        /// <summary>
        /// Rows of any state that belong to a container (live, retained, intents, snapshots, tombstones).
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Row count.</returns>
        Task<long> CountContainerRowsAsync(string containerId, CancellationToken token = default);

        /// <summary>
        /// The current snapshot extent of a live structured value, or null.
        /// </summary>
        /// <param name="liveExtentId">Live value's extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Snapshot row, or null.</returns>
        Task<Extent?> ReadCurrentSnapshotAsync(string liveExtentId, CancellationToken token = default);

        /// <summary>
        /// Record a written snapshot (its intent row exists). When the live value is still at
        /// <paramref name="version"/> the snapshot becomes its current snapshot and the ones it supersedes are
        /// released; otherwise it is released, or retained when <paramref name="backupId"/> names the backup that
        /// took it (that backup's reference is recorded in the same transaction either way).
        /// </summary>
        /// <param name="liveExtentId">Live value's extent identifier.</param>
        /// <param name="version">Version the snapshot was read at.</param>
        /// <param name="snapshotExtentId">The snapshot extent's identifier.</param>
        /// <param name="written">The written file.</param>
        /// <param name="backupId">The backup that took the snapshot, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SnapshotRecordResult> RecordSnapshotAsync(string liveExtentId, long version, string snapshotExtentId, ExtentWriteResult written, string? backupId, CancellationToken token = default);

        #endregion

        #region Backups

        /// <summary>
        /// Insert a backup record (state Creating).
        /// </summary>
        /// <param name="backup">Backup.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The backup.</returns>
        Task<Backup> CreateAsync(Backup backup, CancellationToken token = default);

        /// <summary>
        /// Insert a backup and the job that takes it, in one transaction: neither exists without the other.
        /// </summary>
        /// <param name="backup">Backup, in state Creating.</param>
        /// <param name="job">Its job.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The job.</returns>
        Task<JobCreateResult> CreateAsync(Backup backup, JobCreate job, CancellationToken token = default);

        /// <summary>
        /// Start (or, after a takeover or a retry, start over) the capture of a backup: put it back to Creating and let go of what
        /// an earlier attempt referenced. A completed backup is left as it is. Fenced by the running job.
        /// </summary>
        /// <param name="id">Backup identifier.</param>
        /// <param name="released">Extents the earlier attempt alone kept, to reclaim.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The backup as it is now, or null when it was deleted.</returns>
        Task<Backup?> RestartAsync(string id, List<Extent> released, CancellationToken token = default);

        /// <summary>
        /// Delete a backup and enqueue the job that frees what it held, in one transaction.
        /// </summary>
        /// <param name="id">Backup identifier.</param>
        /// <param name="job">The clean-up job.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The extents released and the job, or null when there is no such backup.</returns>
        Task<ReleasedDelete?> DeleteAsync(string id, JobCreate job, CancellationToken token = default);

        /// <summary>
        /// Read a backup, or null.
        /// </summary>
        /// <param name="id">Backup identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Backup, or null.</returns>
        Task<Backup?> ReadAsync(string id, CancellationToken token = default);

        /// <summary>
        /// List backups newest first, in pages.
        /// </summary>
        /// <param name="maxResults">Page size, 1 to 1000.</param>
        /// <param name="continuationToken">Token from the previous page, or null.</param>
        /// <param name="containerName">Only backups of this container, or null for all.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Page.</returns>
        Task<EnumerationResult<Backup>> EnumerateAsync(int maxResults, string? continuationToken, string? containerName, CancellationToken token = default);

        /// <summary>
        /// List backups of some containers newest first, in pages.
        /// </summary>
        /// <param name="maxResults">Page size, 1 to 1000.</param>
        /// <param name="continuationToken">Token from the previous page, or null.</param>
        /// <param name="containerName">Only backups of this container, or null for all.</param>
        /// <param name="containerNames">Only backups of these containers (any of them); null for all, empty for none.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Page.</returns>
        Task<EnumerationResult<Backup>> EnumerateAsync(int maxResults, string? continuationToken, string? containerName, IReadOnlyCollection<string>? containerNames, CancellationToken token = default);

        /// <summary>
        /// Mark a backup completed with its export location and counts; the extent count is computed from its
        /// references.
        /// </summary>
        /// <param name="id">Backup identifier.</param>
        /// <param name="exportLocation">Export location.</param>
        /// <param name="objectCount">Objects.</param>
        /// <param name="totalBytes">Bytes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The completed backup, or null when it is gone.</returns>
        Task<Backup?> CompleteAsync(string id, string exportLocation, long objectCount, long totalBytes, CancellationToken token = default);

        /// <summary>
        /// Mark a backup failed and release its references.
        /// </summary>
        /// <param name="id">Backup identifier.</param>
        /// <param name="error">Reason.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Retained extents released by the failure (Deleting), for reclaiming.</returns>
        Task<IReadOnlyList<Extent>> FailAsync(string id, string error, CancellationToken token = default);

        /// <summary>
        /// Delete a backup, releasing its references (cascade).
        /// </summary>
        /// <param name="id">Backup identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Retained extents released (Deleting) for reclaiming, or null when the backup did not exist.</returns>
        Task<IReadOnlyList<Extent>?> DeleteAsync(string id, CancellationToken token = default);

        /// <summary>
        /// Take a backup's references and capture its objects at one point in time: every live string extent in
        /// scope is referenced, and every live structured value is referenced through its current snapshot, or
        /// through a snapshot the sink writes from the value as read at that point. Snapshots written for the
        /// backup are recorded (and referenced) after the point-in-time read.
        /// </summary>
        /// <param name="backup">The backup (state Creating); its container id sets the scope.</param>
        /// <param name="sink">Receives objects, snapshot writes, and progress.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What was captured.</returns>
        Task<BackupCaptureResult> CaptureAsync(Backup backup, IBackupCaptureSink sink, CancellationToken token = default);

        /// <summary>
        /// Completed backups due for deletion by retention: past their expiry, or beyond the newest
        /// <paramref name="maxBackups"/> (0 for no count limit).
        /// </summary>
        /// <param name="maxBackups">Most completed backups to keep, or 0.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Backup identifiers.</returns>
        Task<IReadOnlyList<string>> ListRetentionCandidatesAsync(int maxBackups, CancellationToken token = default);

        /// <summary>
        /// Backups still Creating that have not progressed for a while (their node died).
        /// </summary>
        /// <param name="unchangedFor">Age.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Backup identifiers.</returns>
        Task<IReadOnlyList<string>> ListStaleCreatingAsync(TimeSpan unchangedFor, CancellationToken token = default);

        /// <summary>
        /// Register a backup from its export (a database that has never seen it): insert the record if missing,
        /// insert each missing extent row as given (normally Retained), and reference every extent.
        /// </summary>
        /// <param name="backup">The backup record.</param>
        /// <param name="extents">The extents the backup references.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Extent rows inserted.</returns>
        Task<int> RegisterAsync(Backup backup, IReadOnlyList<Extent> extents, CancellationToken token = default);

        /// <summary>
        /// Restore a structured value from a backup's snapshot: insert it as the live value at its key (any live
        /// value there is tombstoned in the same transaction) with every member, and no snapshot yet.
        /// </summary>
        /// <param name="extent">The row to create (new id, container, key, labels, tags, expiry, value type).</param>
        /// <param name="value">Every member of the value.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The tombstoned rows (Deleting), for the caller to reclaim.</returns>
        Task<IReadOnlyList<Extent>> RestoreStructuredAsync(Extent extent, DataTypes.Envelopes.ValueEnvelope value, CancellationToken token = default);

        /// <summary>
        /// The extent identifiers a backup references.
        /// </summary>
        /// <param name="id">Backup identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Identifiers.</returns>
        Task<HashSet<string>> ReadReferencesAsync(string id, CancellationToken token = default);

        #endregion
    }
}
