namespace PepperX.Core.DataTypes.SortedSets
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// A sorted-set range in every form (<c>ZRANGE</c> with <c>BYSCORE</c>/<c>BYLEX</c>/<c>REV</c>/<c>LIMIT</c>,
    /// and the legacy range commands). The parser normalizes <c>REV</c> forms so
    /// <see cref="MinScore"/>/<see cref="MinLex"/> is always the lower bound.
    /// </summary>
    public sealed class SortedSetRangeQuery
    {
        #region Public-Members

        /// <summary>
        /// How the range is addressed.
        /// </summary>
        public SortedSetRangeKindEnum Kind { get; set; } = SortedSetRangeKindEnum.Rank;

        /// <summary>
        /// Rank form: start index (negative from the end).
        /// </summary>
        public long Start { get; set; }

        /// <summary>
        /// Rank form: stop index (inclusive).
        /// </summary>
        public long Stop { get; set; }

        /// <summary>
        /// Score form: lower bound.
        /// </summary>
        public ScoreBound MinScore { get; set; }

        /// <summary>
        /// Score form: upper bound.
        /// </summary>
        public ScoreBound MaxScore { get; set; }

        /// <summary>
        /// Lex form: lower bound.
        /// </summary>
        public LexBound? MinLex { get; set; }

        /// <summary>
        /// Lex form: upper bound.
        /// </summary>
        public LexBound? MaxLex { get; set; }

        /// <summary>
        /// Highest first (<c>REV</c>, <c>ZREV*</c>). For the rank form, ranks count from the highest score.
        /// </summary>
        public bool Reverse { get; set; }

        /// <summary>
        /// Score and lex forms: members to skip (<c>LIMIT</c>).
        /// </summary>
        public long Offset { get; set; }

        /// <summary>
        /// Score and lex forms: members to return, or -1 for all (<c>LIMIT</c>; any negative means all).
        /// </summary>
        public long Count { get; set; } = -1;

        #endregion
    }
}
