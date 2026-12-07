namespace PepperX.Core.DataTypes.KeySpace
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Sort a list, set, or sorted set (<c>SORT</c>, <c>SORT_RO</c>). <c>BY</c> and <c>GET</c> patterns read
    /// other keys of the same container (<c>*</c> is replaced by the element, <c>-&gt;field</c> reads a hash
    /// field); those keys are read, not locked.
    /// </summary>
    public sealed class KeySortRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Weight pattern (<c>BY</c>), or null to sort by the elements. A pattern without <c>*</c> means no
        /// sorting.
        /// </summary>
        public byte[]? ByPattern { get; set; }

        /// <summary>
        /// Elements to skip (<c>LIMIT</c>).
        /// </summary>
        public long Offset { get; set; }

        /// <summary>
        /// Elements to return, or -1 for all (<c>LIMIT</c>).
        /// </summary>
        public long Count { get; set; } = -1;

        /// <summary>
        /// Patterns to return per element (<c>GET</c>; <c>#</c> is the element itself), or empty to return the
        /// elements.
        /// </summary>
        public List<byte[]> GetPatterns { get; set; } = new List<byte[]>();

        /// <summary>
        /// <c>DESC</c>.
        /// </summary>
        public bool Descending { get; set; }

        /// <summary>
        /// Compare as strings (<c>ALPHA</c>) instead of as doubles.
        /// </summary>
        public bool Alpha { get; set; }

        /// <summary>
        /// Store the result as a list here (<c>STORE</c>) instead of returning it; null for none.
        /// </summary>
        public string? Destination { get; set; }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            List<string> keys = new List<string>();
            keys.Add(Key);
            if (Destination != null) keys.Add(Destination);
            return keys;
        }

        #endregion
    }
}
