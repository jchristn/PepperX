namespace PepperX.Core.Memory.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.TimeSeries;

    /// <summary>
    /// The <see cref="ITimeSeriesKeyspace"/> of one Memory-mode time series command. Series live in place in
    /// <see cref="MemoryTimeSeriesValue"/> (<see cref="TimeSeriesMeta"/> plus <see cref="TimeSeriesMemoryStore"/>), so
    /// the reference operations change them directly; this class hands out one handle per key, inserts new series,
    /// keeps the container's <see cref="TimeSeriesLabelIndex"/> current when labels change, and, when the command
    /// ends (<see cref="Complete"/>), settles the accounting of every changed series and publishes the
    /// <c>ts.*</c> events. The caller holds the stripes of every key the command reaches (or the container gate's
    /// write side).
    /// </summary>
    internal sealed class MemoryTimeSeriesKeyspace : ITimeSeriesKeyspace
    {
        #region Private-Members

        private readonly MemoryEngineCore _Core;
        private readonly DataTypeContext _Context;
        private readonly MemoryContainer? _Container;
        private readonly Dictionary<string, TimeSeriesHandle> _Handles = new Dictionary<string, TimeSeriesHandle>(StringComparer.Ordinal);
        private readonly List<MemoryEntry> _Dirty = new List<MemoryEntry>();
        private readonly List<MemoryEntry> _Prepared = new List<MemoryEntry>();
        private readonly List<MemoryEntry> _Created = new List<MemoryEntry>();
        private readonly bool _Write;
        private readonly List<string> _EventNames = new List<string>();
        private readonly List<string> _EventKeys = new List<string>();
        private readonly List<MemoryTimeSeriesValue> _Undoable = new List<MemoryTimeSeriesValue>();
        private readonly List<TimeSeriesMeta> _UndoMeta = new List<TimeSeriesMeta>();
        private bool _Undoes = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate for one command.
        /// </summary>
        /// <param name="core">Engine core.</param>
        /// <param name="context">Command context.</param>
        /// <param name="container">Container, or null when it does not exist (every key is missing).</param>
        internal MemoryTimeSeriesKeyspace(MemoryEngineCore core, DataTypeContext context, MemoryContainer? container)
            : this(core, context, container, false)
        {
        }

        /// <summary>
        /// Instantiate for one command, as a writer or a reader. A writer prepares every existing series it opens (D10,
        /// V24): in a versioned container the series is cloned before the command changes it in place, and
        /// <see cref="Complete"/> keeps the clone as a version of each series the command saved and releases the rest.
        /// </summary>
        /// <param name="core">Engine core.</param>
        /// <param name="context">Context.</param>
        /// <param name="container">Container, or null when it does not exist.</param>
        /// <param name="write">Whether the command may change series.</param>
        internal MemoryTimeSeriesKeyspace(MemoryEngineCore core, DataTypeContext context, MemoryContainer? container, bool write)
        {
            _Write = write;
            _Core = core ?? throw new ArgumentNullException(nameof(core));
            _Context = context ?? throw new ArgumentNullException(nameof(context));
            _Container = container;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public long NowUnixMs()
        {
            return _Core.NowMs(_Context);
        }

        /// <inheritdoc />
        public Task<TimeSeriesHandle> OpenAsync(string key, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            TimeSeriesHandle? cached;
            if (_Handles.TryGetValue(key, out cached)) return Task.FromResult(cached);

            TimeSeriesHandle h = new TimeSeriesHandle { Key = key, Status = TimeSeriesKeyStatusEnum.Missing };
            MemoryEntry? entry = _Container == null ? null : _Core.Lookup(_Container, key);
            _Core.Accessed(_Context, entry);
            if (entry != null)
            {
                MemoryTimeSeriesValue? series = entry.Value as MemoryTimeSeriesValue;
                if (series != null && series.Meta != null && series.Samples != null)
                {
                    if (_Write && _Container != null)
                    {
                        _Core.PrepareChange(_Container, entry);
                        _Prepared.Add(entry);
                        if (_Undoes)
                        {
                            _Undoable.Add(series);
                            _UndoMeta.Add(series.Meta.Clone());
                            series.Samples.BeginUndo();
                        }
                    }
                    h.Status = TimeSeriesKeyStatusEnum.Series;
                    h.Meta = series.Meta;
                    h.Store = series.Samples;
                    h.EngineState = entry;
                }
                else
                {
                    h.Status = TimeSeriesKeyStatusEnum.WrongType;
                }
            }

            _Handles[key] = h;
            return Task.FromResult(h);
        }

        /// <inheritdoc />
        public Task<TimeSeriesHandle> CreateAsync(string key, TimeSeriesMeta meta, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (meta == null) throw new ArgumentNullException(nameof(meta));
            if (_Container == null) throw new InvalidOperationException("The container does not exist.");
            // A new series is kept even when the command goes back.
            CommandBudget.BeginChange();

            MemoryTimeSeriesValue value = new MemoryTimeSeriesValue
            {
                Meta = meta,
                Samples = new TimeSeriesMemoryStore(meta.Uncompressed, meta.ChunkSizeBytes)
            };
            value.Refresh();
            MemoryEntry entry = _Core.Insert(_Container, key, value, _Core.DefaultExpiry(_Container));
            _Created.Add(entry);
            TimeSeriesHandle h = new TimeSeriesHandle
            {
                Key = key,
                Status = TimeSeriesKeyStatusEnum.Series,
                Meta = meta,
                Store = value.Samples,
                EngineState = entry
            };
            _Handles[key] = h;
            return Task.FromResult(h);
        }

        /// <inheritdoc />
        public Task SaveAsync(TimeSeriesHandle handle, bool labelsChanged, CancellationToken token = default)
        {
            if (handle == null) throw new ArgumentNullException(nameof(handle));
            MemoryEntry? entry = handle.EngineState as MemoryEntry;
            if (entry == null || entry.Removed || _Container == null) return Task.CompletedTask;
            if (!_Dirty.Contains(entry)) _Dirty.Add(entry);
            if (labelsChanged) _Container.TimeSeriesIndex.Set(handle.Key, handle.RequireMeta().Labels);
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<string>> QueryIndexAsync(IReadOnlyList<LabelFilter> filters, CancellationToken token = default)
        {
            if (filters == null) throw new ArgumentNullException(nameof(filters));
            IReadOnlyList<string> keys = _Container == null || !_Container.HasTimeSeriesIndex
                ? new List<string>()
                : LiveOnly(_Container.TimeSeriesIndex.Query(filters));
            return Task.FromResult(keys);
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<string>> IndexedKeysAsync(CancellationToken token = default)
        {
            IReadOnlyList<string> keys = _Container == null || !_Container.HasTimeSeriesIndex
                ? new List<string>()
                : LiveOnly(_Container.TimeSeriesIndex.Keys());
            return Task.FromResult(keys);
        }

        /// <inheritdoc />
        public void Notify(string eventName, string key)
        {
            _EventNames.Add(eventName);
            _EventKeys.Add(key);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// From now on keep what <see cref="Undo"/> needs for each series that the command opens, so that a command a script stops
        /// halfway can go back. Call before the first series is opened.
        /// </summary>
        internal void KeepUndo()
        {
            _Undoes = true;
        }

        /// <summary>
        /// Put every series that the command opened back as it was, and forget what it changed and would announce. A series that
        /// the command created stays; creating one cannot be stopped. Does nothing unless <see cref="KeepUndo"/> was called.
        /// </summary>
        internal void Undo()
        {
            if (!_Undoes) return;
            for (int i = 0; i < _Undoable.Count; i++)
            {
                _Undoable[i].Samples!.Undo();
                _Undoable[i].Meta = _UndoMeta[i];
            }
            _Undoable.Clear();
            _UndoMeta.Clear();
            _Dirty.RemoveAll(e => !_Created.Contains(e));
            _EventNames.Clear();
            _EventKeys.Clear();
        }

        /// <summary>
        /// End the command: settle the accounting of every changed series (the first takes the bytes reserved before
        /// the command; an unused reservation is released) and publish the events the operations raised, as
        /// <c>Modified</c> events naming the Redis notification (<c>ts.add</c>, <c>ts.add:dest</c>, ...).
        /// </summary>
        /// <param name="reservedBytes">Bytes reserved before the command.</param>
        internal void Complete(long reservedBytes)
        {
            foreach (MemoryTimeSeriesValue series in _Undoable) series.Samples?.EndUndo();
            _Undoable.Clear();
            _UndoMeta.Clear();
            long reserved = reservedBytes;
            if (_Container != null)
            {
                foreach (MemoryEntry entry in _Dirty)
                {
                    if (entry.Removed) continue;
                    MemoryTimeSeriesValue? series = entry.Value as MemoryTimeSeriesValue;
                    if (series == null) continue;
                    series.Refresh();
                    // A series this command created is already its own new version; changes to an existing series keep
                    // the pre-image OpenAsync prepared as a version (D10, V24).
                    if (_Created.Contains(entry)) _Core.SettleBookkeeping(_Container, entry, reserved, true);
                    else _Core.Settle(_Container, entry, reserved, true);
                    reserved = 0;
                    _Core.Touched(entry);
                }
            }
            if (reserved > 0) _Core.Store.ReleaseBytes(reserved);
            // A series the command opened but did not save keeps no version: its pre-image is released.
            if (_Container != null)
            {
                foreach (MemoryEntry entry in _Prepared) _Core.DiscardChange(_Container, entry);
            }

            if (_Container == null || !_Core.EventsEnabled) return;
            for (int i = 0; i < _EventNames.Count; i++)
            {
                TimeSeriesHandle? h;
                if (!_Handles.TryGetValue(_EventKeys[i], out h) || !h.IsSeries) continue;
                MemoryEntry? entry = h.EngineState as MemoryEntry;
                if (entry == null || entry.Removed) continue;
                _Core.PublishModified(_Container, entry, _EventNames[i]);
            }
        }

        #endregion

        #region Private-Methods

        private List<string> LiveOnly(List<string> keys)
        {
            // The store maintains the index on every commit and removal; this guards against an entry that expired
            // in place and has not been reclaimed yet.
            List<string> live = new List<string>(keys.Count);
            foreach (string key in keys)
            {
                MemoryEntry? entry = _Core.Lookup(_Container, key);
                if (entry != null && entry.Value is MemoryTimeSeriesValue) live.Add(key);
            }
            return live;
        }

        #endregion
    }
}
