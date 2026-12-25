namespace PepperX.Core.Database.Interfaces
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Models;

    /// <summary>
    /// Stored NFS exports (FP7.2) and the cluster's NFS filehandle secret. Exports are few, so they are read whole.
    /// Deleting a container deletes its exports.
    /// </summary>
    public interface INfsExportMethods
    {
        /// <summary>
        /// Every export, ordered by name. <see cref="NfsExport.Path"/> and <see cref="NfsExport.ContainerName"/> are not set.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Exports.</returns>
        Task<List<NfsExport>> ReadAllAsync(CancellationToken token = default);

        /// <summary>
        /// One export by ID, or null.
        /// </summary>
        /// <param name="id">Export ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The export, or null.</returns>
        Task<NfsExport?> ReadAsync(string id, CancellationToken token = default);

        /// <summary>
        /// Store a new export. The name must be unique ignoring case.
        /// </summary>
        /// <param name="export">Export.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when stored; false when another export has the name.</returns>
        Task<bool> CreateAsync(NfsExport export, CancellationToken token = default);

        /// <summary>
        /// Replace an export's fields (not its ID, creation time, or last client).
        /// </summary>
        /// <param name="export">Export.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when replaced; false when another export has the name.</returns>
        /// <exception cref="KeyNotFoundException">No export has the ID.</exception>
        Task<bool> UpdateAsync(NfsExport export, CancellationToken token = default);

        /// <summary>
        /// Delete an export.
        /// </summary>
        /// <param name="id">Export ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when it existed.</returns>
        Task<bool> DeleteAsync(string id, CancellationToken token = default);

        /// <summary>
        /// Record the last client that mounted an export.
        /// </summary>
        /// <param name="id">Export ID.</param>
        /// <param name="address">Client address.</param>
        /// <param name="utc">When.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task RecordClientAsync(string id, string address, DateTime utc, CancellationToken token = default);

        /// <summary>
        /// The cluster's filehandle secret: the stored one, or <paramref name="candidate"/> stored now when there is none.
        /// </summary>
        /// <param name="candidate">A new random secret to store when none is stored.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The secret every controller uses.</returns>
        Task<byte[]> ReadOrCreateFileHandleSecretAsync(byte[] candidate, CancellationToken token = default);
    }
}
