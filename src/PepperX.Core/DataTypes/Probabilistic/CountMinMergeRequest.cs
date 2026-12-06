namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>CMS.MERGE destination numkeys source [source ...] [WEIGHTS weight [weight ...]]</c>.
    /// </summary>
    public sealed class CountMinMergeRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Destination key (must exist).
        /// </summary>
        public string Destination { get; set; } = String.Empty;

        /// <summary>
        /// Source keys (empty when <see cref="ArgumentError"/> is set).
        /// </summary>
        public List<string> Sources { get; set; } = new List<string>();

        /// <summary>
        /// Weights, one per source up to <see cref="WeightErrorIndex"/>.
        /// </summary>
        public List<long> Weights { get; set; } = new List<long>();

        /// <summary>
        /// Index of the first weight that does not parse (raised when that source is reached), or -1.
        /// </summary>
        public int WeightErrorIndex { get; set; } = -1;

        /// <summary>
        /// A numkeys or structure error, raised after the destination check, or null.
        /// </summary>
        public string? ArgumentError { get; set; } = null;

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            List<string> keys = new List<string> { Destination };
            keys.AddRange(Sources);
            return keys;
        }

        #endregion
    }
}
