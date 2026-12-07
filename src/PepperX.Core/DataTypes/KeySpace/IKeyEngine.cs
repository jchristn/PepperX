namespace PepperX.Core.DataTypes.KeySpace
{
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Commands that work on keys of any type: deletion, existence, type, rename and copy, expiry, iteration, and
    /// introspection.
    /// </summary>
    public interface IKeyEngine
    {
        /// <summary>
        /// Delete keys; returns the number deleted (a key named twice counts once).
        /// <para>Redis: <c>DEL</c>, <c>UNLINK</c>.</para>
        /// <para>Complexity: O(N) in the keys, plus O(M) members per structured value (Durable: members are removed
        /// by cascade) in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description>None.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<CountResult> KeyDeleteAsync(DataTypeContext context, KeysRequest request, CancellationToken token = default);

        /// <summary>
        /// Count existing keys; a key named twice counts twice.
        /// <para>Redis: <c>EXISTS</c>.</para>
        /// <para>Complexity: O(N) in the keys in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description>None.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<CountResult> KeyExistsAsync(DataTypeContext context, KeysRequest request, CancellationToken token = default);

        /// <summary>
        /// Update the access clock of existing keys; returns how many exist (duplicates count).
        /// <para>Redis: <c>TOUCH</c>.</para>
        /// <para>Complexity: O(N) in the keys in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description>None.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<CountResult> KeyTouchAsync(DataTypeContext context, KeysRequest request, CancellationToken token = default);

        /// <summary>
        /// A key's type.
        /// <para>Redis: <c>TYPE</c>.</para>
        /// <para>Complexity: O(1) in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description>None.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<KeyTypeResult> KeyTypeAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default);

        /// <summary>
        /// Rename a key (replacing any destination for <c>RENAME</c>); false when <c>RENAMENX</c> found the
        /// destination. Renaming a key to itself succeeds without change.
        /// <para>Redis: <c>RENAME</c>, <c>RENAMENX</c>.</para>
        /// <para>Complexity: Memory O(1); Durable O(1) (the extent row is re-keyed; members do not move).</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>ERR no such key</c> when the source is missing.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<BooleanResult> KeyRenameAsync(DataTypeContext context, KeyRenameRequest request, CancellationToken token = default);

        /// <summary>
        /// Copy a value; false when the destination exists without <c>REPLACE</c> or the source is missing.
        /// <para>Redis: <c>COPY</c>.</para>
        /// <para>Complexity: O(N) in the members copied in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>ERR source and destination objects are the same</c>.</description></item>
        /// <item><description><c>ERR DB index is out of range</c> when the database is not mapped.</description></item>
        /// <item><description><c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> (Memory mode; raised as
        /// <see cref="PepperX.Core.Exceptions.InsufficientStorageException"/>, which the protocols map).</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<BooleanResult> KeyCopyAsync(DataTypeContext context, KeyCopyRequest request, CancellationToken token = default);

        /// <summary>
        /// Move a key to another container; false when missing or the destination has the key.
        /// <para>Redis: <c>MOVE</c>.</para>
        /// <para>Complexity: Memory O(1); Durable O(1) (the extent row changes container).</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>ERR source and destination objects are the same</c>.</description></item>
        /// <item><description><c>ERR DB index is out of range</c>.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<BooleanResult> KeyMoveAsync(DataTypeContext context, KeyMoveRequest request, CancellationToken token = default);

        /// <summary>
        /// Set an expiry under a condition; false when the key is missing or the condition failed.
        /// <para>Redis: <c>EXPIRE</c>, <c>PEXPIRE</c>, <c>EXPIREAT</c>, <c>PEXPIREAT</c>.</para>
        /// <para>Complexity: O(1) in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>ERR invalid expire time in 'expire'</c> (with the command name) when the absolute time
        /// overflows.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<BooleanResult> KeyExpireAsync(DataTypeContext context, KeyExpireRequest request, CancellationToken token = default);

        /// <summary>
        /// Remove an expiry; true when one was removed.
        /// <para>Redis: <c>PERSIST</c>.</para>
        /// <para>Complexity: O(1) in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description>None.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<BooleanResult> KeyPersistAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default);

        /// <summary>
        /// A key's expiry and the engine's now.
        /// <para>Redis: <c>TTL</c>, <c>PTTL</c>, <c>EXPIRETIME</c>, <c>PEXPIRETIME</c>.</para>
        /// <para>Complexity: O(1) in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description>None.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<KeyExpiryResult> KeyExpiryAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default);

        /// <summary>
        /// One page of a container scan.
        /// <para>Redis: <c>SCAN</c>.</para>
        /// <para>Complexity: O(1) per call, O(N) for a full iteration in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description>None (the parser rejects bad cursors).</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<KeyScanResult> KeyScanAsync(DataTypeContext context, KeyScanRequest request, CancellationToken token = default);

        /// <summary>
        /// Every matching, unexpired key.
        /// <para>Redis: <c>KEYS</c>.</para>
        /// <para>Complexity: O(N) in the container's keys in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description>None.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<KeyListResult> KeyListAsync(DataTypeContext context, KeyPatternRequest request, CancellationToken token = default);

        /// <summary>
        /// A random unexpired key, never an expired one.
        /// <para>Redis: <c>RANDOMKEY</c>.</para>
        /// <para>Complexity: Memory O(1); Durable O(log N) (random offset over an index).</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description>None.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<KeyRandomResult> KeyRandomAsync(DataTypeContext context, EmptyRequest request, CancellationToken token = default);

        /// <summary>
        /// Number of keys in the container.
        /// <para>Redis: <c>DBSIZE</c>.</para>
        /// <para>Complexity: O(1) in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description>None.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<CountResult> KeyCountAsync(DataTypeContext context, EmptyRequest request, CancellationToken token = default);

        /// <summary>
        /// Delete every key in the container, publishing <c>Deleted</c> for each.
        /// <para>Redis: <c>FLUSHDB</c>.</para>
        /// <para>Complexity: O(N) in the keys in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description>None.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<OkResult> KeyFlushAsync(DataTypeContext context, KeyFlushRequest request, CancellationToken token = default);

        /// <summary>
        /// Encoding, LFU frequency, idle time, or reference count of a value. Durable mode reports documented
        /// approximations for <c>FREQ</c> and <c>IDLETIME</c> (§6).
        /// <para>Redis: <c>OBJECT ENCODING</c>, <c>OBJECT FREQ</c>, <c>OBJECT IDLETIME</c>, <c>OBJECT REFCOUNT</c>.</para>
        /// <para>Complexity: O(1), O(N) for <c>ENCODING</c> of a structured value in Durable mode in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>ERR An LFU maxmemory policy is not selected, access frequency not tracked. Please note that
        /// when switching between policies at runtime LRU and LFU data will take some time to adjust.</c>
        /// for <c>FREQ</c> without an LFU policy.</description></item>
        /// <item><description><c>ERR An LFU maxmemory policy is selected, idle time not tracked. Please note that when
        /// switching between policies at runtime LRU and LFU data will take some time to adjust.</c> for
        /// <c>IDLETIME</c> under an LFU policy.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<KeyObjectResult> KeyObjectAsync(DataTypeContext context, KeyObjectRequest request, CancellationToken token = default);

        /// <summary>
        /// Bytes a key uses.
        /// <para>Redis: <c>MEMORY USAGE</c>.</para>
        /// <para>Complexity: Memory O(1) (accounted); Durable O(1) from <c>member_bytes</c>.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description>None.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<KeyMemoryUsageResult> KeyMemoryUsageAsync(DataTypeContext context, KeyMemoryUsageRequest request, CancellationToken token = default);

        /// <summary>
        /// Sort the elements of a list, set, or sorted set, optionally by external weights, returning or
        /// storing them. A missing key sorts as empty.
        /// <para>Redis: <c>SORT</c>, <c>SORT_RO</c>.</para>
        /// <para>Complexity: O(N + M log M) in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>WRONGTYPE Operation against a key holding the wrong kind of value</c> when a key holds
        /// another type.</description></item>
        /// <item><description><c>ERR One or more scores can't be converted into double</c> for a numeric sort of a non-number.</description></item>
        /// <item><description><c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> (Memory mode; raised as
        /// <see cref="PepperX.Core.Exceptions.InsufficientStorageException"/>, which the protocols map).</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<KeySortResult> KeySortAsync(DataTypeContext context, KeySortRequest request, CancellationToken token = default);

        /// <summary>
        /// Delete every key of every container that maps to a RESP database (D36), publishing <c>Deleted</c> for
        /// each. The containers come from <see cref="DataTypeContext.ContainerResolver"/>; without a resolver, or
        /// when it lists none, only the context's container is flushed. Memory mode takes each container gate's
        /// write side in ascending container-id order (<see cref="KeyLockOrder.OrderContainers"/>); Durable mode
        /// tombstones each container's keys in one transaction, as <see cref="KeyFlushAsync"/> does per container.
        /// <para>Redis: <c>FLUSHALL</c>.</para>
        /// <para>Complexity: O(N) in the keys of every container in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description>None (argument errors are the parser's).</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<OkResult> KeyFlushAllAsync(DataTypeContext context, KeyFlushRequest request, CancellationToken token = default);
    }
}
