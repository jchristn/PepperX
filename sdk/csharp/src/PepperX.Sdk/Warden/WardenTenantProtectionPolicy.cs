namespace PepperX.Sdk.Warden
{
    using System;
    using PepperX.Sdk.Models;

    /// <summary>
    /// A protection policy that a tenant may choose for its containers.
    /// </summary>
    public class WardenTenantProtectionPolicy
    {
        #region Public-Members

        /// <summary>
        /// Identifier, for <c>ProtectionPolicyId</c> when a container is created and <c>PolicyId</c> of its protection.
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

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenTenantProtectionPolicy()
        {
        }

        #endregion
    }
}
