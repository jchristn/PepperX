namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;
    using PepperX.Core.Caching;
    using PepperX.Core.Database.Postgresql.Implementations;
    using PepperX.Core.Database.Postgresql.Queries;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.Scripting.Host;
    using PepperX.Core.Services;
    using PepperX.Core.Storage;
    using PepperX.Core.Storage.Format;

    /// <summary>
    /// One PostgreSQL transaction of <see cref="PostgresqlDataTypeEngine"/> (D8): its connection, its clock, the
    /// key-level operations every family uses (lookup with the type check, create, change accounting, delete,
    /// expiry, string reads and writes), and the work deferred until commit (events, snapshot notifications,
    /// tombstone destruction, staged string files). A plain command is one session; a transaction (D10) is one
    /// session running several commands, each inside a savepoint. Not thread-safe: one command at a time.
    /// </summary>
    internal sealed class PostgresqlEngineSession
    {
        #region Internal-Members

        /// <summary>
        /// The open connection. Every statement but the prologue of <see cref="BeginCommandAsync"/> reaches the
        /// connection through here, and may change what the prologue read, so taking it drops those rows.
        /// </summary>
        internal NpgsqlConnection Connection
        {
            get
            {
                _Prefetched = null;
                return _Connection;
            }
        }

        /// <summary>The transaction every statement joins.</summary>
        internal NpgsqlTransaction Transaction { get; }

        /// <summary>The engine.</summary>
        internal PostgresqlDataTypeEngine Engine { get; }

        /// <summary>The PostgreSQL driver.</summary>
        internal PostgresqlMetadataDatabaseDriver Pg => Engine.Pg;

        /// <summary>The command's clock (UTC, millisecond precision).</summary>
        internal DateTime Now { get; private set; }

        /// <summary>The command's clock as Unix milliseconds.</summary>
        internal long NowMs { get; private set; }

        /// <summary>True while running the commands of a transaction.</summary>
        internal bool IsTransaction { get; }

        /// <summary>Which attempt of its transaction this session is, from 0.</summary>
        internal int Attempt { get; set; } = 0;

        /// <summary>
        /// True when the next command of the transaction cannot write by its specification, so it needs no savepoint. All
        /// such a command may write is lazy expiry, which stands whether or not the command fails.
        /// </summary>
        internal bool CommandIsReadOnly { get; set; } = false;

        /// <summary>
        /// True when the session gives way to others, because it can run again: it waits only briefly for a lock that comes
        /// before one it holds. Every deadlock has such a wait in it, and PostgreSQL would need a second to find it. Commands and
        /// <c>MULTI</c> take their locks in order, so it is enough when all scripts give way. A wait in order has no limit: it is an
        /// ordinary queue.
        /// </summary>
        internal bool GivesWay { get; set; } = false;

        /// <summary>
        /// Every lock this session asked for, held or not: the next attempt after a conflict takes them all first.
        /// </summary>
        internal IReadOnlyCollection<long> RequestedLocks => _RequestedLocks;

        /// <summary>
        /// What this transaction holds for its scripts until it ends, or null when it has none.
        /// </summary>
        internal ScriptTransactionMemory? Memory { get; set; } = null;

        /// <summary>
        /// Whether the commands that run now are those of a script. What other commands of the transaction hold is not counted,
        /// because the client has sent it.
        /// </summary>
        internal bool RunsScript { get; set; } = false;

        /// <summary>
        /// The graphs of the vector sets that this transaction uses.
        /// </summary>
        internal TransactionVectorGraphs VectorGraphs { get; }

        /// <summary>
        /// True when the values that this transaction deleted are destroyed in the background after its commit, by the node's
        /// sweeper, so that the caller does not wait for them: a transaction with scripts. Otherwise up to 64 are destroyed before
        /// the caller gets its reply.
        /// </summary>
        internal bool SweepsDeleted { get; set; } = false;

        #endregion

        #region Private-Members

        private const int _FileParallelism = 16;
        // Files of a script's strings that are written while the script goes on, at most, rather than all at its end.
        private const int _MostEarlyFiles = 16;
        // Deleted rows that this session destroys itself after the commit, before the caller gets its reply. With more, the node
        // destroys them all in the background.
        private const int _MostTombs = 64;
        private const int _ReadBackRows = 1000;
        // How long the rows are asked for again when PostgreSQL has ended the connection. A restart takes seconds.
        private static readonly TimeSpan _ReadBackPatience = TimeSpan.FromSeconds(30);
        // Strings of plain commands that a transaction keeps in memory until its commit. Past that the oldest go to their files early.
        private const long _MostUnspilledBytes = 64L * 1024 * 1024;
        // What small objects that live until the commit take, as measured, without the key in them.
        private const long _ActionBytes = 256;
        private const long _EventBytes = 320;
        private const long _ExpiryRecordBytes = 512;
        private const long _RowBytes = 1024;
        private const long _StagedBytes = 1024;
        // A parsed number takes six times the two bytes of its text.
        private const int _MetadataFactor = 7;
        private long _CommandHeld = 0;
        private readonly Dictionary<byte[], int> _HeldPayloads = new Dictionary<byte[], int>(ReferenceEqualityComparer.Instance);
        private readonly List<ChangeRecord> _Changes = new List<ChangeRecord>();
        private readonly NpgsqlConnection _Connection;
        private ScriptLockShare? _Share = null;
        private long _Counted = 0;
        private readonly HashSet<long> _HeldLocks = new HashSet<long>();
        private long _HighestLock = Int64.MinValue;
        private readonly HashSet<long> _RequestedLocks = new HashSet<long>();
        private readonly HashSet<string> _Fenced = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<long> _CommandLocks = new List<long>();
        private Dictionary<string, Extent?>? _Prefetched = null;
        private string? _PrefetchedContainerId = null;
        private bool _SavepointOpen = false;
        private bool _CommandHasSavepoint = false;
        private readonly Dictionary<string, SetExpiryPurge> _SetPurges = new Dictionary<string, SetExpiryPurge>(StringComparer.Ordinal);
        private readonly SortedDictionary<string, long[]> _CounterDeltas = new SortedDictionary<string, long[]>(StringComparer.Ordinal);
        private readonly SortedDictionary<string, long[]> _KeptDeltas = new SortedDictionary<string, long[]>(StringComparer.Ordinal);
        private readonly Dictionary<string, Task> _Flushes = new Dictionary<string, Task>(StringComparer.Ordinal);
        // Values some open denies an access to: those the command read, and those it changed.
        private readonly List<Extent> _DeniedReads = new List<Extent>();
        private readonly HashSet<string> _DeniedChanged = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _CommandSuperseded = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _Superseded = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<ObjectEvent> _CommandEvents = new List<ObjectEvent>();
        private readonly List<Func<Task>> _CommandAfterCommit = new List<Func<Task>>();
        private readonly List<StagedObjectWrite> _CommandStaged = new List<StagedObjectWrite>();
        private readonly List<Func<Task>> _AfterCommit = new List<Func<Task>>();
        private readonly List<Extent> _CommandTombs = new List<Extent>();
        private readonly HashSet<string> _CommandSweeps = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<Extent> _Tombs = new List<Extent>();
        private readonly HashSet<string> _Sweeps = new HashSet<string>(StringComparer.Ordinal);
        private readonly SortedDictionary<string, HashSet<string>> _FlushedIndexes = new SortedDictionary<string, HashSet<string>>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<string>> _CommandFlushedIndexes = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        private readonly LinkedList<StagedObjectWrite> _Unspilled = new LinkedList<StagedObjectWrite>();
        private long _UnspilledBytes = 0;
        private int _ReadBacks = 0;
        private int _EarlyFiles = 0;
        private bool _IsPublished = false;
        private readonly List<StagedObjectWrite> _Staged = new List<StagedObjectWrite>();
        private readonly Dictionary<string, StagedObjectWrite> _StagedById = new Dictionary<string, StagedObjectWrite>(StringComparer.Ordinal);
        private readonly HashSet<string> _CreatedIds = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string, Container?> _Containers = new Dictionary<string, Container?>(StringComparer.Ordinal);
        private readonly Dictionary<string, PreparedChange> _Prepared = new Dictionary<string, PreparedChange>(StringComparer.Ordinal);
        private readonly Dictionary<string, ExtentExpiryRecord> _CommandExpiryRecords = new Dictionary<string, ExtentExpiryRecord>(StringComparer.Ordinal);
        private readonly Dictionary<string, ExtentExpiryRecord> _ExpiryRecords = new Dictionary<string, ExtentExpiryRecord>(StringComparer.Ordinal);
        private readonly Dictionary<string, StorageDriverTypeEnum> _ExpiryDrivers = new Dictionary<string, StorageDriverTypeEnum>(StringComparer.Ordinal);
        private readonly HashSet<string> _CommandCreated = new HashSet<string>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="engine">Engine.</param>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction.</param>
        /// <param name="isTransaction">True for a multi-command transaction.</param>
        internal PostgresqlEngineSession(PostgresqlDataTypeEngine engine, NpgsqlConnection connection, NpgsqlTransaction transaction, bool isTransaction)
        {
            Engine = engine;
            _Connection = connection;
            Transaction = transaction;
            IsTransaction = isTransaction;
            VectorGraphs = new TransactionVectorGraphs(this, engine.VectorGraphs);
        }

        #endregion

        /// <summary>
        /// The client whose own opens do not refuse the running command, or null when it does not check share modes (FP6.8).
        /// </summary>
        internal string? ShareClient { get; set; } = null;

        #region Internal-Methods-Lifecycle

        /// <summary>
        /// Take advisory locks (ascending) and fix the clock: the frozen time when given, otherwise PostgreSQL's
        /// wall clock read after the lock wait.
        /// </summary>
        /// <param name="lockIds">Lock ids, ascending and distinct.</param>
        /// <param name="frozenNow">Frozen time, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task LockAsync(long[] lockIds, DateTime? frozenNow, CancellationToken token)
        {
            await LockAsync(lockIds, frozenNow, null, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Take the capture fences of <paramref name="fences"/> shared (archive/SNAPSHOTS_AND_CLONES_PLAN.md SN3.1), then advisory locks
        /// (ascending), and fix the clock: the frozen time when given, otherwise PostgreSQL's wall clock read after the lock wait.
        /// </summary>
        /// <param name="lockIds">Lock ids, ascending and distinct.</param>
        /// <param name="frozenNow">Frozen time, or null.</param>
        /// <param name="fences">Containers whose capture fence to share, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task LockAsync(long[] lockIds, DateTime? frozenNow, IReadOnlyCollection<string>? fences, CancellationToken token)
        {
            DateTime? clock = null;
            if (lockIds.Length > 0)
            {
                Count(lockIds.Length);
                _RequestedLocks.UnionWith(lockIds);
                await using (NpgsqlBatch batch = new NpgsqlBatch(_Connection, Transaction))
                {
                    bool fenced = fences != null && fences.Count > 0;
                    if (fenced)
                    {
                        string[] names = new string[fences!.Count];
                        int i = 0;
                        foreach (string f in fences) names[i++] = f;
                        NpgsqlBatchCommand fence = new NpgsqlBatchCommand(SnapshotQueries.FenceSharedMany);
                        fence.Parameters.Add(new NpgsqlParameter("fences", NpgsqlDbType.Array | NpgsqlDbType.Varchar) { Value = names });
                        batch.BatchCommands.Add(fence);
                    }
                    NpgsqlBatchCommand locks = new NpgsqlBatchCommand(EngineQueries.LockAndClock);
                    locks.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = lockIds });
                    batch.BatchCommands.Add(locks);
                    await using (NpgsqlDataReader reader = await batch.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        if (fenced) await reader.NextResultAsync(token).ConfigureAwait(false);
                        if (await reader.ReadAsync(token).ConfigureAwait(false) && !reader.IsDBNull(0)) clock = reader.GetDateTime(0);
                    }
                }
                foreach (long id in lockIds) Hold(id);
                if (fences != null) foreach (string f in fences) _Fenced.Add(f);
            }

            if (frozenNow.HasValue)
            {
                SetNow(frozenNow.Value);
                return;
            }

            if (!clock.HasValue)
            {
                await using (NpgsqlCommand cmd = Command(EngineQueries.Clock))
                {
                    object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                    clock = result is DateTime dt ? dt : DateTime.UtcNow;
                }
            }
            SetNow(clock.Value);
        }

        /// <summary>
        /// Take more locks inside a running session (a command of a transaction that addresses a key the
        /// transaction did not declare, such as a <c>COPY ... DB</c> destination). Advisory locks are re-entrant.
        /// </summary>
        /// <param name="lockIds">Lock ids, ascending.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task LockMoreAsync(long[] lockIds, CancellationToken token)
        {
            // Each command of a transaction asks again for the locks the transaction took up front; those are held
            // until it ends, so only new ones cost a round trip.
            long[] missing = MissingLocks(lockIds);
            if (missing.Length == 0) return;
            bool briefly = MustGiveWay(missing);
            if (briefly) await ExecuteAsync(KeyLockQueries.LimitWait, token).ConfigureAwait(false);
            await Pg.KeyLocks.AcquireIdsAsync(Connection, Transaction, missing, token).ConfigureAwait(false);
            if (briefly) await ExecuteAsync(KeyLockQueries.UnlimitWait, token).ConfigureAwait(false);
            foreach (long id in missing)
            {
                Hold(id);
                _CommandLocks.Add(id);
            }
        }

        /// <summary>
        /// Count the key locks of this transaction, because it runs scripts.
        /// </summary>
        /// <param name="share">What scripts may hold.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task LimitLocksAsync(ScriptLockShare share, CancellationToken token)
        {
            await share.InitializeAsync(Connection, Transaction, token).ConfigureAwait(false);
            _Share = share;
        }

        /// <summary>
        /// The transaction has ended, and its locks with it.
        /// </summary>
        internal void ReturnLocks()
        {
            _Share?.Return(_Counted);
            _Counted = 0;
        }

        /// <summary>
        /// Take the lock every script shares, before any key lock.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task LockScriptsAsync(CancellationToken token)
        {
            await Pg.KeyLocks.AcquireIdsAsync(Connection, Transaction, new long[] { KeyLockQueries.ScriptLockId }, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Start a command of a transaction in one round trip: keep the command before it, take the locks this one adds,
        /// open its savepoint (unless it cannot write), and read the rows of its keys, which the command's first lookups
        /// then use. The locks come before the savepoint, because undoing a savepoint releases the locks taken in it, and
        /// the rows are read after the locks, so they are current.
        /// </summary>
        /// <param name="lockIds">The command's lock ids, ascending.</param>
        /// <param name="container">The container of <paramref name="keys"/>.</param>
        /// <param name="keys">The keys to read, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task BeginCommandAsync(long[] lockIds, DataTypeContainer container, IReadOnlyList<string>? keys, CancellationToken token)
        {
            _Prefetched = null;
            _CommandHasSavepoint = !CommandIsReadOnly;
            long[] missing = MissingLocks(lockIds);
            bool read = keys != null && keys.Count > 0;
            await using (NpgsqlBatch batch = new NpgsqlBatch(_Connection, Transaction))
            {
                if (_CommandHasSavepoint && _SavepointOpen) batch.BatchCommands.Add(new NpgsqlBatchCommand(EngineQueries.ReleaseSavepoint));
                bool fencing = missing.Length > 0 && !_Fenced.Contains(container.Id);
                if (fencing)
                {
                    // The container's capture fence, shared, before its key locks (archive/SNAPSHOTS_AND_CLONES_PLAN.md SN3.1).
                    NpgsqlBatchCommand fence = new NpgsqlBatchCommand(SnapshotQueries.FenceShared);
                    fence.Parameters.AddWithValue("fence", container.Id);
                    batch.BatchCommands.Add(fence);
                }
                if (missing.Length > 0)
                {
                    bool briefly = MustGiveWay(missing);
                    if (briefly) batch.BatchCommands.Add(new NpgsqlBatchCommand(KeyLockQueries.LimitWait));
                    NpgsqlBatchCommand locks = new NpgsqlBatchCommand(KeyLockQueries.AcquireMany);
                    locks.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = missing });
                    batch.BatchCommands.Add(locks);
                    if (briefly) batch.BatchCommands.Add(new NpgsqlBatchCommand(KeyLockQueries.UnlimitWait));
                }
                if (_CommandHasSavepoint) batch.BatchCommands.Add(new NpgsqlBatchCommand(EngineQueries.Savepoint));
                if (read)
                {
                    NpgsqlBatchCommand rows = new NpgsqlBatchCommand(EngineQueries.ReadLiveMany);
                    AddLookup(rows.Parameters, container, keys!);
                    batch.BatchCommands.Add(rows);
                }
                if (batch.BatchCommands.Count == 0) return;

                Dictionary<string, Extent?>? found = null;
                await using (NpgsqlDataReader reader = await batch.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    // Only the fence, lock, and row queries have result sets.
                    if (fencing) await reader.NextResultAsync(token).ConfigureAwait(false);
                    if (missing.Length > 0) await reader.NextResultAsync(token).ConfigureAwait(false);
                    if (read)
                    {
                        found = new Dictionary<string, Extent?>(StringComparer.Ordinal);
                        foreach (string key in keys!) found[key] = null;
                        while (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            Extent row = Converters.ReadExtent(reader);
                            found[row.Key] = row;
                        }
                    }
                    while (await reader.NextResultAsync(token).ConfigureAwait(false))
                    {
                        // Errors of later statements surface here.
                    }
                }
                foreach (long id in missing) Hold(id);
                if (fencing) _Fenced.Add(container.Id);
                if (_CommandHasSavepoint) _SavepointOpen = true;
                _PrefetchedContainerId = container.Id;
                _Prefetched = found;
            }
        }

        /// <summary>
        /// Undo the current command after it failed, and return its staged writes for removal. A command that ran without a
        /// savepoint has nothing to undo: the expiry it applied is kept.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Staged writes to abandon.</returns>
        internal async Task<List<StagedObjectWrite>> UndoCommandAsync(CancellationToken token)
        {
            if (!_CommandHasSavepoint)
            {
                await EndCommandAsync(token).ConfigureAwait(false);
                KeepCommand();
                return new List<StagedObjectWrite>();
            }
            await ExecuteAsync(EngineQueries.UndoSavepoint, token).ConfigureAwait(false);
            _SavepointOpen = false;
            List<StagedObjectWrite> abandoned = DiscardCommand();
            await WaitForFilesAsync(abandoned).ConfigureAwait(false);
            return abandoned;
        }

        private void Count(long more)
        {
            if (_Share == null) return;
            _Share.Take(_Counted, more);
            _Counted += more;
        }

        private void Hold(long id)
        {
            _HeldLocks.Add(id);
            // Never lowered: a lock given back only makes the session give way more often.
            if (id > _HighestLock) _HighestLock = id;
        }

        private bool MustGiveWay(long[] missing)
        {
            if (!GivesWay) return false;
            foreach (long id in missing)
            {
                if (id < _HighestLock) return true;
            }
            return false;
        }

        private long[] MissingLocks(long[] lockIds)
        {
            List<long> missing = new List<long>();
            foreach (long id in lockIds)
            {
                if (!_HeldLocks.Contains(id)) missing.Add(id);
            }
            if (missing.Count > 0) Count(missing.Count);
            // Noted before they are taken: the one that closes a deadlock is never granted.
            _RequestedLocks.UnionWith(missing);
            return missing.ToArray();
        }

        private void AddLookup(NpgsqlParameterCollection parameters, DataTypeContainer container, IReadOnlyCollection<string> keys)
        {
            byte[][] array = new byte[keys.Count][];
            int i = 0;
            foreach (string k in keys) array[i++] = RedisKeyCodec.Encode(k);
            parameters.AddWithValue("cid", container.Id);
            parameters.Add(new NpgsqlParameter("keys", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = array });
            parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = Now });
        }

        /// <summary>
        /// Take the rows the command's prologue read for some keys, when it read them all and no statement ran since.
        /// </summary>
        private bool TakePrefetched(DataTypeContainer container, IReadOnlyCollection<string> keys, Dictionary<string, Extent> rows)
        {
            Dictionary<string, Extent?>? prefetched = _Prefetched;
            if (prefetched == null || !String.Equals(_PrefetchedContainerId, container.Id, StringComparison.Ordinal)) return false;
            foreach (string key in keys)
            {
                if (!prefetched.ContainsKey(key)) return false;
            }
            foreach (string key in keys)
            {
                // Once each: a second lookup must not share a row object the command may have changed.
                if (prefetched.Remove(key, out Extent? row) && row != null) rows[key] = row;
            }
            return true;
        }

        /// <summary>
        /// Fix the command clock.
        /// </summary>
        /// <param name="now">UTC time.</param>
        internal void SetNow(DateTime now)
        {
            DateTime utc = Converters.AsUtc(now);
            long ms = new DateTimeOffset(utc).ToUnixTimeMilliseconds();
            NowMs = ms;
            Now = DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime;
        }

        /// <summary>
        /// Run a statement that returns nothing.
        /// </summary>
        /// <param name="sql">SQL.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task ExecuteAsync(string sql, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = Command(sql))
            {
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Finish the current command: record each changed value once (version, counters), delete values the
        /// command emptied, and queue their events and snapshot notifications.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task EndCommandAsync(CancellationToken token)
        {
            await CheckSharesAsync(token).ConfigureAwait(false);
            foreach (ChangeRecord change in _Changes)
            {
                if (change.Deleted) continue;
                PreparedChange? prepared = FindPrepared(change.Extent.Id);
                if (change.Unprepared && Engine.StrictVersionChecks && await IsVersionedAsync(change.Container, token).ConfigureAwait(false))
                {
                    throw new InvalidOperationException("StrictVersionChecks: the " + change.Extent.ValueType + " at key '" + RedisKeyCodec.Display(change.Extent.Key) +
                        "' changed (" + (change.Command ?? "no event") + ") in a versioned container without PrepareChangeAsync.");
                }

                StructuredValueCounters counters;
                if (prepared != null && prepared.Copy != null && prepared.ContentChanged)
                {
                    // D10: the command changed a value whose pre-image is now a noncurrent version; the current row
                    // becomes the key's next version.
                    counters = await TouchVersionedAsync(change.Extent, change.CountDelta, change.BytesDelta, PostgresqlVersioning.NewVersionId(prepared.State), token).ConfigureAwait(false);
                }
                else
                {
                    if (IsTransaction)
                    {
                        // Counted at the commit, so a long transaction does not hold the counter's row.
                        counters = await Pg.Structured.TouchRowAsync(Connection, Transaction, change.Extent.Id, change.CountDelta, change.BytesDelta, token).ConfigureAwait(false);
                        AdjustCounters(change.Container.Id, 0, change.BytesDelta);
                    }
                    else
                    {
                        counters = await Pg.Structured.TouchAsync(Connection, Transaction, change.Extent.Id, change.CountDelta, change.BytesDelta, token).ConfigureAwait(false);
                    }
                }
                if (String.Equals(change.Command, "hpersist", StringComparison.Ordinal) && change.LeadCommands == null && change.Extent.ValueType == ValueTypeEnum.Hash)
                {
                    // Redis does not index a hash again for HPERSIST; the change log must not count it as a write.
                    await using (NpgsqlCommand cmd = Command(SearchQueries.QuietChange))
                    {
                        cmd.Parameters.AddWithValue("id", change.Extent.Id);
                        cmd.Parameters.AddWithValue("v", counters.Version);
                        await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                    }
                }
                change.Extent.Version = counters.Version;
                change.Extent.MemberCount = counters.MemberCount;
                change.Extent.MemberBytes = counters.MemberBytes;
                change.Extent.SizeBytes = counters.MemberBytes;

                if (change.Command != null)
                {
                    ValueTypeEnum type = change.Extent.ValueType;
                    if (counters.MemberCount > 0 && (type == ValueTypeEnum.SortedSet || type == ValueTypeEnum.Set || type == ValueTypeEnum.List))
                    {
                        // A sorted set last written by a GEO* command is a geo key (metadata EncodingHint, section 3.1);
                        // sets, sorted sets, and lists keep the encoding Redis would hold after the write (M10-06).
                        string? hint = await Engine.NextEncodingHintAsync(this, change.Extent, counters.MemberCount, counters.MemberBytes, change.Command, change.Geo, token).ConfigureAwait(false);
                        if (!String.Equals(hint, change.Extent.EncodingHint, StringComparison.Ordinal))
                        {
                            await Pg.Structured.SetEncodingHintAsync(Connection, Transaction, change.Extent.Id, hint, token).ConfigureAwait(false);
                            change.Extent.EncodingHint = hint;
                        }
                    }

                    if (change.LeadCommands != null)
                    {
                        foreach (string lead in change.LeadCommands) QueueEvent(ObjectEventTypeEnum.Modified, change.Container, change.Extent, lead);
                    }
                    QueueEvent(ObjectEventTypeEnum.Modified, change.Container, change.Extent, change.Command);
                    if (change.FollowCommands != null)
                    {
                        foreach (string follow in change.FollowCommands) QueueEvent(ObjectEventTypeEnum.Modified, change.Container, change.Extent, follow);
                    }
                }

                if (counters.MemberCount <= 0 && change.Extent.ValueType != ValueTypeEnum.Stream && change.Extent.ValueType != ValueTypeEnum.TimeSeries)
                {
                    // Named "del" as the Memory engine names the removal of an emptied value.
                    // A vector set emptied by VREM is named "vrem", which notifies nothing, as in Redis.
                    // A set whose expired members are not yet notified is not empty in Redis (they stay until a
                    // command names them), so its removal is silent.
                    SetExpiryPurge? pending = change.Extent.ValueType == ValueTypeEnum.Set ? FindPurge(change.Container, change.Extent.Key) : null;
                    string deleteName = pending != null && pending.Pending.Count > 0 ? String.Empty : change.Extent.ValueType == ValueTypeEnum.VectorSet ? "vrem" : "del";
                    await DeleteAsync(change.Container, change.Extent, true, deleteName, token).ConfigureAwait(false);
                    continue;
                }

                string id = change.Extent.Id;
                AfterCommit(() => Engine.NotifySnapshotAsync(id));
            }
            _Changes.Clear();
            await SettlePreparedAsync(token).ConfigureAwait(false);
        }

        /// <summary>
        /// Prepare a structured value for a content change in this command (D10): in a versioned container, copy the
        /// current value to a noncurrent version (<see cref="PostgresqlStructuredVersioning.CopyToNoncurrentAsync"/>)
        /// before the command's first change to it. Call before the first statement that changes the value's member
        /// rows (or its compaction rules, or its stream metadata). Idempotent within a command; does nothing in an
        /// unversioned container, for a value created in this command, or (suspended container) for a value whose
        /// current version is the <c>null</c> version, which is changed in place. A copy the command turns out not
        /// to need is dropped when the command ends; a value it changed gets a new version ID then.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="extent">The value's current row.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task PrepareChangeAsync(DataTypeContainer container, Extent extent, CancellationToken token)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            if (extent == null) throw new ArgumentNullException(nameof(extent));
            if (extent.ValueType == ValueTypeEnum.String) return;
            if (_Prepared.ContainsKey(extent.Id) || _CommandCreated.Contains(extent.Id)) return;
            Container info = await RequireContainerAsync(container, token).ConfigureAwait(false);
            if (!PostgresqlVersioning.IsVersioned(info.VersioningState)) return;

            PreparedChange prepared = new PreparedChange(container, extent, info.VersioningState);
            if (info.VersioningState == ContainerVersioningStateEnum.Enabled || !VersionIdGenerator.IsNullVersion(extent.VersionId))
            {
                prepared.Copy = await PostgresqlStructuredVersioning.CopyToNoncurrentAsync(this, container, extent, token).ConfigureAwait(false);
                AdjustVersionCounters(container.Id, 1, prepared.Copy.SizeBytes, 0);
            }
            _Prepared[extent.Id] = prepared;
        }

        /// <summary>
        /// Whether <see cref="PrepareChangeAsync"/> would copy a value now: a command calls it to decide whether a
        /// cheap check that it changes anything is worth making first (a no-op command then copies nothing).
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="extent">The value's current row.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when a copy would be taken.</returns>
        internal async Task<bool> WouldCopyAsync(DataTypeContainer container, Extent extent, CancellationToken token)
        {
            if (extent.ValueType == ValueTypeEnum.String) return false;
            if (_Prepared.ContainsKey(extent.Id) || _CommandCreated.Contains(extent.Id)) return false;
            Container info = await RequireContainerAsync(container, token).ConfigureAwait(false);
            if (info.VersioningState == ContainerVersioningStateEnum.Enabled) return true;
            return info.VersioningState == ContainerVersioningStateEnum.Suspended && !VersionIdGenerator.IsNullVersion(extent.VersionId);
        }

        /// <summary>
        /// The member count change recorded for a value in this command so far.
        /// </summary>
        /// <param name="extent">Row.</param>
        /// <returns>Delta.</returns>
        internal long PendingCountDelta(Extent extent)
        {
            return Find(extent.Id)?.CountDelta ?? 0;
        }

        /// <summary>
        /// The member byte change recorded for a value in this command so far.
        /// </summary>
        /// <param name="extent">Row.</param>
        /// <returns>Delta.</returns>
        internal long PendingBytesDelta(Extent extent)
        {
            return Find(extent.Id)?.BytesDelta ?? 0;
        }

        /// <summary>
        /// Note a row that became a new version of its key in this command other than by <see cref="CreateAsync(DataTypeContainer, string, ValueTypeEnum, DateTime?, bool, CancellationToken)"/>
        /// (the row <c>RENAME</c> and <c>MOVE</c> carry to the destination key): changes to it need no preparation.
        /// </summary>
        /// <param name="extent">Row.</param>
        internal void NoteNewVersion(Extent extent)
        {
            _CommandCreated.Add(extent.Id);
        }

        /// <summary>
        /// Keep a structured value's current content as a noncurrent version of its key before the row itself leaves
        /// the key (<c>RENAME</c> and <c>MOVE</c> re-key the row): the copy takes the row's version ID and place in the
        /// key's version order (D10). Nothing is kept when the container is unversioned, or Suspended with a null
        /// current version (the key's null marker replaces it).
        /// </summary>
        /// <param name="container">The source container.</param>
        /// <param name="extent">The source row.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task KeepLeavingVersionAsync(DataTypeContainer container, Extent extent, CancellationToken token)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            if (extent == null) throw new ArgumentNullException(nameof(extent));
            if (!await WouldCopyAsync(container, extent, token).ConfigureAwait(false)) return;
            Extent copy = await PostgresqlStructuredVersioning.CopyToNoncurrentAsync(this, container, extent, token).ConfigureAwait(false);
            AdjustVersionCounters(container.Id, 1, copy.SizeBytes, 0);
            ContainerVersioningStateEnum state = (await RequireContainerAsync(container, token).ConfigureAwait(false)).VersioningState;
            AfterCommit(() => CountVersion(state));
        }

        /// <summary>
        /// Keep the current command's deferred work (it succeeded).
        /// </summary>
        internal void KeepCommand()
        {
            if (_CommandEvents.Count > 0)
            {
                // Before this command's deferred work, which publishes the events of string writes, and after the commands
                // before it: a transaction then notifies in the order of its commands.
                ObjectEvent[] events = _CommandEvents.ToArray();
                _AfterCommit.Add(() =>
                {
                    foreach (ObjectEvent evt in events) Engine.Publish(evt);
                    return Task.CompletedTask;
                });
            }
            _AfterCommit.AddRange(_CommandAfterCommit);
            _Tombs.AddRange(_CommandTombs);
            _Sweeps.UnionWith(_CommandSweeps);
            foreach (KeyValuePair<string, List<string>> flushed in _CommandFlushedIndexes)
            {
                HashSet<string>? ids;
                if (!_FlushedIndexes.TryGetValue(flushed.Key, out ids))
                {
                    ids = new HashSet<string>(StringComparer.Ordinal);
                    _FlushedIndexes[flushed.Key] = ids;
                }
                ids.UnionWith(flushed.Value);
            }
            _Staged.AddRange(_CommandStaged);
            _Superseded.UnionWith(_CommandSuperseded);
            foreach (string id in _CommandSuperseded)
            {
                // Nothing can undo this command alone any more, so nothing needs the value that it replaced or deleted.
                if (!_StagedById.TryGetValue(id, out StagedObjectWrite? gone)) continue;
                if (gone.IsHeld) ReleaseValue(gone);
                ForgetUnspilled(gone);
                gone.Drop();
            }
            foreach (KeyValuePair<string, ExtentExpiryRecord> kv in _CommandExpiryRecords) _ExpiryRecords[kv.Key] = kv.Value;
            foreach (KeyValuePair<string, long[]> kv in _CounterDeltas)
            {
                long[]? kept;
                if (!_KeptDeltas.TryGetValue(kv.Key, out kept))
                {
                    _KeptDeltas[kv.Key] = kv.Value;
                    continue;
                }
                for (int i = 0; i < kept.Length; i++) kept[i] += kv.Value[i];
            }
            VectorGraphs.EndCommand(false);
            ClearCommand();
        }

        /// <summary>
        /// Drop the current command's deferred work (it failed and was rolled back); its staged string files are
        /// returned for removal.
        /// </summary>
        /// <returns>Staged writes to abandon.</returns>
        internal List<StagedObjectWrite> DiscardCommand()
        {
            List<StagedObjectWrite> abandoned = new List<StagedObjectWrite>(_CommandStaged);
            foreach (StagedObjectWrite s in _CommandStaged)
            {
                _StagedById.Remove(s.Extent.Id);
                if (s.IsHeld) ReleaseValue(s);
                ForgetUnspilled(s);
            }
            if (_CommandHeld > 0) Memory!.Release(_CommandHeld);
            VectorGraphs.EndCommand(true);
            // Undoing the savepoint released the locks the command took after it.
            foreach (long id in _CommandLocks) _HeldLocks.Remove(id);
            ClearCommand();
            return abandoned;
        }

        /// <summary>
        /// Every staged write of the session (kept or not), for removal after a rollback.
        /// </summary>
        /// <returns>Staged writes.</returns>
        internal List<StagedObjectWrite> AllStaged()
        {
            List<StagedObjectWrite> all = new List<StagedObjectWrite>(_Staged);
            all.AddRange(_CommandStaged);
            return all;
        }

        /// <summary>
        /// The last work before a commit: wait until the string files the kept commands wrote are on disk, then apply the
        /// counter changes. In that order, because the counter update locks the container's row until the commit, and
        /// every other writer to the container would otherwise wait out this one's file flush.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task SettleAsync(CancellationToken token)
        {
            await FlushStagedAsync(token).ConfigureAwait(false);
            foreach (KeyValuePair<string, HashSet<string>> flushed in _FlushedIndexes)
            {
                await PostgresqlSearchOperations.DropFlushedAsync(Connection, Transaction, flushed.Key, flushed.Value, token).ConfigureAwait(false);
            }
            await FlushCountersAsync(token).ConfigureAwait(false);
            // Last, because these sit beside files that stay when the transaction is undone: only the commit can still fail.
            await WriteExpiryRecordsAsync(token).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods-Settle

        /// <summary>
        /// Write the expiry records of the transaction next to their files, all at once: each is flushed to disk twice, and a
        /// script that changes the expiry of several values (BullMQ's relay publishes to four inboxes) waited for them one by one.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        private async Task WriteExpiryRecordsAsync(CancellationToken token)
        {
            if (_ExpiryRecords.Count == 0) return;
            if (_ExpiryRecords.Count == 1)
            {
                foreach (KeyValuePair<string, ExtentExpiryRecord> kv in _ExpiryRecords)
                {
                    await Engine.Storage.For(_ExpiryDrivers[kv.Key]).WriteExpiryRecordAsync(kv.Key, kv.Value, token).ConfigureAwait(false);
                }
                return;
            }
            ParallelOptions options = new ParallelOptions { MaxDegreeOfParallelism = _FileParallelism, CancellationToken = token };
            await Parallel.ForEachAsync(_ExpiryRecords, options, async (kv, ct) => await Engine.Storage.For(_ExpiryDrivers[kv.Key]).WriteExpiryRecordAsync(kv.Key, kv.Value, ct).ConfigureAwait(false)).ConfigureAwait(false);
        }

        /// <summary>
        /// Wait for flushes still running, whatever their outcome (a rollback is about to remove the files).
        /// </summary>
        /// <returns>Task.</returns>
        internal async Task QuiesceAsync()
        {
            foreach (Task flush in _Flushes.Values) await QuietlyAsync(flush).ConfigureAwait(false);
        }

        /// <summary>
        /// Wait until the files of some staged writes that are being written are there, whatever the outcome, so that they can be
        /// removed: the writes of a command that is undone.
        /// </summary>
        /// <param name="staged">Staged writes.</param>
        /// <returns>Task.</returns>
        internal async Task WaitForFilesAsync(List<StagedObjectWrite> staged)
        {
            foreach (StagedObjectWrite s in staged)
            {
                if (_Flushes.Remove(s.Extent.Id, out Task? flush)) await QuietlyAsync(flush).ConfigureAwait(false);
            }
        }

        private static async Task QuietlyAsync(Task flush)
        {
            try
            {
                await flush.ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The write is being abandoned.
            }
        }

        /// <summary>
        /// Put the string files the kept commands wrote on disk: wait for the flushes already started, and flush the rest.
        /// A file whose string a later command of this transaction replaced is skipped, because no committed row will
        /// refer to it.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        private async Task FlushStagedAsync(CancellationToken token)
        {
            if (_Staged.Count == 0) return;
            List<string> locations = new List<string>();
            List<StagedObjectWrite> unwritten = new List<StagedObjectWrite>();
            List<string> superseded = new List<string>();
            foreach (StagedObjectWrite staged in _Staged)
            {
                if (String.IsNullOrEmpty(staged.Extent.StorageLocation)) continue;
                bool isStarted = _Flushes.TryGetValue(staged.Extent.Id, out Task? started);
                if (_Superseded.Contains(staged.Extent.Id))
                {
                    // Usually never written; a script's may be on its way (WriteStringAsync), and is removed once it is there. A
                    // file goes before its row, as everywhere (D37).
                    if (isStarted) await QuietlyAsync(started!).ConfigureAwait(false);
                    if (isStarted || staged.MayHaveFile) await Engine.Storage.DeleteAsync(staged.Extent.StorageLocation, token).ConfigureAwait(false);
                    superseded.Add(staged.Extent.Id);
                    continue;
                }
                if (isStarted)
                {
                    await started!.ConfigureAwait(false);
                    continue;
                }
                if (staged.WriteFile != null) unwritten.Add(staged);
                locations.Add(staged.Extent.StorageLocation);
            }

            if (unwritten.Count == 1)
            {
                await WriteFileAsync(unwritten[0], token).ConfigureAwait(false);
            }
            else if (unwritten.Count > 1)
            {
                ParallelOptions options = new ParallelOptions { MaxDegreeOfParallelism = _FileParallelism, CancellationToken = token };
                await Parallel.ForEachAsync(unwritten, options, async (staged, ct) => await WriteFileAsync(staged, ct).ConfigureAwait(false)).ConfigureAwait(false);
            }
            if (locations.Count > 0) await Engine.Storage.FlushAsync(locations, token).ConfigureAwait(false);

            if (superseded.Count > 0)
            {
                // Rows this transaction both created and replaced: nobody else ever saw them, so there is nothing to
                // reclaim later.
                await using (NpgsqlCommand cmd = Command(ExtentReferenceQueries.PurgeSuperseded))
                {
                    cmd.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Varchar) { Value = superseded.ToArray() });
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }
        }

        private static async Task WriteFileAsync(StagedObjectWrite staged, CancellationToken token)
        {
            Func<CancellationToken, Task>? write = staged.WriteFile;
            if (write == null) return;
            await write(token).ConfigureAwait(false);
            staged.WriteFile = null;
        }

        private void StartFile(StagedObjectWrite staged)
        {
            if (String.IsNullOrEmpty(staged.Extent.StorageLocation)) return;
            string[] location = new[] { staged.Extent.StorageLocation };
            Task file = Task.Run(async () =>
            {
                await WriteFileAsync(staged, CancellationToken.None).ConfigureAwait(false);
                await Engine.Storage.FlushAsync(location, CancellationToken.None).ConfigureAwait(false);
            });
            // Awaited before the commit, or by QuiesceAsync after a rollback.
            _Flushes[staged.Extent.Id] = file;
        }

        /// <summary>
        /// Make sure the file of a row this transaction staged exists (before something is written next to it).
        /// </summary>
        private async Task EnsureFileAsync(string extentId, CancellationToken token)
        {
            if (!_StagedById.TryGetValue(extentId, out StagedObjectWrite? staged)) return;
            if (_Flushes.TryGetValue(extentId, out Task? started)) await started.ConfigureAwait(false);
            else await WriteFileAsync(staged, token).ConfigureAwait(false);
        }

        #endregion

        #region Internal-Methods-Commit

        /// <summary>
        /// Right after the commit: let go of the values that this transaction has written, and of what they count for the memory of its
        /// scripts. The cache gets those that it wants first. What follows can take long, and needs none of them.
        /// </summary>
        internal void ReleaseValues()
        {
            foreach (StagedObjectWrite staged in _Staged)
            {
                Engine.Writes.CacheStaged(staged);
                staged.Drop();
            }
            _HeldPayloads.Clear();
            Memory?.End();
        }

        /// <summary>
        /// After commit, command by command: publish its events, then run its deferred work (snapshot notifications, tombstone
        /// destruction, staged-write completion). A deleted value that somebody still reads is destroyed in the background, when the
        /// last reader is done, and so are all that a transaction with scripts deleted (<see cref="SweepsDeleted"/>). Failures of
        /// deferred work are logged, never thrown: the command has committed.
        /// </summary>
        /// <returns>Task.</returns>
        internal async Task AfterCommitAsync()
        {
            await PublishAsync().ConfigureAwait(false);
            if (_Sweeps.Count > 0 || SweepsDeleted)
            {
                // No connection is needed for each row.
                Engine.Deletes.FinishInBackground(_Tombs);
                foreach (string container in _Sweeps) Engine.Deletes.Sweeper.Start(container);
                return;
            }
            if (_Tombs.Count == 0) return;
            List<Task<bool>> destroys = new List<Task<bool>>(_Tombs.Count);
            foreach (Extent tomb in _Tombs) destroys.Add(TryDestroyAsync(tomb));
            bool[] destroyed = await Task.WhenAll(destroys).ConfigureAwait(false);
            for (int i = 0; i < destroyed.Length; i++)
            {
                // Two values of one key were in each other's way, or somebody reads it.
                if (!destroyed[i] && !await TryDestroyAsync(_Tombs[i]).ConfigureAwait(false)) Engine.Deletes.FinishLater(_Tombs[i]);
            }
        }

        /// <summary>
        /// The part of <see cref="AfterCommitAsync"/> that needs this session's connection, if any: what <see cref="ReadBackAsync"/>
        /// deferred, and for the order of events all that was deferred beside it. Call before the connection goes back to the pool.
        /// </summary>
        /// <returns>Task.</returns>
        internal Task ReadBackAfterCommitAsync()
        {
            return _ReadBacks == 0 ? Task.CompletedTask : PublishAsync();
        }

        private async Task<bool> TryDestroyAsync(Extent tomb)
        {
            try
            {
                return await Engine.Deletes.TryFinishTombstonedAsync(tomb, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Engine.LogDebug("destroying extent " + tomb.Id + " failed: " + ex.Message);
                return false;
            }
        }

        private async Task PublishAsync()
        {
            if (_IsPublished) return;
            _IsPublished = true;
            VectorGraphs.Publish();
            foreach (Func<Task> action in _AfterCommit)
            {
                try
                {
                    await action().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Engine.LogDebug("deferred work failed: " + ex.Message);
                }
            }
        }

        #endregion

        #region Internal-Methods-Keys

        /// <summary>
        /// Create a command on the session's connection and transaction.
        /// </summary>
        /// <param name="sql">SQL.</param>
        /// <returns>Command.</returns>
        internal NpgsqlCommand Command(string sql)
        {
            return new NpgsqlCommand(sql, Connection, Transaction);
        }

        /// <summary>
        /// Add the command clock as <c>@now</c>.
        /// </summary>
        /// <param name="cmd">Command.</param>
        internal void AddNow(NpgsqlCommand cmd)
        {
            cmd.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = Now });
        }

        /// <summary>
        /// Refuse a key longer than <c>Storage.MaxKeyBytes</c> in codec bytes with
        /// <see cref="RedisErrors.KeyTooLongDurable"/>. Called by every path that creates or renames a key (M24-05).
        /// </summary>
        /// <param name="key">Key.</param>
        /// <exception cref="CommandException">The key is too long.</exception>
        internal void EnsureKeyLength(string key)
        {
            int max = Engine.MaxKeyBytes;
            // A key of at most max / 3 chars cannot exceed max bytes (three bytes per char at most); skip the count.
            if (key.Length * 3 <= max) return;
            if (RedisKeyCodec.GetByteCount(key) > max) throw new CommandException(RedisErrors.KeyTooLongDurable(max));
        }

        /// <summary>
        /// The live row of a key, or null when the key is missing or expired.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Row (without labels and tags) or null.</returns>
        internal async Task<Extent?> GetAsync(DataTypeContainer container, string key, CancellationToken token)
        {
            if (_Prefetched != null)
            {
                Dictionary<string, Extent> early = new Dictionary<string, Extent>(StringComparer.Ordinal);
                if (TakePrefetched(container, new string[] { key }, early))
                {
                    return early.TryGetValue(key, out Extent? row) ? await ExpireSetMembersAsync(container, row, token).ConfigureAwait(false) : null;
                }
            }

            await using (NpgsqlCommand cmd = Command("SELECT " + PostgresqlExtentMethods.KeyedColumns + PostgresqlShareModes.Denied + EngineQueries.ReadLiveWhere))
            {
                cmd.Parameters.AddWithValue("cid", container.Id);
                cmd.Parameters.Add(PostgresqlKeys.Param("key", key));
                AddNow(cmd);
                Extent? found = null;
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(token).ConfigureAwait(false)) return null;
                    found = Converters.ReadExtent(reader);
                }

                return await ExpireSetMembersAsync(container, found, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// The live rows of several keys, keyed by key.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="keys">Keys.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows by key.</returns>
        internal async Task<Dictionary<string, Extent>> GetManyAsync(DataTypeContainer container, IReadOnlyCollection<string> keys, CancellationToken token)
        {
            Dictionary<string, Extent> rows = new Dictionary<string, Extent>(StringComparer.Ordinal);
            if (keys.Count == 0) return rows;
            if (!TakePrefetched(container, keys, rows))
            {
                await using (NpgsqlCommand cmd = Command(EngineQueries.ReadLiveMany))
                {
                    AddLookup(cmd.Parameters, container, keys);
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            Extent e = Converters.ReadExtent(reader);
                            rows[e.Key] = e;
                        }
                    }
                }
            }

            List<string> gone = new List<string>();
            foreach (KeyValuePair<string, Extent> pair in rows)
            {
                if (await ExpireSetMembersAsync(container, pair.Value, token).ConfigureAwait(false) == null) gone.Add(pair.Key);
            }

            foreach (string key in gone) rows.Remove(key);
            return rows;
        }

        /// <summary>
        /// Lazy set-member expiry (D36): remove a set's members whose expiry is at or before the command clock,
        /// silently. Redis removes and notifies an expired member only when a command names it or works on the whole
        /// set, so the removed members are kept for this command, which notifies what Redis would
        /// (<see cref="NotifySetExpiryAll"/>, <see cref="NotifySetExpiryTouched"/>, <see cref="SetExpiryRemoved"/>).
        /// A set left with no members is deleted now (an event with an empty name, which no keyspace notification
        /// follows) and reported missing. Other types pass through.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="extent">Row.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The row, or null when the set has no live member left.</returns>
        internal async Task<Extent?> ExpireSetMembersAsync(DataTypeContainer container, Extent extent, CancellationToken token)
        {
            if (extent.ValueType != ValueTypeEnum.Set) return extent;
            List<byte[]> purged = await Pg.Sets.PurgeExpiredMembersAsync(Connection, Transaction, extent.Id, Now, token).ConfigureAwait(false);
            if (purged.Count == 0) return extent;

            long bytes = 0;
            foreach (byte[] member in purged) bytes += member.Length;
            string id = container.Id + "\n" + extent.Key;
            SetExpiryPurge? record;
            if (!_SetPurges.TryGetValue(id, out record))
            {
                record = new SetExpiryPurge(container, extent);
                _SetPurges[id] = record;
            }
            record.Extent = extent;
            foreach (byte[] member in purged) record.Pending.Add(member);

            ChangedInPlace(container, extent, -purged.Count, -bytes, null);
            ChangeRecord? change = Find(extent.Id);
            if (change != null && change.Command == null) change.Command = String.Empty;
            if (PendingCount(extent) > 0) return extent;
            record.Emptied = true;
            await DeleteAsync(container, extent, true, String.Empty, token).ConfigureAwait(false);
            return null;
        }

        /// <summary>
        /// Notify the expired members a whole-set command removed (<c>SADD</c>, <c>SPOP</c>, <c>SRANDMEMBER</c>, and
        /// the sources of the <c>STORE</c> forms of set algebra): <c>sexpired</c> once, then <c>del</c> when the set
        /// emptied, as Redis does.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        internal void NotifySetExpiryAll(DataTypeContainer container, string key)
        {
            SetExpiryPurge? record = FindPurge(container, key);
            if (record == null || record.Pending.Count == 0) return;
            record.Pending.Clear();
            if (record.Emptied)
            {
                QueueEvent(ObjectEventTypeEnum.Modified, container, record.Extent, "sexpired");
                QueueEvent(ObjectEventTypeEnum.Deleted, container, record.Extent, "del");
                return;
            }

            NoteSetExpired(container, record.Extent);
        }

        /// <summary>
        /// Notify the expired members a command named (<c>SISMEMBER</c>, <c>SMISMEMBER</c>, the member of
        /// <c>SMOVE</c>): Redis removes each one it meets, publishing <c>sexpired</c>, or <c>del</c> instead when it
        /// was the set's last member.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="members">Members the command names, in order.</param>
        internal void NotifySetExpiryTouched(DataTypeContainer container, string key, IEnumerable<byte[]> members)
        {
            SetExpiryPurge? record = FindPurge(container, key);
            if (record == null || record.Pending.Count == 0) return;
            foreach (byte[] member in members)
            {
                if (!record.Pending.Remove(member)) continue;
                if (!record.Emptied) NoteSetExpired(container, record.Extent);
                else if (record.Pending.Count == 0) QueueEvent(ObjectEventTypeEnum.Deleted, container, record.Extent, "del");
                else QueueEvent(ObjectEventTypeEnum.Modified, container, record.Extent, "sexpired");
                if (record.Pending.Count == 0) return;
            }
        }

        /// <summary>
        /// The expired members an <c>SREM</c> names: Redis removes them as ordinary members (counted in the reply,
        /// notified as <c>srem</c>, no <c>sexpired</c>). When the set is already gone here, this queues the
        /// <c>srem</c> (and <c>del</c> when Redis would empty the set) itself.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="members">Members the command names.</param>
        /// <returns>Expired members named (each once).</returns>
        internal int SetExpiryRemoved(DataTypeContainer container, string key, IEnumerable<byte[]> members)
        {
            SetExpiryPurge? record = FindPurge(container, key);
            if (record == null || record.Pending.Count == 0) return 0;
            int count = 0;
            foreach (byte[] member in members)
            {
                if (record.Pending.Remove(member)) count++;
            }

            if (count > 0 && record.Emptied)
            {
                QueueEvent(ObjectEventTypeEnum.Modified, container, record.Extent, "srem");
                if (record.Pending.Count == 0) QueueEvent(ObjectEventTypeEnum.Deleted, container, record.Extent, "del");
            }

            return count;
        }

        private SetExpiryPurge? FindPurge(DataTypeContainer container, string key)
        {
            SetExpiryPurge? record;
            return _SetPurges.TryGetValue(container.Id + "\n" + key, out record) ? record : null;
        }

        /// <summary>
        /// Add one <c>sexpired</c> to a live set's change, published before the command's own event.
        /// </summary>
        private void NoteSetExpired(DataTypeContainer container, Extent extent)
        {
            ChangedInPlace(container, extent, 0, 0, null);
            ChangeRecord record = Find(extent.Id)!;
            if (String.IsNullOrEmpty(record.Command))
            {
                record.Command = "sexpired";
                return;
            }

            if (record.LeadCommands == null) record.LeadCommands = new List<string>();
            record.LeadCommands.Add("sexpired");
        }

        /// <summary>
        /// Lazy field expiry for <c>HRANDFIELD</c>, which expires every field of the hash in Redis (commands that name
        /// fields expire only those, in the engine's hash operations): remove a hash's fields whose expiry is at or before the command clock and record the
        /// change (<c>hexpired</c>). A hash left with no field is deleted now (<c>hexpired</c> then <c>del</c>, as
        /// Redis notifies) and reported missing.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="extent">Row (a hash).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The row, or null when the hash has no live field left.</returns>
        internal async Task<Extent?> ExpireHashFieldsAsync(DataTypeContainer container, Extent extent, CancellationToken token)
        {
            if (extent.ValueType != ValueTypeEnum.Hash) return extent;
            MemberCountResult purged = await Pg.Hashes.PurgeExpiredAsync(Connection, Transaction, extent.Id, Now, token).ConfigureAwait(false);
            return await ExpiredMembersRemovedAsync(container, extent, purged, "hexpired", token).ConfigureAwait(false);
        }

        /// <summary>
        /// Record members removed by lazy expiry. A value they emptied is deleted at once, publishing <c>Modified</c>
        /// with the expiry name and then <c>Deleted</c> named <c>del</c> (the order Redis notifies, and the names the
        /// sweeper and the Memory engine use), so a write in the same command creates a fresh value after them.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="extent">Row.</param>
        /// <param name="purged">Members removed.</param>
        /// <param name="expiredName">Event name (<c>hexpired</c> or <c>sexpired</c>).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The row, or null when the value was emptied and deleted.</returns>
        private async Task<Extent?> ExpiredMembersRemovedAsync(DataTypeContainer container, Extent extent, MemberCountResult purged, string expiredName, CancellationToken token)
        {
            if (purged.Count == 0) return extent;
            ChangedInPlace(container, extent, -purged.Count, -purged.Bytes, expiredName);
            if (PendingCount(extent) > 0) return extent;
            QueueEvent(ObjectEventTypeEnum.Modified, container, extent, expiredName);
            // Expiry, and not the command, removes it.
            string? client = ShareClient;
            ShareClient = null;
            await DeleteAsync(container, extent, true, "del", token).ConfigureAwait(false);
            ShareClient = client;
            return null;
        }

        /// <summary>
        /// The live row of a key that must hold a given type, or null when missing.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="type">Required type.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Row or null.</returns>
        /// <exception cref="CommandException">WRONGTYPE.</exception>
        internal async Task<Extent?> GetTypedAsync(DataTypeContainer container, string key, ValueTypeEnum type, CancellationToken token)
        {
            Extent? extent = await GetAsync(container, key, token).ConfigureAwait(false);
            if (extent != null && extent.ValueType != type) throw new CommandException(RedisErrors.WrongType);
            if (extent != null) NoteRead(extent);
            return extent;
        }

        /// <summary>
        /// The live row of a key that must hold a given type, created empty (with the container's default time to
        /// live, P2) when missing.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="type">Type.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Row.</returns>
        /// <exception cref="CommandException">WRONGTYPE.</exception>
        internal async Task<Extent> GetOrCreateAsync(DataTypeContainer container, string key, ValueTypeEnum type, CancellationToken token)
        {
            Extent? extent = await GetTypedAsync(container, key, type, token).ConfigureAwait(false);
            if (extent != null) return extent;
            return await CreateAsync(container, key, type, null, true, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Create the row of a new structured value. Any active row still holding the key (it is expired, or the
        /// caller deleted it in this command) is tombstoned first; the new row continues the key's version.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="type">Type (not String).</param>
        /// <param name="expiresUtc">Expiry, or null.</param>
        /// <param name="useDefaultTtl">Apply the container's default time to live when <paramref name="expiresUtc"/> is null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Row.</returns>
        internal Task<Extent> CreateAsync(DataTypeContainer container, string key, ValueTypeEnum type, DateTime? expiresUtc, bool useDefaultTtl, CancellationToken token)
        {
            return CreateAsync(container, key, type, expiresUtc, useDefaultTtl, null, null, token);
        }

        /// <summary>
        /// Create the row of a new structured value with labels and tags (an envelope replace); see the overload
        /// without them.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="type">Type (not String).</param>
        /// <param name="expiresUtc">Expiry, or null.</param>
        /// <param name="useDefaultTtl">Apply the container's default time to live when <paramref name="expiresUtc"/> is null.</param>
        /// <param name="labels">Labels, or null.</param>
        /// <param name="tags">Tags, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Row.</returns>
        internal async Task<Extent> CreateAsync(DataTypeContainer container, string key, ValueTypeEnum type, DateTime? expiresUtc, bool useDefaultTtl, List<string>? labels, Dictionary<string, string>? tags, CancellationToken token)
        {
            EnsureKeyLength(key);
            Container info = await RequireContainerAsync(container, token).ConfigureAwait(false);
            List<Extent> prior = await TombstoneKeyAsync(container, key, token).ConfigureAwait(false);
            long priorVersion = -1;
            foreach (Extent p in prior)
            {
                priorVersion = Math.Max(priorVersion, p.Version);
                ChangeRecord? record = Find(p.Id);
                if (record != null) record.Deleted = true;
                if (p.State != ExtentStateEnum.Noncurrent) DeferDestroy(p);
            }

            Extent extent = new Extent
            {
                ContainerId = container.Id,
                Key = key,
                ValueType = type,
                State = ExtentStateEnum.Active,
                Sha256 = String.Empty,
                StorageDriver = Engine.Storage.Type,
                CreatedUtc = DateTime.UtcNow,
                LastUpdateUtc = DateTime.UtcNow,
                ExpiresUtc = expiresUtc ?? (useDefaultTtl ? DefaultExpiry(info) : null)
            };
            if (labels != null) extent.Labels = new List<string>(labels);
            if (tags != null) extent.Tags = new Dictionary<string, string>(tags);
            extent.Version = PostgresqlExtentMethods.NextVersion(0, priorVersion);
            extent.VersionId = PostgresqlVersioning.NewVersionId(info.VersioningState);
            await PostgresqlExtentMethods.InsertExtentAsync(Connection, Transaction, extent, token).ConfigureAwait(false);
            AdjustCounters(container.Id, 1, 0);
            if (prior.Count == 0) _CreatedIds.Add(extent.Id);
            _CommandCreated.Add(extent.Id);
            return extent;
        }

        /// <summary>
        /// Record a change to a structured value's members; the version and counters are written once per command
        /// in <see cref="EndCommandAsync"/>, and a value left with no members is deleted then.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="extent">Row.</param>
        /// <param name="countDelta">Change in member count.</param>
        /// <param name="bytesDelta">Change in member bytes (<see cref="PostgresqlMemberBytes"/>).</param>
        /// <param name="command">Lowercase Redis event name for the <c>Modified</c> event, or null for none.</param>
        internal void Changed(DataTypeContainer container, Extent extent, long countDelta, long bytesDelta, string? command)
        {
            ChangeRecord record = Record(container, extent, countDelta, bytesDelta, command);
            PreparedChange? prepared = FindPrepared(extent.Id);
            if (prepared != null) prepared.ContentChanged = true;
            else if (!_CommandCreated.Contains(extent.Id)) record.Unprepared = true;
        }

        /// <summary>
        /// Record a change that is bookkeeping, not content (D10): field and member expiry (lazy, swept, or set by TTL
        /// commands), consumer group state, and encoding. It bumps the value's change counter and counters like
        /// <see cref="Changed"/> but changes the current version in place: no noncurrent version is kept for it, and
        /// no preparation is needed.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="extent">Row.</param>
        /// <param name="countDelta">Change in member count.</param>
        /// <param name="bytesDelta">Change in member bytes (<see cref="PostgresqlMemberBytes"/>).</param>
        /// <param name="command">Lowercase Redis event name for the <c>Modified</c> event, or null for none.</param>
        internal void ChangedInPlace(DataTypeContainer container, Extent extent, long countDelta, long bytesDelta, string? command)
        {
            Record(container, extent, countDelta, bytesDelta, command);
        }

        private ChangeRecord Record(DataTypeContainer container, Extent extent, long countDelta, long bytesDelta, string? command)
        {
            ChangeRecord? record = Find(extent.Id);
            if (record == null)
            {
                record = new ChangeRecord(container, extent);
                _Changes.Add(record);
            }
            record.CountDelta += countDelta;
            record.BytesDelta += bytesDelta;
            if (command != null)
            {
                if (record.Command != null && record.Command != command && IsMemberExpiryName(record.Command))
                {
                    // Lazy expiry ran before the command's own change: both are published, expiry first, as Redis does.
                    if (record.LeadCommands == null) record.LeadCommands = new List<string>();
                    record.LeadCommands.Add(record.Command);
                }
                record.Command = command;
                record.Geo = command.StartsWith("geo", StringComparison.Ordinal);
            }
            return record;
        }

        private static bool IsMemberExpiryName(string command)
        {
            return command == "hexpired" || command == "sexpired";
        }

        /// <summary>
        /// Mark a changed sorted set as written by a <c>GEO*</c> command whose event name is not a geo name
        /// (<c>GEOADD</c> publishes <c>zadd</c>), so its encoding hint becomes <c>geo</c>.
        /// </summary>
        /// <param name="extent">Row, already passed to <see cref="Changed"/>.</param>
        internal void MarkGeo(Extent extent)
        {
            ChangeRecord? record = Find(extent.Id);
            if (record != null) record.Geo = true;
        }

        /// <summary>
        /// A value's member count including this command's pending changes.
        /// </summary>
        /// <param name="extent">Row.</param>
        /// <returns>Count.</returns>
        internal long PendingCount(Extent extent)
        {
            ChangeRecord? record = Find(extent.Id);
            return extent.MemberCount + (record?.CountDelta ?? 0);
        }

        /// <summary>
        /// Delete a key in this transaction (any type): tombstone its row, release its container counters, and
        /// after commit destroy it (string file, member rows by cascade, snapshot file) and publish <c>Deleted</c>.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="extent">Row.</param>
        /// <param name="publish">Publish a <c>Deleted</c> event.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the row was active and is now tombstoned.</returns>
        internal Task<bool> DeleteAsync(DataTypeContainer container, Extent extent, bool publish, CancellationToken token)
        {
            return DeleteAsync(container, extent, publish, null, token);
        }

        /// <summary>
        /// Delete a key in this transaction (any type), naming the <c>Deleted</c> event.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="extent">Row.</param>
        /// <param name="publish">Publish a <c>Deleted</c> event.</param>
        /// <param name="command">Lowercase Redis event name for the <c>Deleted</c> event, or null for none.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the row was active and is now tombstoned.</returns>
        internal Task<bool> DeleteAsync(DataTypeContainer container, Extent extent, bool publish, string? command, CancellationToken token)
        {
            return DeleteAsync(container, extent, publish, command, true, token);
        }

        /// <summary>
        /// Delete a key in this transaction (any type), naming the <c>Deleted</c> event. In a versioned container
        /// (D2, D10) the current value becomes a noncurrent version (a structured value emptied by the command, or one
        /// the command already copied with <see cref="PrepareChangeAsync"/>, is tombstoned instead); a delete marker is
        /// added unless <paramref name="marker"/> is false (the key is about to get a new version, as the destination
        /// of <c>RENAME</c> does).
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="extent">Row.</param>
        /// <param name="publish">Publish a <c>Deleted</c> event.</param>
        /// <param name="command">Lowercase Redis event name for the <c>Deleted</c> event, or null for none.</param>
        /// <param name="marker">Versioned containers: add a delete marker.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the row was active and is now tombstoned or noncurrent.</returns>
        internal async Task<bool> DeleteAsync(DataTypeContainer container, Extent extent, bool publish, string? command, bool marker, CancellationToken token)
        {
            // FP6.8: without a marker the key gets another value at once, so the delete is a write of the file.
            await RequireShareAsync(extent, marker ? FileShareAccessEnum.Delete : FileShareAccessEnum.Write, token).ConfigureAwait(false);
            ChangeRecord? record = Find(extent.Id);
            if (record != null) record.Deleted = true;

            Container info = await RequireContainerAsync(container, token).ConfigureAwait(false);
            // One of several names of a live object (a hard link): only the name goes; the object stays under the others.
            if (extent.ValueType == ValueTypeEnum.String && extent.Posix != null && extent.Posix.LinkCount > 1 && !(extent.ExpiresUtc.HasValue && extent.ExpiresUtc.Value <= Now)
                && await PostgresqlExtentMethods.UnlinkLinkedNameAsync(Connection, Transaction, container.Id, extent.Key, token).ConfigureAwait(false) == true)
            {
                if (marker && PostgresqlVersioning.IsVersioned(info.VersioningState)) await AddDeleteMarkerAsync(container, extent.Key, token).ConfigureAwait(false);
                Engine.Cache.Get(container.Id)?.Remove(extent.Key);
                if (publish) QueueEvent(ObjectEventTypeEnum.Deleted, container, extent, command);
                return true;
            }

            if (PostgresqlVersioning.IsVersioned(info.VersioningState))
            {
                // D10: the current value is kept as a noncurrent version, unless the command emptied it (an empty
                // collection is no value) or already copied its pre-image (the copy is the version kept).
                PreparedChange? prepared = FindPrepared(extent.Id);
                bool copied = prepared != null && prepared.Copy != null;
                if (prepared != null)
                {
                    prepared.ContentChanged = true;
                    prepared.Deleted = true;
                }
                bool keep = !copied && !IsEmptied(extent);
                VersionRetireOutcome outcome = await PostgresqlVersioning.RetireAsync(
                    Connection, Transaction, container.Id, extent.Key, info.VersioningState, RetireScopeEnum.All, !marker, false, marker, keep, token).ConfigureAwait(false);
                RecordVersioning(outcome, info.VersioningState);
                if (outcome.ActiveCount == 0) return false;
                AdjustCounters(container.Id, -outcome.ActiveCount, -outcome.ActiveBytes);
                foreach (Extent reclaimed in outcome.AllReclaimed()) DeferDestroy(reclaimed);
                Engine.Cache.Get(container.Id)?.Remove(extent.Key);
                Extent removed = outcome.Retired.Count > 0 ? outcome.Retired[0] : outcome.ReclaimedCurrent[0];
                if (publish) QueueEvent(ObjectEventTypeEnum.Deleted, container, removed, command);
                return true;
            }

            Extent? tomb = null;
            await using (NpgsqlCommand cmd = Command(EngineQueries.TombstoneByIdReturning + PostgresqlExtentMethods.Columns + ";"))
            {
                cmd.Parameters.AddWithValue("id", extent.Id);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (await reader.ReadAsync(token).ConfigureAwait(false)) tomb = Converters.ReadExtent(reader);
                }
            }
            if (tomb == null) return false;

            AdjustCounters(container.Id, -1, -tomb.SizeBytes);
            DeferDestroy(tomb);
            if (publish) QueueEvent(ObjectEventTypeEnum.Deleted, container, tomb, command);
            return true;
        }

        /// <summary>
        /// Delete a key if it is live.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="publish">Publish a <c>Deleted</c> event.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when a live key was deleted.</returns>
        internal async Task<bool> DeleteKeyAsync(DataTypeContainer container, string key, bool publish, CancellationToken token)
        {
            Extent? extent = await GetAsync(container, key, token).ConfigureAwait(false);
            if (extent == null) return false;
            return await DeleteAsync(container, extent, publish, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Change a key's expiry in place (any type), writing the storage sidecar when the value has a file, and
        /// publish <c>ExpiryChanged</c>. A time at or before the command clock deletes the key at once, as Redis does.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="extent">Row.</param>
        /// <param name="expiresUtc">New expiry, or null to persist.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task SetExpiryAsync(DataTypeContainer container, Extent extent, DateTime? expiresUtc, CancellationToken token)
        {
            if (expiresUtc.HasValue && expiresUtc.Value <= Now)
            {
                await DeleteAsync(container, extent, true, token).ConfigureAwait(false);
                return;
            }

            await using (NpgsqlCommand cmd = Command(EngineQueries.SetExpiry))
            {
                cmd.Parameters.AddWithValue("id", extent.Id);
                cmd.Parameters.Add(new NpgsqlParameter("exp", NpgsqlDbType.TimestampTz) { Value = expiresUtc.HasValue ? Converters.AsUtc(expiresUtc.Value) : DBNull.Value });
                object? version = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                if (version is long v) extent.Version = v;
            }
            extent.ExpiresUtc = expiresUtc;

            if (!String.IsNullOrEmpty(extent.StorageLocation))
            {
                ExtentExpiryRecord record = new ExtentExpiryRecord { ExtentId = extent.Id, ExpiresUtc = expiresUtc, UpdatedUtc = DateTime.UtcNow };
                if (IsTransaction && !_StagedById.ContainsKey(extent.Id))
                {
                    // The file belongs to a committed row: nothing is written next to it until the transaction is about to
                    // commit, or an undone transaction would leave the expiry it did not keep.
                    if (!_ExpiryRecords.ContainsKey(extent.StorageLocation)) HoldMemory(_ExpiryRecordBytes);
                    _CommandExpiryRecords[extent.StorageLocation] = record;
                    _ExpiryDrivers[extent.StorageLocation] = extent.StorageDriver;
                }
                else
                {
                    await EnsureFileAsync(extent.Id, token).ConfigureAwait(false);
                    await Engine.Storage.For(extent).WriteExpiryRecordAsync(extent.StorageLocation, record, token).ConfigureAwait(false);
                }
            }
            if (extent.ValueType != ValueTypeEnum.String)
            {
                string id = extent.Id;
                AfterCommit(() => Engine.NotifySnapshotAsync(id));
            }
            QueueEvent(ObjectEventTypeEnum.ExpiryChanged, container, extent, null);
        }

        /// <summary>
        /// The container row (cached for the session).
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Row.</returns>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        internal async Task<Container> RequireContainerAsync(DataTypeContainer container, CancellationToken token)
        {
            if (!_Containers.TryGetValue(container.Id, out Container? row))
            {
                // On this session's connection: a second pooled connection while holding key locks could starve
                // the pool when many commands wait on one key.
                await using (NpgsqlCommand cmd = Command("SELECT " + PostgresqlContainerMethods.Columns + EngineQueries.ContainerByIdWhere))
                {
                    cmd.Parameters.AddWithValue("cid", container.Id);
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        row = await reader.ReadAsync(token).ConfigureAwait(false) ? Converters.ReadContainer(reader) : null;
                    }
                }
                _Containers[container.Id] = row;
            }
            if (row == null) throw new ContainerNotFoundException(container.Name);
            return row;
        }

        /// <summary>
        /// The expiry the container's default time to live gives a value created now, or null.
        /// </summary>
        /// <param name="container">Container row.</param>
        /// <returns>Expiry or null.</returns>
        internal DateTime? DefaultExpiry(Container container)
        {
            if (!container.DefaultTtlSeconds.HasValue) return null;
            return ObjectExpiry.AddSeconds(Now, container.DefaultTtlSeconds.Value);
        }

        /// <summary>
        /// Labels and tags of a row (strings carry them through in-place rewrites), with its user metadata and part layout, in one
        /// round trip.
        /// </summary>
        /// <param name="extent">Row; its lists are filled.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task LoadLabelsAndTagsAsync(Extent extent, CancellationToken token)
        {
            extent.Labels.Clear();
            extent.Tags.Clear();
            // User metadata and the part layout (S06), which a rewrite of the same bytes carries too.
            Dictionary<string, Extent> byId = new Dictionary<string, Extent>(StringComparer.Ordinal);
            byId[extent.Id] = extent;
            await using (NpgsqlBatch batch = new NpgsqlBatch(Connection, Transaction))
            {
                NpgsqlBatchCommand labels = new NpgsqlBatchCommand(StructuredValueQueries.Labels);
                labels.Parameters.AddWithValue("id", extent.Id);
                batch.BatchCommands.Add(labels);
                NpgsqlBatchCommand tags = new NpgsqlBatchCommand(StructuredValueQueries.Tags);
                tags.Parameters.AddWithValue("id", extent.Id);
                batch.BatchCommands.Add(tags);
                PostgresqlObjectAttributes.AddHydrate(batch, byId);
                await using (NpgsqlDataReader reader = await batch.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) extent.Labels.Add(reader.GetString(0));
                    await reader.NextResultAsync(token).ConfigureAwait(false);
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) extent.Tags[reader.GetString(0)] = reader.GetString(1);
                    await reader.NextResultAsync(token).ConfigureAwait(false);
                    await PostgresqlObjectAttributes.ReadHydratedAsync(reader, byId, token).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// Queue an event for publication after commit.
        /// </summary>
        /// <param name="type">Event type.</param>
        /// <param name="container">Container.</param>
        /// <param name="extent">Row the event is about.</param>
        /// <param name="command">Redis event name for <c>Modified</c>, or null.</param>
        /// <param name="reason">Event reason, or null.</param>
        internal void QueueEvent(ObjectEventTypeEnum type, DataTypeContainer container, Extent extent, string? command, string? reason = null)
        {
            HoldMemory(_EventBytes + (extent.Key.Length * 2L));
            ObjectEvent queued = NewEvent(type, container, extent, command, reason);
            queued.Created = (type == ObjectEventTypeEnum.Modified || type == ObjectEventTypeEnum.Written) && _CreatedIds.Remove(extent.Id);
            _CommandEvents.Add(queued);
        }

        /// <summary>
        /// Describe what happened to a key.
        /// </summary>
        /// <param name="type">Event type.</param>
        /// <param name="container">Container.</param>
        /// <param name="extent">Row.</param>
        /// <param name="command">Redis event name, or null.</param>
        /// <param name="reason">Event reason, or null.</param>
        /// <returns>Event.</returns>
        internal static ObjectEvent NewEvent(ObjectEventTypeEnum type, DataTypeContainer container, Extent extent, string? command, string? reason)
        {
            return new ObjectEvent
            {
                EventType = type,
                ContainerId = container.Id,
                ContainerName = container.Name,
                Key = extent.Key,
                ExtentId = extent.Id,
                ObjectId = extent.ObjectId > 0 ? extent.ObjectId : null,
                SizeBytes = extent.SizeBytes,
                ValueType = extent.ValueType,
                Command = command,
                Version = extent.Version,
                ExpiresUtc = extent.ExpiresUtc,
                Reason = reason,
                TimestampUtc = DateTime.UtcNow
            };
        }

        /// <summary>
        /// Name the <c>Written</c> event a string written in this command publishes after commit.
        /// </summary>
        /// <param name="extentId">Row the string was written to (from <see cref="WriteStringAsync"/>).</param>
        /// <param name="command">Redis event name.</param>
        /// <param name="reason">Event reason, or null.</param>
        internal void NameStringEvent(string extentId, string command, string? reason)
        {
            StagedObjectWrite? staged;
            if (!_StagedById.TryGetValue(extentId, out staged)) return;
            staged.Command = command;
            staged.Reason = reason;
        }

        /// <summary>
        /// Mark a value written in this command as created, so its event notifies <c>new</c> even when it replaced a
        /// key (Redis's <c>RESTORE ... REPLACE</c> deletes the old value and adds the new one).
        /// </summary>
        /// <param name="extentId">Row written in this command.</param>
        internal void MarkCreated(string extentId)
        {
            StagedObjectWrite? staged;
            if (_StagedById.TryGetValue(extentId, out staged))
            {
                staged.Created = true;
                return;
            }
            _CreatedIds.Add(extentId);
        }

        /// <summary>
        /// Run work after the transaction commits.
        /// </summary>
        /// <param name="action">Work.</param>
        internal void AfterCommit(Func<Task> action)
        {
            HoldMemory(_ActionBytes);
            _CommandAfterCommit.Add(action);
        }

        /// <summary>
        /// Run something once the transaction is committed, whatever becomes of the current command. Call between commands.
        /// </summary>
        /// <param name="action">Action.</param>
        internal void AfterTransaction(Func<Task> action)
        {
            _AfterCommit.Add(action);
        }

        #endregion

        #region Internal-Methods-Strings

        /// <summary>
        /// Read a string value's bytes: a value staged earlier in this transaction comes from memory; a committed
        /// one comes through the read service (cache and read lease), falling back to the extent file when a
        /// concurrent replace moved the key.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="extent">The string's row.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Bytes.</returns>
        internal async Task<byte[]> ReadStringAsync(DataTypeContainer container, Extent extent, CancellationToken token)
        {
            NoteRead(extent);
            if (_StagedById.TryGetValue(extent.Id, out StagedObjectWrite? staged) && !staged.IsSpilled) return staged.Payload;
            if (extent.SizeBytes == 0) return Array.Empty<byte>();

            // The cache when it holds this very extent; otherwise the extent file. No read lease is taken: engine
            // writers are serialized by the key lock this command holds, and a lease would need a second pooled
            // connection while holding the lock (pool starvation under contention).
            ContainerCache? cache = Engine.Cache.Get(container.Id);
            if (cache != null && cache.TryGet(extent.Key, out CachedObject? hit) && hit != null && String.Equals(hit.ExtentId, extent.Id, StringComparison.Ordinal))
            {
                return hit.Payload;
            }

            CommandBudget.Hold(extent.SizeBytes);
            if (extent.ContentForm != ContentFormEnum.Extent)
            {
                // A string a range write left inline or as a piece list (FP1, FP2.6) is read through its pieces.
                await using (ExtentPayloadStream assembled = await Engine.Content.OpenAsync(extent, null, null, true, token).ConfigureAwait(false))
                {
                    return await DrainAsync(assembled, extent.SizeBytes, token).ConfigureAwait(false);
                }
            }
            await using (ExtentPayloadStream payload = await Engine.Storage.For(extent).OpenReadAsync(extent.StorageLocation, false, token).ConfigureAwait(false))
            {
                return await DrainAsync(payload, extent.SizeBytes, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Add a <c>Modified</c> event published (in call order) right after a changed value's event (<c>HSETEX ... EX</c>
        /// notifies <c>hset</c> then <c>hexpire</c>). Call after <see cref="Changed"/> for the same row.
        /// </summary>
        /// <param name="extent">Row.</param>
        /// <param name="command">Redis event name.</param>
        internal void FollowChange(Extent extent, string command)
        {
            ChangeRecord? record = Find(extent.Id);
            if (record == null) return;
            if (record.FollowCommands == null) record.FollowCommands = new List<string>();
            record.FollowCommands.Add(command);
        }

        /// <summary>
        /// Publish an <c>ExpiryChanged</c> event right after a string write's <c>Written</c> event
        /// (<c>SET ... EX</c> notifies <c>set</c> then <c>expire</c>).
        /// </summary>
        /// <param name="written">The row <see cref="WriteStringAsync"/> returned.</param>
        /// <param name="expiryCommand">Redis event name.</param>
        internal void FollowWrite(Extent written, string expiryCommand)
        {
            if (_StagedById.TryGetValue(written.Id, out StagedObjectWrite? staged)) staged.ExpiryCommand = expiryCommand;
        }

        /// <summary>
        /// Write a string under a key in this transaction, replacing a value of any type: the extent file is
        /// written now, the row is inserted (and any prior row tombstoned) in the transaction, and after commit the
        /// cache is filled, <c>Written</c> is published, and the replaced extents are destroyed.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="value">Bytes.</param>
        /// <param name="expiresUtc">Expiry, or null for none.</param>
        /// <param name="carryFrom">A prior string whose content type, labels, tags, and metadata object carry over (an
        /// in-place change such as APPEND), or null for a fresh value.</param>
        /// <param name="encodingHint">Encoding hint stored on the row (<c>hyperloglog</c> for HyperLogLog values), or
        /// null.</param>
        /// <param name="command">Redis event name for the <c>Written</c> event, or null for a plain write.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The new row.</returns>
        /// <exception cref="CommandException">The value exceeds the string ceiling.</exception>
        internal async Task<Extent> WriteStringAsync(DataTypeContainer container, string key, byte[] value, DateTime? expiresUtc, Extent? carryFrom, string? encodingHint, string? command, CancellationToken token)
        {
            EnsureKeyLength(key);
            Container info = await RequireContainerAsync(container, token).ConfigureAwait(false);
            if (value.LongLength > Engine.MaxStringBytes) throw new CommandException(RedisErrors.StringTooLong);

            string? contentType = Constants.OctetStreamContentType;
            List<string>? labels = null;
            Dictionary<string, string>? tags = null;
            object? metadataObject = null;
            ObjectAttributes? attributes = null;
            string? etag = null;
            if (carryFrom != null && carryFrom.ValueType == ValueTypeEnum.String)
            {
                // FP3.12: content written to a symbolic link makes it an ordinary file, so the link's content type does not carry over.
                if (!String.Equals(carryFrom.ContentType, PostgresqlSymlinkSchema.SymlinkContentType, StringComparison.Ordinal)) contentType = carryFrom.ContentType;
                Extent carried = carryFrom;
                if (_StagedById.TryGetValue(carryFrom.Id, out StagedObjectWrite? prior))
                {
                    carried = prior.Extent;
                    labels = prior.Extent.Labels;
                    tags = prior.Extent.Tags;
                    metadataObject = prior.MetadataObject;
                }
                else
                {
                    await LoadLabelsAndTagsAsync(carryFrom, token).ConfigureAwait(false);
                    labels = carryFrom.Labels;
                    tags = carryFrom.Tags;
                    metadataObject = await PepperX.Core.Helpers.MetadataObjectCodec.ReadAsync(Engine.Storage.For(carryFrom), carryFrom, token).ConfigureAwait(false);
                }

                // S06: a rewrite of the same bytes under another key (RENAME, MOVE, COPY) keeps the user metadata,
                // content headers, checksum, part layout, and multipart ETag; an in-place change of the bytes (APPEND,
                // SETRANGE, INCR, ...) keeps only the user metadata and content headers, as it keeps labels and tags.
                if (carried.Attributes != null || carried.Etag != null)
                {
                    if (SameBytes(carried, value))
                    {
                        attributes = ObjectAttributes.CloneOrNull(carried.Attributes);
                        etag = carried.Etag;
                    }
                    else
                    {
                        attributes = ObjectAttributes.ForChangedPayload(carried.Attributes);
                    }
                }
            }

            // The intent row is written on a connection of its own: in a container without versions, the key's old rows are
            // retired on this one meanwhile, which takes one round trip less. A versioned key's rows are retired after it, as
            // they always were.
            Task<StagedObjectWrite> staging = Engine.Writes.StageWithoutFileAsync(info, key, value, contentType, labels, tags, metadataObject, expiresUtc, attributes, etag, token);
            List<Extent>? retired = null;
            if (!PostgresqlVersioning.IsVersioned(info.VersioningState))
            {
                try
                {
                    retired = await TombstoneKeyAsync(container, key, token).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    await AbandonUnusedAsync(staging).ConfigureAwait(false);
                    throw;
                }
            }

            StagedObjectWrite staged;
            try
            {
                staged = await staging.ConfigureAwait(false);
            }
            catch (ObjectTooLargeException)
            {
                // The key was checked above with its own error; what is left is the value or its carried metadata.
                throw new CommandException(RedisErrors.StringTooLong);
            }
            staged.Command = command;
            // A command of its own needs this file on disk to commit: write it now, while the statements below run. The
            // other files of a command that writes many (MSET) are written and flushed together at the end, and so are
            // those of a transaction, where a later command may replace the value first.
            if (!IsTransaction && _CommandStaged.Count == 0) StartFile(staged);
            _CommandStaged.Add(staged);
            _StagedById[staged.Extent.Id] = staged;
            HoldValue(staged);
            if (IsTransaction && !staged.IsHeld) await LimitUnspilledAsync(staged, token).ConfigureAwait(false);
            if (IsTransaction && staged.IsHeld && _EarlyFiles < _MostEarlyFiles)
            {
                // A script's string stays in memory until the commit, so its file can be written and flushed while the script
                // goes on, instead of at the commit, where the script would wait for it. One that the script replaces again is
                // removed before the commit (FlushStagedAsync).
                _EarlyFiles++;
                StartFile(staged);
            }

            List<Extent> prior2 = retired ?? await TombstoneKeyAsync(container, key, token).ConfigureAwait(false);
            staged.Created = prior2.Count == 0;
            long priorVersion = -1;
            foreach (Extent p in prior2)
            {
                priorVersion = Math.Max(priorVersion, p.Version);
                ChangeRecord? record = Find(p.Id);
                if (record != null) record.Deleted = true;
            }

            Extent extent = staged.Extent;
            extent.Version = PostgresqlExtentMethods.NextVersion(0, priorVersion);
            // A new version of the same object keeps its mode, owner, link count, and birth time, as a write by S3 or REST does.
            foreach (Extent p in prior2)
            {
                if (p.ValueType == ValueTypeEnum.String && p.ObjectId == extent.ObjectId) extent.InheritFrom(p);
            }
            extent.VersionId = PostgresqlVersioning.NewVersionId(info.VersioningState);
            extent.EncodingHint = encodingHint;
            extent.CommitReplaced = prior2.ConvertAll(p => p.Id);
            await PostgresqlExtentMethods.InsertExtentAsync(Connection, Transaction, extent, token).ConfigureAwait(false);
            // TombstoneKeyAsync already took the prior rows off the counters.
            AdjustCounters(container.Id, 1, extent.SizeBytes);

            List<Extent> replaced = new List<Extent>();
            foreach (Extent p in prior2)
            {
                // A string that became a noncurrent version (versioned containers) keeps its file.
                if (p.State == ExtentStateEnum.Noncurrent) continue;
                // One written earlier in this transaction is purged with it (FlushStagedAsync).
                if (IsTransaction && _CommandSuperseded.Contains(p.Id)) continue;
                if (p.ValueType == ValueTypeEnum.String && !IsHeldValue(p.Id))
                {
                    HoldRow(p);
                    replaced.Add(p);
                }
                else DeferDestroy(p);
            }
            Engine.Cache.Get(container.Id)?.Remove(key);
            AfterCommit(() =>
            {
                Engine.Writes.CompleteStaged(staged, replaced);
                return Task.CompletedTask;
            });
            return extent;
        }

        #endregion

        #region Private-Methods

        /// <summary>
        /// Remove the intent of a write that a failed command did not get to use, once it is recorded.
        /// </summary>
        private async Task AbandonUnusedAsync(Task<StagedObjectWrite> staging)
        {
            try
            {
                StagedObjectWrite unused = await staging.ConfigureAwait(false);
                await Engine.Writes.AbandonStagedAsync(unused).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Nothing was staged, or the janitor removes the intent.
            }
        }

        /// <summary>
        /// Whether a value is byte for byte the payload of a string row (its length and SHA-256 match).
        /// </summary>
        private static bool SameBytes(Extent row, byte[] value)
        {
            if (row.SizeBytes != value.LongLength || String.IsNullOrEmpty(row.Sha256)) return false;
            string sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(value)).ToLowerInvariant();
            return String.Equals(sha, row.Sha256, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Order one changed row's events before another's (<c>LMOVE</c> notifies the destination's push before the
        /// source's pop). Does nothing unless both rows have changes recorded.
        /// </summary>
        /// <param name="first">The row whose events come first.</param>
        /// <param name="second">The row whose events come after.</param>
        internal void ChangeBefore(Extent first, Extent second)
        {
            ChangeRecord? a = Find(first.Id);
            ChangeRecord? b = Find(second.Id);
            if (a == null || b == null || ReferenceEquals(a, b)) return;
            int ia = _Changes.IndexOf(a);
            int ib = _Changes.IndexOf(b);
            if (ia < ib) return;
            _Changes.RemoveAt(ia);
            _Changes.Insert(ib, a);
        }

        private PreparedChange? FindPrepared(string extentId)
        {
            PreparedChange? prepared;
            return _Prepared.TryGetValue(extentId, out prepared) ? prepared : null;
        }

        /// <summary>
        /// Whether a collection has no member left after this command's changes (Redis has no empty hash, list, set,
        /// sorted set, or vector set; such a value is removed, not kept as a version).
        /// </summary>
        private bool IsEmptied(Extent extent)
        {
            switch (extent.ValueType)
            {
                case ValueTypeEnum.Hash:
                case ValueTypeEnum.List:
                case ValueTypeEnum.Set:
                case ValueTypeEnum.SortedSet:
                case ValueTypeEnum.VectorSet:
                    return PendingCount(extent) <= 0;
                default:
                    return false;
            }
        }

        private async Task<StructuredValueCounters> TouchVersionedAsync(Extent extent, long countDelta, long bytesDelta, string versionId, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = Command(StructuredVersionQueries.TouchVersioned))
            {
                cmd.Parameters.AddWithValue("id", extent.Id);
                cmd.Parameters.AddWithValue("dc", countDelta);
                cmd.Parameters.AddWithValue("db", bytesDelta);
                cmd.Parameters.AddWithValue("vid", versionId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(token).ConfigureAwait(false)) throw new ConcurrentModificationException("The value of extent " + extent.Id + " was removed by a concurrent operation; retry the operation.");
                    extent.VersionId = versionId;
                    extent.VersionSequence = reader.GetInt64(3);
                    return new StructuredValueCounters(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2));
                }
            }
        }

        /// <summary>
        /// Settle the command's noncurrent copies (D10): a copy of a value the command did not change is dropped; a
        /// value changed in a suspended container became the key's <c>null</c> version, so the key's earlier
        /// noncurrent <c>null</c> version and <c>null</c> marker are replaced.
        /// </summary>
        private async Task SettlePreparedAsync(CancellationToken token)
        {
            if (_Prepared.Count == 0) return;
            foreach (PreparedChange prepared in _Prepared.Values)
            {
                if (prepared.Copy == null) continue;
                if (!prepared.ContentChanged)
                {
                    await using (NpgsqlCommand cmd = Command(StructuredVersionQueries.DiscardCopy))
                    {
                        cmd.Parameters.AddWithValue("id", prepared.Copy.Id);
                        await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                    }
                    AdjustVersionCounters(prepared.Container.Id, -1, -prepared.Copy.SizeBytes, 0);
                    continue;
                }

                ContainerVersioningStateEnum copiedIn = prepared.State;
                _CommandAfterCommit.Add(() => CountVersion(copiedIn));
                if (prepared.State != ContainerVersioningStateEnum.Suspended || prepared.Deleted) continue;
                VersionRetireOutcome outcome = new VersionRetireOutcome();
                await PostgresqlVersioning.ReplaceNullVersionsAsync(Connection, Transaction, prepared.Container.Id, prepared.Copy.Key, outcome, token).ConfigureAwait(false);
                long bytes = 0;
                foreach (Extent version in outcome.ReclaimedVersions)
                {
                    bytes += version.SizeBytes;
                    DeferDestroy(version);
                }
                AdjustVersionCounters(prepared.Container.Id, -outcome.ReclaimedVersions.Count, -bytes, -outcome.MarkersRemoved);
            }
            _Prepared.Clear();
        }

        /// <summary>
        /// FP6.8: note that the command reads a value's content.
        /// </summary>
        /// <param name="extent">Row.</param>
        internal void NoteRead(Extent extent)
        {
            if (ShareClient != null && PostgresqlShareModes.Denies(extent.ShareDenied, FileShareAccessEnum.Read)) _DeniedReads.Add(extent);
        }

        /// <summary>
        /// FP6.8: refuse an access that another client's open of the file does not share.
        /// </summary>
        /// <param name="extent">Row, read by this command.</param>
        /// <param name="access">The access.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ShareModeConflictException">An open does not share it.</exception>
        internal Task RequireShareAsync(Extent extent, FileShareAccessEnum access, CancellationToken token)
        {
            if (ShareClient == null || extent.ShareDenied == 0) return Task.CompletedTask;
            if (access != FileShareAccessEnum.Read) _DeniedChanged.Add(extent.Id);
            if (!PostgresqlShareModes.Denies(extent.ShareDenied, access)) return Task.CompletedTask;
            return PostgresqlShareModes.RequireAsync(Connection, Transaction, extent.ContainerId, extent.ObjectId, extent.Key, access, ShareClient, token);
        }

        // What the command changed is a write. What it read counts only for a value that it did not change: a write that has to read
        // first, such as APPEND, needs no more than a file client's write does.
        private async Task CheckSharesAsync(CancellationToken token)
        {
            if (ShareClient == null) return;
            foreach (ChangeRecord change in _Changes)
            {
                if (!change.Deleted) await RequireShareAsync(change.Extent, FileShareAccessEnum.Write, token).ConfigureAwait(false);
            }
            if (_DeniedReads.Count == 0) return;
            // Forgotten first: the transaction goes on after a refused command.
            List<Extent> reads = new List<Extent>(_DeniedReads);
            _DeniedReads.Clear();
            foreach (Extent read in reads)
            {
                if (!_DeniedChanged.Contains(read.Id)) await RequireShareAsync(read, FileShareAccessEnum.Read, token).ConfigureAwait(false);
            }
            _DeniedChanged.Clear();
        }

        private ChangeRecord? Find(string extentId)
        {
            foreach (ChangeRecord r in _Changes)
            {
                if (String.Equals(r.Extent.Id, extentId, StringComparison.Ordinal)) return r;
            }
            return null;
        }

        private void ClearCommand()
        {
            _Changes.Clear();
            _DeniedReads.Clear();
            _DeniedChanged.Clear();
            _SetPurges.Clear();
            _CounterDeltas.Clear();
            _CommandEvents.Clear();
            _CommandAfterCommit.Clear();
            _CommandTombs.Clear();
            _CommandSweeps.Clear();
            _CommandFlushedIndexes.Clear();
            _CommandStaged.Clear();
            _CommandSuperseded.Clear();
            _CreatedIds.Clear();
            _Prepared.Clear();
            _CommandCreated.Clear();
            _CommandLocks.Clear();
            _CommandExpiryRecords.Clear();
            _CommandHeld = 0;
            _Prefetched = null;
        }

        /// <summary>
        /// Note a change to a container's object and byte counters, applied once, just before the commit.
        /// </summary>
        private void AdjustCounters(string containerId, long objectDelta, long byteDelta)
        {
            long[] delta = CounterDelta(containerId);
            delta[0] += objectDelta;
            delta[1] += byteDelta;
        }

        /// <summary>
        /// Note a change to a container's versioning counters (noncurrent versions, their bytes, delete markers),
        /// applied with the object counters.
        /// </summary>
        private void AdjustVersionCounters(string containerId, long noncurrentDelta, long noncurrentBytesDelta, long markerDelta)
        {
            long[] delta = CounterDelta(containerId);
            delta[2] += noncurrentDelta;
            delta[3] += noncurrentBytesDelta;
            delta[4] += markerDelta;
        }

        private long[] CounterDelta(string containerId)
        {
            long[]? delta;
            if (!_CounterDeltas.TryGetValue(containerId, out delta))
            {
                delta = new long[5];
                _CounterDeltas[containerId] = delta;
            }
            return delta;
        }

        /// <summary>
        /// Apply the kept commands' counter changes, in container order, skipping those that net to zero. The update
        /// locks the container's row until commit, so it runs last and only when needed (M21: a SET overwriting a
        /// key took the row lock twice mid-command, and 50 writers to one container queued behind one another's
        /// commits, at under 1,000 SETs per second with a p99 of 400 ms).
        /// </summary>
        private async Task FlushCountersAsync(CancellationToken token)
        {
            foreach (KeyValuePair<string, long[]> kv in _KeptDeltas)
            {
                if (kv.Value[0] != 0 || kv.Value[1] != 0)
                    await PostgresqlExtentMethods.AdjustCountersAsync(Connection, Transaction, kv.Key, kv.Value[0], kv.Value[1], token).ConfigureAwait(false);
                await PostgresqlVersioning.AdjustCountersAsync(Connection, Transaction, kv.Key, kv.Value[2], kv.Value[3], kv.Value[4], token).ConfigureAwait(false);
            }
            _KeptDeltas.Clear();
        }

        /// <summary>
        /// Whether this transaction wrote a string: its extent file may not be on disk yet, and names the key it was written under.
        /// </summary>
        /// <param name="extent">Row.</param>
        /// <returns>True when it was written here.</returns>
        internal bool IsStaged(Extent extent)
        {
            return _StagedById.ContainsKey(extent.Id);
        }

        /// <summary>
        /// Move a string to another key of its container without versions (RENAME): the row, and with it the object, its content, and
        /// its attributes, takes the key in one update, and a value at the destination goes. Of a file with several names (hard links) the
        /// one name moves, and the others stay.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="source">Row, not written by this transaction.</param>
        /// <param name="destinationKey">New key.</param>
        /// <param name="destination">Live row at the new key, or null.</param>
        /// <param name="fromCommand">Redis event name for the <c>Deleted</c> event.</param>
        /// <param name="toCommand">Redis event name for the <c>Written</c> event.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task MoveStringAsync(DataTypeContainer container, Extent source, string destinationKey, Extent? destination, string fromCommand, string toCommand, CancellationToken token)
        {
            string sourceKey = source.Key;
            long version = source.Version + 1;
            List<string> replaced = new List<string>();
            if (destination != null)
            {
                replaced.Add(destination.Id);
                version = Math.Max(version, destination.Version + 1);
                await DeleteAsync(container, destination, false, token).ConfigureAwait(false);
                await ReleaseLinkNameAsync(container, destination, token).ConfigureAwait(false);
            }
            else
            {
                // A value that has expired but was not swept yet still holds the key.
                foreach (Extent p in await SupersedeKeyAsync(container, destinationKey, token).ConfigureAwait(false))
                {
                    version = Math.Max(version, p.Version + 1);
                    replaced.Add(p.Id);
                }
            }
            QueueEvent(ObjectEventTypeEnum.Deleted, container, source, fromCommand);
            if (source.Posix != null && source.Posix.LinkCount > 1 && source.ObjectId > 0)
            {
                // One more name, then one less: the object is never without one.
                await using (NpgsqlCommand cmd = Command("SELECT set_config('pepperx.ns_link', 'on', true); " +
                    "SELECT pepperx_entry_create(@cid, @key, @oid, 1::smallint, false); SELECT set_config('pepperx.ns_link', 'off', true); SELECT pepperx_fs_unlink_name(@cid, @from);"))
                {
                    cmd.Parameters.Add(PostgresqlKeys.Param("from", sourceKey));
                    cmd.Parameters.AddWithValue("cid", container.Id);
                    cmd.Parameters.Add(PostgresqlKeys.Param("key", destinationKey));
                    cmd.Parameters.AddWithValue("oid", source.ObjectId);
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
                await PostgresqlExtentMethods.PruneFolderOfAsync(Connection, Transaction, container.Id, sourceKey, token).ConfigureAwait(false);
            }
            else await using (NpgsqlCommand cmd = Command(EngineQueries.MoveRow))
            {
                cmd.Parameters.AddWithValue("id", source.Id);
                cmd.Parameters.AddWithValue("dcid", container.Id);
                cmd.Parameters.Add(PostgresqlKeys.Param("dkey", destinationKey));
                cmd.Parameters.AddWithValue("ver", version);
                if (await cmd.ExecuteScalarAsync(token).ConfigureAwait(false) is long moved) source.Version = moved;
            }
            if (replaced.Count > 0)
            {
                await using (NpgsqlCommand cmd = Command("SELECT pepperx_manifest_wait(@ids::varchar[], (SELECT object_id FROM extents WHERE id = @id), false);"))
                {
                    cmd.Parameters.AddWithValue("ids", replaced.ToArray());
                    cmd.Parameters.AddWithValue("id", source.Id);
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }
            source.Key = destinationKey;
            if (String.Equals(source.ContentType, PostgresqlSymlinkSchema.SymlinkContentType, StringComparison.Ordinal))
            {
                // The entry was made again as a file's; a symbolic link stays one.
                byte[] target = await ReadStringAsync(container, source, token).ConfigureAwait(false);
                await using (NpgsqlCommand cmd = Command("SELECT pepperx_fs_mark_symlink(@cid, @key, @target);"))
                {
                    cmd.Parameters.AddWithValue("cid", container.Id);
                    cmd.Parameters.Add(PostgresqlKeys.Param("key", destinationKey));
                    cmd.Parameters.AddWithValue("target", target);
                    await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                }
            }
            DropCached(container.Id, sourceKey, destinationKey);
            AfterCommit(() =>
            {
                DropCached(container.Id, sourceKey, destinationKey);
                return Task.CompletedTask;
            });
            QueueEvent(ObjectEventTypeEnum.Written, container, source, toCommand);
        }

        /// <summary>
        /// Let another object take the name of a symbolic link that this transaction deleted: the entry of a deleted object stays until
        /// the commit, and only a link's refuses to be taken over.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="deleted">The deleted row.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task ReleaseLinkNameAsync(DataTypeContainer container, Extent deleted, CancellationToken token)
        {
            if (!String.Equals(deleted.ContentType, PostgresqlSymlinkSchema.SymlinkContentType, StringComparison.Ordinal)) return;
            await using (NpgsqlCommand cmd = Command("UPDATE entries SET kind = 1, symlink_target = NULL WHERE entry_id = pepperx_entry_at(@cid, @key) AND kind = 3;"))
            {
                cmd.Parameters.AddWithValue("cid", container.Id);
                cmd.Parameters.Add(PostgresqlKeys.Param("key", deleted.Key));
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        private void DropCached(string containerId, string first, string second)
        {
            ContainerCache? cache = Engine.Cache.Get(containerId);
            cache?.Remove(first);
            cache?.Remove(second);
        }

        /// <summary>
        /// Supersede a key's current value ahead of a new value (versioned containers keep a string as a noncurrent
        /// version; everything else is tombstoned and destroyed after commit). Returns the superseded rows.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Superseded rows (state <c>Noncurrent</c> or <c>Deleting</c>).</returns>
        internal async Task<List<Extent>> SupersedeKeyAsync(DataTypeContainer container, string key, CancellationToken token)
        {
            List<Extent> prior = await TombstoneKeyAsync(container, key, token).ConfigureAwait(false);
            foreach (Extent p in prior)
            {
                ChangeRecord? record = Find(p.Id);
                if (record != null) record.Deleted = true;
                if (p.State != ExtentStateEnum.Noncurrent) DeferDestroy(p);
            }

            return prior;
        }

        /// <summary>
        /// Note the indexes that a flush in this transaction drops. They go just before the commit, or at the next <c>FT.*</c> command.
        /// </summary>
        /// <param name="containerId">Container id.</param>
        /// <param name="ids">Index ids.</param>
        internal void NoteFlushedIndexes(string containerId, List<string> ids)
        {
            if (ids.Count > 0) _CommandFlushedIndexes[containerId] = ids;
        }

        /// <summary>
        /// Take over the dropping of the indexes that a flush in this transaction left.
        /// </summary>
        /// <param name="containerId">Container id.</param>
        /// <returns>Index ids, or null when there are none.</returns>
        internal IReadOnlyCollection<string>? TakeFlushedIndexes(string containerId)
        {
            HashSet<string>? ids;
            if (!_FlushedIndexes.TryGetValue(containerId, out ids)) return null;
            _FlushedIndexes.Remove(containerId);
            return ids;
        }

        /// <summary>
        /// Add a delete marker for a key that no longer has a current value (the source of a structured
        /// <c>RENAME</c> or <c>MOVE</c> in a versioned container). Does nothing in an unversioned container.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task AddDeleteMarkerAsync(DataTypeContainer container, string key, CancellationToken token)
        {
            Container info = await RequireContainerAsync(container, token).ConfigureAwait(false);
            if (!PostgresqlVersioning.IsVersioned(info.VersioningState)) return;
            VersionRetireOutcome outcome = await PostgresqlVersioning.RetireAsync(
                Connection, Transaction, container.Id, key, info.VersioningState, RetireScopeEnum.All, false, true, false, token).ConfigureAwait(false);
            RecordVersioning(outcome, info.VersioningState);
            if (outcome.ActiveCount > 0) AdjustCounters(container.Id, -outcome.ActiveCount, -outcome.ActiveBytes);
            foreach (Extent reclaimed in outcome.AllReclaimed()) DeferDestroy(reclaimed);
        }

        /// <summary>
        /// Whether a container keeps versions (enabled or suspended).
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when versioned.</returns>
        internal async Task<bool> IsVersionedAsync(DataTypeContainer container, CancellationToken token)
        {
            Container info = await RequireContainerAsync(container, token).ConfigureAwait(false);
            return PostgresqlVersioning.IsVersioned(info.VersioningState);
        }

        /// <summary>
        /// The version ID a new version written in a container now gets.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Version ID.</returns>
        internal async Task<string> NewVersionIdAsync(DataTypeContainer container, CancellationToken token)
        {
            Container info = await RequireContainerAsync(container, token).ConfigureAwait(false);
            return PostgresqlVersioning.NewVersionId(info.VersioningState);
        }

        private async Task<List<Extent>> TombstoneKeyAsync(DataTypeContainer container, string key, CancellationToken token)
        {
            Container info = await RequireContainerAsync(container, token).ConfigureAwait(false);
            if (PostgresqlVersioning.IsVersioned(info.VersioningState))
            {
                // Versioned (V1, D10): a current value, string or structured, becomes a noncurrent version; a replaced
                // null version is tombstoned; an expired current value leaves a delete marker first (lazy expiry, D2).
                VersionRetireOutcome outcome = await PostgresqlVersioning.RetireAsync(
                    Connection, Transaction, container.Id, key, info.VersioningState, RetireScopeEnum.All, true, false, false, token).ConfigureAwait(false);
                RecordVersioning(outcome, info.VersioningState);
                foreach (Extent version in outcome.ReclaimedVersions) DeferDestroy(version);
                List<Extent> superseded = new List<Extent>(outcome.Retired);
                superseded.AddRange(outcome.ReclaimedCurrent);
                foreach (Extent p in superseded)
                {
                    await RequireShareAsync(p, FileShareAccessEnum.Write, token).ConfigureAwait(false);
                    if (p.ExpiresUtc.HasValue && p.ExpiresUtc.Value <= Now) QueueEvent(ObjectEventTypeEnum.Expired, container, p, null);
                    if (outcome.Marker != null) p.Version = Math.Max(p.Version, outcome.Marker.Version);
                }
                if (outcome.ActiveCount > 0) AdjustCounters(container.Id, -outcome.ActiveCount, -outcome.ActiveBytes);
                return superseded;
            }

            List<Extent> prior = new List<Extent>();
            await using (NpgsqlCommand cmd = Command(EngineQueries.TombstoneKeyReturning + PostgresqlExtentMethods.KeyedColumns + PostgresqlShareModes.Denied + ";"))
            {
                cmd.Parameters.AddWithValue("cid", container.Id);
                cmd.Parameters.Add(PostgresqlKeys.Param("key", key));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) prior.Add(Converters.ReadExtent(reader));
                }
            }

            long bytes = 0;
            foreach (Extent p in prior)
            {
                await RequireShareAsync(p, FileShareAccessEnum.Write, token).ConfigureAwait(false);
                bytes += p.SizeBytes;
                // A row already expired at the command clock was invisible; retiring it here is its expiry.
                if (p.ExpiresUtc.HasValue && p.ExpiresUtc.Value <= Now) QueueEvent(ObjectEventTypeEnum.Expired, container, p, null);
            }
            if (prior.Count > 0) AdjustCounters(container.Id, -prior.Count, -bytes);
            foreach (Extent p in prior)
            {
                if (IsTransaction && _StagedById.ContainsKey(p.Id)) _CommandSuperseded.Add(p.Id);
            }
            return prior;
        }

        /// <summary>
        /// Count a retire's version and delete marker once the transaction commits.
        /// </summary>
        private void RecordVersioning(VersionRetireOutcome outcome, ContainerVersioningStateEnum state)
        {
            if (outcome.Retired.Count == 0 && outcome.Marker == null) return;
            foreach (Extent version in outcome.Retired) HoldRow(version);
            AfterCommit(() =>
            {
                PostgresqlVersioning.Record(outcome, state);
                return Task.CompletedTask;
            });
        }

        private static Task CountVersion(ContainerVersioningStateEnum state)
        {
            PepperX.Core.Telemetry.PepperXTelemetry.RecordVersioning(VersioningTelemetryKindEnum.VersionCreated, 1, state);
            return Task.CompletedTask;
        }

        /// <summary>
        /// Destroy a tombstoned row's value after the commit. A string that a script of this transaction wrote is purged with the
        /// transaction instead, and its file never written.
        /// </summary>
        /// <param name="tomb">Row.</param>
        internal void DeferDestroy(Extent tomb)
        {
            if (tomb.ValueType == ValueTypeEnum.String) Engine.Cache.Get(tomb.ContainerId)?.Remove(tomb.Key);
            if (tomb.ValueType == ValueTypeEnum.VectorSet) VectorGraphs.Drop(tomb.Id);
            if (IsTransaction && _StagedById.ContainsKey(tomb.Id))
            {
                _CommandSuperseded.Add(tomb.Id);
                return;
            }
            if (_Tombs.Count + _CommandTombs.Count >= _MostTombs)
            {
                DeferSweep(tomb.ContainerId);
                return;
            }
            HoldRow(tomb);
            _CommandTombs.Add(tomb);
        }

        /// <summary>
        /// Destroy the deleted rows of a container in the background once the transaction commits. Nothing has to be kept of them.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        internal void DeferSweep(string containerId)
        {
            _CommandSweeps.Add(containerId);
        }

        /// <summary>
        /// Identifiers of the strings that this transaction has written to a container and that have no row in the database that others
        /// could know.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <returns>Identifiers.</returns>
        internal List<string> StagedIn(string containerId)
        {
            List<string> ids = new List<string>();
            foreach (KeyValuePair<string, StagedObjectWrite> pair in _StagedById)
            {
                if (String.Equals(pair.Value.Extent.ContainerId, containerId, StringComparison.Ordinal) && !_Superseded.Contains(pair.Key)) ids.Add(pair.Key);
            }
            return ids;
        }

        /// <summary>
        /// Run a query now and handle its rows once the transaction commits, in the order of its commands. PostgreSQL keeps the rows
        /// until then, on disk when there are many, and what others do after the commit does not change them. They go with the
        /// connection: when that ends, the query runs again for the rows that are left.
        /// </summary>
        /// <param name="query">Fills in a command. It gets the text that has to come before the query. Called again, it has to ask only for
        /// rows behind the last one that was handled.</param>
        /// <param name="handle">Takes one row.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task ReadBackAsync(Action<NpgsqlCommand, string> query, Action<NpgsqlDataReader> handle, CancellationToken token)
        {
            string name = "pepperx_" + (++_ReadBacks).ToString(CultureInfo.InvariantCulture);
            await using (NpgsqlCommand cmd = Command(String.Empty))
            {
                query(cmd, "DECLARE " + name + " NO SCROLL CURSOR WITH HOLD FOR ");
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
            AfterCommit(async () =>
            {
                long start = Stopwatch.GetTimestamp();
                int pause = 50;
                bool isHeld = true;
                while (true)
                {
                    try
                    {
                        if (isHeld) await FetchAsync(name, handle).ConfigureAwait(false);
                        else await QueryAgainAsync(query, handle).ConfigureAwait(false);
                        return;
                    }
                    catch (Exception ex) when (Stopwatch.GetElapsedTime(start) < _ReadBackPatience)
                    {
                        isHeld = false;
                        Engine.LogDebug("reading rows again after " + ex.Message);
                    }
                    await Task.Delay(pause).ConfigureAwait(false);
                    pause = Math.Min(pause * 2, 2000);
                }
            });
        }

        private async Task FetchAsync(string cursor, Action<NpgsqlDataReader> handle)
        {
            bool any = true;
            while (any)
            {
                any = false;
                await using (NpgsqlCommand cmd = new NpgsqlCommand("FETCH " + _ReadBackRows.ToString(CultureInfo.InvariantCulture) + " FROM " + cursor + ";", _Connection))
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(CancellationToken.None).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(CancellationToken.None).ConfigureAwait(false))
                    {
                        any = true;
                        handle(reader);
                    }
                }
            }
            await using (NpgsqlCommand cmd = new NpgsqlCommand("CLOSE " + cursor + ";", _Connection))
            {
                await cmd.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }

        private async Task QueryAgainAsync(Action<NpgsqlCommand, string> query, Action<NpgsqlDataReader> handle)
        {
            await using (NpgsqlConnection connection = await Engine.Pg.DataSource.OpenConnectionAsync(CancellationToken.None).ConfigureAwait(false))
            await using (NpgsqlCommand cmd = new NpgsqlCommand(String.Empty, connection))
            {
                query(cmd, String.Empty);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(CancellationToken.None).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(CancellationToken.None).ConfigureAwait(false)) handle(reader);
                }
            }
        }

        /// <summary>
        /// Count a row that is kept until the commit for the memory of the script that runs.
        /// </summary>
        /// <param name="row">Row.</param>
        internal void HoldRow(Extent row)
        {
            HoldMemory(_RowBytes + (row.Key.Length * 2L));
        }

        /// <summary>
        /// Stop the script that runs when it has not this much memory left. For a command that builds a value far larger than
        /// its arguments, before it does so.
        /// </summary>
        /// <param name="bytes">Bytes.</param>
        internal void RequireMemory(long bytes)
        {
            if (!RunsScript || Memory == null) return;
            Memory.Add(bytes);
            Memory.Release(bytes);
        }

        // Until the transaction ends, or the current command is undone.
        private void HoldMemory(long bytes)
        {
            if (!RunsScript || Memory == null) return;
            _CommandHeld += bytes;
            Memory.Add(bytes);
        }

        private void HoldValue(StagedObjectWrite staged)
        {
            if (!RunsScript || Memory == null) return;
            HoldMemory(_StagedBytes + (staged.Extent.Key.Length * 2L) + AttributeBytes(staged.Extent));
            staged.IsHeld = true;
            // RENAME and COPY share the bytes of a value that this transaction wrote.
            _HeldPayloads.TryGetValue(staged.Payload, out int uses);
            _HeldPayloads[staged.Payload] = uses + 1;
            Memory.Add((uses == 0 ? staged.Payload.LongLength : 0) + (staged.MetadataBytes * _MetadataFactor));
        }

        private void ReleaseValue(StagedObjectWrite staged)
        {
            staged.IsHeld = false;
            int uses = _HeldPayloads[staged.Payload] - 1;
            if (uses > 0) _HeldPayloads[staged.Payload] = uses;
            else _HeldPayloads.Remove(staged.Payload);
            Memory!.Release((uses == 0 ? staged.Payload.LongLength : 0) + (staged.MetadataBytes * _MetadataFactor));
        }

        // A small command can make a large value (SETRANGE, SETBIT, APPEND, COPY), and a transaction any number of them. A script is
        // stopped at its limit instead. The newest value stays in memory: the next command often changes it again.
        private async Task LimitUnspilledAsync(StagedObjectWrite staged, CancellationToken token)
        {
            staged.Unspilled = _Unspilled.AddLast(staged);
            _UnspilledBytes += staged.Payload.LongLength;
            while (_UnspilledBytes > _MostUnspilledBytes && _Unspilled.Count > 1)
            {
                StagedObjectWrite oldest = _Unspilled.First!.Value;
                ForgetUnspilled(oldest);
                await oldest.SpillAsync(token).ConfigureAwait(false);
            }
        }

        private void ForgetUnspilled(StagedObjectWrite staged)
        {
            if (staged.Unspilled == null) return;
            _Unspilled.Remove(staged.Unspilled);
            staged.Unspilled = null;
            _UnspilledBytes -= staged.Payload.LongLength;
        }

        private bool IsHeldValue(string extentId)
        {
            return _StagedById.TryGetValue(extentId, out StagedObjectWrite? staged) && staged.IsHeld;
        }

        private static long AttributeBytes(Extent row)
        {
            long bytes = 0;
            foreach (string label in row.Labels) bytes += 64 + (label.Length * 2L);
            foreach (KeyValuePair<string, string> tag in row.Tags) bytes += 128 + ((tag.Key.Length + tag.Value.Length) * 2L);
            ObjectAttributes? attributes = row.Attributes;
            if (attributes == null) return bytes;
            // The rest has fixed limits of a few thousand characters.
            bytes += 1024;
            if (attributes.UserMetadata != null)
            {
                foreach (KeyValuePair<string, string> pair in attributes.UserMetadata) bytes += 128 + ((pair.Key.Length + pair.Value.Length) * 2L);
            }
            if (attributes.PartSizes != null) bytes += attributes.PartSizes.Count * 8L;
            if (attributes.PartChecksums != null)
            {
                foreach (string checksum in attributes.PartChecksums) bytes += 32 + (checksum.Length * 2L);
            }
            return bytes;
        }

        private static async Task<byte[]> DrainAsync(Stream source, long expectedLength, CancellationToken token)
        {
            using (MemoryStream ms = new MemoryStream(expectedLength > 0 && expectedLength < Int32.MaxValue ? (int)expectedLength : 0))
            {
                await source.CopyToAsync(ms, token).ConfigureAwait(false);
                // Usually the length is right, and a copy would double the memory of a long value.
                return ms.TryGetBuffer(out ArraySegment<byte> content) && content.Offset == 0 && content.Count == content.Array!.Length ? content.Array : ms.ToArray();
            }
        }

        #endregion

        #region Private-Classes

        /// <summary>
        /// Set members one command's lookups removed because they had expired, not yet notified.
        /// </summary>
        private sealed class SetExpiryPurge
        {
            internal SetExpiryPurge(DataTypeContainer container, Extent extent)
            {
                Container = container;
                Extent = extent;
            }

            internal DataTypeContainer Container { get; }

            internal Extent Extent { get; set; }

            internal HashSet<byte[]> Pending { get; } = new HashSet<byte[]>(PepperX.Core.DataTypes.ByteOrder.Instance);

            internal bool Emptied { get; set; }
        }

        /// <summary>
        /// A structured value prepared for a content change in this command (D10).
        /// </summary>
        private sealed class PreparedChange
        {
            internal PreparedChange(DataTypeContainer container, Extent extent, ContainerVersioningStateEnum state)
            {
                Container = container;
                Extent = extent;
                State = state;
            }

            internal DataTypeContainer Container { get; }

            internal Extent Extent { get; }

            internal ContainerVersioningStateEnum State { get; }

            /// <summary>The noncurrent copy of the pre-image, or null when the value is changed in place.</summary>
            internal Extent? Copy { get; set; }

            internal bool ContentChanged { get; set; }

            internal bool Deleted { get; set; }
        }

        private sealed class ChangeRecord
        {
            internal DataTypeContainer Container { get; }

            internal Extent Extent { get; }

            internal long CountDelta { get; set; }

            internal long BytesDelta { get; set; }

            internal string? Command { get; set; }

            internal List<string>? FollowCommands { get; set; }

            internal List<string>? LeadCommands { get; set; }

            internal bool Deleted { get; set; }

            internal bool Geo { get; set; }

            internal bool Unprepared { get; set; }

            internal ChangeRecord(DataTypeContainer container, Extent extent)
            {
                Container = container;
                Extent = extent;
            }
        }

        #endregion
    }
}
