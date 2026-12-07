namespace PepperX.Core.DataTypes.Streams
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Per-id codes of <c>XDELEX</c> and <c>XACKDEL</c>: -1 no such id, 1 deleted, 2 not deleted because
    /// references remain (<c>ACKED</c>).
    /// </summary>
    public sealed class StreamCodesResult
    {
        #region Public-Members

        /// <summary>
        /// One code per id.
        /// </summary>
        public List<long> Codes { get; set; } = new List<long>();

        #endregion
    }
}
