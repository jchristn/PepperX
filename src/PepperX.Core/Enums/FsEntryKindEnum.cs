namespace PepperX.Core.Enums
{
    /// <summary>
    /// What a name in the namespace is (archive/FILE_PROTOCOLS_PLAN.md FP3).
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
        Structured = 4,

        /// <summary>
        /// A FIFO (named pipe): a name and attributes, no data.
        /// </summary>
        Fifo = 5,

        /// <summary>
        /// A character device: its numbers, no data.
        /// </summary>
        CharacterDevice = 6,

        /// <summary>
        /// A block device: its numbers, no data.
        /// </summary>
        BlockDevice = 7,

        /// <summary>
        /// A socket: a name and attributes, no data.
        /// </summary>
        Socket = 8
    }
}
