namespace PepperX.Core.DataTypes.SortedSets
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Move the lowest, highest, or a score range of members to another sorted set, keeping scores (<c>ZMOVE</c>,
    /// Redis 8.12; the try step of <c>BZMOVE</c>).
    /// </summary>
    public sealed class SortedSetMoveRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Source key.
        /// </summary>
        public string Source { get; set; } = String.Empty;

        /// <summary>
        /// Destination key.
        /// </summary>
        public string Destination { get; set; } = String.Empty;

        /// <summary>
        /// Selection.
        /// </summary>
        public SortedSetMoveSelectionEnum Selection { get; set; } = SortedSetMoveSelectionEnum.Min;

        /// <summary>
        /// Lower bound for <see cref="SortedSetMoveSelectionEnum.Score"/>.
        /// </summary>
        public ScoreBound MinScore { get; set; }

        /// <summary>
        /// Upper bound for <see cref="SortedSetMoveSelectionEnum.Score"/>.
        /// </summary>
        public ScoreBound MaxScore { get; set; }

        /// <summary>
        /// Members to move at most (<c>COUNT</c>, at least 1).
        /// </summary>
        public long Count { get; set; } = 1;

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            List<string> keys = new List<string>();
            keys.Add(Source);
            keys.Add(Destination);
            return keys;
        }

        #endregion
    }
}
