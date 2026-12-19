namespace PepperX.Core.Storage.Distributed
{
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Interfaces;
    using PepperX.StorageNode.Core.Models;

    /// <summary>
    /// Goes through the files of one storage node that no row names, in the order of their extents.
    /// </summary>
    internal sealed class InventoryCursor
    {
        internal TopologyNode Node { get; }

        internal ShardInventoryEntry? Current { get; private set; } = null;

        private readonly IStorageAuditMethods _Audit;
        private List<ShardInventoryEntry> _Unknown = new List<ShardInventoryEntry>();
        private int _Position = 0;
        private string? _Continuation = null;
        private bool _IsLast = false;

        internal InventoryCursor(TopologyNode node, IStorageAuditMethods audit)
        {
            Node = node;
            _Audit = audit;
        }

        internal async Task AdvanceAsync(CancellationToken token)
        {
            while (_Position == _Unknown.Count)
            {
                if (_IsLast)
                {
                    Current = null;
                    return;
                }
                ShardInventoryPage page = await Node.Link!.Client.ListInventoryAsync(new ShardInventoryQuery { ContinuationToken = _Continuation }, token).ConfigureAwait(false);
                _Continuation = page.ContinuationToken;
                _IsLast = page.EndOfResults || page.Objects.Count == 0;
                _Unknown = await _Audit.FindUnknownAsync(Node.Id, page.Objects, token).ConfigureAwait(false);
                _Unknown.Sort((a, b) => string.CompareOrdinal(a.ToId().ToString(), b.ToId().ToString()));
                _Position = 0;
            }
            Current = _Unknown[_Position++];
        }
    }
}
