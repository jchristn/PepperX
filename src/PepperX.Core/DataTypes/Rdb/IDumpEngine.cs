namespace PepperX.Core.DataTypes.Rdb
{
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>DUMP</c> and <c>RESTORE</c> (D36): a value moves between PepperX and Redis as Redis's RDB value payload
    /// (<see cref="RdbValueCodec"/>). Not yet composed into <see cref="IDataTypeEngine"/>; M11F-02 implements it in
    /// both engines and composes it.
    /// </summary>
    public interface IDumpEngine
    {
        /// <summary>
        /// Serialize a key's value: <see cref="RdbValueCodec.Encode"/> of its <see cref="RdbValue"/> (a string's bytes,
        /// or the complete envelope with set-member expiries and stream state). A missing or expired key gives a null
        /// payload. Does not touch the key's access time beyond a normal read.
        /// <para>Redis: <c>DUMP</c>.</para>
        /// <para>Complexity: O(N) in the value's members in both modes.</para>
        /// <para>Errors: none (any type can be dumped; a Redis 8 type is dumped once its library maps it to module
        /// items).</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<DumpResult> DumpAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default);

        /// <summary>
        /// Create a key from a payload. Under the key's lock: call <see cref="RestoreRequest.Prepare"/> with whether the
        /// key exists and the command time; if <see cref="RestorePlan.AlreadyExpired"/>, delete an existing key (only
        /// under <c>REPLACE</c>) and reply <c>+OK</c>; otherwise replace or create the value with its expiry, set-member
        /// and hash-field expiries, and stream state, apply <c>IDLETIME</c> or <c>FREQ</c> to the eviction clock
        /// (Memory mode), and raise the <c>restore</c> keyspace event (plus <c>overwritten</c>, and
        /// <c>type_changed</c> when the type differs, after a replace).
        /// <para>Redis: <c>RESTORE</c>.</para>
        /// <para>Complexity: O(N) in the value's members in both modes (O(N log N) for sorted sets).</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>BUSYKEY Target key name already exists.</c> without <c>REPLACE</c>.</description></item>
        /// <item><description><c>ERR value is not an integer or out of range</c> or <c>ERR Invalid TTL value, must be &gt;= 0</c>
        /// (carried by the request, raised after the key check).</description></item>
        /// <item><description><c>ERR DUMP payload version or checksum are wrong</c>.</description></item>
        /// <item><description><c>ERR invalid expire time in 'restore' command</c> when the relative TTL overflows.</description></item>
        /// <item><description><c>ERR Bad data format</c> when the payload does not load, or holds a type PepperX cannot
        /// store yet.</description></item>
        /// <item><description><c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> (Memory mode; raised as
        /// <see cref="PepperX.Core.Exceptions.InsufficientStorageException"/>, which the protocols map).</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<OkResult> RestoreAsync(DataTypeContext context, RestoreRequest request, CancellationToken token = default);
    }
}
