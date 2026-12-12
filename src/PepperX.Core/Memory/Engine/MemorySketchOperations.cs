namespace PepperX.Core.Memory.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Runtime.ExceptionServices;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Probabilistic;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Memory-mode plumbing for the probabilistic families (<see cref="IBloomEngine"/>, <see cref="ICuckooEngine"/>,
    /// <see cref="ICountMinEngine"/>, <see cref="ITopKEngine"/>, <see cref="ITDigestEngine"/>, D29). Each command runs
    /// a reference operation (<see cref="BloomOperations"/> and the others) over a <see cref="SketchKeyState"/> under
    /// its key's stripe, then applies the outcome: a created sketch becomes a new entry, a replaced one is swapped
    /// in, and an in-place change is re-accounted at <see cref="ProbabilisticSketch.AllocatedBytes"/> plus 128 bytes.
    /// The outcome is applied even when the operation throws a <see cref="CommandException"/>, because Redis keeps
    /// such partial changes (an auto-created Cuckoo filter that is then full, a <c>TDIGEST.ADD</c> stopped part way).
    /// A write command is admitted against the memory limit before it runs, as Redis refuses <c>denyoom</c> commands
    /// when memory is full; its growth is charged afterwards.
    /// </summary>
    internal sealed class MemorySketchOperations
    {
        #region Private-Members

        private readonly MemoryEngineCore _Core;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="core">Engine core.</param>
        internal MemorySketchOperations(MemoryEngineCore core)
        {
            _Core = core ?? throw new ArgumentNullException(nameof(core));
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Run a single-key operation.
        /// </summary>
        /// <typeparam name="T">Result type.</typeparam>
        /// <param name="context">Context.</param>
        /// <param name="key">Key.</param>
        /// <param name="write">Whether the command is a write (creates the container, admits against the limit).</param>
        /// <param name="command">Lowercase Redis command name for the <c>Modified</c> event.</param>
        /// <param name="operation">Reference operation.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<T> OneAsync<T>(DataTypeContext context, string key, bool write, string command, Func<SketchKeyState, T> operation, CancellationToken token)
        {
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, key, write, token).ConfigureAwait(false))
            {
                MemoryContainer? container = held.Container;
                long reserved = write && container != null ? _Core.Reserve(1) : 0;
                try
                {
                    MemoryEntry? entry = _Core.Lookup(container, key);
                    if (!write) _Core.Accessed(context, entry);
                    // The operation changes the sketch in place: in a versioned container it is cloned first (D10, V24).
                    if (write && entry != null && entry.Value is MemorySketchValue) _Core.PrepareChange(container, entry);
                    SketchKeyState state = StateOf(key, entry);
                    T result = default!;
                    ExceptionDispatchInfo? error = null;
                    try
                    {
                        result = operation(state);
                    }
                    catch (CommandException ex)
                    {
                        error = ExceptionDispatchInfo.Capture(ex);
                    }

                    if (container != null)
                    {
                        reserved = Apply(container, entry, state, command, reserved);
                        _Core.DiscardChange(container, entry);
                    }
                    error?.Throw();
                    return result;
                }
                finally
                {
                    if (reserved > 0) _Core.Store.ReleaseBytes(reserved);
                }
            }
        }

        /// <summary>
        /// Run a merge: the destination and every source under their stripes, taken in ascending order. A key named
        /// more than once is one state.
        /// </summary>
        /// <typeparam name="T">Result type.</typeparam>
        /// <param name="context">Context.</param>
        /// <param name="destination">Destination key.</param>
        /// <param name="sources">Source keys.</param>
        /// <param name="command">Lowercase Redis command name for the <c>Modified</c> event.</param>
        /// <param name="operation">Reference operation.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<T> MergeAsync<T>(DataTypeContext context, string destination, IReadOnlyList<string> sources, string command, Func<SketchKeyState, IReadOnlyList<SketchKeyState>, T> operation, CancellationToken token)
        {
            MemoryContainer container = _Core.EnsureContainer(context.Container);
            List<string> keys = new List<string>(sources.Count + 1);
            keys.Add(destination);
            keys.AddRange(sources);
            using (MemoryMultiLock held = await _Core.LockKeysAsync(container, keys, token).ConfigureAwait(false))
            {
                long reserved = _Core.Reserve(1);
                try
                {
                    Dictionary<string, SketchKeyState> states = new Dictionary<string, SketchKeyState>(StringComparer.Ordinal);
                    Dictionary<string, MemoryEntry?> entries = new Dictionary<string, MemoryEntry?>(StringComparer.Ordinal);
                    List<string> order = new List<string>();
                    List<SketchKeyState> sourceStates = new List<SketchKeyState>(sources.Count);
                    SketchKeyState dest = Load(container, destination, states, entries, order);
                    foreach (string k in sources) sourceStates.Add(Load(container, k, states, entries, order));

                    T result = default!;
                    ExceptionDispatchInfo? error = null;
                    try
                    {
                        result = operation(dest, sourceStates);
                    }
                    catch (CommandException ex)
                    {
                        error = ExceptionDispatchInfo.Capture(ex);
                    }

                    foreach (string k in order)
                    {
                        reserved = Apply(container, entries[k], states[k], command, reserved);
                        _Core.DiscardChange(container, entries[k]);
                    }
                    error?.Throw();
                    return result;
                }
                finally
                {
                    if (reserved > 0) _Core.Store.ReleaseBytes(reserved);
                }
            }
        }

        /// <summary>
        /// A detached copy of a sketch (envelope reads), so later writes to the stored sketch never
        /// reach it.
        /// </summary>
        /// <param name="sketch">Sketch.</param>
        /// <returns>The copy.</returns>
        internal static ProbabilisticSketch CopySketch(ProbabilisticSketch sketch)
        {
            return SketchStorage.DecodeBlob(sketch.ValueType, SketchStorage.EncodeBlob(sketch), ProbabilisticSettings.Default);
        }

        /// <summary>
        /// A stored value for a sketch the caller owns.
        /// </summary>
        /// <param name="sketch">Sketch.</param>
        /// <returns>Value.</returns>
        internal static MemorySketchValue NewValue(ProbabilisticSketch sketch)
        {
            MemorySketchValue value = new MemorySketchValue(sketch.ValueType);
            value.Sketch = sketch;
            value.SetAllocatedBytes(sketch.AllocatedBytes);
            return value;
        }

        #endregion

        #region Private-Methods

        private SketchKeyState Load(MemoryContainer container, string key, Dictionary<string, SketchKeyState> states, Dictionary<string, MemoryEntry?> entries, List<string> order)
        {
            SketchKeyState? state;
            if (states.TryGetValue(key, out state)) return state;
            MemoryEntry? entry = _Core.Lookup(container, key);
            // A merge may change any key it loads in place: in a versioned container each is cloned first (D10, V24).
            if (entry != null && entry.Value is MemorySketchValue) _Core.PrepareChange(container, entry);
            state = StateOf(key, entry);
            states[key] = state;
            entries[key] = entry;
            order.Add(key);
            return state;
        }

        private static SketchKeyState StateOf(string key, MemoryEntry? entry)
        {
            if (entry == null) return SketchKeyState.Missing(key);
            MemorySketchValue? value = entry.Value as MemorySketchValue;
            ProbabilisticSketch? sketch = value?.Sketch as ProbabilisticSketch;
            return sketch != null ? SketchKeyState.ForSketch(key, sketch) : SketchKeyState.OtherType(key);
        }

        /// <summary>
        /// Apply an operation's outcome to the store; returns the part of the reservation still held.
        /// </summary>
        private long Apply(MemoryContainer container, MemoryEntry? entry, SketchKeyState state, string command, long reserved)
        {
            ProbabilisticSketch? sketch = state.Sketch;
            if (sketch == null || !state.StateChanged) return reserved;

            MemorySketchValue? current = entry?.Value as MemorySketchValue;
            if (entry == null || current == null || entry.Removed)
            {
                MemoryEntry created = _Core.Insert(container, state.Key, NewValue(sketch), _Core.DefaultExpiry(container), reserved);
                _Core.Touched(created);
                _Core.PublishModified(container, created, command);
                return 0;
            }

            if (state.Replaced || !ReferenceEquals(current.Sketch, sketch))
            {
                _Core.SwapValue(container, entry, NewValue(sketch));
            }
            else
            {
                long allocated = sketch.AllocatedBytes;
                if (!state.Written && current.ValueBytes == MemoryAccountant.SketchBytes(allocated)) return reserved;
                current.SetAllocatedBytes(allocated);
                // A state change the command does not report as a write (an allocation) makes no version.
                if (state.Written) _Core.Settle(container, entry, reserved, true);
                else _Core.SettleBookkeeping(container, entry, reserved, true);
                reserved = 0;
            }

            if (state.Written)
            {
                _Core.Touched(entry);
                _Core.PublishModified(container, entry, command);
            }

            return reserved;
        }

        #endregion
    }
}
