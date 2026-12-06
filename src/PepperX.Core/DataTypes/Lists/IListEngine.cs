namespace PepperX.Core.DataTypes.Lists
{
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// List commands. Blocking commands are a server concern (M12): the blocking registry retries the
    /// non-blocking operation named in each method under the key lock. A list emptied by any operation is
    /// deleted.
    /// </summary>
    public interface IListEngine
    {
        /// <summary>
        /// Push elements; returns the new length (0 when <c>*PUSHX</c> found no list).
        /// <para>Redis: <c>LPUSH</c>, <c>RPUSH</c>, <c>LPUSHX</c>, <c>RPUSHX</c>.</para>
        /// <para>Complexity: Memory O(1) per element; Durable O(1) per element (sparse positions, §3.4).</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>WRONGTYPE Operation against a key holding the wrong kind of value</c> when a key holds
        /// another type.</description></item>
        /// <item><description><c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> (Memory mode; raised as
        /// <see cref="PepperX.Core.Exceptions.InsufficientStorageException"/>, which the protocols map).</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<CountResult> ListPushAsync(DataTypeContext context, ListPushRequest request, CancellationToken token = default);

        /// <summary>
        /// Pop elements.
        /// <para>Redis: <c>LPOP</c>, <c>RPOP</c>.</para>
        /// <para>Complexity: O(N) in the elements popped in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>WRONGTYPE Operation against a key holding the wrong kind of value</c> when a key holds
        /// another type.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<ListElementsResult> ListPopAsync(DataTypeContext context, ListPopRequest request, CancellationToken token = default);

        /// <summary>
        /// Pop from the first non-empty list.
        /// <para>Redis: <c>LMPOP</c>, <c>BLPOP</c>, <c>BRPOP</c>, <c>BLMPOP</c>.</para>
        /// <para>Complexity: O(N + M) in the keys and the elements popped in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>WRONGTYPE Operation against a key holding the wrong kind of value</c> when a key holds
        /// another type. For the first non-empty key of another type, as Redis checks in key order.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<ListMultiPopResult> ListMultiPopAsync(DataTypeContext context, ListMultiPopRequest request, CancellationToken token = default);

        /// <summary>
        /// List length.
        /// <para>Redis: <c>LLEN</c>.</para>
        /// <para>Complexity: O(1) in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>WRONGTYPE Operation against a key holding the wrong kind of value</c> when a key holds
        /// another type.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<CountResult> ListLengthAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default);

        /// <summary>
        /// A range of elements.
        /// <para>Redis: <c>LRANGE</c>.</para>
        /// <para>Complexity: Memory O(S + N) in the offset and the elements returned; Durable O(S + N) through
        /// <c>ORDER BY position OFFSET</c>.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>WRONGTYPE Operation against a key holding the wrong kind of value</c> when a key holds
        /// another type.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<ListElementsResult> ListRangeAsync(DataTypeContext context, ListRangeRequest request, CancellationToken token = default);

        /// <summary>
        /// One element.
        /// <para>Redis: <c>LINDEX</c>.</para>
        /// <para>Complexity: O(N) in the distance from the nearer end in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>WRONGTYPE Operation against a key holding the wrong kind of value</c> when a key holds
        /// another type.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<ListElementResult> ListIndexAsync(DataTypeContext context, ListIndexRequest request, CancellationToken token = default);

        /// <summary>
        /// Replace an element.
        /// <para>Redis: <c>LSET</c>.</para>
        /// <para>Complexity: O(N) in the distance from the nearer end in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>WRONGTYPE Operation against a key holding the wrong kind of value</c> when a key holds
        /// another type.</description></item>
        /// <item><description><c>ERR no such key</c>.</description></item>
        /// <item><description><c>ERR index out of range</c>.</description></item>
        /// <item><description><c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> (Memory mode; raised as
        /// <see cref="PepperX.Core.Exceptions.InsufficientStorageException"/>, which the protocols map).</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<OkResult> ListSetAsync(DataTypeContext context, ListSetRequest request, CancellationToken token = default);

        /// <summary>
        /// Insert around a pivot; returns the new length, -1 when the pivot is missing, 0 when the key is.
        /// <para>Redis: <c>LINSERT</c>.</para>
        /// <para>Complexity: Memory O(N) to find the pivot; Durable O(N) to find the pivot, renumbering when a gap is
        /// exhausted (§3.4).</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>WRONGTYPE Operation against a key holding the wrong kind of value</c> when a key holds
        /// another type.</description></item>
        /// <item><description><c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> (Memory mode; raised as
        /// <see cref="PepperX.Core.Exceptions.InsufficientStorageException"/>, which the protocols map).</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<CountResult> ListInsertAsync(DataTypeContext context, ListInsertRequest request, CancellationToken token = default);

        /// <summary>
        /// Remove occurrences; returns the number removed.
        /// <para>Redis: <c>LREM</c>.</para>
        /// <para>Complexity: O(N + M) in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>WRONGTYPE Operation against a key holding the wrong kind of value</c> when a key holds
        /// another type.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<CountResult> ListRemoveAsync(DataTypeContext context, ListRemoveRequest request, CancellationToken token = default);

        /// <summary>
        /// Trim to a range (deleting the key when the range is empty).
        /// <para>Redis: <c>LTRIM</c>.</para>
        /// <para>Complexity: O(N) in the elements removed in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>WRONGTYPE Operation against a key holding the wrong kind of value</c> when a key holds
        /// another type.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<OkResult> ListTrimAsync(DataTypeContext context, ListTrimRequest request, CancellationToken token = default);

        /// <summary>
        /// Positions of an element.
        /// <para>Redis: <c>LPOS</c>.</para>
        /// <para>Complexity: O(N), O(MAXLEN) with <c>MAXLEN</c> in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>WRONGTYPE Operation against a key holding the wrong kind of value</c> when a key holds
        /// another type.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<ListPositionResult> ListPositionAsync(DataTypeContext context, ListPositionRequest request, CancellationToken token = default);

        /// <summary>
        /// Move one element; null when the source is empty.
        /// <para>Redis: <c>LMOVE</c>, <c>RPOPLPUSH</c>, <c>BLMOVE</c>, <c>BRPOPLPUSH</c>.</para>
        /// <para>Complexity: O(1) in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>WRONGTYPE Operation against a key holding the wrong kind of value</c> when a key holds
        /// another type. For either key (the destination is checked even when the source is empty only if
        /// the source exists, as in Redis).</description></item>
        /// <item><description><c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> (Memory mode; raised as
        /// <see cref="PepperX.Core.Exceptions.InsufficientStorageException"/>, which the protocols map).</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<ListElementResult> ListMoveAsync(DataTypeContext context, ListMoveRequest request, CancellationToken token = default);

        /// <summary>
        /// Move several elements; <see cref="ListElementsResult.Exists"/> false (nil) when nothing moved.
        /// <para>Redis: <c>LMOVEM</c>, <c>BLMOVEM</c>.</para>
        /// <para>Complexity: O(N) in the elements moved in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>WRONGTYPE Operation against a key holding the wrong kind of value</c> when a key holds
        /// another type.</description></item>
        /// <item><description><c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> (Memory mode; raised as
        /// <see cref="PepperX.Core.Exceptions.InsufficientStorageException"/>, which the protocols map).</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<ListElementsResult> ListMoveManyAsync(DataTypeContext context, ListMoveManyRequest request, CancellationToken token = default);
    }
}
