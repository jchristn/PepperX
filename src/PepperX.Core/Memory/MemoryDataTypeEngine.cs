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
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public Task<StringValueResult> StringGetAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            return _Strings.StringGetAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StringSetResult> StringSetAsync(DataTypeContext context, StringSetRequest request, CancellationToken token = default)
        {
            return _Strings.StringSetAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StringValueResult> StringGetExAsync(DataTypeContext context, StringGetExRequest request, CancellationToken token = default)
        {
            return _Strings.StringGetExAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StringValueResult> StringGetDeleteAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            return _Strings.StringGetDeleteAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StringMultiGetResult> StringMultiGetAsync(DataTypeContext context, KeysRequest request, CancellationToken token = default)
        {
            return _Strings.StringMultiGetAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StringMultiSetResult> StringMultiSetAsync(DataTypeContext context, StringMultiSetRequest request, CancellationToken token = default)
        {
            return _Strings.StringMultiSetAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> StringLengthAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            return _Strings.StringLengthAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> StringAppendAsync(DataTypeContext context, StringAppendRequest request, CancellationToken token = default)
        {
            return _Strings.StringAppendAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StringValueResult> StringGetRangeAsync(DataTypeContext context, StringGetRangeRequest request, CancellationToken token = default)
        {
            return _Strings.StringGetRangeAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> StringSetRangeAsync(DataTypeContext context, StringSetRangeRequest request, CancellationToken token = default)
        {
            return _Strings.StringSetRangeAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StringIncrementResult> StringIncrementAsync(DataTypeContext context, StringIncrementRequest request, CancellationToken token = default)
        {
            return _Strings.StringIncrementAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StringIncrementFloatResult> StringIncrementFloatAsync(DataTypeContext context, StringIncrementFloatRequest request, CancellationToken token = default)
        {
            return _Strings.StringIncrementFloatAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StringIncrementExResult> StringIncrementExAsync(DataTypeContext context, StringIncrementExRequest request, CancellationToken token = default)
        {
            return _Strings.StringIncrementExAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StringLcsResult> StringLcsAsync(DataTypeContext context, StringLcsRequest request, CancellationToken token = default)
        {
            return _Strings.StringLcsAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> StringDeleteIfAsync(DataTypeContext context, StringDeleteIfRequest request, CancellationToken token = default)
        {
            return _Strings.StringDeleteIfAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StringDigestResult> StringDigestAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            return _Strings.StringDigestAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<BitValueResult> BitSetAsync(DataTypeContext context, BitSetRequest request, CancellationToken token = default)
        {
            return _Bits.BitSetAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<BitValueResult> BitGetAsync(DataTypeContext context, BitGetRequest request, CancellationToken token = default)
        {
            return _Bits.BitGetAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> BitCountAsync(DataTypeContext context, BitCountRequest request, CancellationToken token = default)
        {
            return _Bits.BitCountAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> BitPositionAsync(DataTypeContext context, BitPositionRequest request, CancellationToken token = default)
        {
            return _Bits.BitPositionAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> BitOperationAsync(DataTypeContext context, BitOperationRequest request, CancellationToken token = default)
        {
            return _Bits.BitOperationAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<BitFieldResult> BitFieldAsync(DataTypeContext context, BitFieldRequest request, CancellationToken token = default)
        {
            return _Bits.BitFieldAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<BitOffsetsResult> BitRangeIntArrayAsync(DataTypeContext context, BitRangeIntArrayRequest request, CancellationToken token = default)
        {
            return _Bits.BitRangeIntArrayAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<BooleanResult> HyperLogLogAddAsync(DataTypeContext context, HyperLogLogAddRequest request, CancellationToken token = default)
        {
            return _HyperLogLogs.HyperLogLogAddAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> HyperLogLogCountAsync(DataTypeContext context, KeysRequest request, CancellationToken token = default)
        {
            return _HyperLogLogs.HyperLogLogCountAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<OkResult> HyperLogLogMergeAsync(DataTypeContext context, HyperLogLogMergeRequest request, CancellationToken token = default)
        {
            return _HyperLogLogs.HyperLogLogMergeAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> KeyDeleteAsync(DataTypeContext context, KeysRequest request, CancellationToken token = default)
        {
            return _Keys.KeyDeleteAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> KeyExistsAsync(DataTypeContext context, KeysRequest request, CancellationToken token = default)
        {
            return _Keys.KeyExistsAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> KeyTouchAsync(DataTypeContext context, KeysRequest request, CancellationToken token = default)
        {
            return _Keys.KeyTouchAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<KeyTypeResult> KeyTypeAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            return _Keys.KeyTypeAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<BooleanResult> KeyRenameAsync(DataTypeContext context, KeyRenameRequest request, CancellationToken token = default)
        {
            return _Keys.KeyRenameAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<BooleanResult> KeyCopyAsync(DataTypeContext context, KeyCopyRequest request, CancellationToken token = default)
        {
            return _Keys.KeyCopyAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<BooleanResult> KeyMoveAsync(DataTypeContext context, KeyMoveRequest request, CancellationToken token = default)
        {
            return _Keys.KeyMoveAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<BooleanResult> KeyExpireAsync(DataTypeContext context, KeyExpireRequest request, CancellationToken token = default)
        {
            return _Keys.KeyExpireAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<BooleanResult> KeyPersistAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            return _Keys.KeyPersistAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<KeyExpiryResult> KeyExpiryAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            return _Keys.KeyExpiryAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<KeyScanResult> KeyScanAsync(DataTypeContext context, KeyScanRequest request, CancellationToken token = default)
        {
            return _Keys.KeyScanAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<KeyListResult> KeyListAsync(DataTypeContext context, KeyPatternRequest request, CancellationToken token = default)
        {
            return _Keys.KeyListAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<KeyRandomResult> KeyRandomAsync(DataTypeContext context, EmptyRequest request, CancellationToken token = default)
        {
            return _Keys.KeyRandomAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> KeyCountAsync(DataTypeContext context, EmptyRequest request, CancellationToken token = default)
        {
            return _Keys.KeyCountAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<OkResult> KeyFlushAsync(DataTypeContext context, KeyFlushRequest request, CancellationToken token = default)
        {
            return _Keys.KeyFlushAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<OkResult> KeyFlushAllAsync(DataTypeContext context, KeyFlushRequest request, CancellationToken token = default)
        {
            return _Keys.KeyFlushAllAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<KeyObjectResult> KeyObjectAsync(DataTypeContext context, KeyObjectRequest request, CancellationToken token = default)
        {
            return _Keys.KeyObjectAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<KeyMemoryUsageResult> KeyMemoryUsageAsync(DataTypeContext context, KeyMemoryUsageRequest request, CancellationToken token = default)
        {
            return _Keys.KeyMemoryUsageAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<KeySortResult> KeySortAsync(DataTypeContext context, KeySortRequest request, CancellationToken token = default)
        {
            return _Keys.KeySortAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> HashSetAsync(DataTypeContext context, HashSetRequest request, CancellationToken token = default)
        {
            return _Hashes.HashSetAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<HashValuesResult> HashGetAsync(DataTypeContext context, HashFieldsRequest request, CancellationToken token = default)
        {
            return _Hashes.HashGetAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<HashEntriesResult> HashGetAllAsync(DataTypeContext context, HashGetAllRequest request, CancellationToken token = default)
        {
            return _Hashes.HashGetAllAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> HashDeleteAsync(DataTypeContext context, HashFieldsRequest request, CancellationToken token = default)
        {
            return _Hashes.HashDeleteAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<BooleanResult> HashExistsAsync(DataTypeContext context, HashFieldRequest request, CancellationToken token = default)
        {
            return _Hashes.HashExistsAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> HashLengthAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            return _Hashes.HashLengthAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> HashStringLengthAsync(DataTypeContext context, HashFieldRequest request, CancellationToken token = default)
        {
            return _Hashes.HashStringLengthAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<HashIncrementResult> HashIncrementAsync(DataTypeContext context, HashIncrementRequest request, CancellationToken token = default)
        {
            return _Hashes.HashIncrementAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<HashIncrementFloatResult> HashIncrementFloatAsync(DataTypeContext context, HashIncrementFloatRequest request, CancellationToken token = default)
        {
            return _Hashes.HashIncrementFloatAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<HashEntriesResult> HashRandomFieldAsync(DataTypeContext context, HashRandomFieldRequest request, CancellationToken token = default)
        {
            return _Hashes.HashRandomFieldAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<HashScanResult> HashScanAsync(DataTypeContext context, MemberScanRequest request, CancellationToken token = default)
        {
            return _Hashes.HashScanAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<HashValuesResult> HashGetDeleteAsync(DataTypeContext context, HashFieldsRequest request, CancellationToken token = default)
        {
            return _Hashes.HashGetDeleteAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<HashValuesResult> HashGetExAsync(DataTypeContext context, HashGetExRequest request, CancellationToken token = default)
        {
            return _Hashes.HashGetExAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<BooleanResult> HashSetExAsync(DataTypeContext context, HashSetExRequest request, CancellationToken token = default)
        {
            return _Hashes.HashSetExAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<HashFieldCodesResult> HashFieldExpireAsync(DataTypeContext context, HashFieldExpireRequest request, CancellationToken token = default)
        {
            return _Hashes.HashFieldExpireAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<HashFieldCodesResult> HashFieldPersistAsync(DataTypeContext context, HashFieldsRequest request, CancellationToken token = default)
        {
            return _Hashes.HashFieldPersistAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<HashFieldExpiryResult> HashFieldExpiryAsync(DataTypeContext context, HashFieldsRequest request, CancellationToken token = default)
        {
            return _Hashes.HashFieldExpiryAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> ListPushAsync(DataTypeContext context, ListPushRequest request, CancellationToken token = default)
        {
            return _Lists.ListPushAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<ListElementsResult> ListPopAsync(DataTypeContext context, ListPopRequest request, CancellationToken token = default)
        {
            return _Lists.ListPopAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<ListMultiPopResult> ListMultiPopAsync(DataTypeContext context, ListMultiPopRequest request, CancellationToken token = default)
        {
            return _Lists.ListMultiPopAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> ListLengthAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            return _Lists.ListLengthAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<ListElementsResult> ListRangeAsync(DataTypeContext context, ListRangeRequest request, CancellationToken token = default)
        {
            return _Lists.ListRangeAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<ListElementResult> ListIndexAsync(DataTypeContext context, ListIndexRequest request, CancellationToken token = default)
        {
            return _Lists.ListIndexAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<OkResult> ListSetAsync(DataTypeContext context, ListSetRequest request, CancellationToken token = default)
        {
            return _Lists.ListSetAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> ListInsertAsync(DataTypeContext context, ListInsertRequest request, CancellationToken token = default)
        {
            return _Lists.ListInsertAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> ListRemoveAsync(DataTypeContext context, ListRemoveRequest request, CancellationToken token = default)
        {
            return _Lists.ListRemoveAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<OkResult> ListTrimAsync(DataTypeContext context, ListTrimRequest request, CancellationToken token = default)
        {
            return _Lists.ListTrimAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<ListPositionResult> ListPositionAsync(DataTypeContext context, ListPositionRequest request, CancellationToken token = default)
        {
            return _Lists.ListPositionAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<ListElementResult> ListMoveAsync(DataTypeContext context, ListMoveRequest request, CancellationToken token = default)
        {
            return _Lists.ListMoveAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<ListElementsResult> ListMoveManyAsync(DataTypeContext context, ListMoveManyRequest request, CancellationToken token = default)
        {
            return _Lists.ListMoveManyAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> SetAddAsync(DataTypeContext context, SetMembersRequest request, CancellationToken token = default)
        {
            return _Sets.SetAddAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> SetRemoveAsync(DataTypeContext context, SetMembersRequest request, CancellationToken token = default)
        {
            return _Sets.SetRemoveAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SetMembersResult> SetMembersAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            return _Sets.SetMembersAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SetContainsResult> SetContainsAsync(DataTypeContext context, SetMembersRequest request, CancellationToken token = default)
        {
            return _Sets.SetContainsAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> SetCardinalityAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            return _Sets.SetCardinalityAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SetMembersResult> SetPopAsync(DataTypeContext context, SetPopRequest request, CancellationToken token = default)
        {
            return _Sets.SetPopAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SetMembersResult> SetRandomMemberAsync(DataTypeContext context, SetRandomMemberRequest request, CancellationToken token = default)
        {
            return _Sets.SetRandomMemberAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<BooleanResult> SetMoveAsync(DataTypeContext context, SetMoveRequest request, CancellationToken token = default)
        {
            return _Sets.SetMoveAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SetMembersResult> SetCombineAsync(DataTypeContext context, SetCombineRequest request, CancellationToken token = default)
        {
            return _Sets.SetCombineAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> SetCombineStoreAsync(DataTypeContext context, SetCombineStoreRequest request, CancellationToken token = default)
        {
            return _Sets.SetCombineStoreAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> SetCombineCardinalityAsync(DataTypeContext context, SetCombineCardinalityRequest request, CancellationToken token = default)
        {
            return _Sets.SetCombineCardinalityAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SetScanResult> SetScanAsync(DataTypeContext context, MemberScanRequest request, CancellationToken token = default)
        {
            return _Sets.SetScanAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<BooleanResult> SetAddExAsync(DataTypeContext context, SetAddExRequest request, CancellationToken token = default)
        {
            return _Sets.SetAddExAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SetMemberCodesResult> SetMemberExpireAsync(DataTypeContext context, SetMemberExpireRequest request, CancellationToken token = default)
        {
            return _Sets.SetMemberExpireAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SetMemberCodesResult> SetMemberPersistAsync(DataTypeContext context, SetMembersRequest request, CancellationToken token = default)
        {
            return _Sets.SetMemberPersistAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SetMemberExpiryResult> SetMemberExpiryAsync(DataTypeContext context, SetMembersRequest request, CancellationToken token = default)
        {
            return _Sets.SetMemberExpiryAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SortedSetAddResult> SortedSetAddAsync(DataTypeContext context, SortedSetAddRequest request, CancellationToken token = default)
        {
            return _SortedSets.SortedSetAddAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> SortedSetRemoveAsync(DataTypeContext context, SortedSetMembersRequest request, CancellationToken token = default)
        {
            return _SortedSets.SortedSetRemoveAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> SortedSetCardinalityAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            return _SortedSets.SortedSetCardinalityAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SortedSetScoresResult> SortedSetScoreAsync(DataTypeContext context, SortedSetMembersRequest request, CancellationToken token = default)
        {
            return _SortedSets.SortedSetScoreAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SortedSetRankResult> SortedSetRankAsync(DataTypeContext context, SortedSetRankRequest request, CancellationToken token = default)
        {
            return _SortedSets.SortedSetRankAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> SortedSetCountAsync(DataTypeContext context, SortedSetCountRequest request, CancellationToken token = default)
        {
            return _SortedSets.SortedSetCountAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> SortedSetLexCountAsync(DataTypeContext context, SortedSetLexCountRequest request, CancellationToken token = default)
        {
            return _SortedSets.SortedSetLexCountAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SortedSetEntriesResult> SortedSetRangeAsync(DataTypeContext context, SortedSetRangeRequest request, CancellationToken token = default)
        {
            return _SortedSets.SortedSetRangeAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> SortedSetRangeStoreAsync(DataTypeContext context, SortedSetRangeStoreRequest request, CancellationToken token = default)
        {
            return _SortedSets.SortedSetRangeStoreAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> SortedSetRemoveRangeAsync(DataTypeContext context, SortedSetRemoveRangeRequest request, CancellationToken token = default)
        {
            return _SortedSets.SortedSetRemoveRangeAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SortedSetEntriesResult> SortedSetPopAsync(DataTypeContext context, SortedSetPopRequest request, CancellationToken token = default)
        {
            return _SortedSets.SortedSetPopAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SortedSetMultiPopResult> SortedSetMultiPopAsync(DataTypeContext context, SortedSetMultiPopRequest request, CancellationToken token = default)
        {
            return _SortedSets.SortedSetMultiPopAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SortedSetEntriesResult> SortedSetRandomMemberAsync(DataTypeContext context, SortedSetRandomMemberRequest request, CancellationToken token = default)
        {
            return _SortedSets.SortedSetRandomMemberAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SortedSetEntriesResult> SortedSetCombineAsync(DataTypeContext context, SortedSetCombineRequest request, CancellationToken token = default)
        {
            return _SortedSets.SortedSetCombineAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> SortedSetCombineStoreAsync(DataTypeContext context, SortedSetCombineStoreRequest request, CancellationToken token = default)
        {
            return _SortedSets.SortedSetCombineStoreAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> SortedSetIntersectCardinalityAsync(DataTypeContext context, SortedSetIntersectCardinalityRequest request, CancellationToken token = default)
        {
            return _SortedSets.SortedSetIntersectCardinalityAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SortedSetScanResult> SortedSetScanAsync(DataTypeContext context, MemberScanRequest request, CancellationToken token = default)
        {
            return _SortedSets.SortedSetScanAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SortedSetEntriesResult> SortedSetMoveAsync(DataTypeContext context, SortedSetMoveRequest request, CancellationToken token = default)
        {
            return _SortedSets.SortedSetMoveAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<SortedSetEntriesResult> SortedSetMoveMembersAsync(DataTypeContext context, SortedSetMoveMembersRequest request, CancellationToken token = default)
        {
            return _SortedSets.SortedSetMoveMembersAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> GeoAddAsync(DataTypeContext context, GeoAddRequest request, CancellationToken token = default)
        {
            return _Geo.GeoAddAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<GeoPositionResult> GeoPositionAsync(DataTypeContext context, GeoMembersRequest request, CancellationToken token = default)
        {
            return _Geo.GeoPositionAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<GeoDistanceResult> GeoDistanceAsync(DataTypeContext context, GeoDistanceRequest request, CancellationToken token = default)
        {
            return _Geo.GeoDistanceAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<GeoHashResult> GeoHashAsync(DataTypeContext context, GeoMembersRequest request, CancellationToken token = default)
        {
            return _Geo.GeoHashAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<GeoSearchResult> GeoSearchAsync(DataTypeContext context, GeoSearchRequest request, CancellationToken token = default)
        {
            return _Geo.GeoSearchAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> GeoSearchStoreAsync(DataTypeContext context, GeoSearchStoreRequest request, CancellationToken token = default)
        {
            return _Geo.GeoSearchStoreAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StreamAddResult> StreamAddAsync(DataTypeContext context, StreamAddRequest request, CancellationToken token = default)
        {
            return _Streams.StreamAddAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> StreamTrimAsync(DataTypeContext context, StreamTrimRequest request, CancellationToken token = default)
        {
            return _Streams.StreamTrimAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> StreamLengthAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            return _Streams.StreamLengthAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StreamEntriesResult> StreamRangeAsync(DataTypeContext context, StreamRangeRequest request, CancellationToken token = default)
        {
            return _Streams.StreamRangeAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> StreamDeleteAsync(DataTypeContext context, StreamIdsRequest request, CancellationToken token = default)
        {
            return _Streams.StreamDeleteAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StreamCodesResult> StreamDeleteExAsync(DataTypeContext context, StreamDeleteExRequest request, CancellationToken token = default)
        {
            return _Streams.StreamDeleteExAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<OkResult> StreamSetIdAsync(DataTypeContext context, StreamSetIdRequest request, CancellationToken token = default)
        {
            return _Streams.StreamSetIdAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StreamReadResult> StreamReadAsync(DataTypeContext context, StreamReadRequest request, CancellationToken token = default)
        {
            return _Streams.StreamReadAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<OkResult> StreamGroupCreateAsync(DataTypeContext context, StreamGroupCreateRequest request, CancellationToken token = default)
        {
            return _Streams.StreamGroupCreateAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<OkResult> StreamGroupSetIdAsync(DataTypeContext context, StreamGroupSetIdRequest request, CancellationToken token = default)
        {
            return _Streams.StreamGroupSetIdAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> StreamGroupDestroyAsync(DataTypeContext context, StreamGroupRequest request, CancellationToken token = default)
        {
            return _Streams.StreamGroupDestroyAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> StreamConsumerCreateAsync(DataTypeContext context, StreamConsumerRequest request, CancellationToken token = default)
        {
            return _Streams.StreamConsumerCreateAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> StreamConsumerDeleteAsync(DataTypeContext context, StreamConsumerRequest request, CancellationToken token = default)
        {
            return _Streams.StreamConsumerDeleteAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StreamReadResult> StreamReadGroupAsync(DataTypeContext context, StreamReadGroupRequest request, CancellationToken token = default)
        {
            return _Streams.StreamReadGroupAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> StreamAcknowledgeAsync(DataTypeContext context, StreamAcknowledgeRequest request, CancellationToken token = default)
        {
            return _Streams.StreamAcknowledgeAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StreamCodesResult> StreamAcknowledgeDeleteAsync(DataTypeContext context, StreamAcknowledgeDeleteRequest request, CancellationToken token = default)
        {
            return _Streams.StreamAcknowledgeDeleteAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> StreamNegativeAcknowledgeAsync(DataTypeContext context, StreamNegativeAcknowledgeRequest request, CancellationToken token = default)
        {
            return _Streams.StreamNegativeAcknowledgeAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StreamPendingSummaryResult> StreamPendingSummaryAsync(DataTypeContext context, StreamGroupRequest request, CancellationToken token = default)
        {
            return _Streams.StreamPendingSummaryAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StreamPendingRangeResult> StreamPendingRangeAsync(DataTypeContext context, StreamPendingRangeRequest request, CancellationToken token = default)
        {
            return _Streams.StreamPendingRangeAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StreamClaimResult> StreamClaimAsync(DataTypeContext context, StreamClaimRequest request, CancellationToken token = default)
        {
            return _Streams.StreamClaimAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StreamAutoClaimResult> StreamAutoClaimAsync(DataTypeContext context, StreamAutoClaimRequest request, CancellationToken token = default)
        {
            return _Streams.StreamAutoClaimAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StreamInfoResult> StreamInfoAsync(DataTypeContext context, StreamInfoRequest request, CancellationToken token = default)
        {
            return _Streams.StreamInfoAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StreamGroupInfoResult> StreamGroupInfoAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            return _Streams.StreamGroupInfoAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<StreamConsumerInfoResult> StreamConsumerInfoAsync(DataTypeContext context, StreamGroupRequest request, CancellationToken token = default)
        {
            return _Streams.StreamConsumerInfoAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<ValueReadResult> ValueReadAsync(DataTypeContext context, ValueReadRequest request, CancellationToken token = default)
        {
            return _Values.ValueReadAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<ValueReplaceResult> ValueReplaceAsync(DataTypeContext context, ValueReplaceRequest request, CancellationToken token = default)
        {
            return _Values.ValueReplaceAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<KeyVersionResult> ValueVersionAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            return _Values.ValueVersionAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public async Task<DataTypeTransactionResult> TransactionExecuteAsync(DataTypeContext context, DataTypeTransactionRequest request, CancellationToken token = default)
        {
            DataTypeContext checkedContext = Checked(context);
            if (request == null) throw new ArgumentNullException(nameof(request));
            bool recorded = false;
            try
            {
                DataTypeTransactionResult result = await _Transactions.TransactionExecuteAsync(checkedContext, request, token).ConfigureAwait(false);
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
        /// <returns>The view; it owns nothing and need not be disposed.</returns>
        internal MemoryDataTypeEngine CreateTransactionView()
        {
            return new MemoryDataTypeEngine(_Core.ForTransaction(), false);
        }

        #endregion

        #region Private-Methods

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
            _Core.Publish(ObjectEventTypeEnum.Modified, args.ContainerId, name, args.Key, args.ExtentId, null, ValueTypeEnum.Hash, "hexpired", null, null, null);
            if (args.KeyRemoved)
                _Core.Publish(ObjectEventTypeEnum.Deleted, args.ContainerId, name, args.Key, args.ExtentId, null, ValueTypeEnum.Hash, "del", null, null, null);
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
