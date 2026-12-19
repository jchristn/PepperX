namespace PepperX.Core.Models
{
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;

    /// <summary>
    /// Which storage nodes to list. Retired ones are left out unless asked for. Null filters match everything.
    /// </summary>
    public class StorageNodeQuery : EnumerationQuery
    {
        /// <summary>
        /// State.
        /// </summary>
        public StorageNodeStateEnum? State { get; set; } = null;

        /// <summary>
        /// Zone.
        /// </summary>
        public string? Zone { get; set; } = null;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public StorageNodeQuery()
        {
        }
    }
}
