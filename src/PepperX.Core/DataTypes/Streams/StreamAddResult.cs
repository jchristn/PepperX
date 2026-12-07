namespace PepperX.Core.DataTypes.Streams
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// The new entry's id, or null when <c>NOMKSTREAM</c> found no stream.
    /// </summary>
    public sealed class StreamAddResult
    {
        #region Public-Members

        /// <summary>
        /// Id, or null.
        /// </summary>
        public StreamId? Id { get; set; }

        #endregion
    }
}
