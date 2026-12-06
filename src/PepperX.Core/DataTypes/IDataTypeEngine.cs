namespace PepperX.Core.DataTypes
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// The data-type engine: every data-type operation, defined once and implemented per mode
    /// (<c>MemoryDataTypeEngine</c> over the in-memory store, <c>PostgresqlDataTypeEngine</c> over PostgreSQL
    /// member tables). RESP, the REST command endpoint, WebSockets, and MCP all call it, so each command's
    /// semantics live in one place per mode.
    /// <para>
    /// The engine is the composition of one interface per operation family (strings and bits, keys and expiry,
    /// hashes, lists, sets, sorted sets, geo, HyperLogLog, streams, and the Redis 8 types). Each family's
    /// interface is added to this composition in the phase that implements it, with its request and result
    /// types, and each operation's XML documentation names its Redis command and complexity. Replies are
    /// <see cref="CommandReply"/> trees.
    /// </para>
    /// </summary>
    public interface IDataTypeEngine : IDisposable
    {
        /// <summary>
        /// The mode this engine serves.
        /// </summary>
        ServerModeEnum Mode { get; }
    }
}
