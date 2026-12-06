namespace PepperX.Core.DataTypes.Engine
{
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Whole-value operations for the object protocols and transactions: envelope reads and replacement (D12) and
    /// the version read behind <c>WATCH</c> (D10).
    /// </summary>
    public interface IValueEngine
    {
        /// <summary>
        /// Read a structured value as its envelope, ordered and paged per <see cref="ValueEnvelopePager"/>,
        /// under the key lock so the snapshot is consistent (D11). A string returns
        /// <see cref="ValueTypeEnum.String"/> with no envelope. Never touches the LRU clock when
        /// <see cref="DataTypeContext.NoTouch"/> is set.
        /// <para>Redis: <c>GET /object</c>, <c>S3 GetObject</c>, <c>WebSocket Read</c>, <c>pepperx_object_read</c>.</para>
        /// <para>Complexity: Memory O(N) for the members returned plus O(offset) to skip; Durable O(N + offset)
        /// through ordered member queries.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description>None.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<ValueReadResult> ValueReadAsync(DataTypeContext context, ValueReadRequest request, CancellationToken token = default);

        /// <summary>
        /// Replace the key's value (of any type) with the envelope's value, atomically under the key lock,
        /// setting labels, tags, metadata object, and expiry as a string write does. Publishes <c>Written</c>
        /// (D22) and bumps the version.
        /// <para>Redis: <c>PUT /object (application/vnd.pepperx.value+json)</c>, <c>S3 PutObject</c>, <c>WebSocket Write</c>, <c>pepperx_object_write</c>.</para>
        /// <para>Complexity: O(N) in the members written in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> (Memory mode; raised as
        /// <see cref="PepperX.Core.Exceptions.InsufficientStorageException"/>, which the protocols map).</description></item>
        /// <item><description><see cref="PepperX.Core.Exceptions.ObjectAlreadyExistsException"/> with
        /// <see cref="ValueReplaceRequest.NoOverwrite"/>.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<ValueReplaceResult> ValueReplaceAsync(DataTypeContext context, ValueReplaceRequest request, CancellationToken token = default);

        /// <summary>
        /// Read a key's existence, extent id, version, and type without touching its LRU clock. An expired key
        /// reads as missing.
        /// <para>Redis: <c>WATCH</c>, <c>x-pepperx-version</c>.</para>
        /// <para>Complexity: O(1) in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description>None.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<KeyVersionResult> ValueVersionAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default);
    }
}
