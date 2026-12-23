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
