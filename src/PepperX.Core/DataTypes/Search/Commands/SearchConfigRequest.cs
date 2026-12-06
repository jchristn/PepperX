namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>FT.CONFIG GET|SET|HELP option [value...]</c>. Deprecated in 8.x in favour of <c>CONFIG</c>; the engine decides which options exist and how many values each takes.
    /// </summary>
    public sealed class SearchConfigRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The subcommand.
        /// </summary>
        public SearchConfigActionEnum Action { get; set; } = SearchConfigActionEnum.Get;

        /// <summary>
        /// Option name, or <c>*</c> for all (GET and HELP).
        /// </summary>
        public string Option { get; set; } = String.Empty;

        /// <summary>
        /// Arguments after the option name (SET).
        /// </summary>
        public List<string> Values { get; set; } = new List<string>();

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public override IReadOnlyList<string> GetKeys()
        {
            return Array.Empty<string>();
        }

        #endregion
    }
}
