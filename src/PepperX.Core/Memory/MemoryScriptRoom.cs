namespace PepperX.Core.Memory
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Keeps readers of a whole container, such as searches and listings, apart from the scripts that hold only the keys they
    /// declare. Any number of scripts are in the room together, or any number of readers, but never both. Both hold the read
    /// side of the container's gate, so neither stops the commands that use single keys. The two groups take turns: once one
    /// waits, no more of the other are let in. Enter after the gate and before any stripe.
    /// </summary>
    internal sealed class MemoryScriptRoom
    {
        #region Internal-Members

        /// <summary>
        /// The script in the room that has run longest, or null.
        /// </summary>
        internal MemoryScriptHold? OldestScript
        {
            get
            {
                lock (_Sync)
                {
                    MemoryScriptHold? oldest = null;
                    foreach (MemoryScriptHold one in _Scripts)
                    {
                        if (oldest == null || one.Elapsed > oldest.Elapsed) oldest = one;
                    }

                    return oldest;
                }
            }
        }

        /// <summary>
        /// Whether nobody is in the room or waits for it.
        /// </summary>
        internal bool IsEmpty
        {
            get
            {
                lock (_Sync) return _Scripts.Count == 0 && _Readers == 0 && _WaitingScripts.Count == 0 && _WaitingReaders.Count == 0;
            }
        }

        #endregion

        #region Private-Members

        private static readonly TimeSpan _ShortestWait = TimeSpan.FromMilliseconds(1);

        private readonly object _Sync = new object();
        private readonly List<MemoryScriptHold> _Scripts = new List<MemoryScriptHold>();
        private readonly LinkedList<MemoryScriptRoomWaiter> _WaitingScripts = new LinkedList<MemoryScriptRoomWaiter>();
        private readonly LinkedList<MemoryScriptRoomWaiter> _WaitingReaders = new LinkedList<MemoryScriptRoomWaiter>();
        private int _Readers = 0;
        private bool _ScriptsWereLast = false;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Enter as a script.
        /// </summary>
        /// <param name="hold">The script.</param>
        /// <param name="busyAfter">Give up once a script in the room has run this long; zero waits as long as it takes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when a script has run too long. It can stand in the way, because a reader of the whole container that
        /// waits for it goes first.</returns>
        internal Task<bool> EnterScriptAsync(MemoryScriptHold hold, TimeSpan busyAfter, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(hold);
            lock (_Sync)
            {
                if (_Readers == 0 && _WaitingReaders.Count == 0)
                {
                    _Scripts.Add(hold);
                    return Task.FromResult(true);
                }
            }

            return WaitUnlessBusyAsync(hold, busyAfter, token);
        }

        /// <summary>
        /// Leave as a script.
        /// </summary>
        /// <param name="hold">The script.</param>
        internal void ExitScript(MemoryScriptHold hold)
        {
            lock (_Sync)
            {
                _Scripts.Remove(hold);
                _ScriptsWereLast = true;
                Admit();
            }
        }

        /// <summary>
        /// Enter as a reader of the whole container.
        /// </summary>
        /// <param name="busyAfter">Give up once a script in the room has run this long; zero waits as long as it takes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when a script has run too long.</returns>
        internal Task<bool> EnterReaderAsync(TimeSpan busyAfter, CancellationToken token)
        {
            lock (_Sync)
            {
                if (_Scripts.Count == 0 && _WaitingScripts.Count == 0)
                {
                    _Readers++;
                    return Task.FromResult(true);
                }
            }

            return WaitUnlessBusyAsync(null, busyAfter, token);
        }

        /// <summary>
        /// Leave as a reader.
        /// </summary>
        internal void ExitReader()
        {
            lock (_Sync)
            {
                _Readers--;
                _ScriptsWereLast = false;
                Admit();
            }
        }

        #endregion

        #region Private-Methods

        private async Task WaitAsync(MemoryScriptHold? hold, CancellationToken token)
        {
            MemoryScriptRoomWaiter waiter = new MemoryScriptRoomWaiter(hold);
            LinkedList<MemoryScriptRoomWaiter> queue = hold != null ? _WaitingScripts : _WaitingReaders;
            lock (_Sync)
            {
                queue.AddLast(waiter.Node);
                Admit();
            }

            using (token.UnsafeRegister(_ => Leave(waiter, token), null))
            {
                await waiter.Source.Task.ConfigureAwait(false);
            }
        }

        private async Task<bool> WaitUnlessBusyAsync(MemoryScriptHold? hold, TimeSpan busyAfter, CancellationToken token)
        {
            using (CancellationTokenSource leave = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                Task wait = WaitAsync(hold, leave.Token);
                while (busyAfter > TimeSpan.Zero)
                {
                    TimeSpan left = busyAfter - (OldestScript?.Elapsed ?? TimeSpan.Zero);
                    if (left <= TimeSpan.Zero) leave.Cancel();
                    try
                    {
                        if (leave.IsCancellationRequested) await wait.ConfigureAwait(false);
                        else await wait.WaitAsync(left > _ShortestWait ? left : _ShortestWait).ConfigureAwait(false);
                        return true;
                    }
                    catch (TimeoutException)
                    {
                        // Still waiting; the next round looks at the scripts again.
                    }
                    catch (OperationCanceledException)
                    {
                        token.ThrowIfCancellationRequested();
                        return false;
                    }
                }

                await wait.ConfigureAwait(false);
                return true;
            }
        }

        // Being let in and leaving are settled under the lock: exactly one of them happens.
        private void Leave(MemoryScriptRoomWaiter waiter, CancellationToken token)
        {
            lock (_Sync)
            {
                if (waiter.Node.List == null) return;
                waiter.Node.List.Remove(waiter.Node);
                waiter.Source.TrySetCanceled(token);
                Admit();
            }
        }

        // The caller holds _Sync.
        private void Admit()
        {
            bool scripts = _WaitingScripts.Count > 0 && _Readers == 0;
            bool readers = _WaitingReaders.Count > 0 && _Scripts.Count == 0;
            if (scripts && _WaitingReaders.Count > 0 && (_Scripts.Count > 0 || _ScriptsWereLast)) scripts = false;
            if (readers && _WaitingScripts.Count > 0 && (_Readers > 0 || scripts)) readers = false;
            LinkedList<MemoryScriptRoomWaiter> queue = scripts ? _WaitingScripts : _WaitingReaders;
            if (!scripts && !readers) return;
            while (queue.First != null)
            {
                MemoryScriptRoomWaiter waiter = queue.First.Value;
                queue.RemoveFirst();
                if (waiter.Hold != null) _Scripts.Add(waiter.Hold);
                else _Readers++;
                waiter.Source.TrySetResult(true);
            }
        }

        #endregion
    }
}
