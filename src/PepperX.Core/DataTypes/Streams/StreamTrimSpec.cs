namespace PepperX.Core.DataTypes.Streams
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// A trimming rule (<c>MAXLEN</c> or <c>MINID</c>, exact or <c>~</c>, with <c>LIMIT</c>).
    /// </summary>
    public sealed class StreamTrimSpec
    {
        #region Public-Members

        /// <summary>
        /// Strategy.
        /// </summary>
        public StreamTrimStrategyEnum Strategy { get; set; } = StreamTrimStrategyEnum.None;

        /// <summary>
        /// <c>~</c>: the engine may trim less (Memory: whole nodes as Redis; Durable: exact).
        /// </summary>
        public bool Approximate { get; set; }

        /// <summary>
        /// Entries to keep for <c>MAXLEN</c>.
        /// </summary>
        public long MaxLength { get; set; }

        /// <summary>
        /// Lowest id to keep for <c>MINID</c>.
        /// </summary>
        public StreamId MinId { get; set; }

        /// <summary>
        /// Entries to remove at most (<c>LIMIT</c>, approximate only), or null for the default (100 times the
        /// node size in Redis; engines document theirs).
        /// </summary>
        public long? Limit { get; set; }

        #endregion
    }
}
