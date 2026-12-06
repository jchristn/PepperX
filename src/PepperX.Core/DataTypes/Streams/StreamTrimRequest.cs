namespace PepperX.Core.DataTypes.Streams
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Trim a stream (<c>XTRIM</c>).
    /// </summary>
    public sealed class StreamTrimRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// The rule.
        /// </summary>
        public StreamTrimSpec Trim { get; set; } = new StreamTrimSpec();

        /// <summary>
        /// Reference policy.
        /// </summary>
        public StreamReferencePolicyEnum Policy { get; set; } = StreamReferencePolicyEnum.KeepRef;

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            return new string[] { Key };
        }

        #endregion
    }
}
