namespace PepperX.Core.Memory
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// One caller waiting for a <see cref="MemoryStripeLock"/>: a reader or a writer, queued until the lock is handed
    /// to it. The lock completes <see cref="Source"/> once the caller holds it, or cancels it when the caller's token
    /// fires first.
    /// </summary>
    internal sealed class MemoryStripeWaiter
    {
        #region Public-Members

        /// <summary>
        /// Whether the caller wants the lock exclusively.
        /// </summary>
        internal bool Writer { get; }

        /// <summary>
        /// Completed when the caller holds the lock; canceled when its token fired while it waited.
        /// </summary>
        internal TaskCompletionSource<bool> Source { get; }

        /// <summary>
        /// The waiter's node in its queue (readers or writers); its <c>List</c> is null once it left the queue.
        /// </summary>
        internal LinkedListNode<MemoryStripeWaiter> Node { get; }

        /// <summary>
        /// The lock waited for.
        /// </summary>
        internal MemoryStripeLock Owner { get; }

        /// <summary>
        /// The cancellation registration, or the default when the token cannot be canceled.
        /// </summary>
        internal CancellationTokenRegistration Registration { get; set; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="owner">The lock waited for.</param>
        /// <param name="writer">Whether the caller wants the lock exclusively.</param>
        internal MemoryStripeWaiter(MemoryStripeLock owner, bool writer)
        {
            Owner = owner ?? throw new ArgumentNullException(nameof(owner));
            Writer = writer;
            Source = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Node = new LinkedListNode<MemoryStripeWaiter>(this);
        }

        #endregion
    }
}
