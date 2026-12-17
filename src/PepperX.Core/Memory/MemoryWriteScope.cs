namespace PepperX.Core.Memory
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;

    /// <summary>
    /// The containers whose gate a running caller holds on the write side, and how its reservations are admitted. It goes
    /// with the commands of an <c>EXEC</c>, a <c>SORT</c> over external keys, or a script, so that eviction for them can
    /// take keys of a container they hold, and a script cannot reach a container it does not hold.
    /// Filled before the commands run; the mode may be changed and read from any thread.
    /// </summary>
    internal sealed class MemoryWriteScope
    {
        #region Public-Members

        /// <summary>
        /// Whether a script runs in this scope. A script takes no lock of its own, so a container outside the scope is an
        /// error for it.
        /// </summary>
        internal bool IsScript { get; }

        /// <summary>
        /// Whether every container is held, those created meanwhile included.
        /// </summary>
        internal bool HoldsEverything { get; }

        /// <summary>
        /// Whether a script runs here that holds only the locks of its keys, and shares their container with others.
        /// </summary>
        internal bool IsShared
        {
            get
            {
                return _Keys != null;
            }
        }

        /// <summary>
        /// The time that stands still while a script runs, or null when the store's clock applies. Set before the script's
        /// first command.
        /// </summary>
        internal DateTime? FrozenUtc { get; set; } = null;

        /// <summary>
        /// Whether the store was out of memory when the transaction got its locks; its scripts go by that. Set before its first
        /// command.
        /// </summary>
        internal bool IsOverMemoryLimit { get; set; } = false;

        /// <summary>
        /// Whether lookups are counted only at the end, because the script may have to run again.
        /// </summary>
        internal bool DefersLookups { get; set; } = false;

        /// <summary>
        /// How reservations are admitted.
        /// </summary>
        internal MemoryReservationModeEnum ReservationMode
        {
            get
            {
                return _Overcommit ? MemoryReservationModeEnum.Overcommit : MemoryReservationModeEnum.Normal;
            }
            set
            {
                _Overcommit = value == MemoryReservationModeEnum.Overcommit;
            }
        }

        #endregion

        #region Private-Members

        private readonly HashSet<string> _ContainerIds;
        private readonly string? _SharedContainerId = null;
        private readonly HashSet<string>? _Keys = null;
        private volatile bool _Overcommit = false;
        private long _Hits = 0;
        private long _Misses = 0;
        private Dictionary<MemoryEntry, uint>? _Frequencies = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="containerIds">Containers held on the write side.</param>
        /// <param name="isScript">Whether a script runs in this scope.</param>
        /// <param name="holdsEverything">Whether every container is held.</param>
        internal MemoryWriteScope(IEnumerable<string> containerIds, bool isScript, bool holdsEverything)
        {
            _ContainerIds = new HashSet<string>(containerIds, StringComparer.Ordinal);
            IsScript = isScript;
            HoldsEverything = holdsEverything;
        }

        /// <summary>
        /// Instantiate for a script that holds the read side of one container's gate and the locks of its keys.
        /// </summary>
        /// <param name="containerId">Container.</param>
        /// <param name="keys">Keys whose locks are held.</param>
        internal MemoryWriteScope(string containerId, IReadOnlyList<DataTypeLockKey> keys)
            : this(Array.Empty<string>(), true, false)
        {
            _SharedContainerId = containerId ?? throw new ArgumentNullException(nameof(containerId));
            _Keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (DataTypeLockKey key in keys)
            {
                if (String.Equals(key.ContainerId, containerId, StringComparison.Ordinal)) _Keys.Add(key.Key);
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Remember how often an entry was used before this run reads it for the first time.
        /// </summary>
        /// <param name="entry">Entry.</param>
        internal void KeepFrequency(MemoryEntry entry)
        {
            _Frequencies ??= new Dictionary<MemoryEntry, uint>(ReferenceEqualityComparer.Instance);
            _Frequencies.TryAdd(entry, entry.LfuState);
        }

        /// <summary>
        /// Take back the accesses of a run that does not count. Those of others in the meantime are lost with them, which a counter
        /// that only estimates can bear.
        /// </summary>
        internal void RestoreFrequencies()
        {
            if (_Frequencies == null) return;
            foreach (KeyValuePair<MemoryEntry, uint> kept in _Frequencies) kept.Key.SetLfuState(kept.Value);
            _Frequencies = null;
        }

        /// <summary>
        /// Remember a lookup for <see cref="RecordLookups"/>.
        /// </summary>
        /// <param name="hit">Whether the key exists.</param>
        internal void AddLookup(bool hit)
        {
            if (hit) _Hits++;
            else _Misses++;
        }

        /// <summary>
        /// Count the lookups of a script that has ended.
        /// </summary>
        /// <param name="statistics">Statistics.</param>
        internal void RecordLookups(MemoryStatistics statistics)
        {
            for (; _Hits > 0; _Hits--) statistics.RecordLookup(true);
            for (; _Misses > 0; _Misses--) statistics.RecordLookup(false);
        }

        /// <summary>
        /// Whether a container's gate is held on the write side.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <returns>True when held.</returns>
        internal bool Holds(string containerId)
        {
            return HoldsEverything || _ContainerIds.Contains(containerId);
        }

        /// <summary>
        /// Whether commands may use a container. For a script that holds only keys, they may use only those
        /// (<see cref="Allows(string, string)"/>).
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <returns>True when they may.</returns>
        internal bool Allows(string containerId)
        {
            return !IsScript || Holds(containerId) || String.Equals(containerId, _SharedContainerId, StringComparison.Ordinal);
        }

        /// <summary>
        /// Whether commands may use a key.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Key.</param>
        /// <returns>True when they may.</returns>
        internal bool Allows(string containerId, string key)
        {
            return Allows(containerId) && (_Keys == null || _Keys.Contains(key));
        }

        #endregion
    }
}
