namespace PepperX.Core.Storage.Distributed
{
    using PepperX.StorageNode.Core.Clients;

    /// <summary>
    /// An address to look for a storage node at.
    /// </summary>
    internal sealed class StorageProbeTarget
    {
        internal string Address { get; }

        internal string? HostHeader { get; }

        internal string? StorageNodeId { get; }

        internal IStorageNodeClient? Direct { get; }

        internal StorageProbeTarget(string address, string? hostHeader, string? storageNodeId, IStorageNodeClient? direct)
        {
            Address = address;
            HostHeader = hostHeader;
            StorageNodeId = storageNodeId;
            Direct = direct;
        }
    }
}
