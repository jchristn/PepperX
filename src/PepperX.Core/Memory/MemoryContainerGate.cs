namespace PepperX.Core.Memory
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// The per-container gate of Memory mode (D9): an async reader-writer lock. Commands that touch keys take the
    /// read side (many at once); container-wide commands (<c>FLUSHDB</c>, <c>KEYS</c>, <c>SCAN</c>, <c>DBSIZE</c>,
    /// <c>RANDOMKEY</c>) and transactions that queue one take the write side, which waits for readers to drain and
    /// holds new readers back until it is released. Writers are served first once waiting, so a stream of readers
    /// cannot starve a container-wide command. The uncontended read path is one compare-and-swap and allocates
    /// nothing. The gate is never re-entered by the same caller.
    /// </summary>
    public sealed class MemoryContainerGate : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Readers currently inside the gate.
        /// </summary>
        public int ReaderCount
        {
            get
            {
                return Volatile.Read(ref _State) & ~_WriterBit;
            }
        }

        /// <summary>
        /// Whether a writer holds the gate or is waiting for readers to drain.
        /// </summary>
        public bool WriterActive
        {
            get
            {
                return (Volatile.Read(ref _State) & _WriterBit) != 0;
            }
        }

        #endregion

        #region Private-Members

        private const int _WriterBit = Int32.MinValue;

        private readonly object _Sync = new object();
        private readonly SemaphoreSlim _Writers = new SemaphoreSlim(1, 1);
        private int _State = 0;
        private TaskCompletionSource<bool> _Open = CompletedSource();
        private TaskCompletionSource<bool>? _Drained = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an open gate.
        /// </summary>
        public MemoryContainerGate()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Enter the read side.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task that completes when the caller is inside.</returns>
        public ValueTask EnterReadAsync(CancellationToken token = default)
        {
            int state = Volatile.Read(ref _State);
            if (state >= 0 && Interlocked.CompareExchange(ref _State, state + 1, state) == state) return default;
            return EnterReadSlowAsync(token);
        }

        /// <summary>
        /// Try to enter the read side without waiting.
        /// </summary>
        /// <returns>True when the caller is inside.</returns>
        public bool TryEnterRead()
        {
            while (true)
            {
                int state = Volatile.Read(ref _State);
                if (state < 0) return false;
                if (Interlocked.CompareExchange(ref _State, state + 1, state) == state) return true;
            }
        }

        /// <summary>
        /// Leave the read side.
        /// </summary>
        public void ExitRead()
        {
            int state = Interlocked.Decrement(ref _State);
            if (state == _WriterBit)
            {
                lock (_Sync)
                {
                    _Drained?.TrySetResult(true);
                }
            }
        }

        /// <summary>
        /// Enter the write side: wait for other writers, then for every reader to leave.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task EnterWriteAsync(CancellationToken token = default)
        {
            await _Writers.WaitAsync(token).ConfigureAwait(false);
            TaskCompletionSource<bool> drained = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_Sync)
            {
                _Open = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _Drained = drained;
                int previous = Interlocked.Or(ref _State, _WriterBit);
                if ((previous & ~_WriterBit) == 0) drained.TrySetResult(true);
            }

            try
            {
                await drained.Task.WaitAsync(token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                Open();
                throw;
            }
        }

        /// <summary>
        /// Leave the write side and let waiting readers in.
        /// </summary>
        public void ExitWrite()
        {
            Open();
        }

        /// <summary>
        /// Release the writer semaphore.
        /// </summary>
        public void Dispose()
        {
            _Writers.Dispose();
        }

        #endregion

        #region Private-Methods

        private async ValueTask EnterReadSlowAsync(CancellationToken token)
        {
            while (true)
            {
                Task wait;
                lock (_Sync)
                {
                    int state = Volatile.Read(ref _State);
                    if (state >= 0)
                    {
                        if (Interlocked.CompareExchange(ref _State, state + 1, state) == state) return;
                        continue;
                    }

                    wait = _Open.Task;
                }

                await wait.WaitAsync(token).ConfigureAwait(false);
            }
        }

        private void Open()
        {
            lock (_Sync)
            {
                Interlocked.And(ref _State, ~_WriterBit);
                _Drained = null;
                _Open.TrySetResult(true);
            }

            _Writers.Release();
        }

        private static TaskCompletionSource<bool> CompletedSource()
        {
            TaskCompletionSource<bool> source = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            source.TrySetResult(true);
            return source;
        }

        #endregion
    }
}
