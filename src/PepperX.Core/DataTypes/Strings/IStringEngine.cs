namespace PepperX.Core.DataTypes.Strings
{
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// String commands (D5). In Durable mode strings keep their extent files and run the existing services inside
    /// the key lock (M8-02); in Memory mode they are immutable payloads. Every write publishes <c>Written</c>.
    /// </summary>
    public interface IStringEngine
    {
        /// <summary>
        /// Get a string.
        /// <para>Redis: <c>GET</c>.</para>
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
        Task<StringValueResult> StringGetAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default);

        /// <summary>
        /// Set a string with an optional condition, expiry, and old-value return. Replaces a value of any type
        /// unless <see cref="StringSetRequest.ReturnOldValue"/> is set or the condition compares the value. An
        /// absolute expiry in the past writes and then expires the key, as Redis does.
        /// <para>Redis: <c>SET</c>, <c>SETNX</c>, <c>SETEX</c>, <c>PSETEX</c>, <c>GETSET</c>.</para>
        /// <para>Complexity: O(1), O(N) for <c>IFDEQ</c>/<c>IFDNE</c> in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>WRONGTYPE Operation against a key holding the wrong kind of value</c> when a key holds
        /// another type. Only with <c>GET</c>/<c>GETSET</c> or an <c>IF*</c> condition.</description></item>
        /// <item><description><c>ERR string exceeds maximum allowed size (proto-max-bulk-len)</c> above the size ceiling
        /// (D25).</description></item>
        /// <item><description><c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> (Memory mode; raised as
        /// <see cref="PepperX.Core.Exceptions.InsufficientStorageException"/>, which the protocols map).</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<StringSetResult> StringSetAsync(DataTypeContext context, StringSetRequest request, CancellationToken token = default);

        /// <summary>
        /// Get a string and set, change, or remove its expiry. A missing key is not created.
        /// <para>Redis: <c>GETEX</c>.</para>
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
        Task<StringValueResult> StringGetExAsync(DataTypeContext context, StringGetExRequest request, CancellationToken token = default);

        /// <summary>
        /// Get a string and delete the key.
        /// <para>Redis: <c>GETDEL</c>.</para>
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
        Task<StringValueResult> StringGetDeleteAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default);

        /// <summary>
        /// Get several strings. A key of another type reads as null, never <c>WRONGTYPE</c>.
        /// <para>Redis: <c>MGET</c>.</para>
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
        Task<StringMultiGetResult> StringMultiGetAsync(DataTypeContext context, KeysRequest request, CancellationToken token = default);

        /// <summary>
        /// Set several strings atomically under every key's lock, replacing values of any type. With a
        /// condition, either all are written or none.
        /// <para>Redis: <c>MSET</c>, <c>MSETNX</c>, <c>MSETEX</c>.</para>
        /// <para>Complexity: O(N) in the keys in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> (Memory mode; raised as
        /// <see cref="PepperX.Core.Exceptions.InsufficientStorageException"/>, which the protocols map).</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<StringMultiSetResult> StringMultiSetAsync(DataTypeContext context, StringMultiSetRequest request, CancellationToken token = default);

        /// <summary>
        /// String length in bytes, 0 when missing.
        /// <para>Redis: <c>STRLEN</c>.</para>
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
        Task<CountResult> StringLengthAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default);

        /// <summary>
        /// Append bytes, creating the key when missing; returns the new length.
        /// <para>Redis: <c>APPEND</c>.</para>
        /// <para>Complexity: Memory O(1) amortized; Durable O(N) (the extent file is rewritten).</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>WRONGTYPE Operation against a key holding the wrong kind of value</c> when a key holds
        /// another type.</description></item>
        /// <item><description><c>ERR string exceeds maximum allowed size (proto-max-bulk-len)</c>.</description></item>
        /// <item><description><c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> (Memory mode; raised as
        /// <see cref="PepperX.Core.Exceptions.InsufficientStorageException"/>, which the protocols map).</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<CountResult> StringAppendAsync(DataTypeContext context, StringAppendRequest request, CancellationToken token = default);

        /// <summary>
        /// A substring by inclusive offsets (negative from the end); empty for a missing key or an empty range,
        /// never null.
        /// <para>Redis: <c>GETRANGE</c>, <c>SUBSTR</c>.</para>
        /// <para>Complexity: O(N) in the bytes returned in both modes.</para>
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
        Task<StringValueResult> StringGetRangeAsync(DataTypeContext context, StringGetRangeRequest request, CancellationToken token = default);

        /// <summary>
        /// Overwrite bytes at an offset, zero-padding; returns the new length. An empty value on a missing key
        /// creates nothing and returns 0.
        /// <para>Redis: <c>SETRANGE</c>.</para>
        /// <para>Complexity: Memory O(1) not counting the copy; Durable O(N) (the extent file is rewritten).</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>WRONGTYPE Operation against a key holding the wrong kind of value</c> when a key holds
        /// another type.</description></item>
        /// <item><description><c>ERR string exceeds maximum allowed size (proto-max-bulk-len)</c> when offset plus length
        /// exceeds the ceiling.</description></item>
        /// <item><description><c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> (Memory mode; raised as
        /// <see cref="PepperX.Core.Exceptions.InsufficientStorageException"/>, which the protocols map).</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<CountResult> StringSetRangeAsync(DataTypeContext context, StringSetRangeRequest request, CancellationToken token = default);

        /// <summary>
        /// Add an integer, keeping any expiry.
        /// <para>Redis: <c>INCR</c>, <c>DECR</c>, <c>INCRBY</c>, <c>DECRBY</c>.</para>
        /// <para>Complexity: O(1) in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>WRONGTYPE Operation against a key holding the wrong kind of value</c> when a key holds
        /// another type.</description></item>
        /// <item><description><c>ERR value is not an integer or out of range</c> when the value is not a 64-bit integer.</description></item>
        /// <item><description><c>ERR increment or decrement would overflow</c>.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<StringIncrementResult> StringIncrementAsync(DataTypeContext context, StringIncrementRequest request, CancellationToken token = default);

        /// <summary>
        /// Add a float, keeping any expiry; stores the result as text.
        /// <para>Redis: <c>INCRBYFLOAT</c>.</para>
        /// <para>Complexity: O(1) in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>WRONGTYPE Operation against a key holding the wrong kind of value</c> when a key holds
        /// another type.</description></item>
        /// <item><description><c>ERR value is not a valid float</c> when the value is not a number.</description></item>
        /// <item><description><c>ERR increment would produce NaN or Infinity</c>.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<StringIncrementFloatResult> StringIncrementFloatAsync(DataTypeContext context, StringIncrementFloatRequest request, CancellationToken token = default);

        /// <summary>
        /// Increment within bounds (refusing or saturating) and set or keep the expiry, in one step.
        /// <para>Redis: <c>INCREX</c>.</para>
        /// <para>Complexity: O(1) in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>WRONGTYPE Operation against a key holding the wrong kind of value</c> when a key holds
        /// another type.</description></item>
        /// <item><description><c>ERR value is not an integer or out of range</c> (integer mode) or <c>ERR value is not a valid
        /// float</c> (float mode) for a non-numeric value.</description></item>
        /// <item><description><c>ERR increment would produce NaN or Infinity</c>.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<StringIncrementExResult> StringIncrementExAsync(DataTypeContext context, StringIncrementExRequest request, CancellationToken token = default);

        /// <summary>
        /// Longest common subsequence of two strings.
        /// <para>Redis: <c>LCS</c>.</para>
        /// <para>Complexity: O(N*M) in the two lengths in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>WRONGTYPE ...</c> (the standard text) when either key holds another type.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<StringLcsResult> StringLcsAsync(DataTypeContext context, StringLcsRequest request, CancellationToken token = default);

        /// <summary>
        /// Delete a key of any type (unconditional) or a string whose value or digest matches; returns 1 when
        /// deleted.
        /// <para>Redis: <c>DELEX</c>.</para>
        /// <para>Complexity: O(1), O(N) for digest conditions in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>WRONGTYPE Operation against a key holding the wrong kind of value</c> when a key holds
        /// another type. With a condition on a non-string.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<CountResult> StringDeleteIfAsync(DataTypeContext context, StringDeleteIfRequest request, CancellationToken token = default);

        /// <summary>
        /// The XXH3-64 digest of a string as 16 hex characters.
        /// <para>Redis: <c>DIGEST</c>.</para>
        /// <para>Complexity: O(N) in the string length in both modes.</para>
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
        Task<StringDigestResult> StringDigestAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default);
    }
}
