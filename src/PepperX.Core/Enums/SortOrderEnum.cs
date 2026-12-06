namespace PepperX.Core.Enums
{
    /// <summary>
    /// A result order (<c>ASC</c> or <c>DESC</c>) for <c>GEOSEARCH</c>, <c>GEORADIUS</c>, and <c>SORT</c>.
    /// </summary>
    public enum SortOrderEnum
    {
        /// <summary>
        /// Unspecified (Redis's default for the command).
        /// </summary>
        None,

        /// <summary>
        /// <c>ASC</c>.
        /// </summary>
        Ascending,

        /// <summary>
        /// <c>DESC</c>.
        /// </summary>
        Descending
    }
}
