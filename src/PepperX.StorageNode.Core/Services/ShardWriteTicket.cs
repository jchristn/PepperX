namespace PepperX.StorageNode.Core.Services
{
    /// <summary>
    /// A write in progress. A delete that comes before its end stops it.
    /// </summary>
    internal sealed class ShardWriteTicket
    {
        internal object Lock { get; } = new object();

        internal bool IsCancelled { get; set; } = false;
    }
}
