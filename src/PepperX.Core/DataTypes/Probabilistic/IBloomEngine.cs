namespace PepperX.Core.DataTypes.Probabilistic
{
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// Scalable Bloom filter commands (<c>BF.*</c>, Redis type <c>MBbloom--</c>), byte-compatible with RedisBloom 8.12
    /// through <c>BF.SCANDUMP</c>/<c>BF.LOADCHUNK</c>. Implementations call <see cref="BloomOperations"/> over a
    /// <see cref="SketchKeyState"/> and persist per its flags.
    /// </summary>
    public interface IBloomEngine
    {
        /// <summary>
        /// Create a filter.
        /// <para>Redis: <c>BF.RESERVE</c>.</para>
        /// <para>Reference implementation: <see cref="BloomOperations.Reserve"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<OkResult> BloomReserveAsync(DataTypeContext context, BloomReserveRequest request, CancellationToken token = default);

        /// <summary>
        /// Add items, creating the filter when allowed.
        /// <para>Redis: <c>BF.ADD</c>, <c>BF.MADD</c>, <c>BF.INSERT</c>.</para>
        /// <para>Reference implementation: <see cref="BloomOperations.Insert"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SketchItemsResult> BloomAddAsync(DataTypeContext context, BloomInsertRequest request, CancellationToken token = default);

        /// <summary>
        /// Whether items may be present.
        /// <para>Redis: <c>BF.EXISTS</c>, <c>BF.MEXISTS</c>.</para>
        /// <para>Reference implementation: <see cref="BloomOperations.Exists"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SketchItemsResult> BloomExistsAsync(DataTypeContext context, SketchItemsRequest request, CancellationToken token = default);

        /// <summary>
        /// Items added.
        /// <para>Redis: <c>BF.CARD</c>.</para>
        /// <para>Reference implementation: <see cref="BloomOperations.Card"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<CountResult> BloomCardAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default);

        /// <summary>
        /// Filter information.
        /// <para>Redis: <c>BF.INFO</c>.</para>
        /// <para>Reference implementation: <see cref="BloomOperations.Info"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SketchInfoResult> BloomInfoAsync(DataTypeContext context, BloomInfoRequest request, CancellationToken token = default);

        /// <summary>
        /// Per-link details.
        /// <para>Redis: <c>BF.DEBUG</c>.</para>
        /// <para>Reference implementation: <see cref="BloomOperations.Debug"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SketchTextResult> BloomDebugAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default);

        /// <summary>
        /// One step of an incremental dump.
        /// <para>Redis: <c>BF.SCANDUMP</c>.</para>
        /// <para>Reference implementation: <see cref="BloomOperations.ScanDump"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SketchDumpResult> BloomScanDumpAsync(DataTypeContext context, SketchScanDumpRequest request, CancellationToken token = default);

        /// <summary>
        /// Restore one dump step.
        /// <para>Redis: <c>BF.LOADCHUNK</c>.</para>
        /// <para>Reference implementation: <see cref="BloomOperations.LoadChunk"/>; errors are its <see cref="PepperX.Core.Exceptions.CommandException"/> texts, plus
        /// <c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> for writes in Memory mode.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<OkResult> BloomLoadChunkAsync(DataTypeContext context, SketchLoadChunkRequest request, CancellationToken token = default);
    }
}
