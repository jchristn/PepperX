namespace PepperX.Core.Enums
{
    /// <summary>
    /// What a name in the namespace is (FILE_PROTOCOLS_PLAN.md FP3).
    /// </summary>
    public enum FsEntryKindEnum
    {
        /// <summary>
        /// A file: a string value.
        /// </summary>
        File = 1,

        /// <summary>
        /// A folder.
        /// </summary>
        Directory = 2,

        /// <summary>
        /// A symbolic link; its target is the object's content.
        /// </summary>
        Symlink = 3,

        /// <summary>
        /// A structured value (hash, list, set, and the rest), read-only as a file.
        /// </summary>
        Structured = 4
    }
}
