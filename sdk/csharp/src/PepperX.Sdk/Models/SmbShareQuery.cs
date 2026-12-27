namespace PepperX.Sdk.Models
{
    /// <summary>
    /// Which SMB shares to list, ordered by name ignoring case. <see cref="EnumerationQuery.Prefix"/> matches the
    /// start of the name, ignoring case. Null filters match everything.
    /// </summary>
    public class SmbShareQuery : EnumerationQuery
    {
        /// <summary>
        /// Only shares of this container (name).
        /// </summary>
        public string? Container { get; set; } = null;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SmbShareQuery()
        {
        }
    }
}
