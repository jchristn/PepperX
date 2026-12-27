namespace PepperX.Core.Database.Interfaces
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Models;
    using PepperX.Core.Storage.Manifest;

    /// <summary>
    /// The manifest queue and segments (archive/FILE_PROTOCOLS_PLAN.md FP1.5), and the database side of restoring manifested
    /// objects in a rebuild. Durable mode only.
    /// </summary>
    public interface IManifestMethods
    {
        /// <summary>
        /// Containers that have records queued, or replaced extents that waited for one, up to a limit.
        /// </summary>
        /// <param name="limit">Most containers to return.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Container identifiers.</returns>
        Task<List<string>> ListQueuedContainersAsync(int limit, CancellationToken token = default);

        /// <summary>
        /// Take up to <paramref name="limit"/> waiting records of a container (no other writer takes them meanwhile), hand
        /// them to <paramref name="write"/> as one segment, and remove them once it returns. Nothing is removed when it
        /// throws.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="limit">Most records in the segment.</param>
        /// <param name="write">Writes the segment to the storage nodes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Records written; 0 when none were waiting.</returns>
        Task<int> DrainAsync(string containerId, int limit, Func<ManifestSegment, CancellationToken, Task> write, CancellationToken token = default);

        /// <summary>
        /// Records still waiting in the queue (not yet in a segment), oldest first: all of them, or those of one object. A
        /// repair reads them with the segments, so a delete committed but not yet written to a segment is not undone.
        /// </summary>
        /// <param name="objectId">Object ID, or null for every queued record.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Records.</returns>
        Task<List<ManifestRecord>> ReadQueuedAsync(long? objectId, CancellationToken token = default);

        /// <summary>
        /// Segments of a container written since its last checkpoint.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Count.</returns>
        Task<int> SegmentsSinceCheckpointAsync(string containerId, CancellationToken token = default);

        /// <summary>
        /// Write a checkpoint of a container: one segment with the whole manifested state (every manifested version row
        /// and its pieces), then forget every earlier segment and return their numbers for the caller to delete from
        /// storage. Returns null when another writer holds the container's checkpoint.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="write">Writes the segment to the storage nodes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Retired segment numbers, or null.</returns>
        Task<List<long>?> CheckpointAsync(string containerId, Func<ManifestSegment, CancellationToken, Task> write, CancellationToken token = default);

        /// <summary>
        /// Rebuild: put back a manifested version row with its pieces and the data extents they name (state Piece, when the
        /// database lacks them). A current version replaces the key's active row, which becomes noncurrent (versioned) or is
        /// tombstoned (returned, for the caller to finish); any other version goes in as noncurrent.
        /// </summary>
        /// <param name="row">The version row, its pieces in <c>CommitPieces</c>.</param>
        /// <param name="dataExtents">Data extent rows to add when missing.</param>
        /// <param name="current">Whether the version is the key's current one.</param>
        /// <param name="versioned">Whether the container is versioned.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The tombstoned row the version replaced, or null.</returns>
        Task<Extent?> RestoreVersionAsync(Extent row, IReadOnlyList<Extent> dataExtents, bool current, bool versioned, CancellationToken token = default);

        /// <summary>
        /// Rebuild: apply the attributes of a manifest record to a version row the extent headers already restored, when the
        /// record's change counter is higher than the row's.
        /// </summary>
        /// <param name="versionRowId">Version row.</param>
        /// <param name="posix">The record's attributes, or null for the defaults.</param>
        /// <param name="changeCounter">The record's change counter.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the row changed.</returns>
        Task<bool> ApplyAttributesAsync(string versionRowId, PosixAttributes? posix, long changeCounter, CancellationToken token = default);

        /// <summary>
        /// Rebuild: give an object the key of its last rename record (FP3.12), with its versions and delete markers, unless another
        /// object holds the key.
        /// </summary>
        /// <param name="containerId">Container.</param>
        /// <param name="objectId">Object.</param>
        /// <param name="key">The key the record names.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the object took the key.</returns>
        Task<bool> ApplyRenameAsync(string containerId, long objectId, string key, CancellationToken token = default);

        /// <summary>
        /// Rebuild: the files whose link count is above the number of names they came back with (FP4.9), after the names in the
        /// manifests were given back (FP4.10): the manifests of an earlier build name one key of an object.
        /// </summary>
        /// <param name="mutate">Set each link count to the names the file has.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The files, with the link counts they had.</returns>
        Task<IReadOnlyList<Extent>> FindMissingLinksAsync(bool mutate, CancellationToken token = default);

        /// <summary>
        /// Rebuild: number the segments written from now on above those already in storage. A database made anew counts from 1, and
        /// a later rebuild reads the segments in the order of their numbers.
        /// </summary>
        /// <param name="highest">Highest segment number in storage.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task AdvanceSegmentsAsync(long highest, CancellationToken token = default);

        /// <summary>
        /// Rebuild: move the object ID sequence past every object ID in use, and give rows whose object ID was allocated
        /// during the rebuild (files written before 0.7.0) new ones when that ID is also another object's.
        /// </summary>
        /// <param name="allocatedRowIds">Rows whose object ID the rebuild allocated.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows given new object IDs.</returns>
        Task<int> RepairObjectIdsAsync(IReadOnlyCollection<string> allocatedRowIds, CancellationToken token = default);
    }
}
