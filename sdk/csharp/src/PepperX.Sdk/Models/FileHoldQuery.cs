namespace PepperX.Sdk.Models
{
    /// <summary>
    /// Which open files and locks of NFS and SMB clients to list, oldest first. <see cref="EnumerationQuery.Containers"/> filters by
    /// container name; <see cref="EnumerationQuery.MaxResults"/>, <see cref="EnumerationQuery.Skip"/>, and
    /// <see cref="EnumerationQuery.ContinuationToken"/> page. The order cannot be changed. Null filters match everything.
    /// </summary>
    public class FileHoldQuery : EnumerationQuery
    {
        /// <summary>
        /// Only opens, or only locks.
        /// </summary>
        public FileHoldKindEnum? Kind { get; set; } = null;

        /// <summary>
        /// Only this protocol.
        /// </summary>
        public FileStateProtocolEnum? Protocol { get; set; } = null;

        /// <summary>
        /// Only what this client holds (<see cref="FileHold.ClientId"/>).
        /// </summary>
        public string? ClientId { get; set; } = null;

        /// <summary>
        /// Only what this node recorded (<see cref="FileHold.NodeId"/>).
        /// </summary>
        public string? NodeId { get; set; } = null;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileHoldQuery()
        {
        }
    }
}
