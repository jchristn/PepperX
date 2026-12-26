namespace PepperX.Core.Models
{
    using System.Collections.Generic;

    /// <summary>
    /// A page of a folder of a snapshot, in name order.
    /// </summary>
    public sealed class SnapshotTreePage
    {
        #region Public-Members

        /// <summary>
        /// Files and folders. The next page starts after the node ID of the last.
        /// </summary>
        public List<SnapshotTreeNode> Nodes { get; } = new List<SnapshotTreeNode>();

        /// <summary>
        /// Whether more follow.
        /// </summary>
        public bool More { get; set; } = false;

        #endregion
    }
}
