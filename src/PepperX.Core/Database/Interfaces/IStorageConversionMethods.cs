namespace PepperX.Core.Database.Interfaces
{
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Models;

    /// <summary>
    /// What the conversion from the old Disk driver reads and changes. Nothing else uses it.
    /// </summary>
    public interface IStorageConversionMethods
    {
        /// <summary>
        /// Count what is left to do.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Totals.</returns>
        Task<LegacyTotals> CountAsync(CancellationToken token = default);

        /// <summary>
        /// Read rows whose file is in the old format, in the order of their identifiers.
        /// </summary>
        /// <param name="after">Identifier of the last row that was read, or null.</param>
        /// <param name="limit">Most rows.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Extents.</returns>
        Task<List<Extent>> ListAsync(string? after, int limit, CancellationToken token = default);

        /// <summary>
        /// Name the storage nodes in rows whose file was converted.
        /// </summary>
        /// <param name="extentIds">Rows.</param>
        /// <param name="location">New location.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task FinishAsync(IReadOnlyCollection<string> extentIds, string location, CancellationToken token = default);

        /// <summary>
        /// Name the storage nodes in a row whose value is in the database, and let its snapshot be written anew.
        /// </summary>
        /// <param name="extentId">Row.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task ForgetSnapshotAsync(string extentId, CancellationToken token = default);

        /// <summary>
        /// Whether a backup needs the file of a row.
        /// </summary>
        /// <param name="extentId">Row.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if one does.</returns>
        Task<bool> IsInBackupAsync(string extentId, CancellationToken token = default);

        /// <summary>
        /// Name the storage nodes in every row that has no file.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows changed.</returns>
        Task<int> FinishWithoutFileAsync(CancellationToken token = default);

        /// <summary>
        /// Read the staged parts whose file is in the old place.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Parts.</returns>
        Task<List<LegacyPart>> ListPartsAsync(CancellationToken token = default);

        /// <summary>
        /// Change the location of a staged part.
        /// </summary>
        /// <param name="partId">Row.</param>
        /// <param name="location">New location.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task FinishPartAsync(string partId, string location, CancellationToken token = default);

        /// <summary>
        /// Find which extents have a row.
        /// </summary>
        /// <param name="extentIds">Identifiers.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Those that have one.</returns>
        Task<HashSet<string>> FindKnownAsync(IReadOnlyCollection<string> extentIds, CancellationToken token = default);
    }
}
