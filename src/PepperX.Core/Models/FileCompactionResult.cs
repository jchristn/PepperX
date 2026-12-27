namespace PepperX.Core.Models
{
    using PepperX.Core.Enums;

    /// <summary>
    /// What a compaction of one object did (archive/FILE_PROTOCOLS_PLAN.md FP2.5).
    /// </summary>
    public class FileCompactionResult
    {
        #region Public-Members

        /// <summary>
        /// Object ID.
        /// </summary>
        public long ObjectId { get; set; } = 0;

        /// <summary>
        /// How it ended. When some commits succeeded before a conflict, <see cref="FileCompactionStatusEnum.Conflict"/> with
        /// the counts of what was committed.
        /// </summary>
        public FileCompactionStatusEnum Status { get; set; } = FileCompactionStatusEnum.NotNeeded;

        /// <summary>
        /// Windows of the piece size rewritten.
        /// </summary>
        public int WindowsRewritten { get; set; } = 0;

        /// <summary>
        /// Pieces before.
        /// </summary>
        public int PiecesBefore { get; set; } = 0;

        /// <summary>
        /// Pieces after.
        /// </summary>
        public int PiecesAfter { get; set; } = 0;

        /// <summary>
        /// Bytes written to new data extents.
        /// </summary>
        public long BytesWritten { get; set; } = 0;

        /// <summary>
        /// Commits made.
        /// </summary>
        public int Commits { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileCompactionResult()
        {
        }

        #endregion
    }
}
