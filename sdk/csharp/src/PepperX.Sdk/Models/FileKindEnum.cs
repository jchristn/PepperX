namespace PepperX.Sdk.Models
{
    /// <summary>
    /// What a node filesystem entry is.
    /// </summary>
    public enum FileKindEnum
    {
        /// <summary>
        /// A file: bytes that can be read and written by range.
        /// </summary>
        File,

        /// <summary>
        /// A folder.
        /// </summary>
        Directory,

        /// <summary>
        /// A symbolic link; its target is text, stored as given and not resolved.
        /// </summary>
        Symlink,

        /// <summary>
        /// A structured value (a hash, stream, list, and so on), read-only as a file.
        /// </summary>
        StructuredValue,

        /// <summary>
        /// A FIFO (named pipe): a name with attributes and no data. Nothing passes through it.
        /// </summary>
        Fifo,

        /// <summary>
        /// A character device: its numbers and no data.
        /// </summary>
        CharacterDevice,

        /// <summary>
        /// A block device: its numbers and no data.
        /// </summary>
        BlockDevice,

        /// <summary>
        /// A socket: a name with attributes and no data.
        /// </summary>
        Socket
    }
}
