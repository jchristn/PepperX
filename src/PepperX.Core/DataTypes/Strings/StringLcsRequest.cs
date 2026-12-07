namespace PepperX.Core.DataTypes.Strings
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Longest common subsequence of two strings (<c>LCS</c>). Missing keys count as empty strings.
    /// </summary>
    public sealed class StringLcsRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// First key.
        /// </summary>
        public string FirstKey { get; set; } = String.Empty;

        /// <summary>
        /// Second key.
        /// </summary>
        public string SecondKey { get; set; } = String.Empty;

        /// <summary>
        /// What to return.
        /// </summary>
        public LcsModeEnum Mode { get; set; } = LcsModeEnum.Sequence;

        /// <summary>
        /// Matches shorter than this are left out (<c>MINMATCHLEN</c>, <c>IDX</c> only).
        /// </summary>
        public long MinMatchLength { get; set; }

        /// <summary>
        /// Include each match's length (<c>WITHMATCHLEN</c>, <c>IDX</c> only).
        /// </summary>
        public bool WithMatchLength { get; set; }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            List<string> keys = new List<string>();
            keys.Add(FirstKey);
            keys.Add(SecondKey);
            return keys;
        }

        #endregion
    }
}
