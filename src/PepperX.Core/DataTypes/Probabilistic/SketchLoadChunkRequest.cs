namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>BF.LOADCHUNK key iterator data</c> and <c>CF.LOADCHUNK key iterator data</c>.
    /// </summary>
    public sealed class SketchLoadChunkRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Iterator.
        /// </summary>
        public long Iterator { get; set; } = 0;

        /// <summary>
        /// The chunk.
        /// </summary>
        public byte[] Data { get; set; } = Array.Empty<byte>();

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
