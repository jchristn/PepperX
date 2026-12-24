namespace PepperX.Sdk.Models
{
    /// <summary>
    /// Which key renames to list, ordered by container then old key. Null filters match everything;
    /// <see cref="EnumerationQuery.CreatedAfterUtc"/> and <see cref="EnumerationQuery.CreatedBeforeUtc"/> filter on the
    /// time of the rename.
    /// </summary>
    public class KeyRenameQuery : EnumerationQuery
    {
        /// <summary>
        /// Container name.
        /// </summary>
        public string? Container { get; set; } = null;

        /// <summary>
        /// Rule that renamed the key.
        /// </summary>
        public KeyRenameRuleEnum? Rule { get; set; } = null;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public KeyRenameQuery()
        {
        }
    }
}
