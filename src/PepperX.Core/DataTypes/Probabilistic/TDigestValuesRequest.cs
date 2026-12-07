namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// A key and numeric arguments: values (<c>TDIGEST.CDF</c>, <c>TDIGEST.RANK</c>, <c>TDIGEST.REVRANK</c>),
    /// quantiles (<c>TDIGEST.QUANTILE</c>), or ranks (<c>TDIGEST.BYRANK</c>, <c>TDIGEST.BYREVRANK</c>).
    /// </summary>
    public sealed class TDigestValuesRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Values or quantiles.
        /// </summary>
        public List<double> Values { get; set; } = new List<double>();

        /// <summary>
        /// Ranks.
        /// </summary>
        public List<long> Ranks { get; set; } = new List<long>();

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
