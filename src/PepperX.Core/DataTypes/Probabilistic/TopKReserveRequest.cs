namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>TOPK.RESERVE key k [width depth decay]</c>.
    /// </summary>
    public sealed class TopKReserveRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// k.
        /// </summary>
        public uint K { get; set; } = 1;

        /// <summary>
        /// Width.
        /// </summary>
        public uint Width { get; set; } = 8;

        /// <summary>
        /// Depth.
        /// </summary>
        public uint Depth { get; set; } = 7;

        /// <summary>
        /// Decay.
        /// </summary>
        public double Decay { get; set; } = 0.9;

        /// <summary>
        /// An argument error Redis reports only after its key checks (so the operation raises it after them), or null.
        /// </summary>
        public string? ArgumentError { get; set; } = null;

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
