namespace PepperX.Core.Database.Interfaces
{
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Models;

    /// <summary>
    /// Receives what a driver captures while it takes a backup (D37): the metadata of every object, snapshots to
    /// write for structured values whose current snapshot is stale, and progress. The driver calls it while it
    /// holds the backup's point-in-time snapshot of the database, so everything it reports is consistent.
    /// </summary>
    public interface IBackupCaptureSink
    {
        /// <summary>
        /// Record one object of the backup.
        /// </summary>
        /// <param name="record">Object record.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task OnObjectAsync(BackupObjectRecord record, CancellationToken token);

        /// <summary>
        /// Write a snapshot of a structured value as read at the backup's point in time: record an intent row for
        /// a new snapshot extent, then write its file.
        /// </summary>
        /// <param name="live">The live value's row (with labels and tags).</param>
        /// <param name="value">The value as read at the backup's point in time.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The written snapshot.</returns>
        Task<BackupSnapshotCapture> WriteSnapshotAsync(Extent live, ValueEnvelope value, CancellationToken token);

        /// <summary>
        /// Report progress.
        /// </summary>
        /// <param name="planned">Objects found at the start.</param>
        /// <param name="processed">Objects recorded so far.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task OnProgressAsync(long planned, long processed, CancellationToken token);

        /// <summary>
        /// Discard every object recorded so far: the point-in-time read lost a race with a concurrent change
        /// (a serialization failure) and starts over. Snapshots already written are kept and settled by the driver.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task OnRestartAsync(CancellationToken token);
    }
}
