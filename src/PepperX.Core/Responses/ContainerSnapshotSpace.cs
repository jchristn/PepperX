namespace PepperX.Core.Responses
{
    using System;

    /// <summary>
    /// How a container's space divides between live data and its snapshots (archive/SNAPSHOTS_AND_CLONES_PLAN.md SN7).
    /// </summary>
    public class ContainerSnapshotSpace
    {
        #region Public-Members

        /// <summary>
        /// Container name.
        /// </summary>
        public string ContainerName { get; set; } = String.Empty;

        /// <summary>
        /// Bytes of the container's live objects (current and noncurrent versions).
        /// </summary>
        public long LiveBytes { get; set; } = 0;

        /// <summary>
        /// Bytes only the container's snapshots hold: deleting every snapshot would free them.
        /// </summary>
        public long SnapshotExclusiveBytes { get; set; } = 0;

        /// <summary>
        /// Bytes the container's snapshots share with its live data: counted in <see cref="LiveBytes"/> too.
        /// </summary>
        public long SharedBytes { get; set; } = 0;

        /// <summary>
        /// The container's snapshots in any state.
        /// </summary>
        public long SnapshotCount { get; set; } = 0;

        #endregion
    }
}
