namespace PepperX.Core.Memory
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// One stripe of <see cref="MemoryLockTable"/>: an async reader-writer lock (archive/WARDEN_PLAN.md PF5). Read-only
    /// commands hold it shared, so reads of one hot key run on every core; everything that changes a key holds it
    /// exclusively. The uncontended paths are one compare-and-swap and allocate nothing; a caller that has to wait
    /// is queued and handed the lock directly when it is its turn. Waiting writers hold new readers back, and a
    /// writer that leaves lets every waiting reader in before the next writer, so neither side starves. The lock is
    /// not reentrant and has no owner: release it exactly once, from any thread. A writer may bring its critical section
    /// as a <see cref="MemoryStripeWork"/> (<see cref="WaitWorkAsync"/>); a holder that releases with
    /// <see cref="ReleaseRunningWork"/> runs the queued work at the head of the writer queue itself before releasing
    /// (flat combining), so writes of one hot key do not hand the lock to a new thread each time.
    /// </summary>
    internal sealed class MemoryStripeLock
    {
        #region Public-Members

        /// <summary>
        /// Readers holding the lock.
        /// </summary>
        internal int ReaderCount
        {
            get
            {
                return Volatile.Read(ref _State) & _ReaderMask;
            }
        }

        /// <summary>
        /// Whether a writer holds the lock.
        /// </summary>
        internal bool WriterHeld
        {
            get
            {
                return (Volatile.Read(ref _State) & _WriterHeld) != 0;
            }
        }

        /// <summary>
        /// Whether a writer holds the lock or waits for it.
        /// </summary>
        internal bool WriterHeldOrWaiting
        {
            get
            {
                return (Volatile.Read(ref _State) & _BlocksReaders) != 0;
            }
        }

        #endregion

        #region Private-Members

        // The state word: a writer holds the lock, writers wait, readers wait, and the number of readers holding it.
        // The two waiting bits change only under _Sync; the fast paths succeed only while they are clear.
        private const int _WriterHeld = 1 << 30;
        private const int _WritersWaiting = 1 << 29;
        private const int _ReadersWaiting = 1 << 28;
        private const int _ReaderMask = _ReadersWaiting - 1;
        private const int _BlocksReaders = _WriterHeld | _WritersWaiting;

        private static readonly Action<object?> _CancelCallback = CancelCallback;
        private static readonly Task<bool> _Granted = Task.FromResult(true);

        private readonly object _Sync = new object();
        private int _State = 0;
        private LinkedList<MemoryStripeWaiter>? _Writers = null;
        private LinkedList<MemoryStripeWaiter>? _Readers = null;
        private bool _WriterReleased = false;
        private MemoryScriptHold? _Hold = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a free lock.
        /// </summary>
        internal MemoryStripeLock()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Take the lock exclusively.
        /// </summary>
        /// <param name="token">Cancellation token; a caller canceled while waiting never holds the lock.</param>
        /// <param name="leavesWhenBusy">Whether a script that holds the lock too long ends the wait with a
        /// <see cref="ScriptBusyException"/>.</param>
        /// <param name="containerId">The caller's container, or null.</param>
        /// <returns>A task that completes when the caller holds the lock (already completed when it was free).</returns>
        internal Task WaitAsync(CancellationToken token, bool leavesWhenBusy = false, string? containerId = null)
        {
            if (Interlocked.CompareExchange(ref _State, _WriterHeld, 0) == 0) return Task.CompletedTask;
            return Enqueue(true, null, leavesWhenBusy, token, containerId);
        }

        /// <summary>
        /// Take the lock exclusively, or have the holder run <paramref name="work"/> for the caller.
        /// </summary>
        /// <param name="work">The caller's critical section.</param>
        /// <param name="token">Cancellation token; a caller canceled while waiting never holds the lock, and its work
        /// does not run.</param>
        /// <returns>True when the caller holds the lock (and runs the work itself); false when a holder ran the work and
        /// the caller never held the lock.</returns>
        internal Task<bool> WaitWorkAsync(MemoryStripeWork work, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(work);
            if (Interlocked.CompareExchange(ref _State, _WriterHeld, 0) == 0) return _Granted;
            return Enqueue(true, work, true, token);
        }

        /// <summary>
        /// Take the lock shared.
        /// </summary>
        /// <param name="token">Cancellation token; a caller canceled while waiting never holds the lock.</param>
        /// <param name="leavesWhenBusy">Whether a script that holds the lock too long ends the wait with a
        /// <see cref="ScriptBusyException"/>.</param>
        /// <param name="containerId">The caller's container, or null.</param>
        /// <returns>A task that completes when the caller holds the lock (already completed when no writer holds or
        /// waits for it).</returns>
        internal Task WaitReadAsync(CancellationToken token, bool leavesWhenBusy = false, string? containerId = null)
        {
            if (TryEnterReadFast()) return Task.CompletedTask;
            return Enqueue(false, null, leavesWhenBusy, token, containerId);
        }

        /// <summary>
        /// Take the lock exclusively only when it is free (no reader, no writer, nobody waiting).
        /// </summary>
        /// <returns>True when taken.</returns>
        internal bool TryWait()
        {
            return Interlocked.CompareExchange(ref _State, _WriterHeld, 0) == 0;
        }

        /// <summary>
        /// Take the lock shared only when no writer holds or waits for it. For a lock that many callers share and few
        /// take exclusively: it adds to the reader count at once and takes the addition back when a writer is there,
        /// which under contention costs far less than a compare-and-swap loop.
        /// </summary>
        /// <returns>True when taken.</returns>
        internal bool TryWaitRead()
        {
            if ((Volatile.Read(ref _State) & _BlocksReaders) != 0) return false;
            if ((Interlocked.Increment(ref _State) & _BlocksReaders) == 0) return true;

            // Counted as a reader for a moment, which may have kept a waiting writer out: leaving as a reader lets it in.
            ReleaseRead();
            return false;
        }

        /// <summary>
        /// Take the lock shared unless a writer holds it, going ahead of writers that wait. For a short critical section
        /// whose caller may already hold the lock shared: the waiting writers cannot run before that caller leaves anyway.
        /// </summary>
        /// <returns>True when taken.</returns>
        internal bool TryWaitReadAheadOfWriters()
        {
            if (TryEnterReadFast()) return true;
            if (WriterHeld) return false;

            // A waiting writer is granted the lock only under _Sync, and a writer that finds the lock free takes it with a
            // compare-and-swap, so the increment must be one too.
            lock (_Sync)
            {
                while (true)
                {
                    int state = Volatile.Read(ref _State);
                    if ((state & _WriterHeld) != 0 || (state & _ReaderMask) == _ReaderMask) return false;
                    if (Interlocked.CompareExchange(ref _State, state + 1, state) == state) return true;
                }
            }
        }

        /// <summary>
        /// Release the lock held exclusively.
        /// </summary>
        internal void Release()
        {
            if (Interlocked.CompareExchange(ref _State, 0, _WriterHeld) == _WriterHeld) return;
            lock (_Sync)
            {
                Interlocked.And(ref _State, ~_WriterHeld);
                _WriterReleased = true;
                Grant();
            }
        }

        /// <summary>
        /// Release the lock held exclusively, first running, still holding it, the work of up to
        /// <paramref name="budget"/> writers queued at the head of the writer queue. Stops at a writer without work
        /// and while readers wait (they go first after a writer, as with <see cref="Release"/>). Each waiter whose work
        /// ran is completed after the lock is released.
        /// </summary>
        /// <param name="budget">Most work items to run.</param>
        internal void ReleaseRunningWork(int budget)
        {
            MemoryStripeWaiter? head = null;
            MemoryStripeWaiter? tail = null;
            while (budget > 0 && (Volatile.Read(ref _State) & _WritersWaiting) != 0)
            {
                MemoryStripeWaiter? batch = null;
                MemoryStripeWaiter? batchTail = null;
                int taken = 0;
                lock (_Sync)
                {
                    LinkedList<MemoryStripeWaiter>? writers = _Writers;
                    bool readersWaiting = _Readers != null && _Readers.Count > 0;
                    while (!readersWaiting && taken < budget && writers != null && writers.First != null && writers.First.Value.Work != null)
                    {
                        MemoryStripeWaiter waiter = writers.First.Value;
                        writers.RemoveFirst();
                        if (batchTail == null) batch = waiter;
                        else batchTail.NextTaken = waiter;
                        batchTail = waiter;
                        taken++;
                    }

                    if (taken > 0 && writers!.Count == 0) Interlocked.And(ref _State, ~_WritersWaiting);
                }

                if (batch == null) break;
                budget -= taken;
                for (MemoryStripeWaiter? w = batch; w != null; w = w.NextTaken)
                {
                    // Out of its queue, so a cancellation that fires now finds nothing to do.
                    w.Registration.Unregister();
                    w.Work!.Run();
                }

                if (tail == null) head = batch;
                else tail.NextTaken = batch;
                tail = batchTail;
            }

            Release();
            while (head != null)
            {
                MemoryStripeWaiter? next = head.NextTaken;
                head.NextTaken = null;
                head.Source.TrySetResult(false);
                head = next;
            }
        }

        /// <summary>
        /// Release the lock held shared.
        /// </summary>
        internal void ReleaseRead()
        {
            int state = Interlocked.Decrement(ref _State);
            if ((state & _ReaderMask) != 0 || (state & (_WritersWaiting | _ReadersWaiting)) == 0) return;
            lock (_Sync)
            {
                Grant();
            }
        }

        /// <summary>
        /// Say which script holds the lock, or that none does. The caller holds it exclusively.
        /// </summary>
        /// <param name="hold">The script's hold, or null.</param>
        internal void SetHold(MemoryScriptHold? hold)
        {
            lock (_Sync)
            {
                _Hold = hold;
                if (hold != null && ((_Writers != null && _Writers.Count > 0) || (_Readers != null && _Readers.Count > 0))) hold.Arm();
            }
        }

        /// <summary>
        /// Send the callers away that do not wait for a slow script; they get a <see cref="ScriptBusyException"/>.
        /// </summary>
        /// <param name="hold">The script's hold. Nothing happens when it is no longer the one that holds the lock.</param>
        internal void RefuseWaiters(MemoryScriptHold hold)
        {
            List<MemoryStripeWaiter> refused = new List<MemoryStripeWaiter>();
            lock (_Sync)
            {
                if (!ReferenceEquals(_Hold, hold)) return;
                Take(_Writers, _WritersWaiting, refused);
                Take(_Readers, _ReadersWaiting, refused);
            }

            foreach (MemoryStripeWaiter waiter in refused)
            {
                waiter.Registration.Unregister();
                waiter.Source.TrySetException(hold.Busy(waiter.ContainerId));
            }
        }

        #endregion

        #region Private-Methods

        // The caller holds _Sync.
        private void Take(LinkedList<MemoryStripeWaiter>? queue, int waitingBit, List<MemoryStripeWaiter> refused)
        {
            if (queue == null) return;
            LinkedListNode<MemoryStripeWaiter>? node = queue.First;
            while (node != null)
            {
                LinkedListNode<MemoryStripeWaiter>? next = node.Next;
                if (node.Value.LeavesWhenBusy)
                {
                    queue.Remove(node);
                    refused.Add(node.Value);
                }

                node = next;
            }

            if (refused.Count > 0 && queue.Count == 0) Interlocked.And(ref _State, ~waitingBit);
        }

        private bool TryEnterReadFast()
        {
            while (true)
            {
                int state = Volatile.Read(ref _State);
                if ((state & _BlocksReaders) != 0 || (state & _ReaderMask) == _ReaderMask) return false;
                if (Interlocked.CompareExchange(ref _State, state + 1, state) == state) return true;
            }
        }

        private Task<bool> Enqueue(bool writer, MemoryStripeWork? work, bool leavesWhenBusy, CancellationToken token, string? containerId = null)
        {
            if (token.IsCancellationRequested) return Task.FromCanceled<bool>(token);

            MemoryStripeWaiter waiter = new MemoryStripeWaiter(this, writer, work) { LeavesWhenBusy = leavesWhenBusy, ContainerId = containerId };
            lock (_Sync)
            {
                if (leavesWhenBusy && _Hold != null)
                {
                    if (_Hold.IsBusy) return Task.FromException<bool>(_Hold.Busy(containerId));
                    _Hold.Arm();
                }

                if (writer)
                {
                    if (_Writers == null) _Writers = new LinkedList<MemoryStripeWaiter>();
                    _Writers.AddLast(waiter.Node);
                    Interlocked.Or(ref _State, _WritersWaiting);
                }
                else
                {
                    if (_Readers == null) _Readers = new LinkedList<MemoryStripeWaiter>();
                    _Readers.AddLast(waiter.Node);
                    Interlocked.Or(ref _State, _ReadersWaiting);
                }

                // The holder may have left between the failed fast path and the waiting bit: hand the lock over now.
                Grant();
            }

            if (token.CanBeCanceled && !waiter.Source.Task.IsCompleted)
            {
                CancellationTokenRegistration registration = token.UnsafeRegister(_CancelCallback, waiter);
                lock (_Sync)
                {
                    if (waiter.Node.List != null)
                    {
                        waiter.Registration = registration;
                        registration = default;
                    }
                }

                // Granted (or canceled) before the registration was recorded: it has nothing left to do.
                registration.Dispose();
            }

            return waiter.Source.Task;
        }

        private static void CancelCallback(object? state)
        {
            MemoryStripeWaiter waiter = (MemoryStripeWaiter)state!;
            waiter.Owner.Cancel(waiter);
        }

        private void Cancel(MemoryStripeWaiter waiter)
        {
            lock (_Sync)
            {
                LinkedList<MemoryStripeWaiter>? queue = waiter.Node.List;
                if (queue == null) return;
                queue.Remove(waiter.Node);
                if (queue.Count == 0) Interlocked.And(ref _State, waiter.Writer ? ~_WritersWaiting : ~_ReadersWaiting);
                waiter.Source.TrySetCanceled();

                // A writer that stops waiting may have been the only thing holding readers back.
                Grant();
            }
        }

        private void Grant()
        {
            // Caller holds _Sync.
            bool writerReleased = _WriterReleased;
            _WriterReleased = false;
            int state = Volatile.Read(ref _State);
            if ((state & _WriterHeld) != 0) return;

            bool writers = _Writers != null && _Writers.Count > 0;
            bool readers = _Readers != null && _Readers.Count > 0;
            if (readers && (!writers || writerReleased))
            {
                GrantReaders();
                return;
            }

            if (writers && (state & _ReaderMask) == 0) GrantWriter();
        }

        private void GrantReaders()
        {
            LinkedList<MemoryStripeWaiter> readers = _Readers!;
            Interlocked.Add(ref _State, readers.Count);
            Interlocked.And(ref _State, ~_ReadersWaiting);
            while (readers.First != null)
            {
                MemoryStripeWaiter waiter = readers.First.Value;
                readers.RemoveFirst();
                Complete(waiter);
            }
        }

        private void GrantWriter()
        {
            LinkedList<MemoryStripeWaiter> writers = _Writers!;
            MemoryStripeWaiter waiter = writers.First!.Value;
            writers.RemoveFirst();
            int clear = writers.Count == 0 ? _WritersWaiting : 0;
            while (true)
            {
                int state = Volatile.Read(ref _State);
                if (Interlocked.CompareExchange(ref _State, (state | _WriterHeld) & ~clear, state) == state) break;
            }

            Complete(waiter);
        }

        private static void Complete(MemoryStripeWaiter waiter)
        {
            // Unregister does not wait for a running callback (which would need _Sync); the callback finds the waiter
            // already out of its queue and does nothing.
            waiter.Registration.Unregister();
            waiter.Source.TrySetResult(true);
        }

        #endregion
    }
}
