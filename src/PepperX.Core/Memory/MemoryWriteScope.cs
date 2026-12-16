namespace PepperX.Core.Memory
{
    using System;
    using System.Collections.Generic;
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
        /// The time that stands still while a script runs, or null when the store's clock applies. Set before the script's
        /// first command.
        /// </summary>
        internal DateTime? FrozenUtc { get; set; } = null;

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
        private volatile bool _Overcommit = false;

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

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether a container's gate is held on the write side.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <returns>True when held.</returns>
        internal bool Holds(string containerId)
        {
            return HoldsEverything || _ContainerIds.Contains(containerId);
        }

        #endregion
    }
}
