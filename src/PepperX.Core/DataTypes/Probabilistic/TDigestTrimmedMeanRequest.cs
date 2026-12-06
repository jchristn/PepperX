namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>TDIGEST.TRIMMED_MEAN key low_cut_percentile high_cut_percentile</c>.
    /// </summary>
    public sealed class TDigestTrimmedMeanRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Low cut.
        /// </summary>
        public double Low { get; set; } = 0;

        /// <summary>
        /// High cut.
        /// </summary>
        public double High { get; set; } = 1;

        /// <summary>
        /// An argument error Redis reports only after its key checks (so the operation raises it after them), or null.
        /// </summary>
        public string? ArgumentError { get; set; } = null;

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            return new string[] { Key };
        }

        #endregion
    }
}
