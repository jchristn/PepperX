namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// Create a count-min sketch (<c>CMS.INITBYDIM key width depth</c>, <c>CMS.INITBYPROB key error probability</c>,
    /// each with an optional <c>CELL_SIZE n</c>).
    /// </summary>
    public sealed class CountMinInitRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// The command's lowercase Redis name (<c>cms.initbydim</c> or <c>cms.initbyprob</c>), carried on the engine's
        /// <c>Modified</c> event.
        /// </summary>
        public string Command { get; set; } = "cms.initbydim";

        /// <summary>
        /// Width.
        /// </summary>
        public ulong Width { get; set; } = 0;

        /// <summary>
        /// Depth.
        /// </summary>
        public ulong Depth { get; set; } = 0;

        /// <summary>
        /// Cell size.
        /// </summary>
        public byte CellSize { get; set; } = 4;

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
