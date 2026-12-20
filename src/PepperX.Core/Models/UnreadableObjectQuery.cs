namespace PepperX.Core.Models
{
    using System.Text.Json.Serialization;
    using PepperX.Core.Enumeration;

    /// <summary>
    /// Which unreadable objects to list. Null filters match everything.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class UnreadableObjectQuery : EnumerationQuery
    {
        /// <summary>
        /// Name of the container.
        /// </summary>
        public string? Container { get; set; } = null;

        /// <summary>
        /// True for what is lost, false for what can be read again when storage returns.
        /// </summary>
        public bool? IsLost { get; set; } = null;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public UnreadableObjectQuery()
        {
        }
    }
}
