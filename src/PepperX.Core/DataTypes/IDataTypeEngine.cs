namespace PepperX.Core.DataTypes
{
    using System;
    using PepperX.Core.DataTypes.Bits;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Geo;
    using PepperX.Core.DataTypes.Hashes;
    using PepperX.Core.DataTypes.HyperLogLogs;
    using PepperX.Core.DataTypes.Json;
    using PepperX.Core.DataTypes.KeySpace;
    using PepperX.Core.DataTypes.Lists;
    using PepperX.Core.DataTypes.Probabilistic;
    using PepperX.Core.DataTypes.Sets;
    using PepperX.Core.DataTypes.SortedSets;
    using PepperX.Core.DataTypes.Streams;
    using PepperX.Core.DataTypes.Strings;
    using PepperX.Core.DataTypes.TimeSeries;
    using PepperX.Core.DataTypes.Vectors;
    using PepperX.Core.Enums;

    /// <summary>
    /// The data-type engine: every data-type operation, defined once and implemented per mode
    /// (<c>MemoryDataTypeEngine</c> over the in-memory store, <c>PostgresqlDataTypeEngine</c> over PostgreSQL
    /// member tables). RESP, the REST command endpoint, WebSockets, and MCP all call it, so each command's
    /// semantics live in one place per mode (D5).
    /// <para>
    /// The engine is the composition of one interface per family: <see cref="IStringEngine"/>,
    /// <see cref="IBitEngine"/>, <see cref="IHyperLogLogEngine"/>, <see cref="IKeyEngine"/>,
    /// <see cref="IHashEngine"/>, <see cref="IListEngine"/>, <see cref="ISetEngine"/>,
    /// <see cref="ISortedSetEngine"/>, <see cref="IGeoEngine"/>, <see cref="IStreamEngine"/>, the probabilistic
    /// families (<see cref="IBloomEngine"/>, <see cref="ICuckooEngine"/>, <see cref="ICountMinEngine"/>,
    /// <see cref="ITopKEngine"/>, <see cref="ITDigestEngine"/>, M11B), whole-value
    /// operations in <see cref="IValueEngine"/>, and the transaction hook in
    /// <see cref="IDataTypeTransactionEngine"/>. The Redis 8 module types (M11A to M11E) add their families here in
    /// their phases: <see cref="IJsonEngine"/> (M11A).
    /// </para>
    /// <para>
    /// Uniform shape: every operation is <c>Task&lt;TResult&gt; NameAsync(DataTypeContext context, TRequest request,
    /// CancellationToken token = default)</c> with named request and result types. Each operation's XML
    /// documentation names its Redis commands, its complexity in each mode, and the Redis errors it raises.
    /// </para>
    /// <para>
    /// Contract for implementers:
    /// <list type="bullet">
    /// <item><description>Errors are <see cref="PepperX.Core.Exceptions.CommandException"/> with texts from
    /// <see cref="RedisErrors"/>; Memory-mode admission failure is
    /// <see cref="PepperX.Core.Exceptions.InsufficientStorageException"/>. Argument errors never reach the engine:
    /// <see cref="PepperX.Core.DataTypes.Parsing.DataTypeCommandParser"/> raises them.</description></item>
    /// <item><description>Results are typed; replies are built only by the family reply mappers
    /// (<c>StringReplies</c>, <c>HashReplies</c>, ...), so both engines produce identical bytes. An engine never
    /// builds a <see cref="CommandReply"/>.</description></item>
    /// <item><description>Every operation is atomic under its keys' locks (D8, D9), lazily expires keys and hash
    /// fields it reads, deletes a structured key its operation empties, bumps the version on every change, and
    /// publishes <c>Written</c>, <c>Modified</c> (with the lowercase Redis event name, for example <c>hset</c>),
    /// <c>Deleted</c>, or <c>ExpiryChanged</c> after the change commits (D19, D22).</description></item>
    /// <item><description>Time comes from <see cref="DataTypeContext.NowUtc"/> when set.</description></item>
    /// <item><description><see cref="DataTypeContext.NoTouch"/> suppresses access-clock updates.</description></item>
    /// </list>
    /// </para>
    /// </summary>
    public interface IDataTypeEngine :
        IStringEngine,
        IBitEngine,
        IHyperLogLogEngine,
        IKeyEngine,
        IHashEngine,
        IListEngine,
        ISetEngine,
        ISortedSetEngine,
        IGeoEngine,
        IStreamEngine,
        ITimeSeriesEngine,
        IBloomEngine,
        ICuckooEngine,
        ICountMinEngine,
        ITopKEngine,
        ITDigestEngine,
        IVectorSetEngine,
        IValueEngine,
        IDataTypeTransactionEngine,
        IJsonEngine,
        PepperX.Core.DataTypes.Rdb.IDumpEngine,
        PepperX.Core.DataTypes.Search.ISearchEngine,
        PepperX.Core.Scripting.IScriptEngine,
        IDisposable
    {
        /// <summary>
        /// The mode this engine serves.
        /// </summary>
        ServerModeEnum Mode { get; }

        /// <summary>
        /// Takes back what file protocol clients cache of a value before a command changes it (FP13); null for none.
        /// </summary>
        PepperX.Core.FileState.CachingGrantService? CachingGrants => null;
    }
}
