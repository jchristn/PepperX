namespace PepperX.Core.Memory
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Bits;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Geo;
    using PepperX.Core.DataTypes.Hashes;
    using PepperX.Core.DataTypes.HyperLogLogs;
    using PepperX.Core.DataTypes.KeySpace;
    using PepperX.Core.DataTypes.Lists;
    using PepperX.Core.DataTypes.Sets;
    using PepperX.Core.DataTypes.SortedSets;
    using PepperX.Core.DataTypes.Streams;
    using PepperX.Core.DataTypes.Strings;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Memory.Engine;
    using PepperX.Core.Scripting;
    using PepperX.Core.Settings;
    using PepperX.Core.Telemetry;

    /// <summary>
    /// The Memory-mode data-type engine (D5): every <see cref="IDataTypeEngine"/> operation over one
    /// <see cref="MemoryStore"/>, atomic under the D9 locks (a single-key command takes the container gate's read
    /// side and its key's stripe; a multi-key command takes its stripes in ascending order; a container-wide command
    /// takes the gate's write side). Accounting is exact on every mutation (P5) and events go through the
    /// <see cref="ObjectEventBus"/> (P4): <c>Written</c> for strings, <c>Modified</c> with the command for structured
    /// values, <c>Deleted</c>, <c>ExpiryChanged</c>, and, from the store's own removals, <c>Expired</c> (lazy and
    /// active expiry), <c>Deleted</c> with reason <c>Evicted</c> (eviction), and <c>Modified</c> with
    /// <c>hexpired</c> (hash fields expiring, then <c>Deleted</c> with <c>del</c> when the last one goes). The engine
    /// takes ownership of the byte arrays in a request (they become the stored value without a copy), and the byte
    /// arrays in a result may be the stored value itself: callers must not change either.
    /// </summary>
    public sealed partial class MemoryDataTypeEngine : IDataTypeEngine
    {
        #region Public-Members

        /// <summary>
        /// Always <see cref="ServerModeEnum.Memory"/>.
        /// </summary>
        public ServerModeEnum Mode => ServerModeEnum.Memory;

        /// <inheritdoc/>
        public PepperX.Core.FileState.CachingGrantService? CachingGrants => _Core.Store.CachingGrants;

        /// <summary>
        /// The store the engine works on.
        /// </summary>
        public MemoryStore Store
        {
            get
            {
                return _Core.Store;
            }
        }

        /// <summary>
        /// The RESP settings the engine reads live, or null for Redis's defaults: <c>StreamNodeMaxEntries</c>
        /// (<c>stream-node-max-entries</c>) lays out the stream nodes of approximate trims, <c>XINFO STREAM</c>, and
        /// <c>DUMP</c>. Pass the running settings object so <c>CONFIG SET</c> and the settings API take effect at once.
        /// </summary>
        public RespSettings? RespSettings
        {
            get
            {
                return _Core.Resp;
            }
            set
            {
                _Core.Resp = value;
            }
        }

        #endregion

        #region Private-Members

        private readonly MemoryEngineCore _Core;
        private readonly bool _OwnsStore;
        private readonly bool _Bridged;
        private bool _Disposed = false;
        private readonly MemoryStringOperations _Strings;
        private readonly MemoryBitOperations _Bits;
        private readonly MemoryHyperLogLogOperations _HyperLogLogs;
        private readonly MemoryKeyOperations _Keys;
        private readonly MemoryHashOperations _Hashes;
        private readonly MemoryListOperations _Lists;
        private readonly MemorySetOperations _Sets;
        private readonly MemorySortedSetOperations _SortedSets;
        private readonly MemoryGeoOperations _Geo;
        private readonly MemoryStreamOperations _Streams;
        private readonly MemoryValueOperations _Values;
        private readonly MemoryTransactionOperations _Transactions;
        private readonly MemoryScriptOperations _Scripts;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate over a store.
        /// </summary>
        /// <param name="store">Store, shared with the Memory metadata and storage drivers.</param>
        /// <param name="events">Event bus, or null to publish nothing. The engine also publishes the store's own
        /// removals (expiry, eviction, hash-field expiry) on it, so create one engine per store and bus.</param>
        /// <param name="ownsStore">Dispose the store with the engine.</param>
        public MemoryDataTypeEngine(MemoryStore store, ObjectEventBus? events = null, bool ownsStore = false)
            : this(new MemoryEngineCore(store ?? throw new ArgumentNullException(nameof(store)), events, false), ownsStore)
        {
            // Attaches to the store. An index can be created in a transaction first, whose operations do not.
            _SearchOperations = new MemorySearchOperations(_Core, false);
            store.EntryRemoved += OnEntryRemoved;
            store.HashFieldsExpired += OnHashFieldsExpired;
            store.SetMembersExpired += OnSetMembersExpired;
            _Bridged = true;
        }

        private MemoryDataTypeEngine(MemoryEngineCore core, bool ownsStore)
        {
            _Core = core;
            _OwnsStore = ownsStore;
            _Strings = new MemoryStringOperations(_Core);
            _Bits = new MemoryBitOperations(_Core);
            _HyperLogLogs = new MemoryHyperLogLogOperations(_Core);
            _Keys = new MemoryKeyOperations(_Core);
            _Hashes = new MemoryHashOperations(_Core);
            _Lists = new MemoryListOperations(_Core);
            _Sets = new MemorySetOperations(_Core);
            _SortedSets = new MemorySortedSetOperations(_Core);
            _Geo = new MemoryGeoOperations(_Core);
            _Streams = new MemoryStreamOperations(_Core);
            _Values = new MemoryValueOperations(_Core);
            _Transactions = new MemoryTransactionOperations(_Core, this);
            // Now, not at the first FT.* command: that may run inside MULTI, whose view does not connect the indexes to the store, and
            // writes and flushes would then pass them by.
            if (!_Core.InTransaction) _SearchOperations = new MemorySearchOperations(_Core, false);
            _Scripts = new MemoryScriptOperations(_Core, this);
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public Task<StringValueResult> StringGetAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Strings.StringGetAsync(c, r, t));
            return _Strings.StringGetAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StringSetResult> StringSetAsync(DataTypeContext context, StringSetRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Strings.StringSetAsync(c, r, t));
            return _Strings.StringSetAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StringValueResult> StringGetExAsync(DataTypeContext context, StringGetExRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Strings.StringGetExAsync(c, r, t));
            return _Strings.StringGetExAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StringValueResult> StringGetDeleteAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Strings.StringGetDeleteAsync(c, r, t));
            return _Strings.StringGetDeleteAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StringMultiGetResult> StringMultiGetAsync(DataTypeContext context, KeysRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Strings.StringMultiGetAsync(c, r, t));
            return _Strings.StringMultiGetAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StringMultiSetResult> StringMultiSetAsync(DataTypeContext context, StringMultiSetRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Strings.StringMultiSetAsync(c, r, t));
            return _Strings.StringMultiSetAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> StringLengthAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Strings.StringLengthAsync(c, r, t));
            return _Strings.StringLengthAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> StringAppendAsync(DataTypeContext context, StringAppendRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Strings.StringAppendAsync(c, r, t));
            return _Strings.StringAppendAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StringValueResult> StringGetRangeAsync(DataTypeContext context, StringGetRangeRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Strings.StringGetRangeAsync(c, r, t));
            return _Strings.StringGetRangeAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> StringSetRangeAsync(DataTypeContext context, StringSetRangeRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Strings.StringSetRangeAsync(c, r, t));
            return _Strings.StringSetRangeAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StringIncrementResult> StringIncrementAsync(DataTypeContext context, StringIncrementRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Strings.StringIncrementAsync(c, r, t));
            return _Strings.StringIncrementAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StringIncrementFloatResult> StringIncrementFloatAsync(DataTypeContext context, StringIncrementFloatRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Strings.StringIncrementFloatAsync(c, r, t));
            return _Strings.StringIncrementFloatAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StringIncrementExResult> StringIncrementExAsync(DataTypeContext context, StringIncrementExRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Strings.StringIncrementExAsync(c, r, t));
            return _Strings.StringIncrementExAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StringLcsResult> StringLcsAsync(DataTypeContext context, StringLcsRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Strings.StringLcsAsync(c, r, t));
            return _Strings.StringLcsAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> StringDeleteIfAsync(DataTypeContext context, StringDeleteIfRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Strings.StringDeleteIfAsync(c, r, t));
            return _Strings.StringDeleteIfAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StringDigestResult> StringDigestAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Strings.StringDigestAsync(c, r, t));
            return _Strings.StringDigestAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<BitValueResult> BitSetAsync(DataTypeContext context, BitSetRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Bits.BitSetAsync(c, r, t));
            return _Bits.BitSetAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<BitValueResult> BitGetAsync(DataTypeContext context, BitGetRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Bits.BitGetAsync(c, r, t));
            return _Bits.BitGetAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> BitCountAsync(DataTypeContext context, BitCountRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Bits.BitCountAsync(c, r, t));
            return _Bits.BitCountAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> BitPositionAsync(DataTypeContext context, BitPositionRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Bits.BitPositionAsync(c, r, t));
            return _Bits.BitPositionAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> BitOperationAsync(DataTypeContext context, BitOperationRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Bits.BitOperationAsync(c, r, t));
            return _Bits.BitOperationAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<BitFieldResult> BitFieldAsync(DataTypeContext context, BitFieldRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Bits.BitFieldAsync(c, r, t));
            return _Bits.BitFieldAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<BitOffsetsResult> BitRangeIntArrayAsync(DataTypeContext context, BitRangeIntArrayRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Bits.BitRangeIntArrayAsync(c, r, t));
            return _Bits.BitRangeIntArrayAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<BooleanResult> HyperLogLogAddAsync(DataTypeContext context, HyperLogLogAddRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._HyperLogLogs.HyperLogLogAddAsync(c, r, t));
            return _HyperLogLogs.HyperLogLogAddAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> HyperLogLogCountAsync(DataTypeContext context, KeysRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._HyperLogLogs.HyperLogLogCountAsync(c, r, t));
            return _HyperLogLogs.HyperLogLogCountAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<OkResult> HyperLogLogMergeAsync(DataTypeContext context, HyperLogLogMergeRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._HyperLogLogs.HyperLogLogMergeAsync(c, r, t));
            return _HyperLogLogs.HyperLogLogMergeAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> KeyDeleteAsync(DataTypeContext context, KeysRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Keys.KeyDeleteAsync(c, r, t));
            return _Keys.KeyDeleteAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> KeyExistsAsync(DataTypeContext context, KeysRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Keys.KeyExistsAsync(c, r, t));
            return _Keys.KeyExistsAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> KeyTouchAsync(DataTypeContext context, KeysRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Keys.KeyTouchAsync(c, r, t));
            return _Keys.KeyTouchAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<KeyTypeResult> KeyTypeAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Keys.KeyTypeAsync(c, r, t));
            return _Keys.KeyTypeAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<BooleanResult> KeyRenameAsync(DataTypeContext context, KeyRenameRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Keys.KeyRenameAsync(c, r, t));
            return _Keys.KeyRenameAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<BooleanResult> KeyCopyAsync(DataTypeContext context, KeyCopyRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Keys.KeyCopyAsync(c, r, t));
            return _Keys.KeyCopyAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<BooleanResult> KeyMoveAsync(DataTypeContext context, KeyMoveRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Keys.KeyMoveAsync(c, r, t));
            return _Keys.KeyMoveAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<BooleanResult> KeyExpireAsync(DataTypeContext context, KeyExpireRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Keys.KeyExpireAsync(c, r, t));
            return _Keys.KeyExpireAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<BooleanResult> KeyPersistAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Keys.KeyPersistAsync(c, r, t));
            return _Keys.KeyPersistAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<KeyExpiryResult> KeyExpiryAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Keys.KeyExpiryAsync(c, r, t));
            return _Keys.KeyExpiryAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<KeyScanResult> KeyScanAsync(DataTypeContext context, KeyScanRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Keys.KeyScanAsync(c, r, t));
            return _Keys.KeyScanAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<KeyListResult> KeyListAsync(DataTypeContext context, KeyPatternRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Keys.KeyListAsync(c, r, t));
            return _Keys.KeyListAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<KeyRandomResult> KeyRandomAsync(DataTypeContext context, EmptyRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Keys.KeyRandomAsync(c, r, t));
            return _Keys.KeyRandomAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> KeyCountAsync(DataTypeContext context, EmptyRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Keys.KeyCountAsync(c, r, t));
            return _Keys.KeyCountAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<OkResult> KeyFlushAsync(DataTypeContext context, KeyFlushRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Keys.KeyFlushAsync(c, r, t));
            return _Keys.KeyFlushAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<OkResult> KeyFlushAllAsync(DataTypeContext context, KeyFlushRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Keys.KeyFlushAllAsync(c, r, t));
            return _Keys.KeyFlushAllAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<KeyObjectResult> KeyObjectAsync(DataTypeContext context, KeyObjectRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Keys.KeyObjectAsync(c, r, t));
            return _Keys.KeyObjectAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<KeyMemoryUsageResult> KeyMemoryUsageAsync(DataTypeContext context, KeyMemoryUsageRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Keys.KeyMemoryUsageAsync(c, r, t));
            return _Keys.KeyMemoryUsageAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<KeySortResult> KeySortAsync(DataTypeContext context, KeySortRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Keys.KeySortAsync(c, r, t));
            return _Keys.KeySortAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> HashSetAsync(DataTypeContext context, HashSetRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Hashes.HashSetAsync(c, r, t));
            return _Hashes.HashSetAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<HashValuesResult> HashGetAsync(DataTypeContext context, HashFieldsRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Hashes.HashGetAsync(c, r, t));
            return _Hashes.HashGetAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<HashEntriesResult> HashGetAllAsync(DataTypeContext context, HashGetAllRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Hashes.HashGetAllAsync(c, r, t));
            return _Hashes.HashGetAllAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> HashDeleteAsync(DataTypeContext context, HashFieldsRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Hashes.HashDeleteAsync(c, r, t));
            return _Hashes.HashDeleteAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<BooleanResult> HashExistsAsync(DataTypeContext context, HashFieldRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Hashes.HashExistsAsync(c, r, t));
            return _Hashes.HashExistsAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> HashLengthAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Hashes.HashLengthAsync(c, r, t));
            return _Hashes.HashLengthAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> HashStringLengthAsync(DataTypeContext context, HashFieldRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Hashes.HashStringLengthAsync(c, r, t));
            return _Hashes.HashStringLengthAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<HashIncrementResult> HashIncrementAsync(DataTypeContext context, HashIncrementRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Hashes.HashIncrementAsync(c, r, t));
            return _Hashes.HashIncrementAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<HashIncrementFloatResult> HashIncrementFloatAsync(DataTypeContext context, HashIncrementFloatRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Hashes.HashIncrementFloatAsync(c, r, t));
            return _Hashes.HashIncrementFloatAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<HashEntriesResult> HashRandomFieldAsync(DataTypeContext context, HashRandomFieldRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Hashes.HashRandomFieldAsync(c, r, t));
            return _Hashes.HashRandomFieldAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<HashScanResult> HashScanAsync(DataTypeContext context, MemberScanRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Hashes.HashScanAsync(c, r, t));
            return _Hashes.HashScanAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<HashValuesResult> HashGetDeleteAsync(DataTypeContext context, HashFieldsRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Hashes.HashGetDeleteAsync(c, r, t));
            return _Hashes.HashGetDeleteAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<HashValuesResult> HashGetExAsync(DataTypeContext context, HashGetExRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Hashes.HashGetExAsync(c, r, t));
            return _Hashes.HashGetExAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<BooleanResult> HashSetExAsync(DataTypeContext context, HashSetExRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Hashes.HashSetExAsync(c, r, t));
            return _Hashes.HashSetExAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<HashFieldCodesResult> HashFieldExpireAsync(DataTypeContext context, HashFieldExpireRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Hashes.HashFieldExpireAsync(c, r, t));
            return _Hashes.HashFieldExpireAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<HashFieldCodesResult> HashFieldPersistAsync(DataTypeContext context, HashFieldsRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Hashes.HashFieldPersistAsync(c, r, t));
            return _Hashes.HashFieldPersistAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<HashFieldExpiryResult> HashFieldExpiryAsync(DataTypeContext context, HashFieldsRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Hashes.HashFieldExpiryAsync(c, r, t));
            return _Hashes.HashFieldExpiryAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> ListPushAsync(DataTypeContext context, ListPushRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Lists.ListPushAsync(c, r, t));
            return _Lists.ListPushAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<ListElementsResult> ListPopAsync(DataTypeContext context, ListPopRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Lists.ListPopAsync(c, r, t));
            return _Lists.ListPopAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<ListMultiPopResult> ListMultiPopAsync(DataTypeContext context, ListMultiPopRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Lists.ListMultiPopAsync(c, r, t));
            return _Lists.ListMultiPopAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> ListLengthAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Lists.ListLengthAsync(c, r, t));
            return _Lists.ListLengthAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<ListElementsResult> ListRangeAsync(DataTypeContext context, ListRangeRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Lists.ListRangeAsync(c, r, t));
            return _Lists.ListRangeAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<ListElementResult> ListIndexAsync(DataTypeContext context, ListIndexRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Lists.ListIndexAsync(c, r, t));
            return _Lists.ListIndexAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<OkResult> ListSetAsync(DataTypeContext context, ListSetRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Lists.ListSetAsync(c, r, t));
            return _Lists.ListSetAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> ListInsertAsync(DataTypeContext context, ListInsertRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Lists.ListInsertAsync(c, r, t));
            return _Lists.ListInsertAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> ListRemoveAsync(DataTypeContext context, ListRemoveRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Lists.ListRemoveAsync(c, r, t));
            return _Lists.ListRemoveAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<OkResult> ListTrimAsync(DataTypeContext context, ListTrimRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Lists.ListTrimAsync(c, r, t));
            return _Lists.ListTrimAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<ListPositionResult> ListPositionAsync(DataTypeContext context, ListPositionRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Lists.ListPositionAsync(c, r, t));
            return _Lists.ListPositionAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<ListElementResult> ListMoveAsync(DataTypeContext context, ListMoveRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Lists.ListMoveAsync(c, r, t));
            return _Lists.ListMoveAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<ListElementsResult> ListMoveManyAsync(DataTypeContext context, ListMoveManyRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Lists.ListMoveManyAsync(c, r, t));
            return _Lists.ListMoveManyAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> SetAddAsync(DataTypeContext context, SetMembersRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Sets.SetAddAsync(c, r, t));
            return _Sets.SetAddAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> SetRemoveAsync(DataTypeContext context, SetMembersRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Sets.SetRemoveAsync(c, r, t));
            return _Sets.SetRemoveAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SetMembersResult> SetMembersAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Sets.SetMembersAsync(c, r, t));
            return _Sets.SetMembersAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SetContainsResult> SetContainsAsync(DataTypeContext context, SetMembersRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Sets.SetContainsAsync(c, r, t));
            return _Sets.SetContainsAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> SetCardinalityAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Sets.SetCardinalityAsync(c, r, t));
            return _Sets.SetCardinalityAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SetMembersResult> SetPopAsync(DataTypeContext context, SetPopRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Sets.SetPopAsync(c, r, t));
            return _Sets.SetPopAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SetMembersResult> SetRandomMemberAsync(DataTypeContext context, SetRandomMemberRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Sets.SetRandomMemberAsync(c, r, t));
            return _Sets.SetRandomMemberAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<BooleanResult> SetMoveAsync(DataTypeContext context, SetMoveRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Sets.SetMoveAsync(c, r, t));
            return _Sets.SetMoveAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SetMembersResult> SetCombineAsync(DataTypeContext context, SetCombineRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Sets.SetCombineAsync(c, r, t));
            return _Sets.SetCombineAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> SetCombineStoreAsync(DataTypeContext context, SetCombineStoreRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Sets.SetCombineStoreAsync(c, r, t));
            return _Sets.SetCombineStoreAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> SetCombineCardinalityAsync(DataTypeContext context, SetCombineCardinalityRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Sets.SetCombineCardinalityAsync(c, r, t));
            return _Sets.SetCombineCardinalityAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SetScanResult> SetScanAsync(DataTypeContext context, MemberScanRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Sets.SetScanAsync(c, r, t));
            return _Sets.SetScanAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<BooleanResult> SetAddExAsync(DataTypeContext context, SetAddExRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Sets.SetAddExAsync(c, r, t));
            return _Sets.SetAddExAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SetMemberCodesResult> SetMemberExpireAsync(DataTypeContext context, SetMemberExpireRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Sets.SetMemberExpireAsync(c, r, t));
            return _Sets.SetMemberExpireAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SetMemberCodesResult> SetMemberPersistAsync(DataTypeContext context, SetMembersRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Sets.SetMemberPersistAsync(c, r, t));
            return _Sets.SetMemberPersistAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SetMemberExpiryResult> SetMemberExpiryAsync(DataTypeContext context, SetMembersRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Sets.SetMemberExpiryAsync(c, r, t));
            return _Sets.SetMemberExpiryAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SortedSetAddResult> SortedSetAddAsync(DataTypeContext context, SortedSetAddRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._SortedSets.SortedSetAddAsync(c, r, t));
            return _SortedSets.SortedSetAddAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> SortedSetRemoveAsync(DataTypeContext context, SortedSetMembersRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._SortedSets.SortedSetRemoveAsync(c, r, t));
            return _SortedSets.SortedSetRemoveAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> SortedSetCardinalityAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._SortedSets.SortedSetCardinalityAsync(c, r, t));
            return _SortedSets.SortedSetCardinalityAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SortedSetScoresResult> SortedSetScoreAsync(DataTypeContext context, SortedSetMembersRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._SortedSets.SortedSetScoreAsync(c, r, t));
            return _SortedSets.SortedSetScoreAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SortedSetRankResult> SortedSetRankAsync(DataTypeContext context, SortedSetRankRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._SortedSets.SortedSetRankAsync(c, r, t));
            return _SortedSets.SortedSetRankAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> SortedSetCountAsync(DataTypeContext context, SortedSetCountRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._SortedSets.SortedSetCountAsync(c, r, t));
            return _SortedSets.SortedSetCountAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> SortedSetLexCountAsync(DataTypeContext context, SortedSetLexCountRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._SortedSets.SortedSetLexCountAsync(c, r, t));
            return _SortedSets.SortedSetLexCountAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SortedSetEntriesResult> SortedSetRangeAsync(DataTypeContext context, SortedSetRangeRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._SortedSets.SortedSetRangeAsync(c, r, t));
            return _SortedSets.SortedSetRangeAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> SortedSetRangeStoreAsync(DataTypeContext context, SortedSetRangeStoreRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._SortedSets.SortedSetRangeStoreAsync(c, r, t));
            return _SortedSets.SortedSetRangeStoreAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> SortedSetRemoveRangeAsync(DataTypeContext context, SortedSetRemoveRangeRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._SortedSets.SortedSetRemoveRangeAsync(c, r, t));
            return _SortedSets.SortedSetRemoveRangeAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SortedSetEntriesResult> SortedSetPopAsync(DataTypeContext context, SortedSetPopRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._SortedSets.SortedSetPopAsync(c, r, t));
            return _SortedSets.SortedSetPopAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SortedSetMultiPopResult> SortedSetMultiPopAsync(DataTypeContext context, SortedSetMultiPopRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._SortedSets.SortedSetMultiPopAsync(c, r, t));
            return _SortedSets.SortedSetMultiPopAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SortedSetEntriesResult> SortedSetRandomMemberAsync(DataTypeContext context, SortedSetRandomMemberRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._SortedSets.SortedSetRandomMemberAsync(c, r, t));
            return _SortedSets.SortedSetRandomMemberAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SortedSetEntriesResult> SortedSetCombineAsync(DataTypeContext context, SortedSetCombineRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._SortedSets.SortedSetCombineAsync(c, r, t));
            return _SortedSets.SortedSetCombineAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> SortedSetCombineStoreAsync(DataTypeContext context, SortedSetCombineStoreRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._SortedSets.SortedSetCombineStoreAsync(c, r, t));
            return _SortedSets.SortedSetCombineStoreAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> SortedSetIntersectCardinalityAsync(DataTypeContext context, SortedSetIntersectCardinalityRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._SortedSets.SortedSetIntersectCardinalityAsync(c, r, t));
            return _SortedSets.SortedSetIntersectCardinalityAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SortedSetScanResult> SortedSetScanAsync(DataTypeContext context, MemberScanRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._SortedSets.SortedSetScanAsync(c, r, t));
            return _SortedSets.SortedSetScanAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SortedSetEntriesResult> SortedSetMoveAsync(DataTypeContext context, SortedSetMoveRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._SortedSets.SortedSetMoveAsync(c, r, t));
            return _SortedSets.SortedSetMoveAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SortedSetEntriesResult> SortedSetMoveMembersAsync(DataTypeContext context, SortedSetMoveMembersRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._SortedSets.SortedSetMoveMembersAsync(c, r, t));
            return _SortedSets.SortedSetMoveMembersAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> GeoAddAsync(DataTypeContext context, GeoAddRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Geo.GeoAddAsync(c, r, t));
            return _Geo.GeoAddAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<GeoPositionResult> GeoPositionAsync(DataTypeContext context, GeoMembersRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Geo.GeoPositionAsync(c, r, t));
            return _Geo.GeoPositionAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<GeoDistanceResult> GeoDistanceAsync(DataTypeContext context, GeoDistanceRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Geo.GeoDistanceAsync(c, r, t));
            return _Geo.GeoDistanceAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<GeoHashResult> GeoHashAsync(DataTypeContext context, GeoMembersRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Geo.GeoHashAsync(c, r, t));
            return _Geo.GeoHashAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<GeoSearchResult> GeoSearchAsync(DataTypeContext context, GeoSearchRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Geo.GeoSearchAsync(c, r, t));
            return _Geo.GeoSearchAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> GeoSearchStoreAsync(DataTypeContext context, GeoSearchStoreRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Geo.GeoSearchStoreAsync(c, r, t));
            return _Geo.GeoSearchStoreAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StreamAddResult> StreamAddAsync(DataTypeContext context, StreamAddRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Streams.StreamAddAsync(c, r, t));
            return _Streams.StreamAddAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> StreamTrimAsync(DataTypeContext context, StreamTrimRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Streams.StreamTrimAsync(c, r, t));
            return _Streams.StreamTrimAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> StreamLengthAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Streams.StreamLengthAsync(c, r, t));
            return _Streams.StreamLengthAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StreamEntriesResult> StreamRangeAsync(DataTypeContext context, StreamRangeRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Streams.StreamRangeAsync(c, r, t));
            return _Streams.StreamRangeAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> StreamDeleteAsync(DataTypeContext context, StreamIdsRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Streams.StreamDeleteAsync(c, r, t));
            return _Streams.StreamDeleteAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StreamCodesResult> StreamDeleteExAsync(DataTypeContext context, StreamDeleteExRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Streams.StreamDeleteExAsync(c, r, t));
            return _Streams.StreamDeleteExAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<OkResult> StreamSetIdAsync(DataTypeContext context, StreamSetIdRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Streams.StreamSetIdAsync(c, r, t));
            return _Streams.StreamSetIdAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StreamReadResult> StreamReadAsync(DataTypeContext context, StreamReadRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Streams.StreamReadAsync(c, r, t));
            return _Streams.StreamReadAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<OkResult> StreamGroupCreateAsync(DataTypeContext context, StreamGroupCreateRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Streams.StreamGroupCreateAsync(c, r, t));
            return _Streams.StreamGroupCreateAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<OkResult> StreamGroupSetIdAsync(DataTypeContext context, StreamGroupSetIdRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Streams.StreamGroupSetIdAsync(c, r, t));
            return _Streams.StreamGroupSetIdAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> StreamGroupDestroyAsync(DataTypeContext context, StreamGroupRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Streams.StreamGroupDestroyAsync(c, r, t));
            return _Streams.StreamGroupDestroyAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> StreamConsumerCreateAsync(DataTypeContext context, StreamConsumerRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Streams.StreamConsumerCreateAsync(c, r, t));
            return _Streams.StreamConsumerCreateAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> StreamConsumerDeleteAsync(DataTypeContext context, StreamConsumerRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Streams.StreamConsumerDeleteAsync(c, r, t));
            return _Streams.StreamConsumerDeleteAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StreamReadResult> StreamReadGroupAsync(DataTypeContext context, StreamReadGroupRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Streams.StreamReadGroupAsync(c, r, t));
            return _Streams.StreamReadGroupAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> StreamAcknowledgeAsync(DataTypeContext context, StreamAcknowledgeRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Streams.StreamAcknowledgeAsync(c, r, t));
            return _Streams.StreamAcknowledgeAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StreamCodesResult> StreamAcknowledgeDeleteAsync(DataTypeContext context, StreamAcknowledgeDeleteRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Streams.StreamAcknowledgeDeleteAsync(c, r, t));
            return _Streams.StreamAcknowledgeDeleteAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> StreamNegativeAcknowledgeAsync(DataTypeContext context, StreamNegativeAcknowledgeRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Streams.StreamNegativeAcknowledgeAsync(c, r, t));
            return _Streams.StreamNegativeAcknowledgeAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StreamPendingSummaryResult> StreamPendingSummaryAsync(DataTypeContext context, StreamGroupRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Streams.StreamPendingSummaryAsync(c, r, t));
            return _Streams.StreamPendingSummaryAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StreamPendingRangeResult> StreamPendingRangeAsync(DataTypeContext context, StreamPendingRangeRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Streams.StreamPendingRangeAsync(c, r, t));
            return _Streams.StreamPendingRangeAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StreamClaimResult> StreamClaimAsync(DataTypeContext context, StreamClaimRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Streams.StreamClaimAsync(c, r, t));
            return _Streams.StreamClaimAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StreamAutoClaimResult> StreamAutoClaimAsync(DataTypeContext context, StreamAutoClaimRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Streams.StreamAutoClaimAsync(c, r, t));
            return _Streams.StreamAutoClaimAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StreamInfoResult> StreamInfoAsync(DataTypeContext context, StreamInfoRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Streams.StreamInfoAsync(c, r, t));
            return _Streams.StreamInfoAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StreamGroupInfoResult> StreamGroupInfoAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Streams.StreamGroupInfoAsync(c, r, t));
            return _Streams.StreamGroupInfoAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StreamConsumerInfoResult> StreamConsumerInfoAsync(DataTypeContext context, StreamGroupRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Streams.StreamConsumerInfoAsync(c, r, t));
            return _Streams.StreamConsumerInfoAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<ValueReadResult> ValueReadAsync(DataTypeContext context, ValueReadRequest request, CancellationToken token = default)
        {
            if (context != null && request != null) Store.ShareModes?.Require(context.Container.Id, request.Key, FileShareAccessEnum.Read, context.ShareClient);
            if (Isolates(context!)) return IsolatedAsync(context!, request!, token, static (e, c, r, t) => e._Values.ValueReadAsync(c, r, t));
            return _Values.ValueReadAsync(Checked(context!), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<ValueReadResult> ValueReadVersionAsync(DataTypeContext context, ValueVersionReadRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Values.ValueReadVersionAsync(c, r, t));
            return _Values.ValueReadVersionAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<ValueRestoreVersionResult> ValueRestoreVersionAsync(DataTypeContext context, ValueRestoreVersionRequest request, CancellationToken token = default)
        {
            if (context != null && request != null) Store.ShareModes?.Require(context.Container.Id, request.Key, FileShareAccessEnum.Write, context.ShareClient);
            if (Isolates(context!)) return IsolatedAsync(context!, request!, token, static (e, c, r, t) => e._Values.ValueRestoreVersionAsync(c, r, t));
            return _Values.ValueRestoreVersionAsync(Checked(context!), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<ValueReplaceResult> ValueReplaceAsync(DataTypeContext context, ValueReplaceRequest request, CancellationToken token = default)
        {
            if (context != null && request != null) Store.ShareModes?.Require(context.Container.Id, request.Key, FileShareAccessEnum.Write, context.ShareClient);
            if (Isolates(context!)) return IsolatedAsync(context!, request!, token, static (e, c, r, t) => e._Values.ValueReplaceAsync(c, r, t));
            return _Values.ValueReplaceAsync(Checked(context!), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<KeyVersionResult> ValueVersionAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            if (Isolates(context)) return IsolatedAsync(context, request, token, static (e, c, r, t) => e._Values.ValueVersionAsync(c, r, t));
            return _Values.ValueVersionAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<ScriptExecutionResult> ScriptExecuteAsync(DataTypeContext context, ScriptExecutionRequest request, CancellationToken token = default)
        {
            DataTypeContext checkedContext = Checked(context);
            if (request == null) throw new ArgumentNullException(nameof(request));
            return CommandCaching.ScriptAsync(CachingGrants, checkedContext, request, () => _Scripts.ScriptExecuteAsync(checkedContext, request, token), token);
        }

        /// <inheritdoc />
        public async Task<DataTypeTransactionResult> TransactionExecuteAsync(DataTypeContext context, DataTypeTransactionRequest request, CancellationToken token = default)
        {
            DataTypeContext checkedContext = Checked(context);
            if (request == null) throw new ArgumentNullException(nameof(request));
            bool recorded = false;
            try
            {
                DataTypeTransactionResult result = await CommandCaching.TransactionAsync(CachingGrants, request, () => _Transactions.TransactionExecuteAsync(checkedContext, request, token), token).ConfigureAwait(false);
                DataTypeTelemetry.RecordTransaction(result.Executed ? DataTypeTelemetry.OutcomeExecuted : DataTypeTelemetry.OutcomeWatchAborted);
                recorded = true;
                return result;
            }
            finally
            {
                if (!recorded) DataTypeTelemetry.RecordTransaction(DataTypeTelemetry.OutcomeError);
            }
        }

        /// <summary>
        /// Stop publishing the store's removals and, when the engine owns it, dispose the store.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            if (_Bridged)
            {
                _Core.Store.EntryRemoved -= OnEntryRemoved;
                _Core.Store.HashFieldsExpired -= OnHashFieldsExpired;
                _Core.Store.SetMembersExpired -= OnSetMembersExpired;
            }

            if (_OwnsStore) _Core.Store.Dispose();
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// A view of this engine for the commands of a transaction that already holds every lock.
        /// </summary>
        /// <param name="scope">What the transaction or script holds on the write side, or null.</param>
        /// <returns>The view; it owns nothing and need not be disposed.</returns>
        internal MemoryDataTypeEngine CreateTransactionView(MemoryWriteScope? scope = null)
        {
            return new MemoryDataTypeEngine(_Core.ForTransaction(scope), false);
        }

        #endregion

        #region Private-Methods

        /// <summary>
        /// Run a typed call for a caller that does not share buffers: the request's byte arrays are replaced by copies
        /// before the engine stores any of them, and the result's by copies before the caller gets it, so neither side
        /// can change the other's bytes (as <see cref="ValueReadAsync"/> and <see cref="ValueReplaceAsync"/> do for
        /// envelopes). The RESP handler shares buffers and skips this.
        /// </summary>
        private static bool Isolates(DataTypeContext context)
        {
            return context != null && !context.SharesBuffers;
        }

        private async Task<TResult> IsolatedAsync<TRequest, TResult>(DataTypeContext context, TRequest request, CancellationToken token, Func<MemoryDataTypeEngine, DataTypeContext, TRequest, CancellationToken, Task<TResult>> call)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            MemoryBufferIsolation.CopyInPlace(request);
            TResult result = await call(this, Checked(context), request, token).ConfigureAwait(false);
            MemoryBufferIsolation.CopyInPlace(result);
            return result;
        }

        private DataTypeContext Checked(DataTypeContext context)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (_Disposed) throw new ObjectDisposedException(nameof(MemoryDataTypeEngine));
            return context;
        }

        private void OnEntryRemoved(object? sender, MemoryEntryRemovedEventArgs args)
        {
            if (!_Core.EventsEnabled) return;
            MemoryContainer? container = _Core.Store.GetContainer(args.ContainerId);
            string name = container != null ? container.GetName() : String.Empty;
            if (args.Reason == MemoryRemovalReasonEnum.Expired)
                _Core.Publish(ObjectEventTypeEnum.Expired, args.ContainerId, name, args.Key, args.ExtentId, null, args.ValueType, "expired", null, null, null);
            else if (args.Reason == MemoryRemovalReasonEnum.Evicted)
                _Core.Publish(ObjectEventTypeEnum.Deleted, args.ContainerId, name, args.Key, args.ExtentId, null, args.ValueType, "evicted", null, null, "Evicted");
        }

        private void OnHashFieldsExpired(object? sender, MemoryFieldsExpiredEventArgs args)
        {
            if (!_Core.EventsEnabled) return;
            MemoryContainer? container = _Core.Store.GetContainer(args.ContainerId);
            string name = container != null ? container.GetName() : String.Empty;
            // A silent lazy removal (a command that did not name the fields) still tells event subscribers, under an
            // empty name that publishes no Redis keyspace event; the command notifies what Redis would.
            _Core.Publish(ObjectEventTypeEnum.Modified, args.ContainerId, name, args.Key, args.ExtentId, null, ValueTypeEnum.Hash, args.Silent ? String.Empty : "hexpired", null, null, null);
            if (args.KeyRemoved)
                _Core.Publish(ObjectEventTypeEnum.Deleted, args.ContainerId, name, args.Key, args.ExtentId, null, ValueTypeEnum.Hash, args.Silent ? String.Empty : "del", null, null, null);
        }

        private void OnSetMembersExpired(object? sender, MemoryFieldsExpiredEventArgs args)
        {
            if (!_Core.EventsEnabled) return;
            MemoryContainer? container = _Core.Store.GetContainer(args.ContainerId);
            string name = container != null ? container.GetName() : String.Empty;
            // A silent lazy removal (a read that did not name the members) still tells event subscribers, under an
            // empty name that publishes no Redis keyspace event; the command notifies what Redis would.
            _Core.Publish(ObjectEventTypeEnum.Modified, args.ContainerId, name, args.Key, args.ExtentId, null, ValueTypeEnum.Set, args.Silent ? String.Empty : "sexpired", null, null, null);
            if (args.KeyRemoved)
                _Core.Publish(ObjectEventTypeEnum.Deleted, args.ContainerId, name, args.Key, args.ExtentId, null, ValueTypeEnum.Set, args.Silent ? String.Empty : "del", null, null, null);
        }

        #endregion
    }
}
