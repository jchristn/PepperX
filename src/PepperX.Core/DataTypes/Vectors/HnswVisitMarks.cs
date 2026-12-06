namespace PepperX.Core.DataTypes.Vectors
{
    using System;

    /// <summary>
    /// Visited-node marks for one search, indexed by <see cref="HnswNode.Slot"/>. Redis keeps an epoch per node per
    /// reader slot; PepperX keeps the epochs here instead, one instance per concurrent search, so readers never
    /// write to nodes.
    /// </summary>
    internal sealed class HnswVisitMarks
    {
        #region Private-Members

        private uint[] _Marks = new uint[64];
        private uint _Epoch = 0;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Start a new search over a graph with the given slot capacity.
        /// </summary>
        /// <param name="slots">Slots in use by the graph.</param>
        internal void Begin(int slots)
        {
            if (_Marks.Length < slots)
            {
                _Marks = new uint[Math.Max(slots, _Marks.Length * 2)];
                _Epoch = 0;
            }
            _Epoch++;
            if (_Epoch == 0)
            {
                Array.Clear(_Marks);
                _Epoch = 1;
            }
        }

        /// <summary>
        /// Mark a node visited; false when it already was during this search.
        /// </summary>
        /// <param name="node">Node.</param>
        /// <returns>True when newly marked.</returns>
        internal bool Visit(HnswNode node)
        {
            int slot = node.Slot;
            if (slot < 0) return true;
            if (_Marks[slot] == _Epoch) return false;
            _Marks[slot] = _Epoch;
            return true;
        }

        #endregion
    }
}
