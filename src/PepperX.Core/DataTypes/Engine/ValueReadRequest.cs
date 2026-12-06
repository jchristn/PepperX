namespace PepperX.Core.DataTypes.Engine
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Read a whole value for REST, S3, WebSockets, or MCP (D12): its envelope, paged per
    /// <see cref="ValueEnvelopePager"/>.
    /// </summary>
    public sealed class ValueReadRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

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
