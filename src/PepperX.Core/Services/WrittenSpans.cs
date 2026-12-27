namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Models;

    /// <summary>
    /// The one data extent a content commit wrote for its new bytes (archive/FILE_PROTOCOLS_PLAN.md FP2.1), and the pieces of each
    /// span inside it, with object offsets relative to the span's start. Not thread safe.
    /// </summary>
    internal sealed class WrittenSpans
    {
        #region Internal-Members

        /// <summary>
        /// The data extent (state Piece, or Pending until the commit promotes it).
        /// </summary>
        internal Extent Data { get; }

        /// <summary>
        /// For each span, in order, its pieces with offsets relative to the span's start. Never null.
        /// </summary>
        internal List<List<ContentPiece>> PerSpan { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="data">The data extent.</param>
        /// <param name="perSpan">Pieces of each span.</param>
        internal WrittenSpans(Extent data, List<List<ContentPiece>> perSpan)
        {
            Data = data ?? throw new ArgumentNullException(nameof(data));
            PerSpan = perSpan ?? throw new ArgumentNullException(nameof(perSpan));
        }

        #endregion
    }
}
