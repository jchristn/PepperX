namespace PepperX.Core.DataTypes.Hashes
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Set hash fields, creating the hash (<c>HSET</c>, <c>HMSET</c>, <c>HSETNX</c>). Setting a field clears its
    /// field expiry. A field named twice takes its last value.
    /// </summary>
    public sealed class HashSetRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Fields and values (expiry ignored).
        /// </summary>
        public List<HashFieldEntry> Fields { get; set; } = new List<HashFieldEntry>();

        /// <summary>
        /// <c>HSETNX</c>: set the single field only when it does not exist.
        /// </summary>
        public bool OnlyIfNew { get; set; }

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
