namespace PepperX.Core.DataTypes.HyperLogLogs
{
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// HyperLogLog commands over Redis's exact string representation, so values move between PepperX and Redis
    /// with <c>GET</c>/<c>SET</c>.
    /// </summary>
    public interface IHyperLogLogEngine
    {
        /// <summary>
        /// Add elements; true when a register changed or the key was created.
        /// <para>Redis: <c>PFADD</c>.</para>
        /// <para>Complexity: O(1) per element in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>WRONGTYPE Key is not a valid HyperLogLog string value.</c> for a non-HLL string; <c>WRONGTYPE
        /// Operation against a key holding the wrong kind of value</c> for another type.</description></item>
        /// <item><description><c>INVALIDOBJ Corrupted HLL object detected</c>.</description></item>
        /// <item><description><c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> (Memory mode; raised as
        /// <see cref="PepperX.Core.Exceptions.InsufficientStorageException"/>, which the protocols map).</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<BooleanResult> HyperLogLogAddAsync(DataTypeContext context, HyperLogLogAddRequest request, CancellationToken token = default);

        /// <summary>
        /// Estimated cardinality of one HLL (writing its cached cardinality back, as Redis does) or of the
        /// union of several.
        /// <para>Redis: <c>PFCOUNT</c>.</para>
        /// <para>Complexity: O(1) for one key, O(N) for several in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description>As for <c>PFADD</c>.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<CountResult> HyperLogLogCountAsync(DataTypeContext context, KeysRequest request, CancellationToken token = default);

        /// <summary>
        /// Merge sources and the destination into the destination.
        /// <para>Redis: <c>PFMERGE</c>.</para>
        /// <para>Complexity: O(N) in the sources in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description>As for <c>PFADD</c>.</description></item>
        /// <item><description><c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> (Memory mode; raised as
        /// <see cref="PepperX.Core.Exceptions.InsufficientStorageException"/>, which the protocols map).</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<OkResult> HyperLogLogMergeAsync(DataTypeContext context, HyperLogLogMergeRequest request, CancellationToken token = default);
    }
}
