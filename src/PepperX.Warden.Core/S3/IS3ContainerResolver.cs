namespace PepperX.Warden.Core.S3
{
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// What the S3 data plane (W9) needs from the container namespace (W7): bucket name to backend container for a
    /// tenant, the tenant's buckets, and the create and delete flows (W7.2, W7.3). The S3 surface rewrites bucket names
    /// in paths, <c>x-amz-copy-source</c>, and responses from the mappings this returns; it never stores mappings
    /// itself. Implementations must be thread-safe and must never return another tenant's bucket.
    /// </summary>
    public interface IS3ContainerResolver
    {
        /// <summary>
        /// Resolve a tenant's active bucket by its frontend name.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="bucketName">Frontend bucket name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The mapping, or null when the tenant has no active bucket of that name.</returns>
        Task<S3BucketMapping?> ResolveAsync(string tenantId, string bucketName, CancellationToken token = default);

        /// <summary>
        /// List the tenant's active buckets, ordered by name.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The buckets. Never null.</returns>
        Task<List<S3BucketMapping>> ListAsync(string tenantId, CancellationToken token = default);

        /// <summary>
        /// Begin <c>CreateBucket</c> (W7.2): reserve the frontend name with a new backend name (a <c>Provisioning</c>
        /// row). The request is then forwarded under the backend name and <see cref="CompleteCreateAsync"/> is called with
        /// the backend's answer.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="bucketName">Frontend bucket name, already checked against PepperX's naming rules.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The reserved mapping, or null when the tenant already uses the name.</returns>
        /// <exception cref="System.ArgumentException">The name is reserved (W7.6).</exception>
        Task<S3BucketMapping?> BeginCreateAsync(string tenantId, string bucketName, CancellationToken token = default);

        /// <summary>
        /// Finish <c>CreateBucket</c>: mark the mapping active when the backend created the container, or remove the
        /// reservation when it did not.
        /// </summary>
        /// <param name="mapping">Mapping from <see cref="BeginCreateAsync"/>.</param>
        /// <param name="succeeded">Whether the backend answered 2xx.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        Task CompleteCreateAsync(S3BucketMapping mapping, bool succeeded, CancellationToken token = default);

        /// <summary>
        /// Begin <c>DeleteBucket</c> (W7.3): mark the mapping <c>Deleting</c>.
        /// </summary>
        /// <param name="mapping">Mapping from <see cref="ResolveAsync"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when marked; false when the mapping is gone or already being changed.</returns>
        Task<bool> BeginDeleteAsync(S3BucketMapping mapping, CancellationToken token = default);

        /// <summary>
        /// Finish <c>DeleteBucket</c>: remove the mapping when the backend deleted the container, or make it active again
        /// when it did not (for example <c>BucketNotEmpty</c>).
        /// </summary>
        /// <param name="mapping">Mapping.</param>
        /// <param name="succeeded">Whether the backend answered 2xx.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        Task CompleteDeleteAsync(S3BucketMapping mapping, bool succeeded, CancellationToken token = default);
    }
}
