namespace PepperX.Core.DataTypes.Streams
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// The result of <c>XINFO CONSUMERS</c>.
    /// </summary>
    public sealed class StreamConsumerInfoResult
    {
        #region Public-Members

        /// <summary>
        /// Consumers in name order.
        /// </summary>
        public List<StreamConsumerInfo> Consumers { get; set; } = new List<StreamConsumerInfo>();

        #endregion
    }
}
