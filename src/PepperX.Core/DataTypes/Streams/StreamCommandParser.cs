namespace PepperX.Core.DataTypes.Streams
{
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Parsing;

    /// <summary>
    /// Parses the stream commands into requests, with Redis's argument errors.
    /// </summary>
    public static class StreamCommandParser
    {
        #region Public-Members

        /// <summary>
        /// The family's command table entries.
        /// </summary>
        public static IReadOnlyList<DataTypeCommandSpec> Specs { get; } = new List<DataTypeCommandSpec>();

        #endregion
    }
}
