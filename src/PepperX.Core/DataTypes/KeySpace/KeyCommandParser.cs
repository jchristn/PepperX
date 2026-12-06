namespace PepperX.Core.DataTypes.KeySpace
{
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Parsing;

    /// <summary>
    /// Parses the key and expiry commands into requests, with Redis's argument errors.
    /// </summary>
    public static class KeyCommandParser
    {
        #region Public-Members

        /// <summary>
        /// The family's command table entries.
        /// </summary>
        public static IReadOnlyList<DataTypeCommandSpec> Specs { get; } = new List<DataTypeCommandSpec>();

        #endregion
    }
}
