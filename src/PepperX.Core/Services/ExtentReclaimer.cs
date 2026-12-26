namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Storage;
    using SyslogLogging;

    /// <summary>
    /// The one place extent files are destroyed (D37). An extent that is no longer live is reclaimed under its row
    /// lock: when a backup or a restored object references it, it is kept as Retained; otherwise its files and row
    /// are destroyed together. Nothing is ever destroyed because a row is missing. Extents the reclaim releases (a
    /// structured value's snapshot, a retained extent whose last sharing row went) are reclaimed in turn. A driver
    /// without backup methods (Memory mode) keeps no files, so the row is simply purged.
    /// </summary>
    public sealed class ExtentReclaimer
    {
        #region Public-Members

        /// <summary>
        /// Extents reclaimed in one call at most, counting the released ones, so a chain can never loop. Default 10000.
        /// </summary>
        public int MaxChain
        {
            get
            {
                return _MaxChain;
            }
            set
            {
                _MaxChain = Math.Clamp(value, 1, 1000000);
            }
        }

        #endregion

        #region Private-Members

        private readonly string _Header = "[ExtentReclaimer] ";
        private readonly IMetadataDatabaseDriver _Db;
        private readonly IExtentStorageDriver _Storage;
        private readonly LoggingModule? _Logging;
        private int _MaxChain = 10000;

        // Extents waiting to be reclaimed. Those that arrive while a batch runs are reclaimed together by the next one: each
        // row delete checks every table that references extents, and one transaction takes the locks for that once.
        private const int _MaxBatch = 64;
        private const int _MaxRunners = 2;
        private const int _MarkBatch = 100;
        private readonly Queue<KeyValuePair<string, TaskCompletionSource<ExtentReclaimResult>>> _Waiting = new Queue<KeyValuePair<string, TaskCompletionSource<ExtentReclaimResult>>>();
        private int _Runners = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the reclaimer.
        /// </summary>
        /// <param name="db">Metadata database driver.</param>
        /// <param name="storage">Extent storage driver.</param>
        /// <param name="logging">Optional logging module.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public ExtentReclaimer(IMetadataDatabaseDriver db, IExtentStorageDriver storage, LoggingModule? logging = null)
        {
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Storage = storage ?? throw new ArgumentNullException(nameof(storage));
            _Logging = logging;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Reclaim an extent that is no longer live (Deleting, Pending, or Retained), then everything it releases.
        /// </summary>
        /// <param name="extent">The extent.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What happened to the extent itself.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="extent"/> is null.</exception>
        public async Task<ExtentReclaimOutcomeEnum> ReclaimAsync(Extent extent, CancellationToken token = default)
        {
            if (extent == null) throw new ArgumentNullException(nameof(extent));

            IBackupMethods? backups = _Db.Backups;
            if (backups == null)
            {
                if (!String.IsNullOrEmpty(extent.StorageLocation)) await _Storage.For(extent).DeleteAsync(extent.StorageLocation, token).ConfigureAwait(false);
                await _Db.Extents.PurgeAsync(extent.Id, token).ConfigureAwait(false);
                return ExtentReclaimOutcomeEnum.Destroyed;
            }

            ExtentReclaimOutcomeEnum first = ExtentReclaimOutcomeEnum.Skipped;
            Queue<string> queue = new Queue<string>();
            queue.Enqueue(extent.Id);
            int handled = 0;
            while (queue.Count > 0 && handled < _MaxChain)
            {
                token.ThrowIfCancellationRequested();
                string id = queue.Dequeue();
                ExtentReclaimResult result = await ReclaimTogetherAsync(backups, id).WaitAsync(token).ConfigureAwait(false);
                if (handled == 0) first = result.Outcome;
                handled++;

                await MarkForBackupsOnlyAsync(result.ForBackupsOnly, token).ConfigureAwait(false);
                foreach (Extent released in result.Released) queue.Enqueue(released.Id);
            }

            if (queue.Count > 0)
            {
                _Logging?.Warn(_Header + queue.Count + " released extent(s) left for the janitor after reclaiming " + extent.Id);
            }
            return first;
        }

        /// <summary>
        /// Reclaim several extents, logging (not throwing) individual failures.
        /// </summary>
        /// <param name="extents">Extents.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Extents destroyed.</returns>
        public async Task<int> ReclaimManyAsync(IEnumerable<Extent> extents, CancellationToken token = default)
        {
            if (extents == null) return 0;
            int destroyed = 0;
            foreach (Extent extent in extents)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (await ReclaimAsync(extent, token).ConfigureAwait(false) == ExtentReclaimOutcomeEnum.Destroyed) destroyed++;
                }
                catch (Exception ex) when (!(ex is OperationCanceledException))
                {
                    _Logging?.Warn(_Header + "could not reclaim extent " + extent.Id + ", the janitor will retry: " + ex.Message);
                }
            }
            return destroyed;
        }

        /// <summary>
        /// Reclaim many extents, most of them in one transaction. Those another session holds are left to it.
        /// </summary>
        /// <param name="backups">Backup methods.</param>
        /// <param name="extents">Extents.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Extents destroyed.</returns>
        internal async Task<int> ReclaimBatchAsync(IBackupMethods backups, IReadOnlyList<Extent> extents, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(backups);
            ArgumentNullException.ThrowIfNull(extents);
            int destroyed = 0;
            IReadOnlyList<Extent> next = extents;
            // Each round reclaims the snapshots that the one before released. They have none of their own.
            for (int round = 0; next.Count > 0 && round < 3; round++)
            {
                Dictionary<string, Extent> byId = new Dictionary<string, Extent>(StringComparer.Ordinal);
                foreach (Extent extent in next) byId[extent.Id] = extent;
                ExtentReclaimBatch batch;
                try
                {
                    batch = await backups.ReclaimSimpleAsync(byId.Keys, DestroyFilesAsync, token).ConfigureAwait(false);
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    // Nothing was committed. One of them may be the reason.
                    _Logging?.Debug(_Header + "reclaiming " + byId.Count + " extents one at a time after " + ex.Message);
                    return destroyed + await ReclaimManyAsync(next, token).ConfigureAwait(false);
                }
                destroyed += batch.Destroyed.Count;
                _Storage.ExtentsDeleted();
                await MarkForBackupsOnlyAsync(batch.ForBackupsOnly, token).ConfigureAwait(false);
                destroyed += await ReclaimManyAsync(batch.Declined.ConvertAll(id => byId[id]), token).ConfigureAwait(false);
                next = batch.Released;
            }
            return destroyed;
        }

        /// <summary>
        /// Mark the files of retained extents that only backups need, so that a rebuild from storage alone leaves their values deleted.
        /// Those that a row shares get no mark. A failure is logged, not thrown: a deleted value that a rebuild brings back is better
        /// than a live one that it does not.
        /// </summary>
        /// <param name="extentIds">Extent identifiers.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal Task MarkForBackupsOnlyAsync(IReadOnlyCollection<string> extentIds, CancellationToken token)
        {
            return MarkAsync(extentIds, false, token);
        }

        /// <summary>
        /// Settle the retained files of objects whose manifest records were just written. While the record of a piece list is queued, the
        /// file it replaced is kept without a mark. Now it is destroyed when nothing references it, and marked, unless it is, when
        /// something does.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="objectIds">Object IDs of the records.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task SettleReplacedAsync(string containerId, IReadOnlyCollection<long> objectIds, CancellationToken token)
        {
            if (objectIds.Count == 0 || _Db.Backups == null) return;
            List<string> retained;
            try
            {
                retained = await _Db.Backups.ListRetainedOfObjectsAsync(containerId, objectIds, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                _Logging?.Debug(_Header + "could not list the retained extents of " + objectIds.Count + " object(s): " + ex.Message);
                return;
            }
            // The rows are locked while their files are marked, so a few at a time.
            for (int at = 0; at < retained.Count; at += _MarkBatch)
            {
                List<string> batch = retained.GetRange(at, Math.Min(_MarkBatch, retained.Count - at));
                try
                {
                    IReadOnlyList<Extent> released = await _Db.Backups.ReleaseRetainedAsync(batch, token).ConfigureAwait(false);
                    foreach (Extent row in released) batch.Remove(row.Id);
                    if (released.Count > 0) await ReclaimBatchAsync(_Db.Backups, released, token).ConfigureAwait(false);
                }
                catch (Exception ex) when (!(ex is OperationCanceledException))
                {
                    _Logging?.Debug(_Header + "could not free replaced extents, the janitor will retry: " + ex.Message);
                }
                await MarkAsync(batch, true, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Whether a row owns the file at its storage location (and so may delete it). A row sharing another
        /// extent's file never does; a live structured value owns only a pre-v0.2.0 snapshot named after itself.
        /// </summary>
        /// <param name="extent">Row.</param>
        /// <returns>True when the row owns its file.</returns>
        public bool OwnsFile(Extent extent)
        {
            if (extent == null) return false;
            if (String.IsNullOrEmpty(extent.StorageLocation)) return false;
            if (!String.IsNullOrEmpty(extent.FileExtentId)) return false;
            if (extent.ValueType != ValueTypeEnum.String && String.IsNullOrEmpty(extent.SourceExtentId))
            {
                return String.Equals(_Storage.For(extent).ExtentIdOf(extent.StorageLocation), extent.Id, StringComparison.Ordinal);
            }
            return true;
        }

        #endregion

        #region Private-Methods

        private async Task MarkAsync(IReadOnlyCollection<string> extentIds, bool unlessMarked, CancellationToken token)
        {
            if (extentIds.Count == 0 || _Db.Backups == null) return;
            try
            {
                await _Db.Backups.MarkForBackupsOnlyAsync(extentIds, async (row, ct) =>
                {
                    if (!OwnsFile(row)) return;
                    if (unlessMarked)
                    {
                        ExtentExpiryRecord? had = await _Storage.For(row).ReadExpiryRecordAsync(row.StorageLocation, ct).ConfigureAwait(false);
                        if (had != null && had.ExpiresUtc <= DateTime.UtcNow) return;
                    }
                    ExtentExpiryRecord record = new ExtentExpiryRecord { ExtentId = row.Id, ExpiresUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow };
                    await _Storage.For(row).WriteExpiryRecordAsync(row.StorageLocation, record, ct).ConfigureAwait(false);
                }, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                _Logging?.Debug(_Header + "could not mark " + extentIds.Count + " retained extent(s): " + ex.Message);
            }
        }

        private Task<ExtentReclaimResult> ReclaimTogetherAsync(IBackupMethods backups, string id)
        {
            TaskCompletionSource<ExtentReclaimResult> done = new TaskCompletionSource<ExtentReclaimResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_Waiting)
            {
                _Waiting.Enqueue(new KeyValuePair<string, TaskCompletionSource<ExtentReclaimResult>>(id, done));
                if (_Runners >= _MaxRunners) return done.Task;
                _Runners++;
            }
            using (ExecutionContext.SuppressFlow())
            {
                _ = Task.Run(() => RunBatchesAsync(backups));
            }
            return done.Task;
        }

        private async Task RunBatchesAsync(IBackupMethods backups)
        {
            while (true)
            {
                List<KeyValuePair<string, TaskCompletionSource<ExtentReclaimResult>>> batch = new List<KeyValuePair<string, TaskCompletionSource<ExtentReclaimResult>>>();
                lock (_Waiting)
                {
                    while (batch.Count < _MaxBatch && _Waiting.Count > 0) batch.Add(_Waiting.Dequeue());
                    if (batch.Count == 0)
                    {
                        _Runners--;
                        return;
                    }
                }

                Dictionary<string, Extent> destroyed = new Dictionary<string, Extent>(StringComparer.Ordinal);
                ExtentReclaimBatch? together = null;
                if (batch.Count > 1)
                {
                    try
                    {
                        HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
                        foreach (KeyValuePair<string, TaskCompletionSource<ExtentReclaimResult>> item in batch) ids.Add(item.Key);
                        together = await backups.ReclaimSimpleAsync(ids, DestroyFilesAsync, CancellationToken.None).ConfigureAwait(false);
                        foreach (Extent row in together.Destroyed) destroyed[row.Id] = row;
                    }
                    catch (Exception ex)
                    {
                        // Nothing was committed, so each is reclaimed on its own; a file already gone is no obstacle.
                        _Logging?.Debug(_Header + "reclaiming " + batch.Count + " extents one at a time after " + ex.Message);
                    }
                }

                if (together != null) await MarkForBackupsOnlyAsync(together.ForBackupsOnly, CancellationToken.None).ConfigureAwait(false);
                foreach (KeyValuePair<string, TaskCompletionSource<ExtentReclaimResult>> item in batch)
                {
                    if (destroyed.Remove(item.Key, out Extent? row))
                    {
                        ExtentReclaimResult result = new ExtentReclaimResult { Extent = row, Outcome = ExtentReclaimOutcomeEnum.Destroyed };
                        result.Released.AddRange(together!.Released.FindAll(r => r.SourceExtentId == row.Id));
                        item.Value.TrySetResult(result);
                        continue;
                    }
                    try
                    {
                        item.Value.TrySetResult(await backups.ReclaimAsync(item.Key, DestroyFilesAsync, CancellationToken.None).ConfigureAwait(false));
                    }
                    catch (Exception ex)
                    {
                        item.Value.TrySetException(ex);
                    }
                }
                _Storage.ExtentsDeleted();
            }
        }

        private async Task DestroyFilesAsync(Extent row, CancellationToken token)
        {
            if (!OwnsFile(row)) return;
            IExtentStorageDriver driver = _Storage.For(row);
            if (!driver.DeletesWithRow) await driver.DeleteAsync(row.StorageLocation, token).ConfigureAwait(false);
        }

        #endregion
    }
}
