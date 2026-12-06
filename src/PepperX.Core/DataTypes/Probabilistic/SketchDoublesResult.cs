namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Double results (<c>TDIGEST.QUANTILE</c>, <c>TDIGEST.CDF</c>, <c>TDIGEST.BYRANK</c>, <c>TDIGEST.MIN</c>, and the rest).
    /// </summary>
    public sealed class SketchDoublesResult
    {
        #region Public-Members

        /// <summary>
        /// Values.
        /// </summary>
        public List<double> Values { get; set; } = new List<double>();

        #endregion
    }
}
