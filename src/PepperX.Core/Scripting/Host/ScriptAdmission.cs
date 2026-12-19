namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Scripting.Lua.Runtime;

    /// <summary>
    /// Limits how many scripts run at once and how much memory they reserve. Callers wait here before they take any lock, so a
    /// waiting script never holds one. Scopes take turns, and a named scope never gets the last free slot of a node that has more than
    /// one, so one with many callers does not keep the others waiting. Thread-safe.
    /// </summary>
    internal sealed class ScriptAdmission
    {
        #region Internal-Members

        /// <summary>Most scripts at once. Applied when a script starts or ends.</summary>
        internal int MaxConcurrent
        {
            get
            {
                return _MaxConcurrent;
            }
            set
            {
                _MaxConcurrent = Math.Max(1, value);
            }
        }

        /// <summary>Scripts that have a slot.</summary>
        internal int Running
        {
            get
            {
                lock (_Sync) return _Running;
            }
        }

        /// <summary>Memory of all scripts.</summary>
        internal LuaMemoryPool Memory { get; }

        /// <summary>Replies that are being sent. They do not count toward <see cref="Memory"/>, and may take as much again.</summary>
        internal UnreadReplies Unread { get; }

        #endregion

        #region Private-Members

        private readonly object _Sync = new object();
        private readonly Dictionary<string, ScriptAdmissionScope> _Scopes = new Dictionary<string, ScriptAdmissionScope>(StringComparer.Ordinal);
        // Scopes with waiting callers; the first one is next.
        private readonly LinkedList<string> _Turns = new LinkedList<string>();
        private volatile int _MaxConcurrent;
        private int _Running = 0;
        private long _Arrivals = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="maxConcurrent">Most scripts at once.</param>
        /// <param name="memoryBytes">Memory of all scripts, in bytes.</param>
        internal ScriptAdmission(int maxConcurrent, long memoryBytes)
        {
            MaxConcurrent = maxConcurrent;
            Memory = new LuaMemoryPool(memoryBytes);
            Unread = new UnreadReplies(() => memoryBytes);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Wait for a slot.
        /// </summary>
        /// <param name="scope">Script scope.</param>
        /// <param name="scopeLimit">Most scripts that the scope may run at once, or 0 for no limit.</param>
        /// <param name="bytes">Memory to reserve until the slot is disposed, in bytes.</param>
        /// <param name="patience">Longest wait, or zero to wait without end. It includes waiting again after <see cref="ScriptSlot.LeaveWhileAsync"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The slot.</returns>
        /// <exception cref="ScriptBusyException">No slot became free in time.</exception>
        internal Task<ScriptSlot> EnterAsync(string scope, int scopeLimit, long bytes, TimeSpan patience, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(scope);
            return QueueAsync(scope, scopeLimit, bytes, patience, Interlocked.Increment(ref _Arrivals), TimeSpan.Zero, token);
        }

        /// <summary>
        /// Give back memory that was counted outside of a slot, and let waiting callers in.
        /// </summary>
        /// <param name="bytes">Size.</param>
        internal void Release(long bytes)
        {
            lock (_Sync)
            {
                Memory.Release(bytes);
                Admit();
            }
        }

        #endregion

        #region Private-Methods

        // A caller that gives up its place and comes back has the order and the waiting time of before.
        private async Task<ScriptSlot> QueueAsync(string scope, int scopeLimit, long bytes, TimeSpan patience, long order, TimeSpan queued, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            long start = Stopwatch.GetTimestamp();
            TimeSpan left = patience == TimeSpan.Zero ? Timeout.InfiniteTimeSpan : patience > queued ? patience - queued : TimeSpan.Zero;
            ScriptAdmissionWaiter waiter = new ScriptAdmissionWaiter(bytes, scopeLimit, order);
            LinkedListNode<ScriptAdmissionWaiter> node;
            lock (_Sync)
            {
                if (!_Scopes.TryGetValue(scope, out ScriptAdmissionScope? owner))
                {
                    owner = new ScriptAdmissionScope();
                    _Scopes[scope] = owner;
                }
                if (owner.Waiting.Count == 0) _Turns.AddLast(scope);
                LinkedListNode<ScriptAdmissionWaiter>? before = owner.Waiting.Last;
                while (before != null && before.Value.Order > order) before = before.Previous;
                node = before == null ? owner.Waiting.AddFirst(waiter) : owner.Waiting.AddAfter(before, waiter);
                Admit();
            }

            if (!waiter.Admitted.Task.IsCompleted)
            {
                try
                {
                    await waiter.Admitted.Task.WaitAsync(left, token).ConfigureAwait(false);
                }
                catch (Exception e) when (e is TimeoutException || e is OperationCanceledException)
                {
                    lock (_Sync)
                    {
                        if (node.List != null)
                        {
                            ScriptAdmissionScope owner = _Scopes[scope];
                            owner.Waiting.Remove(node);
                            if (owner.Waiting.Count == 0) _Turns.Remove(scope);
                            Forget(scope, owner);
                            // The caller at the front may have been the only one that did not fit.
                            Admit();
                            if (e is TimeoutException) throw new ScriptBusyException();
                            throw;
                        }
                    }

                    // The slot came at the same moment.
                    if (e is OperationCanceledException)
                    {
                        Leave(scope, bytes);
                        throw;
                    }
                }
            }

            queued += Stopwatch.GetElapsedTime(start);
            return new ScriptSlot(() => Leave(scope, bytes), again => QueueAsync(scope, scopeLimit, bytes, patience, order, queued, again));
        }

        private void Leave(string scope, long bytes)
        {
            lock (_Sync)
            {
                Memory.Release(bytes);
                _Running--;
                ScriptAdmissionScope owner = _Scopes[scope];
                owner.Running--;
                Forget(scope, owner);
                Admit();
            }
        }

        private void Forget(string scope, ScriptAdmissionScope owner)
        {
            if (owner.Running == 0 && owner.Waiting.Count == 0) _Scopes.Remove(scope);
        }

        private int LimitOf(string scope, int scopeLimit)
        {
            // A scope belongs to one tenant of a proxy. Connections without a proxy have none, and share the whole node.
            int most = scope.Length > 0 && _MaxConcurrent > 1 ? _MaxConcurrent - 1 : _MaxConcurrent;
            return scopeLimit == 0 ? most : Math.Min(scopeLimit, most);
        }

        private void Admit()
        {
            LinkedListNode<string>? turn = _Turns.First;
            while (turn != null && _Running < _MaxConcurrent)
            {
                LinkedListNode<string>? next = turn.Next;
                ScriptAdmissionScope owner = _Scopes[turn.Value];
                ScriptAdmissionWaiter waiter = owner.Waiting.First!.Value;
                if (owner.Running < LimitOf(turn.Value, waiter.ScopeLimit))
                {
                    // Running scripts may use the memory for a moment. Nobody overtakes then, so a caller cannot starve.
                    if (!Memory.TryReserve(waiter.Bytes)) return;
                    owner.Waiting.RemoveFirst();
                    owner.Running++;
                    _Running++;
                    _Turns.Remove(turn);
                    if (owner.Waiting.Count > 0)
                    {
                        _Turns.AddLast(turn);
                        next ??= turn;
                    }
                    waiter.Admitted.SetResult(true);
                }
                turn = next;
            }
        }

        #endregion
    }
}
