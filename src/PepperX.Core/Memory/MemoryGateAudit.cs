namespace PepperX.Core.Memory
{
    using System;
    using System.Diagnostics;
    using System.Threading;

    /// <summary>
    /// Debug-only check that no caller waits for a <see cref="MemoryContainerGate"/> it already holds, which deadlocks as
    /// soon as a writer waits. Holds are tracked per logical caller in an <see cref="AsyncLocal{T}"/>, so a caller may
    /// resume on any thread. Every method is compiled out of release builds.
    /// </summary>
    internal static class MemoryGateAudit
    {
        #region Private-Members

        private static readonly AsyncLocal<MemoryGateAuditScope?> _Current = new AsyncLocal<MemoryGateAuditScope?>();

        #endregion

        #region Public-Methods

        /// <summary>
        /// Start tracking the holds of the calling async method. Call it from that method itself or from a
        /// non-async method it calls directly: a value set inside an async callee does not reach its caller.
        /// </summary>
        [Conditional("DEBUG")]
        internal static void Begin()
        {
            MemoryGateAuditScope? outer = _Current.Value;
            _Current.Value = new MemoryGateAuditScope(outer != null && outer.Holds(null) ? outer : null);
        }

        /// <summary>
        /// Stop tracking in work that was started from a holder but runs on its own (a background task inherits the
        /// holder's context).
        /// </summary>
        [Conditional("DEBUG")]
        internal static void Detach()
        {
            _Current.Value = null;
        }

        /// <summary>
        /// Throw when the caller is about to wait for a gate it holds.
        /// </summary>
        /// <param name="gate">Gate.</param>
        /// <exception cref="InvalidOperationException">The caller holds the gate.</exception>
        [Conditional("DEBUG")]
        internal static void AssertNotHeld(MemoryContainerGate gate)
        {
            MemoryGateAuditScope? scope = _Current.Value;
            if (scope != null && scope.Holds(gate))
                throw new InvalidOperationException("A container gate was entered twice by one caller, which deadlocks when a writer waits. Run the inner work through the transaction view instead.");
        }

        /// <summary>
        /// Record a gate the caller entered.
        /// </summary>
        /// <param name="gate">Gate.</param>
        [Conditional("DEBUG")]
        internal static void Entered(MemoryContainerGate gate)
        {
            _Current.Value?.Add(gate);
        }

        /// <summary>
        /// Record a gate the caller left.
        /// </summary>
        /// <param name="gate">Gate.</param>
        [Conditional("DEBUG")]
        internal static void Exited(MemoryContainerGate gate)
        {
            _Current.Value?.Remove(gate);
        }

        #endregion
    }
}
