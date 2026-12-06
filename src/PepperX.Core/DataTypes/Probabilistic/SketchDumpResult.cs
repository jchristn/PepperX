namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One <c>SCANDUMP</c> step.
    /// </summary>
    public sealed class SketchDumpResult
    {
        #region Public-Members

        /// <summary>
        /// The iterator to reply with.
        /// </summary>
        public long Iterator { get; set; } = 0;

        /// <summary>
        /// The chunk, or null for a nil reply.
        /// </summary>
        public byte[]? Data { get; set; } = null;

        #endregion
    }
}
