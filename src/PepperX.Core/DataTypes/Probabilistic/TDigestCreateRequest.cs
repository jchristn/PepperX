namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>TDIGEST.CREATE key [COMPRESSION compression]</c>.
    /// </summary>
    public sealed class TDigestCreateRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Compression.
        /// </summary>
        public long Compression { get; set; } = 100;

        /// <summary>
        /// An argument error Redis reports only after its key checks (so the operation raises it after them), or null.
        /// </summary>
        public string? ArgumentError { get; set; } = null;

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
