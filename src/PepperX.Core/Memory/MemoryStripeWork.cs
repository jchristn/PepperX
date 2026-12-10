namespace PepperX.Core.Memory
{
    /// <summary>
    /// A short, synchronous critical section that a writer waiting for a contended <see cref="MemoryStripeLock"/>
    /// hands to the lock's holder (flat combining). The holder runs it before releasing the lock, so a hot key's
    /// writes run back to back on one thread instead of handing the lock to a new thread for every write. Run must
    /// not wait, take another stripe, or depend on the thread or execution context it runs on.
    /// </summary>
    internal abstract class MemoryStripeWork
    {
        #region Public-Methods

        /// <summary>
        /// Run the critical section with the stripe held exclusively, keeping its result or exception for the waiter.
        /// Never throws.
        /// </summary>
        internal abstract void Run();

        #endregion
    }
}
