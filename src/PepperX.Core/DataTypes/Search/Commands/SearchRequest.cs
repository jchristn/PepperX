namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Base of the Query Engine requests that name an index. Search commands are keyless (D33): an index is not a
    /// key, so <see cref="GetKeys"/> is empty.
    /// <para>Redis looks the index up before it parses most of a command's options, so a missing index wins over a
    /// bad option. The parser therefore records such option errors in <see cref="ArgumentError"/> instead of
    /// throwing; the engine resolves <see cref="IndexName"/> first (replying
    /// <see cref="SearchErrors.IndexNotFound"/>) and then calls <see cref="ThrowIfArgumentError"/>.</para>
    /// </summary>
    public abstract class SearchRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Index (or alias) name as given.
        /// </summary>
        public string IndexName { get; set; } = String.Empty;

        /// <summary>
        /// The Redis error text of an option error found after the point where Redis checks the index, or null.
        /// </summary>
        public string? ArgumentError { get; set; } = null;

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public override IReadOnlyList<string> GetKeys()
        {
            return Array.Empty<string>();
        }

        /// <summary>
        /// Throw the deferred option error, if any. Call after the index is known to exist.
        /// </summary>
        /// <exception cref="CommandException">With <see cref="ArgumentError"/>.</exception>
        public void ThrowIfArgumentError()
        {
            if (ArgumentError != null) throw new CommandException(ArgumentError);
        }

        #endregion
    }
}
