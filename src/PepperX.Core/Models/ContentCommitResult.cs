namespace PepperX.Core.Models
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// What a content commit made. Not thread safe.
    /// </summary>
    public class ContentCommitResult
    {
        #region Public-Members

        /// <summary>
        /// Object ID.
        /// </summary>
        public long ObjectId { get; set; } = 0;

        /// <summary>
        /// The new version row (its extent identifier).
        /// </summary>
        public string ExtentId { get; set; } = String.Empty;

        /// <summary>
        /// Version ID.
        /// </summary>
        public string VersionId { get; set; } = Constants.NullVersionId;

        /// <summary>
        /// Change counter after the commit.
        /// </summary>
        public long ChangeCounter { get; set; } = 0;

        /// <summary>
        /// Logical size in bytes.
        /// </summary>
        public long SizeBytes { get; set; } = 0;

        /// <summary>
        /// How the content is stored.
        /// </summary>
        public ContentFormEnum ContentForm { get; set; } = ContentFormEnum.Extent;

        /// <summary>
        /// Number of pieces (0 unless a piece list).
        /// </summary>
        public int PieceCount { get; set; } = 0;

        /// <summary>
        /// Entity tag.
        /// </summary>
        public string? Etag { get; set; } = null;

        /// <summary>
        /// Bytes this commit wrote to new data extents (archive/FILE_PROTOCOLS_PLAN.md FP2): the new bytes, and any inline content it
        /// had to move into an extent. 0 when nothing new was stored in an extent (inline content, a resize, a copy by
        /// reference).
        /// </summary>
        public long DataBytesWritten { get; set; } = 0;

        /// <summary>
        /// FP2.7: bytes a server-side copy placed in the object, by reference or (for an inline source) by copying.
        /// </summary>
        public long BytesCopied { get; set; } = 0;

        /// <summary>
        /// The object's key when the commit was made.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// The object's container name.
        /// </summary>
        public string ContainerName { get; set; } = String.Empty;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty result.
        /// </summary>
        public ContentCommitResult()
        {
        }

        #endregion
    }
}
