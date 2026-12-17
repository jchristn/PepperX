namespace PepperX.Core.DataTypes.Hashes
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Add a float to a hash field (<c>HINCRBYFLOAT</c>).
    /// </summary>
    public sealed class HashIncrementFloatRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// The field.
        /// </summary>
        public byte[] Field { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Amount to add (finite).
        /// </summary>
        public double Delta { get; set; }

        #endregion

        #region Internal-Members

        /// <summary>
        /// The amount as the client wrote it, or null. It keeps the digits that <see cref="Delta"/> cannot hold.
        /// </summary>
        internal byte[]? DeltaText { get; set; } = null;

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
