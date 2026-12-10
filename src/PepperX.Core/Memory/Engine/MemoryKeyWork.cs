namespace PepperX.Core.Memory.Engine
{
    using System;
    using System.Runtime.ExceptionServices;

    /// <summary>
    /// A single-key write of the Memory engine queued on its contended stripe (<see cref="MemoryStripeWork"/>): the
    /// body runs with the stripe held exclusively, either on the waiter's own thread once the lock is handed to it, or
    /// on the holder's thread before it releases the lock. The waiter reads the outcome with <see cref="GetResult"/>.
    /// </summary>
    /// <typeparam name="TState">State passed to the body (the request).</typeparam>
    /// <typeparam name="TResult">Result of the body.</typeparam>
    internal sealed class MemoryKeyWork<TState, TResult> : MemoryStripeWork
    {
        #region Private-Members

        private readonly MemoryContainer _Container;
        private readonly TState _State;
        private readonly Func<MemoryContainer, TState, TResult> _Body;
        private TResult _Result = default!;
        private ExceptionDispatchInfo? _Exception = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="container">Container the key lives in; its gate's read side is held by the waiter.</param>
        /// <param name="state">State passed to the body.</param>
        /// <param name="body">Critical section; synchronous and short.</param>
        internal MemoryKeyWork(MemoryContainer container, TState state, Func<MemoryContainer, TState, TResult> body)
        {
            _Container = container ?? throw new ArgumentNullException(nameof(container));
            _State = state;
            _Body = body ?? throw new ArgumentNullException(nameof(body));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// See <see cref="MemoryStripeWork.Run"/>.
        /// </summary>
        internal override void Run()
        {
            try
            {
                _Result = _Body(_Container, _State);
            }
            catch (Exception ex)
            {
                _Exception = ExceptionDispatchInfo.Capture(ex);
            }
        }

        /// <summary>
        /// The body's result, or its exception rethrown. Call only after the holder ran the work.
        /// </summary>
        /// <returns>Result.</returns>
        internal TResult GetResult()
        {
            _Exception?.Throw();
            return _Result;
        }

        #endregion
    }
}
