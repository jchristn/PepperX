namespace PepperX.Core.Models
{
    using System.Text.Json.Serialization;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;

    /// <summary>
    /// Which SMB accounts to list, ordered by name (ignoring case). <c>Prefix</c> filters on the name.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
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
