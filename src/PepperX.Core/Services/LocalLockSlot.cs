namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// One reader/writer lock of <see cref="LocalLockRegistry"/>. Unlike <see cref="ReaderWriterLockSlim"/> it has no
    /// thread affinity: a read entered before an <c>await</c> may be exited on whichever thread the continuation runs,
    /// which is how a streamed object read releases it. Readers wait only while a writer holds the lock (not while one
    /// waits), so two reads that share a slot never deadlock behind a waiting delete. Waiting never blocks a thread: a
    /// reader needs a pool thread to finish and leave, and blocked writers could occupy all of them.
    /// </summary>
    internal sealed class LocalLockSlot
    {
        #region Private-Members

        private static readonly Action<object?> _CancelCallback = state =>
        {
            LocalLockWaiter waiter = (LocalLockWaiter)state!;
            waiter.Owner.Cancel(waiter);
        };

        private readonly object _Sync = new object();
        private readonly LinkedList<LocalLockWaiter> _Waiters = new LinkedList<LocalLockWaiter>();
        private int _Readers = 0;
        private bool _Writer = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an unheld slot.
        /// </summary>
        internal LocalLockSlot()
        {
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Enter as a reader, waiting while a writer holds the slot.
        /// </summary>
        /// <param name="token">Cancellation token; a caller canceled while waiting does not hold the slot.</param>
        /// <returns>A task that completes when the caller holds the slot.</returns>
        internal Task EnterReadAsync(CancellationToken token = default)
        {
            return EnterAsync(false, token);
        }

        /// <summary>
        /// Exit as a reader.
        /// </summary>
        /// <exception cref="SynchronizationLockException">No reader holds the slot.</exception>
        internal void ExitRead()
        {
            lock (_Sync)
            {
                if (_Readers <= 0) throw new SynchronizationLockException("The read lock is being released without being held.");
                _Readers--;
                Grant();
            }
        }

        /// <summary>
        /// Enter as the writer, waiting for readers and any other writer.
        /// </summary>
        /// <param name="token">Cancellation token; a caller canceled while waiting does not hold the slot.</param>
        /// <returns>A task that completes when the caller holds the slot.</returns>
        internal Task EnterWriteAsync(CancellationToken token = default)
        {
            return EnterAsync(true, token);
        }

        /// <summary>
        /// Enter as the writer only if the slot is free.
        /// </summary>
        /// <returns>True when taken.</returns>
        internal bool TryEnterWrite()
        {
            lock (_Sync)
            {
                return TryTake(true);
            }
        }

        /// <summary>
        /// Exit as the writer.
        /// </summary>
        /// <exception cref="SynchronizationLockException">No writer holds the slot.</exception>
        internal void ExitWrite()
        {
            lock (_Sync)
            {
                if (!_Writer) throw new SynchronizationLockException("The write lock is being released without being held.");
                _Writer = false;
                Grant();
            }
        }

        #endregion

        #region Private-Methods

        private Task EnterAsync(bool writer, CancellationToken token)
        {
            if (token.IsCancellationRequested) return Task.FromCanceled(token);
            LocalLockWaiter waiter;
            lock (_Sync)
            {
                if (TryTake(writer)) return Task.CompletedTask;
                waiter = new LocalLockWaiter(this, writer);
                _Waiters.AddLast(waiter);
            }
            return token.CanBeCanceled ? WaitAsync(waiter, token) : waiter.Source.Task;
        }

        private static async Task WaitAsync(LocalLockWaiter waiter, CancellationToken token)
        {
            using (token.UnsafeRegister(_CancelCallback, waiter))
            {
                await waiter.Source.Task.ConfigureAwait(false);
            }
        }

        // Being let in and leaving are settled under the lock: exactly one of them happens.
        private void Cancel(LocalLockWaiter waiter)
        {
            lock (_Sync)
            {
                if (_Waiters.Remove(waiter)) waiter.Source.TrySetCanceled();
            }
        }

        private bool TryTake(bool writer)
        {
            // Caller holds _Sync.
            if (_Writer || (writer && _Readers > 0)) return false;
            if (writer) _Writer = true;
            else _Readers++;
            return true;
        }

        // Lets in every waiting reader, or the first waiting writer when no reader waits.
        private void Grant()
        {
            // Caller holds _Sync. Readers wait only for a writer, so none waits while readers hold the slot.
            if (_Writer || _Waiters.Count == 0) return;
            for (LinkedListNode<LocalLockWaiter>? node = _Waiters.First; node != null;)
            {
                LinkedListNode<LocalLockWaiter>? next = node.Next;
                if (!node.Value.Writer) Admit(node);
                node = next;
            }
            if (_Readers == 0 && _Waiters.First != null) Admit(_Waiters.First);
        }

        private void Admit(LinkedListNode<LocalLockWaiter> node)
        {
            TryTake(node.Value.Writer);
            _Waiters.Remove(node);
            node.Value.Source.TrySetResult();
        }

        #endregion
    }
}
