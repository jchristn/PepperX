namespace PepperX.Core.Memory
{
    using System.Collections.Generic;

    /// <summary>
    /// The gates one logical caller holds, for <see cref="MemoryGateAudit"/> (debug builds only). Thread-safe, because the
    /// caller may resume on any thread.
    /// </summary>
    internal sealed class MemoryGateAuditScope
    {
        #region Private-Members

        private readonly MemoryGateAuditScope? _Parent;
        private readonly List<MemoryContainerGate> _Held = new List<MemoryContainerGate>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="parent">The scope of the caller's caller, or null.</param>
        internal MemoryGateAuditScope(MemoryGateAuditScope? parent)
        {
            _Parent = parent;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Record a gate as held.
        /// </summary>
        /// <param name="gate">Gate.</param>
        internal void Add(MemoryContainerGate gate)
        {
            lock (_Held) _Held.Add(gate);
        }

        /// <summary>
        /// Forget one hold of a gate, here or in the nearest parent that has it.
        /// </summary>
        /// <param name="gate">Gate.</param>
        internal void Remove(MemoryContainerGate gate)
        {
            for (MemoryGateAuditScope? scope = this; scope != null; scope = scope._Parent)
            {
                lock (scope._Held)
                {
                    if (scope._Held.Remove(gate)) return;
                }
            }
        }

        /// <summary>
        /// Whether this caller or one above it holds a gate.
        /// </summary>
        /// <param name="gate">Gate, or null for any gate.</param>
        /// <returns>True when held.</returns>
        internal bool Holds(MemoryContainerGate? gate)
        {
            for (MemoryGateAuditScope? scope = this; scope != null; scope = scope._Parent)
            {
                lock (scope._Held)
                {
                    if (gate == null ? scope._Held.Count > 0 : scope._Held.Contains(gate)) return true;
                }
            }

            return false;
        }

        #endregion
    }
}
