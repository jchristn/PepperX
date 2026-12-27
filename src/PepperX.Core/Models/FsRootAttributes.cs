namespace PepperX.Core.Models
{
    using System;

    /// <summary>
    /// The attributes of a container's root folder that differ from the container's defaults (archive/FILE_PROTOCOLS_PLAN.md FP3.12).
    /// The root has no version row, so these are kept apart: a null property means the default (the container's default folder
    /// mode, owner, and group; Windows attributes 0; the container's creation time).
    /// </summary>
    public class FsRootAttributes
    {
        #region Public-Members

        /// <summary>
        /// Permission bits, or null for the container's default folder mode.
        /// </summary>
        public int? Mode { get; set; } = null;

        /// <summary>
        /// Owner, or null for the container's default.
        /// </summary>
        public long? Uid { get; set; } = null;

        /// <summary>
        /// Group, or null for the container's default.
        /// </summary>
        public long? Gid { get; set; } = null;

        /// <summary>
        /// Windows attributes, or null for none.
        /// </summary>
        public int? DosAttributes { get; set; } = null;

        /// <summary>
        /// Last access, UTC, or null for the container's creation time.
        /// </summary>
        public DateTime? AccessedUtc { get; set; } = null;

        /// <summary>
        /// Last change of the folder's names or of its modification time, UTC, or null for the container's creation time.
        /// </summary>
        public DateTime? ModifiedUtc { get; set; } = null;

        /// <summary>
        /// Last change of the folder's names or attributes, UTC, or null for the container's creation time.
        /// </summary>
        public DateTime? ChangedUtc { get; set; } = null;

        /// <summary>
        /// Changes so far: 0 for a root nobody changed, and one more for each change of its names or attributes.
        /// </summary>
        public long ChangeCounter { get; set; } = 0;

        #endregion

        #region Public-Methods

        /// <summary>
        /// A copy.
        /// </summary>
        /// <returns>The copy.</returns>
        public FsRootAttributes Clone()
        {
            return (FsRootAttributes)MemberwiseClone();
        }

        #endregion
    }
}
