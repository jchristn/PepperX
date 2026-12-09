namespace PepperX.Warden.Core.Security
{
    using System;
    using System.Collections.Generic;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// The computed effective permissions of one principal in one tenant (<c>AUTHENTICATION.md</c>, Effective
    /// Permissions Resolution), built under the tenant's and the global authorization versions it records. Immutable
    /// and thread-safe; cached until either version moves (W5.8).
    /// </summary>
    public sealed class EffectivePermissionSet
    {
        /// <summary>
        /// Tenant. Never null.
        /// </summary>
        public string TenantId { get; }

        /// <summary>
        /// Principal type.
        /// </summary>
        public PrincipalTypeEnum PrincipalType { get; }

        /// <summary>
        /// Principal ID (user or credential). Never null.
        /// </summary>
        public string PrincipalId { get; }

        /// <summary>
        /// False when the principal, its tenant, or (for a credential) the credential itself is missing, disabled, or
        /// expired; such a set permits nothing.
        /// </summary>
        public bool PrincipalActive { get; }

        /// <summary>
        /// Why <see cref="PrincipalActive"/> is false, or null.
        /// </summary>
        public string? InactiveReason { get; }

        /// <summary>
        /// The user has every permission in the tenant without RBAC (<c>IsAdmin</c>, or <c>IsTenantAdmin</c> in this
        /// tenant). Used as the owner ceiling of the user's credentials; never true for a credential.
        /// </summary>
        public bool FullAccess { get; }

        /// <summary>
        /// The expanded grants. Never null.
        /// </summary>
        public IReadOnlyList<EffectiveGrant> Grants { get; }

        /// <summary>
        /// The unassigned-principal compatibility grants, applied only to operations that are not admin-class (W5.7).
        /// Empty unless the principal has no assignments and the fallback is enabled. Never null.
        /// </summary>
        public IReadOnlyList<EffectiveGrant> FallbackGrants { get; }

        /// <summary>
        /// For a credential: the owning user's set, the owner ceiling (step 7), or null when the ceiling is off or the
        /// credential has no owner.
        /// </summary>
        public EffectivePermissionSet? Owner { get; }

        /// <summary>
        /// For a credential: the owning user's ID, or null.
        /// </summary>
        public string? OwnerId { get; }

        /// <summary>
        /// Tenant authorization version the set was built under.
        /// </summary>
        public long TenantVersion { get; }

        /// <summary>
        /// Global authorization version the set was built under.
        /// </summary>
        public long GlobalVersion { get; }

        /// <summary>
        /// When the set was built (UTC).
        /// </summary>
        public DateTime BuiltUtc { get; } = DateTime.UtcNow;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="principalType">Principal type.</param>
        /// <param name="principalId">Principal ID.</param>
        /// <param name="principalActive">Whether the principal is usable.</param>
        /// <param name="inactiveReason">Why not, or null.</param>
        /// <param name="fullAccess">Full access in the tenant without RBAC.</param>
        /// <param name="grants">Grants, or null for none.</param>
        /// <param name="fallbackGrants">Fallback grants, or null for none.</param>
        /// <param name="owner">Owner ceiling set, or null.</param>
        /// <param name="ownerId">Owner ID, or null.</param>
        /// <param name="tenantVersion">Tenant version.</param>
        /// <param name="globalVersion">Global version.</param>
        /// <exception cref="ArgumentException"><paramref name="tenantId"/> or <paramref name="principalId"/> is null or
        /// empty.</exception>
        public EffectivePermissionSet(string tenantId, PrincipalTypeEnum principalType, string principalId, bool principalActive, string? inactiveReason, bool fullAccess, IEnumerable<EffectiveGrant>? grants, IEnumerable<EffectiveGrant>? fallbackGrants, EffectivePermissionSet? owner, string? ownerId, long tenantVersion, long globalVersion)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            ArgumentException.ThrowIfNullOrEmpty(principalId);
            TenantId = tenantId;
            PrincipalType = principalType;
            PrincipalId = principalId;
            PrincipalActive = principalActive;
            InactiveReason = inactiveReason;
            FullAccess = fullAccess;
            Grants = grants != null ? new List<EffectiveGrant>(grants) : new List<EffectiveGrant>();
            FallbackGrants = fallbackGrants != null ? new List<EffectiveGrant>(fallbackGrants) : new List<EffectiveGrant>();
            Owner = owner;
            OwnerId = ownerId;
            TenantVersion = tenantVersion;
            GlobalVersion = globalVersion;
        }
    }
}
