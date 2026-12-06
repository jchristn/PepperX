namespace PepperX.Core.DataTypes.Probabilistic
{
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// Top-K commands (<c>TOPK.*</c>, Redis type <c>TopK-TYPE</c>). Implementations call <see cref="TopKOperations"/>.
    /// </summary>
    public interface ITopKEngine
    {
        /// <summary>
        /// Create a sketch.
        /// <para>Redis: <c>TOPK.RESERVE</c>.</para>
        /// <para>Reference implementation: <see cref="TopKOperations.Reserve"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<OkResult> TopKReserveAsync(DataTypeContext context, TopKReserveRequest request, CancellationToken token = default);

        /// <summary>
        /// Add items (with increments for <c>INCRBY</c>).
        /// <para>Redis: <c>TOPK.ADD</c>, <c>TOPK.INCRBY</c>.</para>
        /// <para>Reference implementation: <see cref="TopKOperations.Add"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<TopKItemsResult> TopKAddAsync(DataTypeContext context, TopKAddRequest request, CancellationToken token = default);

        /// <summary>
        /// Whether items are in the top list.
        /// <para>Redis: <c>TOPK.QUERY</c>.</para>
        /// <para>Reference implementation: <see cref="TopKOperations.Query"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SketchItemsResult> TopKQueryAsync(DataTypeContext context, SketchItemsRequest request, CancellationToken token = default);

        /// <summary>
        /// Estimated counts.
        /// <para>Redis: <c>TOPK.COUNT</c>.</para>
        /// <para>Reference implementation: <see cref="TopKOperations.Query"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SketchItemsResult> TopKCountAsync(DataTypeContext context, SketchItemsRequest request, CancellationToken token = default);

        /// <summary>
        /// The top list.
        /// <para>Redis: <c>TOPK.LIST</c>.</para>
        /// <para>Reference implementation: <see cref="TopKOperations.List"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<TopKListResult> TopKListAsync(DataTypeContext context, TopKListRequest request, CancellationToken token = default);

        /// <summary>
        /// Sketch information.
        /// <para>Redis: <c>TOPK.INFO</c>.</para>
        /// <para>Reference implementation: <see cref="TopKOperations.Info"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SketchInfoResult> TopKInfoAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default);
    }
}
