namespace PepperX.Core.DataTypes.Strings
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// One matching range of an <c>LCS IDX</c> reply (inclusive byte offsets).
    /// </summary>
    public sealed class StringLcsMatch
    {
        #region Public-Members

        /// <summary>
        /// Start in the first string.
        /// </summary>
        public long FirstStart { get; set; }

        /// <summary>
        /// End in the first string.
        /// </summary>
        public long FirstEnd { get; set; }

        /// <summary>
        /// Start in the second string.
        /// </summary>
        public long SecondStart { get; set; }

        /// <summary>
        /// End in the second string.
        /// </summary>
        public long SecondEnd { get; set; }

        /// <summary>
        /// Match length.
        /// </summary>
        public long Length { get; set; }

        #endregion
    }
}
