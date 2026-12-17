namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Vectors;
    using PepperX.Core.Models;

    /// <summary>
    /// The graphs of the vector sets that a transaction uses: at most one for each set, kept from one command to the next and shared
    /// with other callers when the transaction commits. They are only a shortcut. The rows have everything, so a graph is dropped
    /// rather than that a script runs out of memory. The transaction holds the exclusive lock of each set. Not thread-safe.
    /// </summary>
    internal sealed class TransactionVectorGraphs
    {
        #region Private-Members

        // All graphs of a transaction together, scripts or not.
        private const long _MaxBytes = 256L * 1024 * 1024;
        // What an element takes beside its accounted bytes: 154 at most, measured with 3 to 1,000 dimensions.
        private const long _ElementBytes = 160;
        private readonly PostgresqlEngineSession _Session;
        private readonly VectorSetGraphCache _Shared;
        private readonly Dictionary<string, Entry> _Entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        // Graphs that were too large for the script. Trying again with each command would cost time.
        private readonly HashSet<string> _Refused = new HashSet<string>(StringComparer.Ordinal);
        // What the current command has loaded or changed. Undoing the command takes away the rows, and perhaps the lock, behind them.
        private readonly HashSet<string> _CommandUsed = new HashSet<string>(StringComparer.Ordinal);
        private long _Bytes = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="session">Session of the transaction.</param>
        /// <param name="shared">Graphs of committed versions.</param>
        internal TransactionVectorGraphs(PostgresqlEngineSession session, VectorSetGraphCache shared)
        {
            _Session = session ?? throw new ArgumentNullException(nameof(session));
            _Shared = shared ?? throw new ArgumentNullException(nameof(shared));
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Find the graph of a row as the current command has read it.
        /// </summary>
        /// <param name="extent">Row.</param>
        /// <param name="forWrite">Whether the caller is going to change the graph. It then calls <see cref="Keep"/> or <see cref="Unchanged"/>.</param>
        /// <returns>Graph, or null.</returns>
        internal VectorSet? Find(Extent extent, bool forWrite)
        {
            VectorSet? set = null;
            if (_Entries.TryGetValue(extent.Id, out Entry? entry))
            {
                if (entry.Extent.Version == extent.Version) set = entry.Set;
                else Drop(extent.Id);
            }
            if (set == null && _Shared.TryGet(extent.Id, extent.Version, out set) && set != null) KeepAs(extent, set, true);
            if (set != null && forWrite)
            {
                // Nobody else can find it from here on, and nobody else has it: the key is locked.
                _Shared.Remove(extent.Id);
                _CommandUsed.Add(extent.Id);
                if (_Entries.TryGetValue(extent.Id, out entry)) entry.IsShared = false;
            }
            return set;
        }

        /// <summary>
        /// Keep a graph that has been loaded or changed.
        /// </summary>
        /// <param name="extent">Row. The end of the command gives it its new version.</param>
        /// <param name="set">Graph.</param>
        internal void Keep(Extent extent, VectorSet set)
        {
            KeepAs(extent, set, false);
        }

        /// <summary>
        /// Say that a graph found for a change is as it was.
        /// </summary>
        /// <param name="extent">Row.</param>
        internal void Unchanged(Extent extent)
        {
            if (_Entries.TryGetValue(extent.Id, out Entry? entry) && !entry.IsNew) _CommandUsed.Remove(extent.Id);
        }

        /// <summary>
        /// Drop a graph.
        /// </summary>
        /// <param name="extentId">Extent identifier.</param>
        internal void Drop(string extentId)
        {
            if (!_Entries.Remove(extentId, out Entry? entry)) return;
            _Bytes -= entry.Bytes;
            if (entry.Held > 0) _Session.Memory?.Release(entry.Held);
        }

        /// <summary>
        /// Drop all graphs.
        /// </summary>
        internal void DropAll()
        {
            DropOthers(String.Empty);
        }

        /// <summary>
        /// Note the end of a command.
        /// </summary>
        /// <param name="isUndone">Whether the command was undone.</param>
        internal void EndCommand(bool isUndone)
        {
            foreach (string id in _CommandUsed)
            {
                if (isUndone) Drop(id);
                else if (_Entries.TryGetValue(id, out Entry? entry)) entry.IsNew = false;
            }
            _CommandUsed.Clear();
        }

        /// <summary>
        /// Share the graphs that this transaction has loaded or changed. Call after the commit. The keys may be unlocked by then, so a
        /// graph that others could find all the time is left out: somebody may be changing it right now.
        /// </summary>
        internal void Publish()
        {
            foreach (Entry entry in _Entries.Values)
            {
                if (!entry.IsShared && entry.Set.Count > 0) _Shared.Put(entry.Extent.Id, entry.Extent.Version, entry.Set);
            }
            _Entries.Clear();
        }

        #endregion

        #region Private-Methods

        private void KeepAs(Extent extent, VectorSet set, bool isShared)
        {
            _CommandUsed.Add(extent.Id);
            if (_Refused.Contains(extent.Id)) return;
            long bytes = set.AccountedBytes + (set.Count * _ElementBytes);
            if (!_Entries.TryGetValue(extent.Id, out Entry? entry))
            {
                entry = new Entry(extent, set);
                _Entries[extent.Id] = entry;
            }
            entry.Extent = extent;
            entry.Set = set;
            entry.IsShared = isShared;
            _Bytes += bytes - entry.Bytes;
            entry.Bytes = bytes;
            if (_Bytes > _MaxBytes) DropOthers(extent.Id);

            if (_Session.Memory == null || !_Session.RunsScript) return;
            if (bytes > entry.Held && !_Session.Memory.TryAdd(bytes - entry.Held))
            {
                Drop(extent.Id);
                _Refused.Add(extent.Id);
                return;
            }
            if (bytes < entry.Held) _Session.Memory.Release(entry.Held - bytes);
            entry.Held = bytes;
        }

        private void DropOthers(string extentId)
        {
            foreach (string id in new List<string>(_Entries.Keys))
            {
                if (id != extentId) Drop(id);
            }
        }

        #endregion

        #region Private-Classes

        private sealed class Entry
        {
            internal Extent Extent { get; set; }

            internal VectorSet Set { get; set; }

            internal long Bytes { get; set; } = 0;

            internal long Held { get; set; } = 0;

            internal bool IsNew { get; set; } = true;

            // Others can find the graph too.
            internal bool IsShared { get; set; } = false;

            internal Entry(Extent extent, VectorSet set)
            {
                Extent = extent;
                Set = set;
            }
        }

        #endregion
    }
}
