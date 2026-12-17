namespace PepperX.Core.Memory
{
    using System;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Scripting.Host;

    /// <summary>
    /// One caller's attempts to get below the memory limit, as Redis does before it runs a command, a script, or <c>EXEC</c>. While
    /// the keys to evict are in use the caller has to release its locks and wait, so that nobody waits for it meanwhile. All waits
    /// together are bounded by <see cref="MemoryEvictor.MaxRoomWait"/>. A script also queues for its place again after each wait. That
    /// time does not count here, or a script would get an error for want of memory because others run, but it has a limit of its own,
    /// which includes the queue before the first wait (<see cref="ScriptSlot.LeaveWhileAsync"/>). Not thread-safe.
    /// </summary>
    internal sealed class MemoryRoomWait
    {
        #region Internal-Members

        /// <summary>Whether all the time is used.</summary>
        internal bool IsOver => _Waited >= _Evictor.MaxRoomWait;

        #endregion

        #region Private-Members

        // What a wait counts at least, so that a caller whose locks take long to get does not go on for ever.
        private static readonly TimeSpan _Least = TimeSpan.FromMilliseconds(5);

        private readonly MemoryEvictor _Evictor;
        private TimeSpan _Waited = TimeSpan.Zero;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="evictor">Evictor.</param>
        internal MemoryRoomWait(MemoryEvictor evictor)
        {
            _Evictor = evictor ?? throw new ArgumentNullException(nameof(evictor));
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Evict down to the limit, without waiting.
        /// </summary>
        /// <param name="scope">What the caller holds, or null.</param>
        /// <returns>The answer. <see cref="MemoryRoomEnum.Busy"/> asks for <see cref="WaitAsync(CancellationToken)"/> and another attempt; once the
        /// time is over it is <see cref="MemoryRoomEnum.Full"/> instead.</returns>
        internal MemoryRoomEnum TrySettle(MemoryWriteScope? scope)
        {
            MemoryRoomEnum room = _Evictor.MakeRoom(scope);
            return room == MemoryRoomEnum.Busy && IsOver ? MemoryRoomEnum.Full : room;
        }

        /// <summary>
        /// Wait as <see cref="WaitAsync(CancellationToken)"/> does, without the caller's place among the scripts that run.
        /// </summary>
        /// <param name="slot">Place, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal Task WaitAsync(ScriptSlot? slot, CancellationToken token)
        {
            return slot == null ? WaitAsync(token) : slot.LeaveWhileAsync(() => WaitAsync(token), token);
        }

        /// <summary>
        /// Wait until there is room, or until the time is over. The caller must hold no lock.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task WaitAsync(CancellationToken token)
        {
            TimeSpan left = _Evictor.MaxRoomWait - _Waited;
            if (left <= TimeSpan.Zero) return;
            long start = Stopwatch.GetTimestamp();
            await _Evictor.WaitForRoomAsync(left, token).ConfigureAwait(false);
            TimeSpan took = Stopwatch.GetElapsedTime(start);
            _Waited += took > _Least ? took : _Least;
        }

        #endregion
    }
}
