namespace PepperX.Warden.Core.Responses
{
    using System;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// A protection policy as a tenant sees it: what it does, and nothing about the storage nodes behind it.
    /// </summary>
    public class TenantProtectionPolicy
    {
        /// <summary>
        /// Identifier, for <c>ProtectionPolicyId</c> of a container.
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// Name.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// Copies or erasure coding.
        /// </summary>
        public ProtectionSchemeEnum Scheme { get; set; } = ProtectionSchemeEnum.Replication;

        /// <summary>
        /// Copies, or null with erasure coding.
        /// </summary>
        public int? Copies { get; set; } = null;

        /// <summary>
        /// Data shards, or null with copies.
        /// </summary>
        public int? DataShards { get; set; } = null;

        /// <summary>
        /// Parity shards, or null with copies.
        /// </summary>
        public int? ParityShards { get; set; } = null;

        /// <summary>
        /// What two shards of an object never share.
        /// </summary>
        public FailureDomainLevelEnum FailureDomainLevel { get; set; } = FailureDomainLevelEnum.Host;

        /// <summary>
        /// Bytes stored for each byte of data.
        /// </summary>
        public double StorageOverhead { get; set; } = 1;

        /// <summary>
        /// Whether containers that name no policy follow this one.
        /// </summary>
        public bool IsDefault { get; set; } = false;

        /// <summary>
        /// Whether the storage can hold the policy at the moment.
        /// </summary>
        public bool Available { get; set; } = true;

        /// <summary>
        /// Build from a policy of PepperX.
        /// </summary>
        /// <param name="policy">Policy.</param>
        /// <returns>The tenant's view. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="policy"/> is null.</exception>
        public static TenantProtectionPolicy From(ProtectionPolicy policy)
        {
            ArgumentNullException.ThrowIfNull(policy);
            return new TenantProtectionPolicy
            {
                Id = policy.Id,
                Name = policy.Name,
                Scheme = policy.Scheme,
                Copies = policy.Copies,
                DataShards = policy.DataShards,
                ParityShards = policy.ParityShards,
                FailureDomainLevel = policy.FailureDomainLevel,
                StorageOverhead = policy.StorageOverhead,
                IsDefault = policy.IsDefault,
                Available = policy.IsSatisfiable
            };
        }
    }
}
