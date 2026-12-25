namespace PepperX.Core.Models
{
    using System.Text.Json.Serialization;
    using PepperX.Core.Enumeration;

    /// <summary>
    /// Which SMB shares to list, ordered by name (ignoring case). <c>Prefix</c> filters on the name.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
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
