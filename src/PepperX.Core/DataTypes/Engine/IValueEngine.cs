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
        /// Read one version of a key by version ID (S3_VERSIONING_PLAN.md D10, V25): the current version or a
        /// noncurrent one, as its envelope, ordered and paged as <see cref="ValueReadAsync"/> pages the current value,
        /// under the key lock. A string version returns <see cref="ValueTypeEnum.String"/> with no envelope (the caller
        /// reads its bytes through the string path). A delete marker returns <see cref="ValueReadResult.IsDeleteMarker"/>
        /// with <see cref="ValueReadResult.Exists"/> false; an unknown version ID returns neither. Never touches the
        /// LRU clock.
        /// <para>Redis: none (object protocols only: <c>GET /object?versionId=</c>, <c>S3 GetObject versionId</c>,
        /// <c>WebSocket Read</c>, <c>pepperx_object_read</c>).</para>
        /// <para>Complexity: O(N) for the members returned plus O(offset) to skip, plus O(V) in the key's versions to
        /// find the version (Memory).</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description>None.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<ValueReadResult> ValueReadVersionAsync(DataTypeContext context, ValueVersionReadRequest request, CancellationToken token = default);

        /// <summary>
        /// Restore one version of a structured value (S3_VERSIONING_PLAN.md D10, V25): a copy of the version, with its
        /// labels and tags and no expiry, becomes the key's new current version, atomically under the key lock; the
        /// current value is retired by the container's versioning rules as any write retires it. Restoring the current
        /// version writes a copy of it as a new version, as S3 <c>CopyObject</c> of a version onto its key does.
        /// Publishes <c>Written</c>. A string version is not restored here (<see cref="ValueRestoreVersionResult.Restored"/>
        /// false, <see cref="ValueRestoreVersionResult.ValueType"/> String); an unknown version or a delete marker is
        /// <see cref="ValueRestoreVersionResult.Found"/> false.
        /// <para>Redis: none (object protocols only).</para>
        /// <para>Complexity: O(N) in the members copied in both modes.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> (Memory mode; raised as
        /// <see cref="PepperX.Core.Exceptions.InsufficientStorageException"/>).</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<ValueRestoreVersionResult> ValueRestoreVersionAsync(DataTypeContext context, ValueRestoreVersionRequest request, CancellationToken token = default);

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
