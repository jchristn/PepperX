namespace PepperX.Core.DataTypes.HyperLogLogs
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Merge HyperLogLogs into a destination, which is included in the merge (<c>PFMERGE</c>).
    /// </summary>
    public sealed class HyperLogLogMergeRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Destination key.
        /// </summary>
        public string Destination { get; set; } = String.Empty;

        /// <summary>
        /// Source keys (possibly none).
        /// </summary>
        public List<string> Sources { get; set; } = new List<string>();

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            List<string> keys = new List<string>();
            keys.Add(Destination);
            keys.AddRange(Sources);
            return keys;
        }

        #endregion
    }
}
