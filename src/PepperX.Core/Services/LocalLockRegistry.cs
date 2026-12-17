namespace PepperX.Core.Services
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A fixed pool of reader/writer locks addressed by a string key, used by the Local delete-coordination
    /// mode to make deletes wait for in-flight reads within a single process. A lock taken before an await may be
    /// released on another thread (see <see cref="LocalLockSlot"/>). Distinct keys may share a lock
    /// (which only adds serialization, never incorrectness); the same key always maps to the same lock.
    /// This type is thread-safe.
    /// </summary>
    public sealed class LocalLockRegistry : IDisposable
    {
        #region Private-Members

        private readonly LocalLockSlot[] _Locks;
        private readonly int _Count;
        private bool _Disposed;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the registry.
        /// </summary>
        /// <param name="poolSize">Number of underlying locks. Clamped to the range 16 to 65536. Default 1024.</param>
        public LocalLockRegistry(int poolSize = 1024)
        {
            _Count = Math.Clamp(poolSize, 16, 65536);
            _Locks = new LocalLockSlot[_Count];
            for (int i = 0; i < _Count; i++) _Locks[i] = new LocalLockSlot();
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Enter a read lock for a key. Balance with <see cref="ExitRead"/>.
        /// </summary>
        /// <param name="key">Lock key.</param>
        /// <param name="token">Cancellation token; a caller canceled while waiting does not hold the lock.</param>
        /// <returns>A task that completes when the caller holds the lock.</returns>
        public Task EnterReadAsync(string key, CancellationToken token = default)
        {
            return LockFor(key).EnterReadAsync(token);
        }

        /// <summary>
        /// Exit a read lock for a key.
        /// </summary>
        /// <param name="key">Lock key.</param>
        public void ExitRead(string key)
        {
            LockFor(key).ExitRead();
        }

        /// <summary>
        /// Enter a write lock for a key, waiting for in-flight readers. Balance with <see cref="ExitWrite"/>.
        /// </summary>
        /// <param name="key">Lock key.</param>
        /// <param name="token">Cancellation token; a caller canceled while waiting does not hold the lock.</param>
        /// <returns>A task that completes when the caller holds the lock.</returns>
        public Task EnterWriteAsync(string key, CancellationToken token = default)
        {
            return LockFor(key).EnterWriteAsync(token);
        }

        /// <summary>
        /// Try to enter a write lock for a key without waiting. Balance a true result with
        /// <see cref="ExitWrite"/>.
        /// </summary>
        /// <param name="key">Lock key.</param>
        /// <returns>True if the lock was taken; false if a reader or writer holds it.</returns>
        public bool TryEnterWrite(string key)
        {
            return LockFor(key).TryEnterWrite();
        }

        /// <summary>
        /// Exit a write lock for a key.
        /// </summary>
        /// <param name="key">Lock key.</param>
        public void ExitWrite(string key)
        {
            LockFor(key).ExitWrite();
        }

        /// <summary>
        /// Mark the registry disposed (the slots hold no unmanaged resources).
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
        }

        #endregion

        #region Private-Methods

        private LocalLockSlot LockFor(string key)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            uint hash = 2166136261;
            for (int i = 0; i < key.Length; i++)
            {
                hash ^= key[i];
                hash *= 16777619;
            }
            return _Locks[hash % (uint)_Count];
        }

        #endregion
    }
}
