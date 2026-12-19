namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Threading;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Scripting.Lua.Runtime;

    /// <summary>
    /// The budget of the commands that a script calls. What a command holds counts toward the memory limit of the script and of all
    /// scripts, until its reply has become a Lua value. Work that outlives a command, or runs beside it, does not count.
    /// Thread-safe, as long as the script itself does not run.
    /// </summary>
    internal sealed class ScriptCommandBudget : CommandBudget
    {
        #region Internal-Members

        /// <summary>
        /// Bytes that the last command holds.
        /// </summary>
        internal long HeldBytes
        {
            get
            {
                return Volatile.Read(ref _Held);
            }
        }

        #endregion

        #region Protected-Members

        /// <inheritdoc/>
        protected override bool CountsValues => _CountsValues;

        /// <inheritdoc/>
        protected override bool Deferred => Volatile.Read(ref _Changes);

        /// <inheritdoc/>
        protected override long HeldTotal => HeldBytes;

        #endregion

        #region Private-Members

        private readonly object _Sync = new object();
        private readonly LuaBudget _Budget;
        private readonly bool _CountsValues;
        private bool _Runs = false;
        private bool _Changes = false;
        private long _Held = 0;
        private Func<bool>? _Changing = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="budget">Budget of the Lua state.</param>
        /// <param name="countsValues">True in Durable mode, whose commands have stored values in memory only while they run.</param>
        internal ScriptCommandBudget(LuaBudget budget, bool countsValues)
        {
            _Budget = budget ?? throw new ArgumentNullException(nameof(budget));
            _CountsValues = countsValues;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Asked before a command makes a change that is kept; false stops the command before it does.
        /// </summary>
        /// <param name="changing">Answers false when the script was killed.</param>
        internal void OnChange(Func<bool> changing)
        {
            _Changing = changing ?? throw new ArgumentNullException(nameof(changing));
        }

        /// <summary>
        /// A command starts.
        /// </summary>
        internal void Begin()
        {
            // Nothing else uses the budget before the command starts.
            _Changes = false;
            _Runs = true;
        }

        /// <summary>
        /// The command has ended. What it holds still counts.
        /// </summary>
        internal void End()
        {
            lock (_Sync) _Runs = false;
        }

        /// <summary>
        /// A part of what the last command holds is no longer needed.
        /// </summary>
        /// <param name="bytes">Bytes. More than <see cref="HeldBytes"/> means all.</param>
        internal void Drop(long bytes)
        {
            if (HeldBytes == 0) return;
            lock (_Sync)
            {
                long dropped = Math.Min(bytes, _Held);
                _Held -= dropped;
                if (dropped > 0) _Budget.GiveBack(dropped);
            }
        }

        #endregion

        #region Protected-Methods

        /// <inheritdoc/>
        protected override void Add(long bytes)
        {
            lock (_Sync)
            {
                if (!_Runs) return;
                _Held += bytes;
                if (_Changes) _Budget.HoldDeferred(bytes);
                else _Budget.Hold(bytes);
            }
        }

        /// <inheritdoc/>
        protected override void Remove(long bytes)
        {
            lock (_Sync)
            {
                if (!_Runs) return;
                long dropped = Math.Min(bytes, _Held);
                _Held -= dropped;
                _Budget.GiveBack(dropped);
            }
        }

        /// <inheritdoc/>
        protected override void Spend(long units)
        {
            lock (_Sync)
            {
                if (_Runs && !_Changes) _Budget.Spend(units);
            }
        }

        /// <inheritdoc/>
        protected override void Defer()
        {
            if (_Changes) return;
            // A command that undoes itself is stopped here, before it keeps anything, when the script was killed while it ran.
            if (_Changing != null && !_Changing()) throw new LuaAbortException(LuaAbortReason.Requested);
            lock (_Sync) _Changes = true;
        }

        #endregion
    }
}
