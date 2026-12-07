namespace PepperX.Core.DataTypes.Streams
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// A stream and where to read it from (<c>XREAD</c>, <c>XREADGROUP</c>).
    /// </summary>
    public sealed class StreamReadPosition
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Start kind.
        /// </summary>
        public StreamReadStartKindEnum Kind { get; set; } = StreamReadStartKindEnum.Id;

        /// <summary>
        /// The id for <see cref="StreamReadStartKindEnum.Id"/>.
        /// </summary>
        public StreamId Id { get; set; }

        #endregion
    }
}
