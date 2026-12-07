namespace PepperX.Core.DataTypes.Probabilistic
{
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// T-digest commands (<c>TDIGEST.*</c>, Redis type <c>TDIS-TYPE</c>). Implementations call
    /// <see cref="TDigestOperations"/>; note that its reads can change the stored digest (compression).
    /// </summary>
    public interface ITDigestEngine
    {
        /// <summary>
        /// Create a digest.
        /// <para>Redis: <c>TDIGEST.CREATE</c>.</para>
        /// <para>Reference implementation: <see cref="TDigestOperations.Create"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<OkResult> TDigestCreateAsync(DataTypeContext context, TDigestCreateRequest request, CancellationToken token = default);

        /// <summary>
        /// Empty a digest.
        /// <para>Redis: <c>TDIGEST.RESET</c>.</para>
        /// <para>Reference implementation: <see cref="TDigestOperations.Reset"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<OkResult> TDigestResetAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default);

        /// <summary>
        /// Add values.
        /// <para>Redis: <c>TDIGEST.ADD</c>.</para>
        /// <para>Reference implementation: <see cref="TDigestOperations.Add"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<OkResult> TDigestAddAsync(DataTypeContext context, TDigestAddRequest request, CancellationToken token = default);

        /// <summary>
        /// Merge digests into a destination.
        /// <para>Redis: <c>TDIGEST.MERGE</c>.</para>
        /// <para>Reference implementation: <see cref="TDigestOperations.Merge"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<OkResult> TDigestMergeAsync(DataTypeContext context, TDigestMergeRequest request, CancellationToken token = default);

        /// <summary>
        /// Smallest value.
        /// <para>Redis: <c>TDIGEST.MIN</c>.</para>
        /// <para>Reference implementation: <see cref="TDigestOperations.MinMax"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SketchDoublesResult> TDigestMinAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default);

        /// <summary>
        /// Largest value.
        /// <para>Redis: <c>TDIGEST.MAX</c>.</para>
        /// <para>Reference implementation: <see cref="TDigestOperations.MinMax"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SketchDoublesResult> TDigestMaxAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default);

        /// <summary>
        /// Values at quantiles.
        /// <para>Redis: <c>TDIGEST.QUANTILE</c>.</para>
        /// <para>Reference implementation: <see cref="TDigestOperations.Quantile"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SketchDoublesResult> TDigestQuantileAsync(DataTypeContext context, TDigestValuesRequest request, CancellationToken token = default);

        /// <summary>
        /// Fractions at or below values.
        /// <para>Redis: <c>TDIGEST.CDF</c>.</para>
        /// <para>Reference implementation: <see cref="TDigestOperations.Cdf"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SketchDoublesResult> TDigestCdfAsync(DataTypeContext context, TDigestValuesRequest request, CancellationToken token = default);

        /// <summary>
        /// Ranks of values.
        /// <para>Redis: <c>TDIGEST.RANK</c>.</para>
        /// <para>Reference implementation: <see cref="TDigestOperations.Rank"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SketchItemsResult> TDigestRankAsync(DataTypeContext context, TDigestValuesRequest request, CancellationToken token = default);

        /// <summary>
        /// Reverse ranks of values.
        /// <para>Redis: <c>TDIGEST.REVRANK</c>.</para>
        /// <para>Reference implementation: <see cref="TDigestOperations.Rank"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SketchItemsResult> TDigestRevRankAsync(DataTypeContext context, TDigestValuesRequest request, CancellationToken token = default);

        /// <summary>
        /// Values at ranks.
        /// <para>Redis: <c>TDIGEST.BYRANK</c>.</para>
        /// <para>Reference implementation: <see cref="TDigestOperations.ByRank"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SketchDoublesResult> TDigestByRankAsync(DataTypeContext context, TDigestValuesRequest request, CancellationToken token = default);

        /// <summary>
        /// Values at reverse ranks.
        /// <para>Redis: <c>TDIGEST.BYREVRANK</c>.</para>
        /// <para>Reference implementation: <see cref="TDigestOperations.ByRank"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SketchDoublesResult> TDigestByRevRankAsync(DataTypeContext context, TDigestValuesRequest request, CancellationToken token = default);

        /// <summary>
        /// Mean between two cut quantiles.
        /// <para>Redis: <c>TDIGEST.TRIMMED_MEAN</c>.</para>
        /// <para>Reference implementation: <see cref="TDigestOperations.TrimmedMean"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SketchDoublesResult> TDigestTrimmedMeanAsync(DataTypeContext context, TDigestTrimmedMeanRequest request, CancellationToken token = default);

        /// <summary>
        /// Digest information.
        /// <para>Redis: <c>TDIGEST.INFO</c>.</para>
        /// <para>Reference implementation: <see cref="TDigestOperations.Info"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SketchInfoResult> TDigestInfoAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default);
    }
}
