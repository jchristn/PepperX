namespace PepperX.Core.DataTypes.Engine
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Envelopes;

    /// <summary>
    /// Read one version of a key's value by version ID (S3_VERSIONING_PLAN.md D10, V25): its envelope, paged per
    /// <see cref="ValueEnvelopePager"/>, exactly as <see cref="ValueReadRequest"/> reads the current value.
    /// </summary>
    public sealed class ValueVersionReadRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// The version ID (a generated ID, or <c>null</c> for the null version).
        /// </summary>
        public string VersionId { get; set; } = String.Empty;

        /// <summary>
        /// Members to skip (<c>?offset=</c>).
        /// </summary>
        public long Offset { get; set; }

        /// <summary>
        /// Members to return (<c>?count=</c>), or null for as many as the render limit allows.
        /// </summary>
        public long? Count { get; set; }

        /// <summary>
        /// Render limit (<c>Storage.MaxRenderMembers</c>).
        /// </summary>
        public int MaxRenderMembers { get; set; } = 10000;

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
