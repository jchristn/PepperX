namespace PepperX.Core.DataTypes.Search.Index
{
    using System.Collections.Generic;

    /// <summary>
    /// Sorted-array snapshots of numeric fields (PF8), so counting the documents in a range does not walk the range.
    /// </summary>
    public sealed partial class MemorySearchIndex
    {
        #region Private-Methods-Numeric

        /// <summary>
        /// The field's sorted-array snapshot, or null when there is none yet.
        /// </summary>
        private SearchNumericSnapshot? NumericSnapshot(int fieldIndex)
        {
            lock (_NumericSnapshotSync)
            {
                SearchNumericSnapshot? snapshot;
                return _NumericSnapshots.TryGetValue(fieldIndex, out snapshot) ? snapshot : null;
            }
        }

        /// <summary>
        /// Record a walk of <paramref name="walked"/> values of a numeric field; once the walks since the field last
        /// changed add up to its size, snapshot it, so walking never costs more than twice what building does.
        /// </summary>
        private void NoteNumericWalk(int fieldIndex, SortedSet<KeyValuePair<double, long>> numbers, long walked)
        {
            lock (_NumericSnapshotSync)
            {
                if (_NumericSnapshots.ContainsKey(fieldIndex)) return;
                long total = _NumericWalked.GetValueOrDefault(fieldIndex) + walked;
                if (total < numbers.Count)
                {
                    _NumericWalked[fieldIndex] = total;
                    return;
                }
                _NumericSnapshots[fieldIndex] = new SearchNumericSnapshot(numbers);
                _NumericWalked.Remove(fieldIndex);
            }
        }

        private void InvalidateNumeric(int fieldIndex)
        {
            lock (_NumericSnapshotSync)
            {
                _NumericSnapshots.Remove(fieldIndex);
                _NumericWalked.Remove(fieldIndex);
            }
        }

        #endregion
    }
}
