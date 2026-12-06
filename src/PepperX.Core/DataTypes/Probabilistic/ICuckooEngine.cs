namespace PepperX.Core.DataTypes.Probabilistic
{
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// Cuckoo filter commands (<c>CF.*</c>, Redis type <c>MBbloomCF</c>), byte-compatible with RedisBloom 8.12 through
    /// <c>CF.SCANDUMP</c>/<c>CF.LOADCHUNK</c>. Implementations call <see cref="CuckooOperations"/>.
    /// </summary>
    public interface ICuckooEngine
    {
        /// <summary>
        /// Create a filter.
        /// <para>Redis: <c>CF.RESERVE</c>.</para>
        /// <para>Reference implementation: <see cref="CuckooOperations.Reserve"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<OkResult> CuckooReserveAsync(DataTypeContext context, CuckooReserveRequest request, CancellationToken token = default);

        /// <summary>
        /// Add items, creating the filter when allowed.
        /// <para>Redis: <c>CF.ADD</c>, <c>CF.ADDNX</c>, <c>CF.INSERT</c>, <c>CF.INSERTNX</c>.</para>
        /// <para>Reference implementation: <see cref="CuckooOperations.Insert"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SketchItemsResult> CuckooAddAsync(DataTypeContext context, CuckooInsertRequest request, CancellationToken token = default);

        /// <summary>
        /// Whether items may be present.
        /// <para>Redis: <c>CF.EXISTS</c>, <c>CF.MEXISTS</c>.</para>
        /// <para>Reference implementation: <see cref="CuckooOperations.Check"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SketchItemsResult> CuckooExistsAsync(DataTypeContext context, SketchItemsRequest request, CancellationToken token = default);

        /// <summary>
        /// Fingerprint matches of an item.
        /// <para>Redis: <c>CF.COUNT</c>.</para>
        /// <para>Reference implementation: <see cref="CuckooOperations.Check"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SketchItemsResult> CuckooCountAsync(DataTypeContext context, SketchItemsRequest request, CancellationToken token = default);

        /// <summary>
        /// Delete one copy of an item.
        /// <para>Redis: <c>CF.DEL</c>.</para>
        /// <para>Reference implementation: <see cref="CuckooOperations.Delete"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SketchItemsResult> CuckooDeleteAsync(DataTypeContext context, SketchItemsRequest request, CancellationToken token = default);

        /// <summary>
        /// Move fingerprints to older sub-filters and free empty ones.
        /// <para>Redis: <c>CF.COMPACT</c>.</para>
        /// <para>Reference implementation: <see cref="CuckooOperations.Compact"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<OkResult> CuckooCompactAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default);

        /// <summary>
        /// Filter information.
        /// <para>Redis: <c>CF.INFO</c>.</para>
        /// <para>Reference implementation: <see cref="CuckooOperations.Info"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SketchInfoResult> CuckooInfoAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default);

        /// <summary>
        /// One-line details.
        /// <para>Redis: <c>CF.DEBUG</c>.</para>
        /// <para>Reference implementation: <see cref="CuckooOperations.Debug"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SketchTextResult> CuckooDebugAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default);

        /// <summary>
        /// One step of an incremental dump.
        /// <para>Redis: <c>CF.SCANDUMP</c>.</para>
        /// <para>Reference implementation: <see cref="CuckooOperations.ScanDump"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SketchDumpResult> CuckooScanDumpAsync(DataTypeContext context, SketchScanDumpRequest request, CancellationToken token = default);

        /// <summary>
        /// Restore one dump step.
        /// <para>Redis: <c>CF.LOADCHUNK</c>.</para>
        /// <para>Reference implementation: <see cref="CuckooOperations.LoadChunk"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<OkResult> CuckooLoadChunkAsync(DataTypeContext context, SketchLoadChunkRequest request, CancellationToken token = default);
    }
}
