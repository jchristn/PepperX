namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The part layouts of several extents as read from <c>extent_parts</c>, by extent identifier. Not thread-safe.
    /// </summary>
    internal sealed class PartLayouts
    {
        #region Internal-Members

        /// <summary>
        /// Part sizes in part order.
        /// </summary>
        internal Dictionary<string, List<long>> Sizes { get; } = new Dictionary<string, List<long>>(StringComparer.Ordinal);

        /// <summary>
        /// Part checksums in part order; an entry is null where a part has none.
        /// </summary>
        internal Dictionary<string, List<string?>> Checksums { get; } = new Dictionary<string, List<string?>>(StringComparer.Ordinal);

        #endregion
    }
}
