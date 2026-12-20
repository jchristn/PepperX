namespace PepperX.StorageNode.Core.Volumes
{
    using System.Threading.Tasks;
    using PepperX.StorageNode.Core.Format;
    using PepperX.StorageNode.Core.Models;

    /// <summary>
    /// A shard on its way into the journal of its volume, or the note that one was deleted.
    /// </summary>
    internal sealed class JournalTicket
    {
        /// <summary>
        /// Shard.
        /// </summary>
        internal ShardId Id { get; }

        /// <summary>
        /// The whole file. Null for a deleted shard, and after it was written.
        /// </summary>
        internal byte[]? Image { get; set; } = null;

        /// <summary>
        /// Whether the shard was deleted before it came into the journal.
        /// </summary>
        internal bool IsDeleted { get; set; } = false;

        /// <summary>
        /// Whether the journal has the shard, or has it in the batch that comes next.
        /// </summary>
        internal bool IsAppended { get; set; } = false;

        /// <summary>
        /// True when the journal has the shard on the disk. False when it has no room, and the file has to be flushed.
        /// </summary>
        internal TaskCompletionSource<bool> Done { get; } = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>
        /// Instantiate the ticket.
        /// </summary>
        /// <param name="id">Shard.</param>
        internal JournalTicket(ShardId id)
        {
            Id = id;
        }
    }
}
