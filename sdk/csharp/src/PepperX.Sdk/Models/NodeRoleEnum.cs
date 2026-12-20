namespace PepperX.Sdk.Models
{
    /// <summary>
    /// What a member of the cluster does.
    /// </summary>
    public enum NodeRoleEnum
    {
        /// <summary>
        /// Serves clients and owns no data.
        /// </summary>
        Controller,

        /// <summary>
        /// Keeps shards.
        /// </summary>
        StorageNode
    }
}
