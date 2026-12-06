namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One <c>REDUCE name n arg... [AS alias]</c> of a <c>GROUPBY</c>.
    /// </summary>
    public sealed class SearchReducer
    {
        #region Public-Members

        /// <summary>
        /// Reducer function name as given (for example <c>COUNT</c>).
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// Its arguments as given.
        /// </summary>
        public List<string> Arguments { get; set; } = new List<string>();

        /// <summary>
        /// <c>AS</c>, or Redis's generated alias (<c>__generated_alias</c> + name + arguments).
        /// </summary>
        public string Alias { get; set; } = String.Empty;

        /// <summary>
        /// True when <see cref="Alias"/> was generated.
        /// </summary>
        public bool AliasGenerated { get; set; } = false;

        #endregion
    }
}
