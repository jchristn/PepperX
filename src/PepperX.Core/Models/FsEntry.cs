namespace PepperX.Core.Models
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// A name in a container's namespace (archive/FILE_PROTOCOLS_PLAN.md FP3): which object it names and what kind of object that is.
    /// </summary>
    public class FsEntry
    {
        #region Public-Members

        /// <summary>
        /// Entry ID: stable while the name exists, and the cookie a directory listing resumes after. 0 for the root and, in
        /// Memory mode, for every name.
        /// </summary>
        public long EntryId { get; set; } = 0;

        /// <summary>
        /// Object the name refers to. 0 for a folder that exists only because it holds names, in Memory mode.
        /// </summary>
        public long ObjectId { get; set; } = 0;

        /// <summary>
        /// Name within its folder; empty for the root.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// Path from the root, without a trailing '/'; empty for the root.
        /// </summary>
        public string Path { get; set; } = String.Empty;

        /// <summary>
        /// Kind of object.
        /// </summary>
        public FsEntryKindEnum Kind { get; set; } = FsEntryKindEnum.File;

        /// <summary>
        /// Target of a symbolic link, else null.
        /// </summary>
        public string? SymlinkTarget { get; set; } = null;

        /// <summary>
        /// True for a file whose last name went while a client had it open (F26): it has no name and no path, and is reached by its
        /// object ID until the last open is closed.
        /// </summary>
        public bool IsUnlinked { get; set; } = false;

        #endregion
    }
}
