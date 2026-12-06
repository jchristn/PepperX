namespace PepperX.Core.DataTypes.Streams
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// The result of <c>XINFO GROUPS</c>.
    /// </summary>
    public sealed class StreamGroupInfoResult
    {
        #region Public-Members

        /// <summary>
        /// Groups in creation order.
        /// </summary>
        public List<StreamGroupInfo> Groups { get; set; } = new List<StreamGroupInfo>();

        #endregion
    }
}
