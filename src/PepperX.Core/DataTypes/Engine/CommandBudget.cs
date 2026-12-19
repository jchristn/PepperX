namespace PepperX.Core.DataTypes.Engine
{
    using System;
    using System.Threading;

    /// <summary>
    /// Limits what a command may hold and how long it may run while it builds its result. Only a command of a script has one; for
    /// every other command the static methods do nothing. An operation calls <see cref="Hold"/> before it allocates what can
    /// become much larger than the arguments, such as each row it reads or each item of a reply. All of it counts until the
    /// command's reply has been handed over, so that an operation releases only what it drops within a loop.
    /// <para>
    /// The methods can throw, and a script cannot catch that. In Memory mode nothing is undone, so an operation must not call them
    /// between two changes that belong together, or has to call <see cref="BeginChange"/> before the first.
    /// </para>
    /// </summary>
    internal abstract class CommandBudget
    {
        #region Internal-Members

        /// <summary>
        /// The budget of the command that runs, or null.
        /// </summary>
        internal static CommandBudget? Current => Volatile.Read(ref _Users) == 0 ? null : _Current.Value;

        /// <summary>
        /// Bytes that the command holds, for <see cref="ReleaseTo"/>. Zero without a budget.
        /// </summary>
        internal static long Held => Current?.HeldTotal ?? 0;

        #endregion

        #region Protected-Members

        /// <summary>
        /// Whether a stored value counts while a command has it in memory.
        /// </summary>
        protected abstract bool CountsValues { get; }

        /// <summary>
        /// Whether the command may no longer be stopped.
        /// </summary>
        protected abstract bool Deferred { get; }

        /// <summary>
        /// Bytes that the command holds.
        /// </summary>
        protected abstract long HeldTotal { get; }

        #endregion

        #region Private-Members

        private static readonly AsyncLocal<CommandBudget?> _Current = new AsyncLocal<CommandBudget?>();
        // Without scripts, the thousands of items of a reply need not look for a budget each.
        private static int _Users = 0;
        private const long _Batch = 1023;
        private static bool IsChanging => Current?.Deferred ?? false;
        private const int _SmallBatch = 16 * 1024;
        [ThreadStatic]
        private static int _Small;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Count memory that the command is about to hold. Stops it when that is too much.
        /// </summary>
        /// <param name="bytes">Bytes.</param>
        /// <exception cref="System.OperationCanceledException">A limit is reached.</exception>
        internal static void Hold(long bytes)
        {
            if (Volatile.Read(ref _Users) != 0) _Current.Value?.Add(bytes);
        }

        /// <summary>
        /// As <see cref="Hold"/>, for the many small objects of a reply. They are added up for each thread, so that a budget learns of
        /// them 16 KiB at a time.
        /// </summary>
        /// <param name="bytes">Bytes, at most a few thousand.</param>
        /// <exception cref="System.OperationCanceledException">A limit is reached.</exception>
        internal static void Count(int bytes)
        {
            if (Volatile.Read(ref _Users) == 0) return;
            int small = _Small + bytes;
            if (small >= _SmallBatch)
            {
                _Small = 0;
                _Current.Value?.Add(small);
            }
            else
            {
                _Small = small;
            }
        }

        /// <summary>
        /// As <see cref="Count"/>, for a small part of a stored value, which only Durable mode counts (see <see cref="HoldValue"/>).
        /// </summary>
        /// <param name="bytes">Bytes, at most a few thousand.</param>
        /// <exception cref="System.OperationCanceledException">A limit is reached.</exception>
        internal static void CountValue(int bytes)
        {
            if (Volatile.Read(ref _Users) == 0) return;
            CommandBudget? budget = _Current.Value;
            if (budget != null && budget.CountsValues) Count(bytes);
        }

        /// <summary>
        /// Count a stored value that the command is about to build or load as a whole. In Memory mode that is the data itself, which
        /// the limits of the store count and not those of the command, so only Durable mode counts it here.
        /// </summary>
        /// <param name="bytes">Bytes.</param>
        /// <exception cref="System.OperationCanceledException">A limit is reached.</exception>
        internal static void HoldValue(long bytes)
        {
            CommandBudget? budget = Current;
            if (budget != null && budget.CountsValues) budget.Add(bytes);
        }

        /// <summary>
        /// Count the items of a result that grows in a loop. Looks at the limits, and at the token, once in a while.
        /// </summary>
        /// <param name="count">Items so far. The method is called for each of them.</param>
        /// <param name="size">Bytes per item.</param>
        /// <param name="token">Cancellation token.</param>
        /// <exception cref="System.OperationCanceledException">A limit is reached, or the command is cancelled.</exception>
        internal static void Grow(long count, int size, CancellationToken token)
        {
            if ((count & _Batch) != 0 || count == 0) return;
            if (!IsChanging) token.ThrowIfCancellationRequested();
            Hold((_Batch + 1L) * size);
        }

        /// <summary>
        /// Look at the token once in a while, in a long loop that awaits nothing.
        /// </summary>
        /// <param name="step">Number of the step. The method is called for each.</param>
        /// <param name="token">Cancellation token.</param>
        /// <exception cref="System.OperationCanceledException">The command is cancelled.</exception>
        internal static void Check(long step, CancellationToken token)
        {
            if ((step & _Batch) == 0 && !IsChanging) token.ThrowIfCancellationRequested();
        }

        /// <summary>
        /// Give back memory that the command has dropped.
        /// </summary>
        /// <param name="bytes">Bytes that <see cref="Hold"/> has counted.</param>
        internal static void Release(long bytes)
        {
            if (Volatile.Read(ref _Users) != 0) _Current.Value?.Remove(bytes);
        }

        /// <summary>
        /// Give back all that the command has come to hold since then, such as a page that has been read.
        /// </summary>
        /// <param name="held">Value of <see cref="Held"/> at that time.</param>
        internal static void ReleaseTo(long held)
        {
            CommandBudget? budget = Current;
            if (budget == null) return;
            long bytes = budget.HeldTotal - held;
            if (bytes > 0) budget.Remove(bytes);
        }

        /// <summary>
        /// Count work, for a long loop that has no cancellation token. Stops the command when its time is over.
        /// </summary>
        /// <param name="units">Steps. One is about a nanosecond to ten.</param>
        /// <exception cref="System.OperationCanceledException">A limit is reached.</exception>
        internal static void Work(long units)
        {
            if (Volatile.Read(ref _Users) != 0) _Current.Value?.Spend(units);
        }

        /// <summary>
        /// From here on the command changes data, or changes it in several steps that belong together: until it ends, what it holds
        /// still counts, but nothing here stops it. The write methods of the Memory engine call it. An operation calls it itself
        /// when it changes a value in place before that, or cannot find out first how much it needs.
        /// </summary>
        internal static void BeginChange()
        {
            Current?.Defer();
        }

        /// <summary>
        /// Evaluate something that the command does not pay for, or that has a limit of its own.
        /// </summary>
        /// <typeparam name="T">Type of the result.</typeparam>
        /// <param name="budget">Budget to use meanwhile, or null for none.</param>
        /// <param name="evaluate">What to evaluate.</param>
        /// <returns>Its result.</returns>
        internal static T Under<T>(CommandBudget? budget, Func<T> evaluate)
        {
            CommandBudget? outer = _Current.Value;
            Interlocked.Increment(ref _Users);
            _Current.Value = budget;
            try
            {
                return evaluate();
            }
            finally
            {
                _Current.Value = outer;
                Interlocked.Decrement(ref _Users);
            }
        }

        /// <summary>
        /// Use this budget for the commands that the calling async method runs. Call <see cref="Leave"/> afterwards, in any case.
        /// </summary>
        internal void Enter()
        {
            Interlocked.Increment(ref _Users);
            _Current.Value = this;
        }

        /// <summary>
        /// End what <see cref="Enter"/> started.
        /// </summary>
        internal void Leave()
        {
            _Current.Value = null;
            Interlocked.Decrement(ref _Users);
        }

        #endregion

        #region Protected-Methods

        /// <summary>
        /// Count memory.
        /// </summary>
        /// <param name="bytes">Bytes.</param>
        protected abstract void Add(long bytes);

        /// <summary>
        /// Give back memory.
        /// </summary>
        /// <param name="bytes">Bytes.</param>
        protected abstract void Remove(long bytes);

        /// <summary>
        /// Do not stop the command any more.
        /// </summary>
        protected abstract void Defer();

        /// <summary>
        /// Count work.
        /// </summary>
        /// <param name="units">Steps.</param>
        protected abstract void Spend(long units);

        #endregion
    }
}
