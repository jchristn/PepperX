namespace PepperX.Core.Models
{
    using System.Text.Json.Serialization;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;

    /// <summary>
    /// Which key renames to list, ordered by container then old key. Null filters match everything; CreatedAfterUtc and
    /// CreatedBeforeUtc filter on the time of the rename.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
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
