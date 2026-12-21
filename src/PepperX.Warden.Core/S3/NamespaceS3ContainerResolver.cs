namespace PepperX.Warden.Core.S3
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Services;

    /// <summary>
    /// The S3 data plane's view of the container namespace (W9 over W7): buckets are a tenant's frontend containers in
    /// <c>Database.Containers</c>, resolved through <see cref="ContainerNamespaceService"/> (only <c>Active</c> ones
    /// resolve or list), and <c>CreateBucket</c> and <c>DeleteBucket</c> move records through the same
    /// <c>Provisioning</c>, <c>Active</c>, and <c>Deleting</c> states as <see cref="ContainerProvisioningService"/>.
    /// Authorization is the S3 handler's (it authorizes before calling); this class only keeps the mapping.
    /// <para>
    /// The difference from <see cref="ContainerProvisioningService.CreateAsync"/>: the S3 handler forwards
    /// <c>CreateBucket</c> itself through Switchboard and reports only whether the node answered 2xx. W7.2's single
    /// retry with a new backend name on a backend 409 is therefore not possible here: the client's request has already
    /// been answered by the node when <see cref="CompleteCreateAsync"/> runs, and the response transform cannot send the
    /// request again. Backend names carry 11 random base-36 characters after a millisecond timestamp, so a collision
    /// on a fresh name is not expected in practice; if one happens the client gets the node's 409 (with the name
    /// rewritten) and the reservation is removed, so a retry by the client gets a new name.
    /// </para>
    /// <para>
    /// A failed create removes the reservation. When the node answered with an error after creating the container
    /// anyway, the backend container is left unmapped and the reconciler (W7.4) records it as an orphan; backend data
    /// is never deleted automatically. When the replica stops before the node answers, the record stays
    /// <c>Provisioning</c> (or <c>Deleting</c>) and the reconciler finishes or rolls it back after
    /// <see cref="NamespaceOptions.PendingGraceSeconds"/>, by whether the backend container exists.
    /// </para>
    /// Thread-safe.
    /// </summary>
    public sealed class NamespaceS3ContainerResolver : IS3ContainerResolver
    {
        private const int _PageSize = 1000;
        private const int _MaxPages = 1000;
        /// <summary>
        /// Snapshot and backup ownership (S10 in <c>archive/SNAPSHOTS_AND_CLONES_PLAN.md</c>), or null. When set, a bucket delete
        /// first records the owner of every snapshot and backup the node holds of the container.
        /// </summary>
        public OwnershipService? Ownership { get; set; } = null;

        private readonly ContainerNamespaceService _Namespace;
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="ns">The container namespace; its driver and options are used.</param>
        /// <exception cref="ArgumentNullException"><paramref name="ns"/> is null.</exception>
        public NamespaceS3ContainerResolver(ContainerNamespaceService ns)
        {
            _Namespace = ns ?? throw new ArgumentNullException(nameof(ns));
            _Database = ns.Database;
        }

        /// <inheritdoc />
        public async Task<S3BucketMapping?> ResolveAsync(string tenantId, string bucketName, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(tenantId) || String.IsNullOrEmpty(bucketName)) return null;
            FrontendContainer? container = await _Namespace.ResolveAsync(tenantId, bucketName, token).ConfigureAwait(false);
            return container == null ? null : ToMapping(container);
        }

        /// <inheritdoc />
        public async Task<List<S3BucketMapping>> ListAsync(string tenantId, CancellationToken token = default)
        {
            List<S3BucketMapping> buckets = new List<S3BucketMapping>();
            if (String.IsNullOrEmpty(tenantId)) return buckets;
            EnumerationQuery query = new EnumerationQuery();
            query.MaxResults = _PageSize;
            query.Ordering = EnumerationOrderEnum.NameAscending;
            for (int page = 0; page < _MaxPages; page++)
            {
                query.Skip = page * _PageSize;
                EnumerationResult<FrontendContainer> result = await _Database.Containers.EnumerateAsync(tenantId, query, token).ConfigureAwait(false);
                foreach (FrontendContainer container in result.Objects)
                {
                    if (container.State == ContainerStateEnum.Active) buckets.Add(ToMapping(container));
                }

                if (result.EndOfResults || result.Objects.Count == 0) break;
            }

            buckets.Sort((x, y) => String.CompareOrdinal(x.Name, y.Name));
            return buckets;
        }

        /// <inheritdoc />
        public async Task<S3BucketMapping?> BeginCreateAsync(string tenantId, string bucketName, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            if (!ContainerNameRules.IsValidName(bucketName)) throw new ArgumentException("The bucket name is not a valid container name.", nameof(bucketName));
            if (ContainerNameRules.IsReserved(bucketName, _Namespace.Options)) throw new ArgumentException("The bucket name is reserved.", nameof(bucketName));

            if (await _Database.Containers.ReadByNameAsync(tenantId, bucketName, token).ConfigureAwait(false) != null) return null;
            FrontendContainer record = new FrontendContainer();
            record.TenantId = tenantId;
            record.Name = bucketName;
            record.State = ContainerStateEnum.Provisioning;
            for (int i = 0; i < 2; i++)
            {
                record.BackendName = ContainerNameRules.NewBackendName(_Namespace.Options.BackendPrefix);
                FrontendContainer? created = await _Database.Containers.CreateAsync(record, token).ConfigureAwait(false);
                if (created != null) return ToMapping(created);

                // Either another request took the name (unique per tenant) or the backend name collided (unique
                // globally); only the second is worth another try.
                if (await _Database.Containers.ReadByNameAsync(tenantId, bucketName, token).ConfigureAwait(false) != null) return null;
            }

            return null;
        }

        /// <inheritdoc />
        public async Task CompleteCreateAsync(S3BucketMapping mapping, bool succeeded, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(mapping);
            if (succeeded)
            {
                await _Database.Containers.TransitionAsync(mapping.TenantId, mapping.ContainerId, ContainerStateEnum.Provisioning, ContainerStateEnum.Active, token).ConfigureAwait(false);
            }
            else
            {
                await _Database.Containers.DeleteInStateAsync(mapping.TenantId, mapping.ContainerId, ContainerStateEnum.Provisioning, token).ConfigureAwait(false);
            }

            await _Namespace.InvalidateAsync(ToContainer(mapping), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<bool> BeginDeleteAsync(S3BucketMapping mapping, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(mapping);
            bool moved = await _Database.Containers.TransitionAsync(mapping.TenantId, mapping.ContainerId, ContainerStateEnum.Active, ContainerStateEnum.Deleting, token).ConfigureAwait(false);
            if (!moved) return false;
            FrontendContainer container = ToContainer(mapping);
            await _Namespace.InvalidateAsync(container, token).ConfigureAwait(false);
            OwnershipService? ownership = Ownership;
            if (ownership != null) await ownership.RetireAsync(container, token).ConfigureAwait(false);
            return true;
        }

        /// <inheritdoc />
        public async Task CompleteDeleteAsync(S3BucketMapping mapping, bool succeeded, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(mapping);
            if (succeeded)
            {
                await _Database.Containers.DeleteInStateAsync(mapping.TenantId, mapping.ContainerId, ContainerStateEnum.Deleting, token).ConfigureAwait(false);
            }
            else
            {
                await _Database.Containers.TransitionAsync(mapping.TenantId, mapping.ContainerId, ContainerStateEnum.Deleting, ContainerStateEnum.Active, token).ConfigureAwait(false);
            }

            await _Namespace.InvalidateAsync(ToContainer(mapping), token).ConfigureAwait(false);
        }

        private static S3BucketMapping ToMapping(FrontendContainer container)
        {
            S3BucketMapping mapping = new S3BucketMapping();
            mapping.TenantId = container.TenantId;
            mapping.ContainerId = container.Id;
            mapping.Name = container.Name;
            mapping.BackendName = container.BackendName;
            mapping.CreatedUtc = container.CreatedUtc;
            return mapping;
        }

        private static FrontendContainer ToContainer(S3BucketMapping mapping)
        {
            FrontendContainer container = new FrontendContainer();
            container.Id = mapping.ContainerId;
            container.TenantId = mapping.TenantId;
            container.Name = mapping.Name;
            container.BackendName = mapping.BackendName;
            return container;
        }
    }
}
