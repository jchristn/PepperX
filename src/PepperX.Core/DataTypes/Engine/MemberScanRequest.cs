namespace PepperX.Core.DataTypes.Engine
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// One page of a member scan of a hash, set, or sorted set (<c>HSCAN</c>, <c>SSCAN</c>, <c>ZSCAN</c>).
    /// </summary>
    public sealed class MemberScanRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Cursor from the previous page, or 0 to start. Engines choose the encoding; a cursor stays valid across
        /// nodes in Durable mode (M10-05).
        /// </summary>
        public ulong Cursor { get; set; }

        /// <summary>
        /// Glob pattern, or null for all members. <c>MATCH *</c> is given as null, because Redis skips matching
        /// for it (so the empty member is returned).
        /// </summary>
        public byte[]? Pattern { get; set; }

        /// <summary>
        /// Work hint (<c>COUNT</c>), at least 1.
        /// </summary>
        public long Count { get; set; } = 10;

        /// <summary>
        /// For <c>HSCAN</c>: return fields only (<c>NOVALUES</c>).
        /// </summary>
        public bool NoValues { get; set; }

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
