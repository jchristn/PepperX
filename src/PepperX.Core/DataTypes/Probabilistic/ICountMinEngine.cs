namespace PepperX.Core.DataTypes.Probabilistic
{
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// Count-min sketch commands (<c>CMS.*</c>, Redis type <c>CMSk-TYPE</c>). Implementations call
    /// <see cref="CountMinOperations"/>.
    /// </summary>
    public interface ICountMinEngine
    {
        /// <summary>
        /// Create a sketch.
        /// <para>Redis: <c>CMS.INITBYDIM</c>, <c>CMS.INITBYPROB</c>.</para>
        /// <para>Reference implementation: <see cref="CountMinOperations.Init"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<OkResult> CountMinInitAsync(DataTypeContext context, CountMinInitRequest request, CancellationToken token = default);

        /// <summary>
        /// Change item counts.
        /// <para>Redis: <c>CMS.INCRBY</c>.</para>
        /// <para>Reference implementation: <see cref="CountMinOperations.IncrementBy"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SketchItemsResult> CountMinIncrementAsync(DataTypeContext context, CountMinIncrementRequest request, CancellationToken token = default);

        /// <summary>
        /// Estimate item counts.
        /// <para>Redis: <c>CMS.QUERY</c>.</para>
        /// <para>Reference implementation: <see cref="CountMinOperations.Query"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SketchItemsResult> CountMinQueryAsync(DataTypeContext context, SketchItemsRequest request, CancellationToken token = default);

        /// <summary>
        /// Replace the destination with a weighted sum of sources.
        /// <para>Redis: <c>CMS.MERGE</c>.</para>
        /// <para>Reference implementation: <see cref="CountMinOperations.Merge"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<OkResult> CountMinMergeAsync(DataTypeContext context, CountMinMergeRequest request, CancellationToken token = default);

        /// <summary>
        /// Sketch information.
        /// <para>Redis: <c>CMS.INFO</c>.</para>
        /// <para>Reference implementation: <see cref="CountMinOperations.Info"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SketchInfoResult> CountMinInfoAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default);
    }
}
