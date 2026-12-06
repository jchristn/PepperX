namespace PepperX.Core.DataTypes.Strings
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// The result of <c>LCS</c>.
    /// </summary>
    public sealed class StringLcsResult
    {
        #region Public-Members

        /// <summary>
        /// The subsequence (<see cref="LcsModeEnum.Sequence"/>).
        /// </summary>
        public byte[] Sequence { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Its length (every mode).
        /// </summary>
        public long Length { get; set; }

        /// <summary>
        /// Matching ranges, last match first as Redis lists them (<see cref="LcsModeEnum.Indexes"/>).
        /// </summary>
        public List<StringLcsMatch> Matches { get; set; } = new List<StringLcsMatch>();

        #endregion
    }
}
