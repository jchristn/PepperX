namespace PepperX.Core.Database.Interfaces
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Models;

    /// <summary>
    /// Unlink while open (archive/FILE_PROTOCOLS_PLAN.md F26, FP3.11): the open handles file protocol hosts record by object ID, and the
    /// deferred deletes of objects whose last name went while one was open. The deferral itself happens where the last name
    /// goes (<see cref="IExtentMethods.DeleteCurrentAsync(string, string, bool, bool, CancellationToken)"/> in an unversioned
    /// container): an object with an open handle becomes <see cref="PepperX.Core.Enums.ExtentStateEnum.Unlinked"/> instead of
    /// <see cref="PepperX.Core.Enums.ExtentStateEnum.Deleting"/>. In Durable mode every controller sees every handle, and the
    /// NFS and SMB state stores' own opens (<c>fs_opens</c> rows that name the object) count as handles too.
    /// </summary>
    /// <remarks>
    /// Times are the calling controller's clock, so a lease is judged as the file protocol state janitor judges it.
    /// Thread safety: every member may be called concurrently, and in Durable mode from many controllers.
    /// </remarks>
    public interface IDeferredDeleteMethods
    {
        /// <summary>
        /// Record an open handle on an object, owned by a controller whose lease is started or renewed here.
        /// </summary>
        /// <param name="handle">The handle; its key must be new.</param>
        /// <param name="lease">The owning controller's lease length.</param>
        /// <param name="now">Current time.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task RegisterHandleAsync(FsOpenHandle handle, TimeSpan lease, DateTimeOffset now, CancellationToken token = default);

        /// <summary>
        /// Remove an open handle.
        /// </summary>
        /// <param name="handleKey">Handle key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the handle was recorded and is now removed.</returns>
        Task<bool> ReleaseHandleAsync(string handleKey, CancellationToken token = default);

        /// <summary>
        /// Renew the lease of a controller's handles. A lease that already lapsed is not revived: its handles stop counting
        /// and the reaper removes them.
        /// </summary>
        /// <param name="nodeId">Controller.</param>
        /// <param name="lease">Lease length.</param>
        /// <param name="now">Current time.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the lease was live and is renewed; false when it is unknown or lapsed.</returns>
        Task<bool> RenewAsync(string nodeId, TimeSpan lease, DateTimeOffset now, CancellationToken token = default);

        /// <summary>
        /// Whether an object has an open handle whose owner holds a lease at <paramref name="now"/>.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="objectId">Object ID.</param>
        /// <param name="now">Current time.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when open.</returns>
        Task<bool> IsOpenAsync(string containerId, long objectId, DateTimeOffset now, CancellationToken token = default);

        /// <summary>
        /// The deferral decision for an object about to lose its last name (Durable: <c>pepperx_fs_defer_if_open</c>): when it
        /// has an open handle in an unversioned container, it becomes unlinked (its names go now) and the result is true, and
        /// the caller must not delete it; otherwise nothing changes and the result is false.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="objectId">Object ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when deferred.</returns>
        Task<bool> DeferIfOpenAsync(string containerId, long objectId, CancellationToken token = default);

        /// <summary>
        /// Remove the handles of controllers whose lease lapsed (or that never had one); they hold nothing any more.
        /// </summary>
        /// <param name="now">Current time.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Handles removed.</returns>
        Task<int> ExpireHandlesAsync(DateTimeOffset now, CancellationToken token = default);

        /// <summary>
        /// Free unlinked objects no live handle holds any more, oldest first: each object's row moves to
        /// <see cref="PepperX.Core.Enums.ExtentStateEnum.Deleting"/> and its deferred delete goes; the caller reclaims the
        /// returned rows as tombstones. Handles of controllers whose lease lapsed are removed first.
        /// </summary>
        /// <param name="now">Current time.</param>
        /// <param name="limit">Most objects, 1 or more.</param>
        /// <param name="containerId">Only this container, or null.</param>
        /// <param name="objectId">Only this object, or null.</param>
        /// <param name="force">Free them whatever handles remain (the container is being deleted).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The tombstoned rows and the handles removed.</returns>
        Task<DeferredDeleteReap> ReapAsync(DateTimeOffset now, int limit, string? containerId, long? objectId, bool force, CancellationToken token = default);

        /// <summary>
        /// List deferred deletes, oldest first.
        /// </summary>
        /// <param name="containerId">Only this container, or null.</param>
        /// <param name="limit">Most rows, 1 or more.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Deferred deletes.</returns>
        Task<IReadOnlyList<FsDeferredDelete>> ListAsync(string? containerId, int limit, CancellationToken token = default);

        /// <summary>
        /// Count the deferred deletes and the recorded handles.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Counts.</returns>
        Task<FsDeferredDeleteStatistics> ReadStatisticsAsync(CancellationToken token = default);
    }
}
