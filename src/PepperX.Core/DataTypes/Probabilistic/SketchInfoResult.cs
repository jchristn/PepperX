namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The fields of a <c>*.INFO</c> reply, in Redis's order.
    /// </summary>
    public sealed class SketchInfoResult
    {
        #region Public-Members

        /// <summary>
        /// Fields.
        /// </summary>
        public List<SketchInfoField> Fields { get; set; } = new List<SketchInfoField>();

        /// <summary>
        /// <c>BF.INFO key field</c>: one field, a one-element array in RESP2 and a one-pair map in RESP3.
        /// </summary>
        public bool SingleField { get; set; } = false;

        #endregion
    }
}
