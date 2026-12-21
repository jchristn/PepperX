namespace PepperX.Core.Requests
{
    using System;

    /// <summary>
    /// Take a snapshot of a container.
    /// </summary>
    public class SnapshotCreateRequest
    {
        #region Public-Members

        /// <summary>
        /// Name, unique within the container (1 to 255 characters: letters, digits, <c>.</c>, <c>_</c>, <c>-</c>). Defaults to the
        /// snapshot's identifier.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// Optional description, at most 1024 characters.
        /// </summary>
        public string? Description { get; set; } = null;

        /// <summary>
        /// Days to keep the snapshot, or null (and 0) to keep it until it is deleted. Ignored when <see cref="ExpiresUtc"/> is set.
        /// </summary>
        public int? RetentionDays { get; set; } = null;

        /// <summary>
        /// UTC time to delete the snapshot at, or null.
        /// </summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SnapshotCreateRequest()
        {
        }

        #endregion
    }
}
