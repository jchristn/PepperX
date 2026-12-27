namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Data;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Caching;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Events;
    using PepperX.Core.Models;
    using PepperX.Core.Telemetry;
    using PepperX.Core.Scripting;
    using PepperX.Core.Scripting.Host;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;
    using SyslogLogging;

    /// <summary>
    /// The Durable-mode data-type engine (D5, D6, D8): every operation runs in one PostgreSQL transaction holding the
    /// transaction-scoped advisory locks of its keys, taken in ascending lock order. Structured values live in the
    /// member tables of migration 7 and change in place (D11); strings keep their extent files, checksums, cache, and
    /// read leases, written through <see cref="ObjectWriteService.StageAsync(PepperX.Core.Models.Container, string, byte[], string?, System.Collections.Generic.List{string}?, System.Collections.Generic.Dictionary{string, string}?, object?, System.DateTime?, bool, System.Threading.CancellationToken)"/> with the row committed in the same
    /// transaction. Events are published once, after commit (§3.5 P4), and every changed structured value is handed
    /// to the snapshot writer (D7). <see cref="TransactionExecuteAsync"/> runs a whole queue in one transaction (D10).
    /// <para>
    /// The operations are split by family across partial files in <c>Database/Postgresql/Engine/</c>. This type is
    /// thread-safe; each call uses its own connection.
    /// </para>
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine : IDataTypeEngine
    {
        #region Public-Members

        /// <inheritdoc/>
        public ServerModeEnum Mode => ServerModeEnum.Durable;

        /// <inheritdoc/>
        public PepperX.Core.FileState.CachingGrantService? CachingGrants => Pg.CachingGrants;

        /// <summary>
        /// How many times a command is retried when PostgreSQL reports a transient conflict (a unique-index race
        /// with a concurrent non-engine writer, a deadlock, or a serialization failure). Default 3, minimum 0.
        /// </summary>
        public int ConflictRetries
        {
            get
            {
                return _ConflictRetries;
            }
            set
            {
                _ConflictRetries = Math.Max(0, value);
            }
        }

        /// <summary>
        /// How many entries from a stream's head <c>XINFO STREAM</c> reads to lay out its nodes under the live
        /// <c>stream-node-max-entries</c>: a stream up to this length reports Redis's exact <c>radix-tree-keys</c>,
        /// a longer one an extrapolation from its head. Default 10,000, minimum 1.
        /// </summary>
        public int StreamInfoNodeSampleEntries
        {
            get
            {
                return _StreamInfoNodeSampleEntries;
            }
            set
            {
                _StreamInfoNodeSampleEntries = Math.Max(1, value);
            }
        }

        /// <summary>
        /// How many scripts this node runs at once. By default one for each processor; never more than a quarter of
        /// <c>Database.MaxPoolSize</c>, because each script holds a connection for its whole run.
        /// </summary>
        public ScriptSlots ScriptSlots { get; }

        #endregion

        #region Internal-Members

        /// <summary>The PostgreSQL driver.</summary>
        internal PostgresqlMetadataDatabaseDriver Pg { get; }

        /// <summary>Extent storage.</summary>
        internal IExtentStorageDriver Storage { get; }

        /// <summary>String writes.</summary>
        internal ObjectWriteService Writes { get; }

        /// <summary>Reads of a string stored inline or as a piece list (FP1, FP2.6).</summary>
        internal ContentResolver Content { get; }

        /// <summary>String reads.</summary>
        internal ObjectReadService Reads { get; }

        /// <summary>Tombstone destruction.</summary>
        internal ObjectDeleteService Deletes { get; }

        /// <summary>Container caches.</summary>
        internal ContainerCacheManager Cache { get; }

        /// <summary>The string ceiling: the smaller of <c>Storage.MaxObjectBytes</c> and Redis's 512 MiB.</summary>
        internal long MaxStringBytes { get; }

        /// <summary>The key ceiling in bytes, <c>Storage.MaxKeyBytes</c> (read live), for every key-creating and renaming path (M24-05).</summary>
        internal int MaxKeyBytes => _Settings.Storage.MaxKeyBytes;

        /// <summary>
        /// Test hook: runs after a single command's body and bookkeeping, just before its transaction commits, with
        /// the command's connection (fault injection and connection-drop tests). Null in production.
        /// </summary>
        internal Func<NpgsqlConnection, CancellationToken, Task>? BeforeCommitHook { get; set; }

        /// <summary>
        /// Test hook (D10): when true, a command that changes a structured value's content in a versioned container
        /// without first calling <see cref="PostgresqlEngineSession.PrepareChangeAsync"/> fails with
        /// <see cref="InvalidOperationException"/> and rolls back, so a call site that would lose a version is found.
        /// False in production.
        /// </summary>
        internal bool StrictVersionChecks { get; set; }

        #endregion

        #region Private-Members

        private static readonly AsyncLocal<PostgresqlEngineSession?> _Ambient = new AsyncLocal<PostgresqlEngineSession?>();
        private const string _UniqueViolation = "23505";
        private const string _ForeignKeyViolation = "23503";
        private const string _DeadlockDetected = "40P01";
        private const string _LockNotAvailable = "55P03";
        private const int _UnlockedRetries = 100;
        private const int _SerialRetries = 10;
        private const string _SerializationFailure = "40001";
        private const string _OutOfSharedMemory = "53200";
        private const string _ScriptConflict = "ERR the script could not run because of conflicting transactions; retry";
        private const string _ScriptTooManyKeys = "ERR the script locked more keys than PostgreSQL has room for; use fewer keys in one script, or raise max_locks_per_transaction";
        private const long _RedisMaxStringBytes = 512L * 1024 * 1024;
        private readonly ScriptLockShare _ScriptLocks = new ScriptLockShare();
        private readonly string _Header = "[PostgresqlDataTypeEngine] ";
        private readonly ObjectEventBus? _Events;
        private readonly StructuredSnapshotWriter? _Snapshots;
        private readonly LoggingModule? _Logging;
        private readonly PepperXSettings _Settings;
        private int _ConflictRetries = 3;
        private int _StreamInfoNodeSampleEntries = 10000;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the Durable engine over a node's drivers and services.
        /// </summary>
        /// <param name="db">PostgreSQL metadata driver (initialized).</param>
        /// <param name="storage">Extent storage driver.</param>
        /// <param name="settings">Application settings.</param>
        /// <param name="writes">Write service (string files).</param>
        /// <param name="reads">Read service (string reads with cache and leases).</param>
        /// <param name="deletes">Delete service (tombstone destruction).</param>
        /// <param name="cache">Container cache manager.</param>
        /// <param name="events">Event bus, or null for none.</param>
        /// <param name="snapshots">Snapshot writer, or null (stale values are then picked up by any node's writer).</param>
        /// <param name="logging">Logging, or null.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public PostgresqlDataTypeEngine(PostgresqlMetadataDatabaseDriver db, IExtentStorageDriver storage, PepperXSettings settings, ObjectWriteService writes, ObjectReadService reads, ObjectDeleteService deletes, ContainerCacheManager cache, ObjectEventBus? events = null, StructuredSnapshotWriter? snapshots = null, LoggingModule? logging = null)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            Pg = db ?? throw new ArgumentNullException(nameof(db));
            Storage = storage ?? throw new ArgumentNullException(nameof(storage));
            Content = new ContentResolver(db, storage);
            Writes = writes ?? throw new ArgumentNullException(nameof(writes));
            Reads = reads ?? throw new ArgumentNullException(nameof(reads));
            Deletes = deletes ?? throw new ArgumentNullException(nameof(deletes));
            Cache = cache ?? throw new ArgumentNullException(nameof(cache));
            MaxStringBytes = Math.Min(settings.Storage.MaxObjectBytes, _RedisMaxStringBytes);
            MaxJsonDocumentBytes = settings.Storage.MaxJsonDocumentBytes;
            VectorExactScanThreshold = settings.Storage.VectorExactScanThreshold;
            _Events = events;
            _Snapshots = snapshots;
            _Logging = logging;
            _Settings = settings;
            int ceiling = Math.Max(1, settings.Database.MaxPoolSize / 4);
            ScriptSlots = new ScriptSlots(Environment.ProcessorCount, ceiling);
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public void Dispose()
        {
            // The engine owns no connections between calls; the drivers and services belong to the server. Only what it left to be
            // destroyed is still at work.
            Deletes.Sweeper.Dispose();
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Run one command over keys of the context's container: open a transaction, take the keys' locks in
        /// ascending order, fix the clock, run the body, record changes, commit, then publish and finish. Inside
        /// <see cref="TransactionExecuteAsync"/> the body joins the open transaction under a savepoint instead.
        /// </summary>
        /// <typeparam name="T">Result type.</typeparam>
        /// <param name="context">Context.</param>
        /// <param name="keys">Keys to lock.</param>
        /// <param name="body">Command body.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<T> RunAsync<T>(DataTypeContext context, IReadOnlyList<string> keys, Func<PostgresqlEngineSession, Task<T>> body, CancellationToken token)
        {
            return RunOwnedAsync(context, KeyLockOrder.LockIds(context.Container.Id, keys), keys, true, body, token);
        }

        /// <summary>
        /// Run one command holding explicit lock ids (keys in several containers).
        /// </summary>
        /// <typeparam name="T">Result type.</typeparam>
        /// <param name="context">Context.</param>
        /// <param name="lockIds">Lock ids in any order.</param>
        /// <param name="body">Command body.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<T> RunLockedAsync<T>(DataTypeContext context, long[] lockIds, Func<PostgresqlEngineSession, Task<T>> body, CancellationToken token)
        {
            return RunOwnedAsync(context, lockIds, null, true, body, token);
        }

        /// <summary>
        /// As <see cref="RunAsync"/>, but never sharing a transaction with other waiting commands: for a command that keeps
        /// state cached between commands (a vector set's graph), which a shared transaction cannot use.
        /// </summary>
        internal Task<T> RunUncombinedAsync<T>(DataTypeContext context, IReadOnlyList<string> keys, Func<PostgresqlEngineSession, Task<T>> body, CancellationToken token)
        {
            return RunOwnedAsync(context, KeyLockOrder.LockIds(context.Container.Id, keys), keys, false, body, token);
        }

        private async Task<T> RunOwnedAsync<T>(DataTypeContext context, long[] lockIds, IReadOnlyList<string>? keys, bool combine, Func<PostgresqlEngineSession, Task<T>> body, CancellationToken token)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            long[] ordered = KeyLockOrder.Order(lockIds);
            Func<PostgresqlEngineSession, Task<T>> command = body;
            body = s =>
            {
                s.ShareClient = context.ShareClient;
                return command(s);
            };

            PostgresqlEngineSession? ambient = _Ambient.Value;
            if (ambient != null && ReferenceEquals(ambient.Engine, this))
            {
                return await RunInTransactionAsync(ambient, context, ordered, keys, body, token).ConfigureAwait(false);
            }

            // M15-03: one span per Durable data-type command transaction (the Memory engine has none).
            using (Activity? activity = DataTypeTelemetry.StartDurableTransaction(false, ordered.Length))
            {
                try
                {
                    if (combine && CombineCommands && ordered.Length == 1 && !context.NowUtc.HasValue)
                        return await RunCombinedAsync(context, ordered, body, token).ConfigureAwait(false);
                    return await RunLockedAttemptsAsync(context, ordered, body, token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    PepperXTelemetry.RecordException(activity, ex);
                    if (ex is ShareModeConflictException) throw;
                    CommandException? named = AsCommandError(ex);
                    if (named != null) throw named;
                    throw;
                }
            }
        }

        /// <summary>
        /// The RESP error for a key the entry triggers refused (archive/FILE_PROTOCOLS_PLAN.md F14, F15), or null for any other error.
        /// </summary>
        /// <param name="error">The error.</param>
        /// <returns>The command error, or null.</returns>
        internal static CommandException? AsCommandError(Exception error)
        {
            return KeyCommandErrors.From(error) ?? KeyCommandErrors.From(PostgresqlNamespaceErrors.Translate(error));
        }

        /// <summary>
        /// How often to try again. PostgreSQL ends a deadlock by cancelling any transaction that waits near it, also one that still
        /// waits for its first locks, which are taken in one order. Such a transaction has done nothing yet.
        /// </summary>
        /// <param name="locked">Whether the attempt had its first locks.</param>
        /// <returns>Retries.</returns>
        private int RetriesAfter(bool locked)
        {
            return locked || _ConflictRetries == 0 ? _ConflictRetries : Math.Max(_ConflictRetries, _UnlockedRetries);
        }

        internal async Task<T> RunLockedAttemptsAsync<T>(DataTypeContext context, long[] ordered, Func<PostgresqlEngineSession, Task<T>> body, CancellationToken token)
        {
            for (int attempt = 0; ; attempt++)
            {
                PostgresqlEngineSession? done = null;
                T result = default!;
                NpgsqlConnection connection = await Pg.DataSource.OpenConnectionAsync(token).ConfigureAwait(false);
                await using (new PostgresqlConnectionScope(connection, LogDebug).ConfigureAwait(false))
                {
                    NpgsqlTransaction tx = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, token).ConfigureAwait(false);
                    PostgresqlEngineSession session = new PostgresqlEngineSession(this, connection, tx, false);
                    bool locked = false;
                    bool committed = false;
                    try
                    {
                        await session.LockAsync(ordered, context.NowUtc, new[] { context.Container.Id }, token).ConfigureAwait(false);
                        locked = true;
                        result = await body(session).ConfigureAwait(false);
                        await session.EndCommandAsync(token).ConfigureAwait(false);
                        session.KeepCommand();
                        await session.SettleAsync(token).ConfigureAwait(false);
                        if (BeforeCommitHook != null) await BeforeCommitHook(connection, token).ConfigureAwait(false);
                        // Not cancellable: a caller that gives up during COMMIT would leave its outcome unknown.
                        await tx.CommitAsync(CancellationToken.None).ConfigureAwait(false);
                        committed = true;
                        done = session;
                        session.ReleaseValues();
                        await session.ReadBackAfterCommitAsync().ConfigureAwait(false);
                    }
                    catch (Exception ex) when (!committed && attempt < RetriesAfter(locked) && IsTransient(ex))
                    {
                        await RollbackAsync(tx, session).ConfigureAwait(false);
                        _Logging?.Debug(_Header + "retrying after " + ex.Message);
                    }
                    catch (Exception)
                    {
                        if (!committed) await RollbackAsync(tx, session).ConfigureAwait(false);
                        throw;
                    }
                }
                if (done != null)
                {
                    // After the connection is back in the pool: the after-commit work (file destruction, lease
                    // drains, snapshot notification) takes connections of its own, and holding this one meanwhile
                    // could exhaust the pool when many commands finish at once.
                    await done.AfterCommitAsync().ConfigureAwait(false);
                    return result;
                }
                await Task.Delay(5 * Math.Min(attempt + 1, 10), token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Hand a changed structured value to the snapshot writer.
        /// </summary>
        /// <param name="extentId">Extent id.</param>
        /// <returns>Task.</returns>
        internal Task NotifySnapshotAsync(string extentId)
        {
            if (_Snapshots == null) return Task.CompletedTask;
            return _Snapshots.NotifyChangedAsync(extentId, CancellationToken.None);
        }

        /// <summary>
        /// Whether anybody gets events.
        /// </summary>
        internal bool PublishesEvents => _Events != null && _Events.Active;

        /// <summary>
        /// The session of the <c>MULTI</c> or script that the current command runs in, or null.
        /// </summary>
        internal PostgresqlEngineSession? AmbientSession
        {
            get
            {
                PostgresqlEngineSession? session = _Ambient.Value;
                return session != null && ReferenceEquals(session.Engine, this) ? session : null;
            }
        }

        /// <summary>
        /// Publish an event.
        /// </summary>
        /// <param name="evt">Event.</param>
        internal void Publish(ObjectEvent evt)
        {
            _Events?.Publish(evt);
        }

        /// <summary>
        /// Log at debug level.
        /// </summary>
        /// <param name="message">Message.</param>
        internal void LogDebug(string message)
        {
            _Logging?.Debug(_Header + message);
        }

        #endregion

        #region Private-Methods

        /// <summary>
        /// Whether a command lost a race and runs again from the start: a conflict PostgreSQL reported, or a value that
        /// <c>FLUSHDB</c>, <c>FLUSHALL</c>, or a container delete removed under the command (they take no key locks), which
        /// shows as a change to a row that is no longer live or, once the row is purged, as a foreign key violation.
        /// </summary>
        private static bool IsTransient(Exception error)
        {
            if (error is ConcurrentModificationException) return true;
            if (!(error is PostgresException ex)) return false;
            return ex.SqlState == _ForeignKeyViolation || ex.SqlState == _UniqueViolation || ex.SqlState == _DeadlockDetected || ex.SqlState == _LockNotAvailable ||
                ex.SqlState == _SerializationFailure;
        }

        private async Task RollbackAsync(NpgsqlTransaction tx, PostgresqlEngineSession session)
        {
            try
            {
                await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // A broken connection has already rolled back.
            }
            await tx.DisposeAsync().ConfigureAwait(false);
            await session.QuiesceAsync().ConfigureAwait(false);
            await AbandonAsync(session.AllStaged()).ConfigureAwait(false);
        }

        private async Task AbandonAsync(List<StagedObjectWrite> staged)
        {
            foreach (StagedObjectWrite s in staged)
            {
                try
                {
                    await Writes.AbandonStagedAsync(s).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // The janitor's orphan pass removes it later.
                }
            }
        }

        private async Task<T> RunInTransactionAsync<T>(PostgresqlEngineSession session, DataTypeContext context, long[] lockIds, IReadOnlyList<string>? keys, Func<PostgresqlEngineSession, Task<T>> body, CancellationToken token)
        {
            if (context.NowUtc.HasValue) session.SetNow(context.NowUtc.Value);
            await session.BeginCommandAsync(lockIds, context.Container, keys, token).ConfigureAwait(false);
            try
            {
                T result = await body(session).ConfigureAwait(false);
                await session.EndCommandAsync(token).ConfigureAwait(false);
                // The savepoint is released in the round trip that starts the next command, or by the commit.
                session.KeepCommand();
                return result;
            }
            catch (Exception ex) when (ex is CommandException || ex is ShareModeConflictException)
            {
                await AbandonAsync(await session.UndoCommandAsync(token).ConfigureAwait(false)).ConfigureAwait(false);
                if (ex is ShareModeConflictException) throw AsCommandError(ex)!;
                throw;
            }
        }

        #endregion
    }
}
