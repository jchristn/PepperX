namespace PepperX.Warden.Core.Security
{
    using System;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// Who may set a user's <c>IsAdmin</c> and <c>IsTenantAdmin</c> flags, and who may change a system administrator's
    /// user record (decided by the user, 2026-12-09). <c>IsAdmin</c> is set or cleared only by a system administrator (an
    /// administrator principal, the administrator API key, or a user with <c>IsAdmin</c>). <c>IsTenantAdmin</c> is set or
    /// cleared by a system administrator or by a tenant administrator of the user's own tenant (a user with
    /// <c>IsTenantAdmin</c> acting in that tenant). RBAC grants never count: a role, even <c>TenantAdmin</c>, does not
    /// make its holder a tenant administrator here. A user record that carries <c>IsAdmin</c> is changed, deleted, or
    /// nuked only by a system administrator, so a tenant administrator cannot take over a system administrator's account.
    /// A credential never counts as either kind of administrator. Thread-safe; stateless.
    /// </summary>
    public static class AdminFlagPolicy
    {
        /// <summary>
        /// Whether the caller is a system administrator.
        /// </summary>
        /// <param name="caller">The authenticated request.</param>
        /// <returns>True for an administrator principal, the administrator API key, or a user with <c>IsAdmin</c>.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="caller"/> is null.</exception>
        public static bool IsSystemAdministrator(RequestContext caller)
        {
            ArgumentNullException.ThrowIfNull(caller);
            return caller.IsAdmin;
        }

        /// <summary>
        /// Whether the caller is a tenant administrator of <paramref name="tenantId"/>: a user with <c>IsTenantAdmin</c>
        /// whose own tenant is that tenant.
        /// </summary>
        /// <param name="caller">The authenticated request.</param>
        /// <param name="tenantId">Tenant.</param>
        /// <returns>True when the caller administers that tenant through the flag.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="caller"/> is null.</exception>
        public static bool IsTenantAdministratorOf(RequestContext caller, string? tenantId)
        {
            ArgumentNullException.ThrowIfNull(caller);
            if (String.IsNullOrEmpty(tenantId) || !caller.IsAuthenticated) return false;
            User? user = caller.Authentication.User;
            if (caller.Authentication.PrincipalType != PrincipalTypeEnum.User || user == null) return false;
            return user.IsTenantAdmin && String.Equals(user.TenantId, tenantId, StringComparison.Ordinal);
        }

        /// <summary>
        /// Check a create or update of a user's flags.
        /// </summary>
        /// <param name="caller">The authenticated request.</param>
        /// <param name="tenantId">The user's tenant.</param>
        /// <param name="existing">The record before the change, or null on create.</param>
        /// <param name="isAdmin">Requested <c>IsAdmin</c>, or null to keep (false on create).</param>
        /// <param name="isTenantAdmin">Requested <c>IsTenantAdmin</c>, or null to keep (false on create).</param>
        /// <returns>Null when allowed, otherwise the reason it is refused (403).</returns>
        /// <exception cref="ArgumentNullException"><paramref name="caller"/> is null.</exception>
        public static string? CheckFlags(RequestContext caller, string tenantId, User? existing, bool? isAdmin, bool? isTenantAdmin)
        {
            ArgumentNullException.ThrowIfNull(caller);
            bool system = IsSystemAdministrator(caller);
            bool currentAdmin = existing != null && existing.IsAdmin;
            bool currentTenantAdmin = existing != null && existing.IsTenantAdmin;
            bool wantAdmin = isAdmin ?? currentAdmin;
            bool wantTenantAdmin = isTenantAdmin ?? currentTenantAdmin;

            if (wantAdmin != currentAdmin && !system) return "Only a system administrator may set or clear IsAdmin.";
            if (wantTenantAdmin != currentTenantAdmin && !system && !IsTenantAdministratorOf(caller, tenantId))
            {
                return "Only a system administrator or a tenant administrator of this tenant may set or clear IsTenantAdmin.";
            }

            return null;
        }

        /// <summary>
        /// Check a change to an existing user record that does not touch the flags (profile, password, active, delete,
        /// nuke): a record carrying <c>IsAdmin</c> may be changed only by a system administrator.
        /// </summary>
        /// <param name="caller">The authenticated request.</param>
        /// <param name="existing">The record.</param>
        /// <returns>Null when allowed, otherwise the reason it is refused (403).</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static string? CheckChange(RequestContext caller, User existing)
        {
            ArgumentNullException.ThrowIfNull(caller);
            ArgumentNullException.ThrowIfNull(existing);
            if (existing.IsAdmin && !IsSystemAdministrator(caller)) return "Only a system administrator may change a system administrator's user record.";
            return null;
        }
    }
}
