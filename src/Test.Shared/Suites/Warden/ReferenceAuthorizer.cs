namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// An authorizer written independently of Warden's, straight from <c>AUTHENTICATION.md</c> (Permission
    /// Evaluation Order, Resource Scope, Default Permissions By Role) and archive/WARDEN_PLAN.md W5.2: the acceptance test
    /// compares Warden's decisions with this one over a generated matrix. It shares no code with
    /// <c>PepperX.Warden.Core.Security</c>.
    /// </summary>
    public static class ReferenceAuthorizer
    {
        private static readonly ResourceTypeEnum[] _Scopable = new ResourceTypeEnum[]
        {
            ResourceTypeEnum.Container, ResourceTypeEnum.Object, ResourceTypeEnum.ObjectVersion, ResourceTypeEnum.SearchIndex, ResourceTypeEnum.Backup, ResourceTypeEnum.Analytics, ResourceTypeEnum.Snapshot, ResourceTypeEnum.SnapshotContent
        };

        /// <summary>
        /// Decide a request for a user's grants.
        /// </summary>
        /// <param name="grants">Grants.</param>
        /// <param name="type">Resource type.</param>
        /// <param name="op">Operation.</param>
        /// <param name="resourceId">Resource, or null.</param>
        /// <returns>Permitted, DeniedExplicit, or DeniedImplicit.</returns>
        public static AuthorizationResultEnum Decide(IEnumerable<ReferenceGrant> grants, ResourceTypeEnum type, OperationTypeEnum op, string? resourceId)
        {
            string? target = Array.IndexOf(_Scopable, type) >= 0 ? resourceId : null;
            List<OperationTypeEnum> required = new List<OperationTypeEnum>();
            if (op == OperationTypeEnum.All) required.AddRange(new OperationTypeEnum[] { OperationTypeEnum.Create, OperationTypeEnum.Read, OperationTypeEnum.Update, OperationTypeEnum.Delete, OperationTypeEnum.Execute, OperationTypeEnum.Admin });
            else if (op == OperationTypeEnum.Write) required.AddRange(new OperationTypeEnum[] { OperationTypeEnum.Create, OperationTypeEnum.Update, OperationTypeEnum.Delete });
            else required.Add(op);

            List<ReferenceGrant> applicable = new List<ReferenceGrant>();
            foreach (ReferenceGrant g in grants)
            {
                bool typeOk = g.Types.Contains(ResourceTypeEnum.All) || g.Types.Contains(type);
                bool scopeOk = g.ResourceScoped ? (target != null && g.ResourceId == target) : (target == null || g.Inherits);
                if (typeOk && scopeOk) applicable.Add(g);
            }

            foreach (ReferenceGrant g in applicable)
            {
                if (!g.Deny) continue;
                foreach (OperationTypeEnum o in required)
                {
                    if (Grants(g, o)) return AuthorizationResultEnum.DeniedExplicit;
                }
            }

            foreach (OperationTypeEnum o in required)
            {
                bool any = false;
                foreach (ReferenceGrant g in applicable)
                {
                    if (!g.Deny && Grants(g, o)) any = true;
                }

                if (!any) return AuthorizationResultEnum.DeniedImplicit;
            }

            return AuthorizationResultEnum.Permitted;
        }

        /// <summary>
        /// Decide a request for a credential under the owner ceiling.
        /// </summary>
        /// <param name="credential">The credential's grants.</param>
        /// <param name="owner">The owner's grants.</param>
        /// <param name="ownerFull">The owner is a tenant administrator.</param>
        /// <param name="type">Resource type.</param>
        /// <param name="op">Operation.</param>
        /// <param name="resourceId">Resource, or null.</param>
        /// <returns>Permitted, DeniedExplicit, or DeniedImplicit.</returns>
        public static AuthorizationResultEnum DecideCredential(IEnumerable<ReferenceGrant> credential, IEnumerable<ReferenceGrant> owner, bool ownerFull, ResourceTypeEnum type, OperationTypeEnum op, string? resourceId)
        {
            AuthorizationResultEnum own = Decide(credential, type, op, resourceId);
            if (own != AuthorizationResultEnum.Permitted || ownerFull) return own;
            AuthorizationResultEnum ceiling = Decide(owner, type, op, resourceId);
            return ceiling;
        }

        /// <summary>
        /// A built-in role's grants at a scope, from the requirements (not from Warden's definitions).
        /// </summary>
        /// <param name="role">Role name.</param>
        /// <param name="resourceScoped">Resource-scoped assignment.</param>
        /// <param name="resourceId">Resource of a resource-scoped assignment.</param>
        /// <param name="inherits">Tenant assignment inherits to resources.</param>
        /// <returns>The grants.</returns>
        public static List<ReferenceGrant> BuiltIn(string role, bool resourceScoped, string? resourceId, bool inherits)
        {
            ResourceTypeEnum[] identity = new ResourceTypeEnum[]
            {
                ResourceTypeEnum.User, ResourceTypeEnum.Credential, ResourceTypeEnum.Session, ResourceTypeEnum.Role,
                ResourceTypeEnum.Permission, ResourceTypeEnum.Assignment, ResourceTypeEnum.Audit, ResourceTypeEnum.Tenant
            };
            List<ResourceTypeEnum> identityRead = new List<ResourceTypeEnum>(identity);
            identityRead.Add(ResourceTypeEnum.RequestHistory);

            List<ReferenceGrant> list = new List<ReferenceGrant>();
            switch (role)
            {
                case "TenantAdmin":
                    list.Add(Make(new ResourceTypeEnum[] { ResourceTypeEnum.All }, new OperationTypeEnum[] { OperationTypeEnum.All }));
                    break;
                case "SecurityAdmin":
                    list.Add(Make(identity, new OperationTypeEnum[] { OperationTypeEnum.Admin }));
                    list.Add(Make(identityRead.ToArray(), new OperationTypeEnum[] { OperationTypeEnum.Read }));
                    break;
                case "Auditor":
                    list.Add(Make(identityRead.ToArray(), new OperationTypeEnum[] { OperationTypeEnum.Read }));
                    break;
                case "ContainerAdmin":
                    list.Add(Make(new ResourceTypeEnum[] { ResourceTypeEnum.Container, ResourceTypeEnum.Object, ResourceTypeEnum.ObjectVersion, ResourceTypeEnum.SearchIndex, ResourceTypeEnum.Backup, ResourceTypeEnum.Analytics, ResourceTypeEnum.Snapshot, ResourceTypeEnum.SnapshotContent }, new OperationTypeEnum[] { OperationTypeEnum.All }));
                    break;
                case "Editor":
                    list.Add(Make(new ResourceTypeEnum[] { ResourceTypeEnum.Object, ResourceTypeEnum.SearchIndex, ResourceTypeEnum.Channel, ResourceTypeEnum.Script }, new OperationTypeEnum[] { OperationTypeEnum.Read, OperationTypeEnum.Create, OperationTypeEnum.Update, OperationTypeEnum.Delete }));
                    list.Add(Make(new ResourceTypeEnum[] { ResourceTypeEnum.Container, ResourceTypeEnum.Snapshot }, new OperationTypeEnum[] { OperationTypeEnum.Read }));
                    break;
                case "Viewer":
                    list.Add(Make(new ResourceTypeEnum[] { ResourceTypeEnum.Container, ResourceTypeEnum.Snapshot, ResourceTypeEnum.Object, ResourceTypeEnum.SearchIndex, ResourceTypeEnum.Channel, ResourceTypeEnum.Script }, new OperationTypeEnum[] { OperationTypeEnum.Read }));
                    break;
                case "TenantMember":
                    list.Add(Make(new ResourceTypeEnum[] { ResourceTypeEnum.Tenant }, new OperationTypeEnum[] { OperationTypeEnum.Read }));
                    break;
                case "Custom":
                    break;
                default:
                    throw new ArgumentException("Unknown role " + role);
            }

            foreach (ReferenceGrant g in list)
            {
                g.ResourceScoped = resourceScoped;
                g.ResourceId = resourceScoped ? resourceId : null;
                g.Inherits = inherits;
            }

            return list;
        }

        private static ReferenceGrant Make(ResourceTypeEnum[] types, OperationTypeEnum[] ops)
        {
            ReferenceGrant g = new ReferenceGrant();
            g.Types = new HashSet<ResourceTypeEnum>(types);
            g.Operations = new HashSet<OperationTypeEnum>(ops);
            return g;
        }

        private static bool Grants(ReferenceGrant g, OperationTypeEnum o)
        {
            if (g.Operations.Contains(OperationTypeEnum.All) || g.Operations.Contains(o)) return true;
            return g.Operations.Contains(OperationTypeEnum.Write) && (o == OperationTypeEnum.Create || o == OperationTypeEnum.Update || o == OperationTypeEnum.Delete);
        }
    }
}
