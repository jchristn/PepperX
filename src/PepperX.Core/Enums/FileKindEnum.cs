namespace PepperX.Core.Enums
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// What a name in a container's folder tree is, as the filesystem API reports it (archive/FILE_PROTOCOLS_PLAN.md FP6, design/files/DX.md).
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum FileKindEnum
    {
        /// <summary>
        /// A file: bytes, readable and writable by range.
        /// </summary>
        File,

        /// <summary>
        /// A folder.
        /// </summary>
        Directory,

        /// <summary>
        /// A symbolic link; its target is stored as given and not resolved.
        /// </summary>
        Symlink,

        /// <summary>
        /// A hash, list, set, sorted set, stream, or other structured value: read-only as a file.
        /// </summary>
        StructuredValue,

        /// <summary>
        /// A FIFO (named pipe): a name with attributes and no data. PepperX keeps it for clients; nothing passes through it.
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
