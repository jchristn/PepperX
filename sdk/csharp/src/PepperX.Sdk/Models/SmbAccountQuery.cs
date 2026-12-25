namespace PepperX.Sdk.Models
{
    /// <summary>
    /// Which SMB accounts to list, ordered by name ignoring case. <see cref="EnumerationQuery.Prefix"/> matches the
    /// start of the name, ignoring case. Null filters match everything.
    /// </summary>
    public class SmbAccountQuery : EnumerationQuery
    {
        /// <summary>
        /// Only accounts from this source.
        /// </summary>
        public SmbAccountSourceEnum? Source { get; set; } = null;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SmbAccountQuery()
        {
        }
    }
}
