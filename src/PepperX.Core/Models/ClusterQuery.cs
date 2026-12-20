namespace PepperX.Core.Models
{
    using System.Text.Json.Serialization;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;

    /// <summary>
    /// Which members of the cluster to list. Null filters match everything.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class ClusterQuery : EnumerationQuery
    {
        /// <summary>
        /// Only members with this role.
        /// </summary>
        public NodeRoleEnum? Role { get; set; } = null;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ClusterQuery()
        {
        }
    }
}
