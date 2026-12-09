namespace PepperX.Warden.Core.Enums
{
    /// <summary>
    /// Orderings for enumeration. Ties break on the primary key.
    /// </summary>
    public enum EnumerationOrderEnum
    {
        /// <summary>
        /// Oldest first.
        /// </summary>
        CreatedAscending,

        /// <summary>
        /// Newest first.
        /// </summary>
        CreatedDescending,

        /// <summary>
        /// By name, A to Z.
        /// </summary>
        NameAscending,

        /// <summary>
        /// By name, Z to A.
        /// </summary>
        NameDescending
    }
}
