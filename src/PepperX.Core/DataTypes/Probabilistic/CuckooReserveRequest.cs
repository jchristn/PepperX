namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// Create a Cuckoo filter (<c>CF.RESERVE key capacity [BUCKETSIZE n] [MAXITERATIONS n] [EXPANSION n]</c>).
    /// </summary>
    public sealed class CuckooReserveRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Capacity.
        /// </summary>
        public long Capacity { get; set; } = 1024;

        /// <summary>
        /// Slots per bucket.
        /// </summary>
        public long BucketSize { get; set; } = 2;

        /// <summary>
        /// Kick-out iterations.
        /// </summary>
        public long MaxIterations { get; set; } = 20;

        /// <summary>
        /// Expansion.
        /// </summary>
        public long Expansion { get; set; } = 1;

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
