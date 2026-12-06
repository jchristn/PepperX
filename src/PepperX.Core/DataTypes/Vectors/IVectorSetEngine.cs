namespace PepperX.Core.DataTypes.Vectors
{
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// Vector set commands (Redis 8.12.1 <c>V*</c>). Both engines implement them over <see cref="VectorSet"/> with
    /// <see cref="VectorSetOperations"/>, so results, errors, and their order are the same in both modes. Searches
    /// are approximate, as in Redis; <c>TRUTH</c> and small sets give exact results.
    /// </summary>
    public interface IVectorSetEngine
    {
        /// <summary>
        /// Add an element, or replace an existing element's vector (the element is reinserted with a new node id); true when the element is new.
        /// <para>Redis: <c>VADD</c>.</para>
        /// <para>Complexity: O(log N) graph insertion with EF candidates in both modes (Durable: one vset_elements row written, the cached graph updated in place).</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>WRONGTYPE Operation against a key holding the wrong kind of value</c>.</description></item>
        /// <item><description><c>ERR asked quantization mismatch with existing vector set</c>, <c>ERR asked M value mismatch with existing vector set</c>.</description></item>
        /// <item><description><c>ERR Vector dimension mismatch - got N but set has M</c>, <c>ERR cannot add projection to existing set without projection</c>, <c>ERR projection dimension mismatch with existing set</c>, <c>ERR Input dimension mismatch for projection - got N but projection expects M</c>.</description></item>
        /// <item><description><c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> (Memory mode; raised as <see cref="PepperX.Core.Exceptions.InsufficientStorageException"/>).</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<BooleanResult> VectorAddAsync(DataTypeContext context, VectorAddRequest request, CancellationToken token = default);

        /// <summary>
        /// Nearest elements to a vector or to an element's vector, with optional filter; exact with TRUTH (and in Durable mode below Storage.VectorExactScanThreshold).
        /// <para>Redis: <c>VSIM</c>.</para>
        /// <para>Complexity: O(log N) approximate in both modes; O(N) with TRUTH or below the exact-scan threshold.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>WRONGTYPE ...</c>.</description></item>
        /// <item><description><c>ERR element not found in set</c>, <c>ERR invalid vector specification</c>, the dimension and projection mismatches, then the request's <see cref="VectorSimilarityRequest.OptionError"/>, in that order (a missing key replies an empty array first).</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<VectorSimilarityResult> VectorSimilarityAsync(DataTypeContext context, VectorSimilarityRequest request, CancellationToken token = default);

        /// <summary>
        /// Remove an element and relink its neighbors; the key is deleted with its last element.
        /// <para>Redis: <c>VREM</c>.</para>
        /// <para>Complexity: O(M^2) relinking per level in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>WRONGTYPE ...</c>.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<BooleanResult> VectorRemoveAsync(DataTypeContext context, VectorElementRequest request, CancellationToken token = default);

        /// <summary>
        /// Number of elements (0 for a missing key).
        /// <para>Redis: <c>VCARD</c>.</para>
        /// <para>Complexity: O(1) in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>WRONGTYPE ...</c>.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<CountResult> VectorCardinalityAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default);

        /// <summary>
        /// Stored vector dimension (after REDUCE).
        /// <para>Redis: <c>VDIM</c>.</para>
        /// <para>Complexity: O(1) in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>ERR key does not exist</c>.</description></item>
        /// <item><description><c>WRONGTYPE ...</c>.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<CountResult> VectorDimensionAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default);

        /// <summary>
        /// An element's vector as Redis reports it (dequantized), or its raw stored form.
        /// <para>Redis: <c>VEMB</c>.</para>
        /// <para>Complexity: O(D) in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>WRONGTYPE ...</c>.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<VectorEmbeddingResult> VectorEmbeddingAsync(DataTypeContext context, VectorEmbeddingRequest request, CancellationToken token = default);

        /// <summary>
        /// An element's attributes.
        /// <para>Redis: <c>VGETATTR</c>.</para>
        /// <para>Complexity: O(1) in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>WRONGTYPE ...</c>.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<VectorAttributeResult> VectorGetAttributeAsync(DataTypeContext context, VectorElementRequest request, CancellationToken token = default);

        /// <summary>
        /// Set (or remove, with an empty value) an element's attributes; false for a missing key or element.
        /// <para>Redis: <c>VSETATTR</c>.</para>
        /// <para>Complexity: O(1) in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>WRONGTYPE ...</c>.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<BooleanResult> VectorSetAttributeAsync(DataTypeContext context, VectorSetAttributeRequest request, CancellationToken token = default);

        /// <summary>
        /// Set parameters and graph statistics.
        /// <para>Redis: <c>VINFO</c>.</para>
        /// <para>Complexity: O(1) in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>WRONGTYPE ...</c>.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<VectorInfoResult> VectorInfoAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default);

        /// <summary>
        /// An element's graph neighbors per level, optionally with similarities.
        /// <para>Redis: <c>VLINKS</c>.</para>
        /// <para>Complexity: O(M * levels) in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>WRONGTYPE ...</c>.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<VectorLinksResult> VectorLinksAsync(DataTypeContext context, VectorLinksRequest request, CancellationToken token = default);

        /// <summary>
        /// Random elements by random walks on the graph, as Redis picks them.
        /// <para>Redis: <c>VRANDMEMBER</c>.</para>
        /// <para>Complexity: O(count * log N) in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>WRONGTYPE ...</c>.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<VectorElementsResult> VectorRandomMemberAsync(DataTypeContext context, VectorRandomMemberRequest request, CancellationToken token = default);

        /// <summary>
        /// Whether an element is in the set.
        /// <para>Redis: <c>VISMEMBER</c>.</para>
        /// <para>Complexity: O(1) in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>WRONGTYPE ...</c>.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<BooleanResult> VectorIsMemberAsync(DataTypeContext context, VectorElementRequest request, CancellationToken token = default);

        /// <summary>
        /// Elements in byte order between two bounds.
        /// <para>Redis: <c>VRANGE</c>.</para>
        /// <para>Complexity: O(log N + count) in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>WRONGTYPE ...</c>.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<VectorElementsResult> VectorRangeAsync(DataTypeContext context, VectorRangeRequest request, CancellationToken token = default);
    }
}
