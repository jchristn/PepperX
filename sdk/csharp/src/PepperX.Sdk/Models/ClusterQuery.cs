namespace PepperX.Sdk.Models
{
    /// <summary>
    /// Which members of the cluster to list. Null filters match everything.
    /// </summary>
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
