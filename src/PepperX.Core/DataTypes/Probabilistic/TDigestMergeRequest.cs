namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>TDIGEST.MERGE destination numkeys source [source ...] [COMPRESSION compression] [OVERRIDE]</c>.
    /// </summary>
    public sealed class TDigestMergeRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Destination key.
        /// </summary>
        public string Destination { get; set; } = String.Empty;

        /// <summary>
        /// Source keys (empty when <see cref="ArgumentError"/> is set).
        /// </summary>
        public List<string> Sources { get; set; } = new List<string>();

        /// <summary>
        /// <c>COMPRESSION</c>, or null.
        /// </summary>
        public long? Compression { get; set; } = null;

        /// <summary>
        /// <c>OVERRIDE</c>: ignore the destination's current contents.
        /// </summary>
        public bool Override { get; set; } = false;

        /// <summary>
        /// An argument error raised after the destination type check, or null.
        /// </summary>
        public string? ArgumentError { get; set; } = null;

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            List<string> keys = new List<string> { Destination };
            keys.AddRange(Sources);
            return keys;
        }

        #endregion
    }
}
