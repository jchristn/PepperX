namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// How a container's space divides between live data and its snapshots.
    /// </summary>
    public class ContainerSnapshotSpace
    {
        #region Public-Members

        /// <summary>Container name.</summary>
        public string ContainerName { get; set; } = String.Empty;

        /// <summary>Bytes of live data.</summary>
        public long LiveBytes { get; set; } = 0;

        /// <summary>Bytes only the container's snapshots hold; deleting every snapshot frees them.</summary>
        public long SnapshotExclusiveBytes { get; set; } = 0;

        /// <summary>Bytes the snapshots share with live data.</summary>
        public long SharedBytes { get; set; } = 0;

        /// <summary>Snapshots of the container.</summary>
        public long SnapshotCount { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ContainerSnapshotSpace()
        {
        }

        #endregion
    }
}
