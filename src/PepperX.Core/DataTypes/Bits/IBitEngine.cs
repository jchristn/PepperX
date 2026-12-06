namespace PepperX.Core.DataTypes.Bits
{
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Bitmap and bitfield commands over strings, using <see cref="PepperX.Core.DataTypes.RedisBitOperations"/>
    /// and <see cref="PepperX.Core.DataTypes.BitFieldOperation"/>.
    /// </summary>
    public interface IBitEngine
    {
        /// <summary>
        /// Set or clear a bit; returns the previous bit.
        /// <para>Redis: <c>SETBIT</c>.</para>
        /// <para>Complexity: Memory O(1) (O(N) when growing); Durable O(N) (the extent file is rewritten).</para>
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
        Task<BitValueResult> BitSetAsync(DataTypeContext context, BitSetRequest request, CancellationToken token = default);

        /// <summary>
        /// Read a bit (0 past the end or for a missing key).
        /// <para>Redis: <c>GETBIT</c>.</para>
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
        Task<BitValueResult> BitGetAsync(DataTypeContext context, BitGetRequest request, CancellationToken token = default);

        /// <summary>
        /// Count set bits.
        /// <para>Redis: <c>BITCOUNT</c>.</para>
        /// <para>Complexity: O(N) in the range in both modes.</para>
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
        Task<CountResult> BitCountAsync(DataTypeContext context, BitCountRequest request, CancellationToken token = default);

        /// <summary>
        /// Position of the first bit with the value, or -1.
        /// <para>Redis: <c>BITPOS</c>.</para>
        /// <para>Complexity: O(N) in the range in both modes.</para>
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
        Task<CountResult> BitPositionAsync(DataTypeContext context, BitPositionRequest request, CancellationToken token = default);

        /// <summary>
        /// Combine sources into the destination (replacing any type); returns the destination length. Missing
        /// sources count as empty strings.
        /// <para>Redis: <c>BITOP</c>.</para>
        /// <para>Complexity: O(N) in the longest source in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>WRONGTYPE Operation against a key holding the wrong kind of value</c> when a key holds
        /// another type. For a source of another type.</description></item>
        /// <item><description><c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> (Memory mode; raised as
        /// <see cref="PepperX.Core.Exceptions.InsufficientStorageException"/>, which the protocols map).</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<CountResult> BitOperationAsync(DataTypeContext context, BitOperationRequest request, CancellationToken token = default);

        /// <summary>
        /// Run bitfield subcommands atomically. A missing key is created only when a write subcommand runs.
        /// <para>Redis: <c>BITFIELD</c>, <c>BITFIELD_RO</c>.</para>
        /// <para>Complexity: O(1) per subcommand (Durable: plus rewriting the extent file once) in both modes.</para>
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
        Task<BitFieldResult> BitFieldAsync(DataTypeContext context, BitFieldRequest request, CancellationToken token = default);

        /// <summary>
        /// Offsets of set (or clear) bits in a range.
        /// <para>Redis: <c>BITRANGEINTARRAY</c>.</para>
        /// <para>Complexity: O(N + M) in the range bytes and the offsets returned in both modes.</para>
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
        Task<BitOffsetsResult> BitRangeIntArrayAsync(DataTypeContext context, BitRangeIntArrayRequest request, CancellationToken token = default);
    }
}
