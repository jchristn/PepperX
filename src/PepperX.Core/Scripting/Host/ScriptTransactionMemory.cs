namespace PepperX.Core.Scripting.Host
{
    using System;
    using PepperX.Core.Scripting.Lua.Runtime;

    /// <summary>
    /// The memory that a transaction holds for its scripts until it ends: the values they wrote, and what has to be done after
    /// the commit. It counts toward the memory limit of the script that runs, with what earlier scripts of the transaction
    /// hold, and toward the memory of all scripts. Not thread-safe, because a transaction runs one command at a time.
    /// </summary>
    internal sealed class ScriptTransactionMemory
    {
        #region Internal-Members

        /// <summary>
        /// Bytes held now.
        /// </summary>
        internal long HeldBytes { get; private set; } = 0;

        /// <summary>Releases what the transaction can do without. Called before a script is stopped for want of memory. Or null.</summary>
        internal Action? Spare { get; set; } = null;

        #endregion

        #region Private-Members

        private LuaBudget? _Budget = null;
        private LuaMemoryPool? _Pool = null;
        // What the place of the script, or of the transaction, has reserved already.
        private long _Covered = 0;
        // Reserved by this object. While a script runs its budget has the reservation.
        private long _Reserved = 0;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// A script starts. Call after its budget has started.
        /// </summary>
        /// <param name="budget">The script's budget.</param>
        /// <param name="limits">The script's limits.</param>
        internal void Enter(LuaBudget budget, ScriptLimits limits)
        {
            ArgumentNullException.ThrowIfNull(limits);
            _Budget = budget ?? throw new ArgumentNullException(nameof(budget));
            _Pool = limits.Pool;
            _Covered = LuaBudget.FirstReservation(limits.MaxMemoryBytes);
            _Budget.Adopt(_Reserved);
            _Budget.Spare = () => Spare?.Invoke();
            _Reserved = 0;
            if (HeldBytes > 0) _Budget.Hold(HeldBytes);
        }

        /// <summary>
        /// The script has ended. Call before its budget ends.
        /// </summary>
        internal void Leave()
        {
            if (_Budget == null) return;
            _Budget.Spare = null;
            _Reserved = _Budget.HandOver(HeldBytes - _Covered);
            _Budget = null;
        }

        /// <summary>
        /// Count memory that the transaction holds from now on. Stops the script that runs when it is too much.
        /// </summary>
        /// <param name="bytes">Bytes.</param>
        internal void Add(long bytes)
        {
            HeldBytes += bytes;
            _Budget?.Hold(bytes);
        }

        /// <summary>
        /// Count memory that the transaction can do without, if there is plenty left.
        /// </summary>
        /// <param name="bytes">Bytes.</param>
        /// <returns>False when nothing was counted.</returns>
        internal bool TryAdd(long bytes)
        {
            if (_Budget == null || !_Budget.TryHold(bytes)) return false;
            HeldBytes += bytes;
            return true;
        }

        /// <summary>
        /// Give back memory that the transaction has dropped.
        /// </summary>
        /// <param name="bytes">Bytes.</param>
        internal void Release(long bytes)
        {
            HeldBytes -= bytes;
            if (_Budget != null)
            {
                _Budget.Release(bytes);
                return;
            }
            long unused = _Reserved - Math.Max(0, HeldBytes - _Covered);
            if (unused <= 0) return;
            _Reserved -= unused;
            _Pool!.Release(unused);
        }

        /// <summary>
        /// The transaction has ended, whatever its outcome.
        /// </summary>
        internal void End()
        {
            if (_Reserved > 0) _Pool!.Release(_Reserved);
            _Reserved = 0;
            HeldBytes = 0;
        }

        #endregion
    }
}
