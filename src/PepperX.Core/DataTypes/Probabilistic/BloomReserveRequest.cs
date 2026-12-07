namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// Create a Bloom filter (<c>BF.RESERVE key error_rate capacity [EXPANSION n] [NONSCALING]</c>).
    /// </summary>
    public sealed class BloomReserveRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Error rate (already capped at 0.25).
        /// </summary>
        public double ErrorRate { get; set; } = 0.01;

        /// <summary>
        /// Initial capacity.
        /// </summary>
        public long Capacity { get; set; } = 100;

        /// <summary>
        /// Expansion factor.
        /// </summary>
        public long Expansion { get; set; } = 2;

        /// <summary>
        /// Whether the filter never adds links (also set by <c>EXPANSION 0</c>).
        /// </summary>
        public bool NonScaling { get; set; } = false;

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
