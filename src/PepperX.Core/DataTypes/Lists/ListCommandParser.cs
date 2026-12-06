namespace PepperX.Core.DataTypes.Lists
{
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Parsing;

    /// <summary>
    /// Parses the list commands into requests, with Redis's argument errors.
    /// </summary>
    public static class ListCommandParser
    {
        #region Public-Members

        /// <summary>
        /// The family's command table entries.
        /// </summary>
        public static IReadOnlyList<DataTypeCommandSpec> Specs { get; } = new List<DataTypeCommandSpec>();

        #endregion
    }
}
