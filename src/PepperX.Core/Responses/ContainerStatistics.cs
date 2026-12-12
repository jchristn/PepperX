namespace PepperX.Core.Responses
{
    using System;

    /// <summary>
    /// Per-container rollup used in the statistics response.
    /// </summary>
    public class ContainerStatistics
    {
        #region Public-Members

        /// <summary>
        /// Container identifier.
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// Container name.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// Number of active objects.
        /// </summary>
        public long ObjectCount { get; set; } = 0;

        /// <summary>
        /// Total bytes across active objects.
        /// </summary>
        public long TotalBytes { get; set; } = 0;

        /// <summary>
        /// Number of noncurrent object versions kept by versioning (D8); not counted in <see cref="ObjectCount"/>.
        /// </summary>
        public long NoncurrentVersionCount { get; set; } = 0;

        /// <summary>
        /// Total bytes of the noncurrent object versions (D8); not counted in <see cref="TotalBytes"/>.
        /// </summary>
        public long NoncurrentBytes { get; set; } = 0;

        /// <summary>
        /// Number of delete markers (D8).
        /// </summary>
        public long DeleteMarkerCount { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a container statistics rollup.
        /// </summary>
        public ContainerStatistics()
        {
        }

        #endregion
    }
}
