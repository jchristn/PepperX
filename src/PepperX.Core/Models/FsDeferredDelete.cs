namespace PepperX.Core.Models
{
    using System;

    /// <summary>
    /// An object whose last name was removed while a file client held it open (archive/FILE_PROTOCOLS_PLAN.md F26): it has no name on
    /// any protocol, keeps its content, and is freed by the deferred-delete reaper at its last close or when the controller
    /// holding its last open handle loses its lease.
    /// </summary>
    public sealed class FsDeferredDelete
    {
        #region Public-Members

        /// <summary>
        /// Object ID.
        /// </summary>
        public long ObjectId { get; set; } = 0;

        /// <summary>
        /// Container identifier.
        /// </summary>
        public string ContainerId { get; set; } = String.Empty;

        /// <summary>
        /// The key the object had when its last name went.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Logical size of the object's content when its last name went, in bytes.
        /// </summary>
        public long SizeBytes { get; set; } = 0;

        /// <summary>
        /// When its last name went, UTC.
        /// </summary>
        public DateTimeOffset UnlinkedUtc { get; set; } = DateTimeOffset.MinValue;

        #endregion
    }
}
