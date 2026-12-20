namespace PepperX.Core.Storage.Distributed
{
    using PepperX.StorageNode.Core.Models;

    /// <summary>
    /// A shard file that no row names.
    /// </summary>
    internal sealed class RebuildFile
    {
        internal TopologyNode Node { get; }

        internal ShardInventoryEntry Entry { get; }

        internal ShardDescription? Description { get; set; } = null;

        internal ShardTrailer? Trailer { get; set; } = null;

        internal RebuildFile(TopologyNode node, ShardInventoryEntry entry)
        {
            Node = node;
            Entry = entry;
        }
    }
}
