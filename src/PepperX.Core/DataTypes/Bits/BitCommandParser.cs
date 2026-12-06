namespace PepperX.Core.DataTypes.Bits
{
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Parsing;

    /// <summary>
    /// Parses the bitmap and bitfield commands into requests, with Redis's argument errors.
    /// </summary>
    public static class BitCommandParser
    {
        #region Public-Members

        /// <summary>
        /// The family's command table entries.
        /// </summary>
        public static IReadOnlyList<DataTypeCommandSpec> Specs { get; } = new List<DataTypeCommandSpec>();

        #endregion
    }
}
