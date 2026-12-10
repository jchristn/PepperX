namespace PepperX.Warden.Core.Services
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

    /// <summary>
    /// Tenants: names required and unique ignoring case (UT-11), base domains unique across tenants, protected tenants cannot be deleted or renamed,
    /// and disabling a tenant revokes every session in it. Deleting a tenant deletes its identity records; its PepperX
    /// containers are W7's concern. Thread-safe.
    /// </summary>
    public class TenantService
    {
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public TenantService(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <summary>
        /// Create a tenant. The ID, timestamps, and protection come from the input; domains are normalized to lowercase.
        /// </summary>
        /// <param name="tenant">Tenant.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The tenant.</returns>
        /// <exception cref="IdentityRuleException">A value is invalid, the account does not exist, or the name (ignoring
        /// case) or a domain is taken.</exception>
        public async Task<Tenant> CreateAsync(Tenant tenant, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(tenant);
            tenant.Name = IdentityRules.RequireName(tenant.Name, "tenant");
            tenant.RestBaseDomain = NormalizeDomain(tenant.RestBaseDomain);
            tenant.S3BaseDomain = NormalizeDomain(tenant.S3BaseDomain);
            if (tenant.AccountId != null) IdentityRules.Found(await _Database.Accounts.ReadAsync(tenant.AccountId, token).ConfigureAwait(false), "Account");
            if (tenant.ParentId != null) IdentityRules.Found(await _Database.Tenants.ReadAsync(tenant.ParentId, token).ConfigureAwait(false), "Parent tenant");
            await RequireNameFreeAsync(tenant.Name, tenant.Id, token).ConfigureAwait(false);
            await RequireDomainsFreeAsync(tenant, token).ConfigureAwait(false);
            return await _Database.Tenants.CreateAsync(tenant, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Read a tenant.
        /// </summary>
        /// <param name="id">ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The tenant.</returns>
        /// <exception cref="IdentityRuleException">It does not exist.</exception>
        public async Task<Tenant> ReadAsync(string id, CancellationToken token = default)
        {
            return IdentityRules.Found(await _Database.Tenants.ReadAsync(id, token).ConfigureAwait(false), "Tenant");
        }

        /// <summary>
        /// Enumerate every tenant (system administrators).
        /// </summary>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page.</returns>
        public Task<EnumerationResult<Tenant>> EnumerateAsync(EnumerationQuery query, CancellationToken token = default)
        {
            return _Database.Tenants.EnumerateAsync(query, token);
        }

        /// <summary>
        /// Update a tenant's name, region, domains, and active flag. Disabling it revokes its sessions.
        /// </summary>
        /// <param name="tenant">Tenant with the new values.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The tenant.</returns>
        /// <exception cref="IdentityRuleException">It does not exist, a value is invalid, the new name (ignoring case)
        /// or a domain is taken, or a protected tenant would be renamed.</exception>
        public async Task<Tenant> UpdateAsync(Tenant tenant, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(tenant);
            Tenant existing = await ReadAsync(tenant.Id, token).ConfigureAwait(false);
            string name = IdentityRules.RequireName(tenant.Name, "tenant");
            if (existing.IsProtected && !String.Equals(existing.Name, name, StringComparison.Ordinal)) throw new IdentityRuleException(IdentityRuleEnum.Protected, "A protected tenant cannot be renamed.");
            if (!String.Equals(existing.Name, name, StringComparison.Ordinal)) await RequireNameFreeAsync(name, existing.Id, token).ConfigureAwait(false);
            bool disabling = existing.Active && !tenant.Active;
            existing.Name = name;
            existing.Region = tenant.Region;
            existing.RestBaseDomain = NormalizeDomain(tenant.RestBaseDomain);
            existing.S3BaseDomain = NormalizeDomain(tenant.S3BaseDomain);
            existing.Active = tenant.Active;
            await RequireDomainsFreeAsync(existing, token).ConfigureAwait(false);
            Tenant updated = IdentityRules.Found(await _Database.Tenants.UpdateAsync(existing, token).ConfigureAwait(false), "Tenant");
            if (disabling) await _Database.Sessions.RevokeByTenantAsync(existing.Id, "Tenant disabled", token).ConfigureAwait(false);
            return updated;
        }

        /// <summary>
        /// Delete a tenant and its identity records.
        /// </summary>
        /// <param name="id">ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="IdentityRuleException">It does not exist or is protected.</exception>
        public async Task DeleteAsync(string id, CancellationToken token = default)
        {
            Tenant existing = await ReadAsync(id, token).ConfigureAwait(false);
            if (existing.IsProtected) throw new IdentityRuleException(IdentityRuleEnum.Protected, "A protected tenant cannot be deleted.");
            await _Database.Tenants.DeleteAsync(id, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Every tenant whose name another tenant also has, ignoring case: duplicates created before names were unique
        /// (UT-11). They are left as they are; the server reports them at start.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The tenants, grouped by name. Never null.</returns>
        public Task<List<Tenant>> DuplicateNamesAsync(CancellationToken token = default)
        {
            return _Database.Tenants.ReadDuplicateNamesAsync(token);
        }

        /// <summary>
        /// Refuse a name another tenant has, ignoring case (UT-11). A tenant keeps its own name, so renaming it to a
        /// different case of the same name is allowed.
        /// </summary>
        private async Task RequireNameFreeAsync(string name, string? selfId, CancellationToken token)
        {
            List<Tenant> others = await _Database.Tenants.ReadByNameAsync(name, token).ConfigureAwait(false);
            foreach (Tenant other in others)
            {
                if (String.Equals(other.Id, selfId, StringComparison.Ordinal)) continue;
                if (String.Equals(other.Name, name, StringComparison.OrdinalIgnoreCase)) throw new IdentityRuleException(IdentityRuleEnum.Conflict, "A tenant with that name already exists.");
            }
        }

        private async Task RequireDomainsFreeAsync(Tenant tenant, CancellationToken token)
        {
            foreach (string? domain in new string?[] { tenant.RestBaseDomain, tenant.S3BaseDomain })
            {
                if (domain == null) continue;
                Tenant? other = await _Database.Tenants.ReadByDomainAsync(domain, token).ConfigureAwait(false);
                if (other != null && !String.Equals(other.Id, tenant.Id, StringComparison.Ordinal)) throw new IdentityRuleException(IdentityRuleEnum.Conflict, "The domain " + domain + " belongs to another tenant.");
            }
        }

        private static string? NormalizeDomain(string? domain)
        {
            if (String.IsNullOrWhiteSpace(domain)) return null;
            string value = domain.Trim().TrimEnd('.').ToLowerInvariant();
            if (value.Length > 253 || value.Contains(' ') || value.Contains('/') || value.Contains(':')) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "A base domain is a host name without scheme, port, or path.");
            return value;
        }
    }
}
