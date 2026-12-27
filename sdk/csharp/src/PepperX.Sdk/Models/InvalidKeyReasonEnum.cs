namespace PepperX.Sdk.Models
{
    /// <summary>
    /// Why a key cannot be a file path, as <see cref="PepperX.Sdk.InvalidKeyException.Reason"/> reports it. Every
    /// protocol refuses such a key at write.
    /// </summary>
    public enum InvalidKeyReasonEnum
    {
        /// <summary>
        /// The key is empty, or has an empty part between two slashes.
        /// </summary>
        EmptyPart,

        /// <summary>
        /// The key starts with a slash.
        /// </summary>
        LeadingSlash,

        /// <summary>
        /// A part is '.' or '..'.
        /// </summary>
        DotPart,

        /// <summary>
        /// The key contains a NUL byte.
        /// </summary>
        NulByte,

        /// <summary>
        /// A part is longer than 255 bytes.
        /// </summary>
        LongPart,

        /// <summary>
        /// A folder of the key is a file.
        /// </summary>
        ParentIsFile,

        /// <summary>
        /// The key names a folder, so it cannot also be a file.
        /// </summary>
        IsFolder,

        /// <summary>
        /// The key ending in '/' names a file, so it cannot also be a folder.
        /// </summary>
        IsFile,

        /// <summary>
        /// The key names a symbolic link, which object protocols do not write through.
        /// </summary>
        IsLink,

        /// <summary>
        /// A key ending in '/' is a folder and cannot hold content.
        /// </summary>
        FolderContent
    }
}
