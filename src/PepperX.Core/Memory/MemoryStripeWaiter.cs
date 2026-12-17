namespace PepperX.Core.Memory
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// One caller waiting for a <see cref="MemoryStripeLock"/>: a reader or a writer, queued until the lock is handed
    /// to it. The lock completes <see cref="Source"/> with true once the caller holds it, or cancels it when the
    /// caller's token fires first. A writer that brought its <see cref="Work"/> may instead have it run by the holder
    /// before the lock is released; <see cref="Source"/> then completes with false and the caller never holds the lock.
    /// </summary>
    internal sealed class MemoryStripeWaiter
    {
        #region Public-Members

        /// <summary>
        /// Whether the caller wants the lock exclusively.
        /// </summary>
        internal bool Writer { get; }

        /// <summary>
        /// Whether the caller gives up when a script has held the stripe for too long.
        /// </summary>
        internal bool LeavesWhenBusy { get; set; } = false;

        /// <summary>
        /// The caller's container, or null when it is not known or the caller uses several.
        /// </summary>
        internal string? ContainerId { get; set; } = null;

        /// <summary>
        /// Completed when the caller holds the lock; canceled when its token fired while it waited.
        /// </summary>
        internal TaskCompletionSource<bool> Source { get; }

        /// <summary>
        /// Work the holder may run for this writer, or null.
        /// </summary>
        internal MemoryStripeWork? Work { get; }

        /// <summary>
        /// The next waiter taken with this one by <see cref="MemoryStripeLock.ReleaseRunningWork"/>; only that method
        /// uses it.
        /// </summary>
        internal MemoryStripeWaiter? NextTaken { get; set; }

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
            : this(owner, writer, null)
        {
        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="owner">The lock waited for.</param>
        /// <param name="writer">Whether the caller wants the lock exclusively.</param>
        /// <param name="work">Work the holder may run for a writer, or null.</param>
        internal MemoryStripeWaiter(MemoryStripeLock owner, bool writer, MemoryStripeWork? work)
        {
            Owner = owner ?? throw new ArgumentNullException(nameof(owner));
            Writer = writer;
            Work = writer ? work : null;
            Source = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Node = new LinkedListNode<MemoryStripeWaiter>(this);
        }

        #endregion
    }
}
