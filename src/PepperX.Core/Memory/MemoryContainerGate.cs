namespace PepperX.Core.Memory
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// The per-container gate of Memory mode (D9): an async reader-writer lock. Every operation that takes a key stripe
    /// of the container takes the read side first (many at once), over every protocol; container-wide commands
    /// (<c>FLUSHDB</c>, <c>KEYS</c>, <c>SCAN</c>, <c>DBSIZE</c>, <c>RANDOMKEY</c>), transactions that queue one, and
    /// scripts take the write side, which waits for readers to drain and holds new readers back until it is released.
    /// Waiting writers hold new readers back, and a writer that leaves lets every waiting reader in before the next
    /// writer, so neither side starves. The uncontended read path is one compare-and-swap and allocates nothing.
    /// The order is always gates (ascending container id), then stripes (ascending). The gate has no owner: it may be
    /// released from any thread, and one caller must never enter it twice (debug builds check this). Thread-safe.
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
                return _Lock.ReaderCount;
            }
        }

        /// <summary>
        /// Whether a writer holds the gate or is waiting for it.
        /// </summary>
        public bool WriterActive
        {
            get
            {
                return _Lock.WriterHeldOrWaiting;
            }
        }

        /// <summary>
        /// Whether a writer holds the gate.
        /// </summary>
        public bool WriterHeld
        {
            get
            {
                return _Lock.WriterHeld;
            }
        }

        /// <summary>
        /// The script that holds the write side, or null when no script does.
        /// </summary>
        public MemoryScriptHold? ScriptHold
        {
            get
            {
                return Volatile.Read(ref _ScriptHold);
            }
        }

        #endregion

        #region Internal-Members

        /// <summary>
        /// Keeps readers of the whole container apart from the scripts that hold only their own keys.
        /// </summary>
        internal MemoryScriptRoom Room { get; } = new MemoryScriptRoom();

        /// <summary>
        /// The script that keeps callers out of the container: the one that holds the write side, or the one that has run longest
        /// beside other operations. Null when there is none.
        /// </summary>
        internal MemoryScriptHold? RunningScript
        {
            get
            {
                return ScriptHold ?? Room.OldestScript;
            }
        }

        #endregion

        #region Private-Members

        private static readonly TimeSpan _ShortestWait = TimeSpan.FromMilliseconds(1);

        private readonly MemoryStripeLock _Lock = new MemoryStripeLock();
        private MemoryScriptHold? _ScriptHold = null;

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
        /// Enter the read side, waiting as long as it takes.
        /// </summary>
        /// <param name="token">Cancellation token; a caller canceled while waiting is not inside and leaves nothing behind.</param>
        /// <returns>A task that completes when the caller is inside.</returns>
        public ValueTask EnterReadAsync(CancellationToken token = default)
        {
            MemoryGateAudit.AssertNotHeld(this);
            if (!_Lock.TryWaitRead()) return EnterReadSlowAsync(token);
            MemoryGateAudit.Entered(this);
            return default;
        }

        /// <summary>
        /// Enter the read side, giving up when a script is in the way: once the caller has waited
        /// <paramref name="busyAfter"/> and one script has held the gate for at least as long.
        /// </summary>
        /// <param name="busyAfter">How long to wait for a script. Zero or less waits as long as it takes.</param>
        /// <param name="token">Cancellation token; a caller canceled while waiting is not inside and leaves nothing behind.</param>
        /// <returns>True when the caller is inside; false when it gave up, and then it has left the queue.</returns>
        public ValueTask<bool> EnterReadAsync(TimeSpan busyAfter, CancellationToken token = default)
        {
            MemoryGateAudit.AssertNotHeld(this);
            if (!_Lock.TryWaitRead()) return new ValueTask<bool>(EnterSlowAsync(false, busyAfter, token));
            MemoryGateAudit.Entered(this);
            return new ValueTask<bool>(true);
        }

        /// <summary>
        /// Try to enter the read side without waiting. Fails when a writer holds the gate or waits for it.
        /// </summary>
        /// <returns>True when the caller is inside.</returns>
        public bool TryEnterRead()
        {
            if (!_Lock.TryWaitRead()) return false;
            MemoryGateAudit.Entered(this);
            return true;
        }

        /// <summary>
        /// Try to enter the read side without waiting, ahead of any writer that waits. Fails only when a writer holds the
        /// gate. For eviction, whose caller often is inside already: it never waits, so entering again cannot deadlock.
        /// </summary>
        /// <returns>True when the caller is inside.</returns>
        public bool TryEnterReadAheadOfWriters()
        {
            if (!_Lock.TryWaitReadAheadOfWriters()) return false;
            MemoryGateAudit.Entered(this);
            return true;
        }

        /// <summary>
        /// Leave the read side.
        /// </summary>
        public void ExitRead()
        {
            MemoryGateAudit.Exited(this);
            _Lock.ReleaseRead();
        }

        /// <summary>
        /// Enter the write side, waiting as long as it takes.
        /// </summary>
        /// <param name="token">Cancellation token; a caller canceled while waiting is not inside and leaves nothing behind.</param>
        /// <returns>Task.</returns>
        public Task EnterWriteAsync(CancellationToken token = default)
        {
            return EnterWriteAsync(TimeSpan.Zero, token);
        }

        /// <summary>
        /// Enter the write side, giving up when a script is in the way, as <see cref="EnterReadAsync(TimeSpan, CancellationToken)"/>.
        /// </summary>
        /// <param name="busyAfter">How long to wait for a script. Zero or less waits as long as it takes.</param>
        /// <param name="token">Cancellation token; a caller canceled while waiting is not inside and leaves nothing behind.</param>
        /// <returns>True when the caller is inside; false when it gave up, and then it has left the queue.</returns>
        public Task<bool> EnterWriteAsync(TimeSpan busyAfter, CancellationToken token = default)
        {
            MemoryGateAudit.AssertNotHeld(this);
            return EnterSlowAsync(true, busyAfter, token);
        }

        /// <summary>
        /// Enter the write side only when the gate is free (nobody inside, nobody waiting).
        /// </summary>
        /// <returns>True when the caller is inside.</returns>
        public bool TryEnterWrite()
        {
            if (!_Lock.TryWait()) return false;
            MemoryGateAudit.Entered(this);
            return true;
        }

        /// <summary>
        /// Name the script the write side is held for, or null for none. Only the holder of the write side may call this;
        /// <see cref="ExitWrite"/> clears it.
        /// </summary>
        /// <param name="hold">Script, or null.</param>
        public void SetScriptHold(MemoryScriptHold? hold)
        {
            Volatile.Write(ref _ScriptHold, hold);
        }

        /// <summary>
        /// Leave the write side and let waiting callers in.
        /// </summary>
        public void ExitWrite()
        {
            MemoryGateAudit.Exited(this);
            Volatile.Write(ref _ScriptHold, null);
            _Lock.Release();
        }

        /// <summary>
        /// Dispose the gate. It holds no unmanaged resources; this is kept for callers that own one.
        /// </summary>
        public void Dispose()
        {
        }

        #endregion

        #region Private-Methods

        private async ValueTask EnterReadSlowAsync(CancellationToken token)
        {
            await _Lock.WaitReadAsync(token).ConfigureAwait(false);
            MemoryGateAudit.Entered(this);
        }

        private async Task<bool> EnterSlowAsync(bool writer, TimeSpan busyAfter, CancellationToken token)
        {
            bool entered = busyAfter > TimeSpan.Zero
                ? await WaitUnlessBusyAsync(writer, busyAfter, token).ConfigureAwait(false)
                : await WaitAsync(writer, token).ConfigureAwait(false);
            if (entered) MemoryGateAudit.Entered(this);
            return entered;
        }

        private async Task<bool> WaitAsync(bool writer, CancellationToken token)
        {
            await (writer ? _Lock.WaitAsync(token) : _Lock.WaitReadAsync(token)).ConfigureAwait(false);
            return true;
        }

        private async Task<bool> WaitUnlessBusyAsync(bool writer, TimeSpan busyAfter, CancellationToken token)
        {
            if (writer && _Lock.TryWait()) return true;
            using (CancellationTokenSource leave = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                // The caller keeps its place in the queue until it gives up.
                Task wait = writer ? _Lock.WaitAsync(leave.Token) : _Lock.WaitReadAsync(leave.Token);
                TimeSpan next = busyAfter;
                while (true)
                {
                    try
                    {
                        await wait.WaitAsync(next).ConfigureAwait(false);
                        return true;
                    }
                    catch (TimeoutException)
                    {
                        // Still waiting; see below whether a script is the reason.
                    }

                    MemoryScriptHold? hold = RunningScript;
                    TimeSpan held = hold == null ? TimeSpan.Zero : hold.Elapsed;
                    if (held < busyAfter)
                    {
                        next = busyAfter - held;
                        if (next < _ShortestWait) next = _ShortestWait;
                        continue;
                    }

                    // Leaving and being let in are settled under the lock: exactly one of them happens.
                    leave.Cancel();
                    try
                    {
                        await wait.ConfigureAwait(false);
                        return true;
                    }
                    catch (OperationCanceledException)
                    {
                        token.ThrowIfCancellationRequested();
                        return false;
                    }
                }
            }
        }

        #endregion
    }
}
