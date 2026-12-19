// Vendored from Lua-CSharp (MIT) and modified for PepperX. See README.md in Scripting/Lua.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using PepperX.Core.Scripting.Lua.Internal;

namespace PepperX.Core.Scripting.Lua.Runtime;

/// <summary>Why a script was stopped from outside.</summary>
internal enum LuaAbortReason
{
    None,
    Deadline,
    Memory,
    Requested,

    /// <summary>The script ran too long for the locks it holds, and will run again with others.</summary>
    Preempted,
}

/// <summary>Raised when a limit stops a script. Scripts cannot catch it.</summary>
internal sealed class LuaAbortException(LuaAbortReason reason)
    : OperationCanceledException($"The script was stopped: {reason}.")
{
    public LuaAbortReason Reason { get; } = reason;
}

/// <summary>
/// Work and memory limits for one global state, shared by its coroutines.
/// The interpreter and every library loop call <see cref="Spend"/>; everything that allocates
/// calls <see cref="Charge"/> before allocating. After an abort every later call throws again,
/// so no code path can continue running a stopped script.
/// </summary>
internal sealed class LuaBudget
{
    internal const int MaxNativeDepth = 199;
    const int Slice = 20_000;

    long ticks = Slice;
    long used;
    long held;
    long threshold = long.MaxValue;
    long limit = long.MaxValue;
    long deadline = long.MaxValue;
    long preemptAt = long.MaxValue;
    CancellationToken token;
    volatile LuaAbortReason requested;
    internal readonly List<LuaState> Resumed = [];
    readonly LuaGlobalState owner;

    internal LuaBudget(LuaGlobalState owner) => this.owner = owner;

    public LuaAbortReason Reason { get; private set; }
    public long UsedBytes => used;
    public int Measurements { get; private set; }
    public long LiveBytes { get; private set; }

    /// <summary>Starts a run. The memory already in use by the state counts toward the limit.</summary>
    /// <param name="memoryLimit">Limit for this run.</param>
    /// <param name="time">Time limit.</param>
    /// <param name="cancellationToken">Stops the run.</param>
    /// <param name="sharedPool">Memory of all scripts, of which the caller has reserved <see cref="FirstReservation"/> for this
    /// run and releases it afterwards. The budget reserves what the script needs beyond that, until <see cref="End"/>.</param>
    public void Start(
        long memoryLimit,
        TimeSpan time,
        CancellationToken cancellationToken = default,
        LuaMemoryPool? sharedPool = null
    )
    {
        End();
        pool = sharedPool;
        reserved = FirstReservation(memoryLimit);
        Reason = LuaAbortReason.None;
        requested = LuaAbortReason.None;
        token = cancellationToken;
        limit = memoryLimit;
        deadline =
            time == Timeout.InfiniteTimeSpan || time == TimeSpan.MaxValue
                ? long.MaxValue
                : Stopwatch.GetTimestamp() + (long)(time.TotalSeconds * Stopwatch.Frequency);
        held = 0;
        ticks = Slice;
        Resumed.Clear();
        // A pooled state holds only its libraries between runs, so one measurement serves every run.
        if (baseline == 0)
        {
            Measure(0);
            baseline = LiveBytes;
        }
        used = baseline;
        reclaimed = 0;
        unwoundAt = baseline;
        Unwound = false;
        threshold = FirstReservation(limit);
    }

    /// <summary>What a run may use before its memory is measured.</summary>
    internal static long FirstReservation(long memoryLimit) => memoryLimit / 4;

    /// <summary>Gives the memory that the run has reserved back to the shared pool, and lifts the limits. <see cref="Reason"/>
    /// stays.</summary>
    public void End()
    {
        requested = LuaAbortReason.None;
        token = default;
        deadline = long.MaxValue;
        preemptAt = long.MaxValue;
        limit = long.MaxValue;
        threshold = long.MaxValue;
        ticks = Slice;
        if (extra > 0)
            pool!.Release(extra);
        extra = 0;
        pool = null;
    }

    /// <summary>Takes over memory that the caller has reserved from the shared pool. Call after <see cref="Start"/>.</summary>
    internal void Adopt(long bytes)
    {
        reserved += bytes;
        extra += bytes;
    }

    /// <summary>Leaves up to this much of what the run has reserved to the caller, who releases it later. Call before
    /// <see cref="End"/>.</summary>
    /// <returns>The bytes that now belong to the caller.</returns>
    internal long HandOver(long bytes)
    {
        var kept = Math.Clamp(bytes, 0, extra);
        reserved -= kept;
        extra -= kept;
        return kept;
    }

    LuaMemoryPool? pool;
    long reserved;
    long extra;

    long baseline;
    long reclaimed;
    long unwoundAt;

    /// <summary>Whether this run has continued on a fresh stack at least once.</summary>
    internal bool Unwound { get; private set; }

    /// <summary>
    /// Whether a nested call has to continue on a fresh native stack. Every native frame can keep values alive that the script has
    /// dropped, and the tracer cannot see them. They were all allocated at some time, so unwinding the frames after each eighth
    /// of the limit also bounds what they can hide. Ordinary scripts never allocate enough for it.
    /// </summary>
    internal bool TakeUnwind()
    {
        var allocated = used + reclaimed;
        if (limit == long.MaxValue || allocated - unwoundAt < limit / 8)
            return false;
        unwoundAt = allocated;
        Unwound = true;
        return true;
    }

    /// <summary>
    /// Stop the script with <see cref="LuaAbortReason.Preempted"/> when it runs longer than this, unless
    /// <see cref="EndPreemption"/> comes first.
    /// </summary>
    internal void Preempt(TimeSpan time)
    {
        preemptAt = Stopwatch.GetTimestamp() + (long)(time.TotalSeconds * Stopwatch.Frequency);
        ticks = Slice / 10;
    }

    /// <summary>
    /// The script is about to do what cannot be undone, so it can no longer be preempted. This is the last time, for a script that
    /// is late or has used more memory than this.
    /// </summary>
    internal void EndPreemption(long mostBytes)
    {
        if (preemptAt == long.MaxValue)
            return;
        if (Reason == LuaAbortReason.None && used - baseline > mostBytes)
            preemptAt = 0;
        CheckLimits();
        preemptAt = long.MaxValue;
        ticks = Slice;
    }

    /// <summary>Stops the running script from another thread.</summary>
    public void RequestAbort() => requested = LuaAbortReason.Requested;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Spend(long units)
    {
        if ((ticks -= units) < 0)
            CheckLimits();
    }

    /// <summary>Checks the time and stop requests now. For the host, whose work between two checks can take long.</summary>
    internal void CheckNow() => CheckLimits();

    /// <summary>Memory held by the host for this run, in bytes.</summary>
    internal long HeldBytes => held;

    /// <summary>Records work in a place that must not throw. The next <see cref="Spend"/> acts on it.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Debit(long units) => ticks -= units;

    /// <summary>Records work that scales with a number of characters or bytes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SpendLength(int length)
    {
        if (length >= 32 && (ticks -= length >> 5) < 0)
            CheckLimits();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Charge(long bytes)
    {
        if ((used += bytes) > threshold)
            Exceeded(bytes, bytes);
        if ((ticks -= bytes >> 6) < 0)
            CheckLimits();
    }

    public void ChargeString(long length) => Charge(24 + (length * 2));

    /// <summary>Charges a buffer that only a library function references, until <see cref="Release"/>.</summary>
    public void Hold(long bytes)
    {
        held += bytes;
        if ((used += bytes) > threshold)
            Exceeded(bytes, 0);
        if ((ticks -= bytes >> 6) < 0)
            CheckLimits();
    }

    /// <summary>As <see cref="Hold"/>, for a caller that cannot stop now. The next charge or check sees it.</summary>
    internal void HoldDeferred(long bytes)
    {
        held += bytes;
        used += bytes;
    }

    public void Release(long bytes) => held -= bytes;

    /// <summary>As <see cref="Release"/>, and without waiting for the next measurement. For the host, whose commands can hold much
    /// more than the script keeps of their replies.</summary>
    internal void GiveBack(long bytes)
    {
        held -= bytes;
        used -= bytes;
        reclaimed += bytes;
    }

    /// <summary>
    /// Stops the script when an error belongs to the process, such as running out of memory. A script must not
    /// catch it: the state may be inconsistent, and the script could cause it again.
    /// </summary>
    internal void ThrowIfFatal(Exception error)
    {
        for (Exception? e = error; e != null; e = e.InnerException)
        {
            if (e is OutOfMemoryException or InsufficientExecutionStackException)
            {
                if (Reason == LuaAbortReason.None)
                    Reason = LuaAbortReason.Memory;
                ticks = -1;
                throw new LuaAbortException(Reason);
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    void CheckLimits()
    {
        if (Reason == LuaAbortReason.None)
        {
            if (requested != LuaAbortReason.None)
                Reason = requested;
            else if (token.IsCancellationRequested)
                Reason = LuaAbortReason.Requested;
            else if (Stopwatch.GetTimestamp() >= deadline)
                Reason = LuaAbortReason.Deadline;
            else if (preemptAt != long.MaxValue && Stopwatch.GetTimestamp() >= preemptAt)
                Reason = LuaAbortReason.Preempted;
        }
        if (Reason != LuaAbortReason.None)
        {
            // Stay exhausted, so that the next check fails as well.
            ticks = -1;
            throw new LuaAbortException(Reason);
        }
        // A short budget needs more frequent checks.
        ticks = preemptAt == long.MaxValue ? Slice : Slice / 10;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    void Exceeded(long pending, long uncounted)
    {
        if (Reason == LuaAbortReason.None)
        {
            if (pending < limit)
                Measure(uncounted);
            var over = IsOver(pending);
            if (over && Spare != null && pending < limit)
            {
                Spare();
                Measure(uncounted);
                over = IsOver(pending);
            }
            if (over)
                Reason = LuaAbortReason.Memory;
        }
        if (Reason != LuaAbortReason.None)
        {
            ticks = -1;
            throw new LuaAbortException(Reason);
        }
        if (ticks < 0)
            CheckLimits();
    }

    // Keep a margin of a tenth: near the limit each measurement then pays for itself.
    bool IsOver(long pending) => pending >= limit || used > limit - (limit / 10) || (pool != null && !Reserve());

    /// <summary>Releases held memory that the host can do without. Called before the script is stopped for want of memory.</summary>
    internal Action? Spare { get; set; }

    /// <summary>
    /// Count memory as <see cref="Hold"/> does, for something that is not needed, unless that would take the script over half of its
    /// limit or the pool has no room. Never stops the script.
    /// </summary>
    internal bool TryHold(long bytes)
    {
        if (Reason != LuaAbortReason.None || bytes > limit / 2)
            return false;
        if (used > (limit / 2) - bytes)
            Measure(0);
        if (used > (limit / 2) - bytes)
            return false;
        held += bytes;
        used += bytes;
        if (used <= threshold)
            return true;
        threshold = Math.Min(limit, Math.Max(used * 2, limit / 4));
        if (pool == null || Reserve())
            return true;
        held -= bytes;
        used -= bytes;
        return false;
    }

    /// <summary>
    /// Reserves memory up to the threshold. When the shared pool is empty the script goes on with what it has, as long as that
    /// leaves the margin that keeps measurements rare.
    /// </summary>
    bool Reserve()
    {
        var missing = threshold - reserved;
        if (missing <= 0)
            return true;
        if (pool!.TryReserve(missing))
        {
            reserved += missing;
            extra += missing;
            return true;
        }
        threshold = reserved;
        return used <= reserved - (reserved / 10);
    }

    /// <summary>Counts what the script can reach, instead of adding up what it has allocated.</summary>
    /// <param name="pending">What is about to be allocated and is not part of <see cref="HeldBytes"/>.</param>
    internal void Measure(long pending)
    {
        LuaHeapTracer tracer = new(owner, Resumed);
        LiveBytes = tracer.Run();
        reclaimed += used;
        Measurements++;
        ticks -= tracer.Visited / 2;
        used = LiveBytes + held + pending;
        reclaimed -= used;
        threshold = limit == long.MaxValue ? long.MaxValue : Math.Min(limit, Math.Max(used * 2, limit / 4));
    }
}
