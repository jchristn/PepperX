namespace PepperX.Core.DataTypes.Streams
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// The result of a stream read: only streams with entries (or, for a group history read, every requested
    /// stream).
    /// </summary>
    public sealed class StreamReadResult
    {
        #region Public-Members

        /// <summary>
        /// Streams in request order.
        /// </summary>
        public List<StreamReadStream> Streams { get; set; } = new List<StreamReadStream>();

        /// <summary>
        /// Per requested position, the concrete id the read started after (<c>$</c> and <c>+</c> resolved). The
        /// blocking registry retries with these, as Redis does.
        /// </summary>
        public List<StreamId> ResolvedIds { get; set; } = new List<StreamId>();

        #endregion
    }
}
