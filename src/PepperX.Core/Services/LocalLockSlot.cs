namespace PepperX.Core.Services
{
    using System;
    using System.Threading;

    /// <summary>
    /// One reader/writer lock of <see cref="LocalLockRegistry"/>. Unlike <see cref="ReaderWriterLockSlim"/> it has no
    /// thread affinity: a read entered before an <c>await</c> may be exited on whichever thread the continuation runs,
    /// which is how a streamed object read releases it. Readers wait only while a writer holds the lock (not while one
    /// waits), so two reads that share a slot never deadlock behind a waiting delete.
    /// </summary>
    internal sealed class LocalLockSlot
    {
        #region Private-Members

        private readonly object _Sync = new object();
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
        internal void EnterRead()
        {
            lock (_Sync)
            {
                while (_Writer) Monitor.Wait(_Sync);
                _Readers++;
            }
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
                if (_Readers == 0) Monitor.PulseAll(_Sync);
            }
        }

        /// <summary>
        /// Enter as the writer, waiting for readers and any other writer.
        /// </summary>
        internal void EnterWrite()
        {
            lock (_Sync)
            {
                while (_Writer || _Readers > 0) Monitor.Wait(_Sync);
                _Writer = true;
            }
        }

        /// <summary>
        /// Enter as the writer only if the slot is free.
        /// </summary>
        /// <returns>True when taken.</returns>
        internal bool TryEnterWrite()
        {
            lock (_Sync)
            {
                if (_Writer || _Readers > 0) return false;
                _Writer = true;
                return true;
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
                Monitor.PulseAll(_Sync);
            }
        }

        #endregion
    }
}
