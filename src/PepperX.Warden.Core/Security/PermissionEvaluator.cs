namespace PepperX.Warden.Core.Security
{
    using System;
    using System.Collections.Generic;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// Evaluates an effective permission set against one request (<c>AUTHENTICATION.md</c>, Permission Evaluation
    /// Order and steps 7 to 9): a matching deny wins, then every concrete operation the request needs must be
    /// permitted, otherwise the request is denied implicitly. A credential is also held to its owner's access (the
    /// owner ceiling). Pure and thread-safe.
    /// </summary>
    public static class PermissionEvaluator
    {
        /// <summary>
        /// Evaluate a request.
        /// </summary>
        /// <param name="set">The principal's effective permissions.</param>
        /// <param name="resourceType">Resource type.</param>
        /// <param name="operation">Operation; <see cref="OperationTypeEnum.Write"/> needs Create, Update, and Delete,
        /// <see cref="OperationTypeEnum.All"/> needs every operation.</param>
        /// <param name="resourceId">Target resource ID, or null for a tenant-level operation. Ignored for resource
        /// types that are not resource-scopable (<see cref="OperationScopeMap.ResourceScopable"/>).</param>
        /// <param name="adminClass">Admin-class: the fallback grants do not apply (W5.7).</param>
        /// <param name="collection">A collection read (<see cref="OperationScope.IsCollection"/>): a resource-scoped
        /// grant on any resource satisfies it; the data plane filters rows with <see cref="Filter"/>.</param>
        /// <returns>The decision. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="set"/> is null.</exception>
        public static AuthorizationDecision Evaluate(EffectivePermissionSet set, ResourceTypeEnum resourceType, OperationTypeEnum operation, string? resourceId, bool adminClass, bool collection = false)
        {
            ArgumentNullException.ThrowIfNull(set);
            AuthorizationDecision own = EvaluateOwn(set, resourceType, operation, resourceId, adminClass, collection);

            // The ceiling applies when the resolver attached the owner's set (a credential without an owner under the
            // ceiling is resolved as inactive).
            if (set.PrincipalType != PrincipalTypeEnum.Credential || set.Owner == null || !own.IsPermitted) return own;
            EffectivePermissionSet owner = set.Owner;
            if (!owner.PrincipalActive) return AuthorizationDecision.Deny(AuthorizationResultEnum.DeniedImplicit, "owner ceiling: the credential's owner is not active");
            if (owner.FullAccess) return own;
            AuthorizationDecision ceiling = EvaluateOwn(owner, resourceType, operation, resourceId, adminClass, collection);
            if (ceiling.IsPermitted) return own;
            return AuthorizationDecision.Deny(ceiling.Result == AuthorizationResultEnum.DeniedExplicit ? AuthorizationResultEnum.DeniedExplicit : AuthorizationResultEnum.DeniedImplicit, "owner ceiling: " + ceiling.Reason, ceiling.MatchedPermissions);
        }

        /// <summary>
        /// The resources, of those given, that a request may touch: each is evaluated as its own resource-scoped
        /// request. For filtering collection results.
        /// </summary>
        /// <param name="set">The principal's effective permissions.</param>
        /// <param name="resourceType">Resource type.</param>
        /// <param name="operation">Operation.</param>
        /// <param name="resourceIds">Candidate resource IDs.</param>
        /// <param name="adminClass">Admin-class.</param>
        /// <returns>The permitted IDs, in input order. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="set"/> or <paramref name="resourceIds"/> is null.</exception>
        public static List<string> Filter(EffectivePermissionSet set, ResourceTypeEnum resourceType, OperationTypeEnum operation, IEnumerable<string> resourceIds, bool adminClass)
        {
            ArgumentNullException.ThrowIfNull(set);
            ArgumentNullException.ThrowIfNull(resourceIds);
            List<string> permitted = new List<string>();
            foreach (string id in resourceIds)
            {
                if (String.IsNullOrEmpty(id)) continue;
                if (Evaluate(set, resourceType, operation, id, adminClass).IsPermitted) permitted.Add(id);
            }

            return permitted;
        }

        private static AuthorizationDecision EvaluateOwn(EffectivePermissionSet set, ResourceTypeEnum resourceType, OperationTypeEnum operation, string? resourceId, bool adminClass, bool collection)
        {
            if (!set.PrincipalActive) return AuthorizationDecision.Deny(AuthorizationResultEnum.DeniedImplicit, set.InactiveReason ?? "the principal is not active");
            bool scopable = OperationScopeMap.ResourceScopable.Contains(resourceType);
            string? target = scopable ? resourceId : null;
            bool anyResource = collection && scopable && target == null;
            List<OperationTypeEnum> needed = OperationTypes.Expand(operation);

            List<string> denies = new List<string>();
            List<string> permits = new List<string>();
            HashSet<OperationTypeEnum> covered = new HashSet<OperationTypeEnum>();
            Collect(set.Grants, resourceType, needed, target, anyResource, denies, permits, covered);
            if (!adminClass) Collect(set.FallbackGrants, resourceType, needed, target, anyResource, denies, permits, covered);

            if (denies.Count > 0) return AuthorizationDecision.Deny(AuthorizationResultEnum.DeniedExplicit, "denied by permission", denies);
            if (covered.Count == needed.Count) return new AuthorizationDecision(AuthorizationResultEnum.Permitted, "permitted", null, permits);
            return AuthorizationDecision.Deny(AuthorizationResultEnum.DeniedImplicit, "no permission grants " + resourceType + ":" + operation + (target != null ? " on this resource" : ""));
        }

        private static void Collect(IReadOnlyList<EffectiveGrant> grants, ResourceTypeEnum resourceType, List<OperationTypeEnum> needed, string? target, bool anyResource, List<string> denies, List<string> permits, HashSet<OperationTypeEnum> covered)
        {
            foreach (EffectiveGrant g in grants)
            {
                if (!g.CoversResourceType(resourceType)) continue;
                bool scoped = anyResource ? (g.ResourceScope == ResourceScopeEnum.Resource || g.CoversResource(null)) : g.CoversResource(target);
                if (!scoped) continue;

                // A resource-scoped deny does not hide the whole collection; the rows are filtered instead.
                if (anyResource && g.PermissionType == PermissionTypeEnum.Deny && g.ResourceScope == ResourceScopeEnum.Resource) continue;

                bool matched = false;
                foreach (OperationTypeEnum op in needed)
                {
                    if (!OperationTypes.Covers(g.OperationTypes, op)) continue;
                    matched = true;
                    if (g.PermissionType == PermissionTypeEnum.Permit) covered.Add(op);
                }

                if (!matched) continue;
                if (g.PermissionType == PermissionTypeEnum.Deny)
                {
                    if (!denies.Contains(g.PermissionId)) denies.Add(g.PermissionId);
                }
                else if (!permits.Contains(g.PermissionId))
                {
                    permits.Add(g.PermissionId);
                }
            }
        }
    }
}
