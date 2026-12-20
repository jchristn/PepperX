namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Models;
    using PepperX.Warden.Core.Backend;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// Publishes protection policies to tenants and lists what a tenant may choose. The policies live in PepperX; which
    /// tenant may choose which lives in Warden's database. Thread-safe.
    /// </summary>
    public sealed class ProtectionPublicationService
    {
        /// <summary>
        /// Most tenants that one policy can name. Publish to all tenants beyond that.
        /// </summary>
        public const int MaxTenants = 1000;

        private readonly DatabaseDriverBase _Database;
        private readonly IBackendPolicyClient _Backend;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <param name="backend">Reads the policies of PepperX.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public ProtectionPublicationService(DatabaseDriverBase database, IBackendPolicyClient backend)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
            _Backend = backend ?? throw new ArgumentNullException(nameof(backend));
        }

        /// <summary>
        /// Whether a tenant may choose a policy.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="policyId">Policy.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the policy is published to the tenant.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public static async Task<bool> IsPublishedAsync(DatabaseDriverBase database, string tenantId, string policyId, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(database);
            List<ProtectionPolicyPublication> records = await database.ProtectionPolicyPublications.ListByTenantAsync(tenantId, token).ConfigureAwait(false);
            return records.Exists(record => record.Active && String.Equals(record.PolicyId, policyId, StringComparison.Ordinal));
        }

        /// <summary>
        /// Who may choose a policy.
        /// </summary>
        /// <param name="policyId">Policy.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The publication. Never null.</returns>
        /// <exception cref="IdentityRuleException">PepperX has no such policy.</exception>
        /// <exception cref="BackendUnavailableException">PepperX did not answer.</exception>
        public async Task<ProtectionPolicyPublicationResponse> ReadAsync(string policyId, CancellationToken token = default)
        {
            ProtectionPolicy policy = await RequireAsync(policyId, token).ConfigureAwait(false);
            ProtectionPolicyPublicationResponse response = new ProtectionPolicyPublicationResponse { PolicyId = policy.Id, PolicyName = policy.Name };
            foreach (ProtectionPolicyPublication record in await _Database.ProtectionPolicyPublications.ListByPolicyAsync(policy.Id, token).ConfigureAwait(false))
            {
                if (!record.Active) continue;
                if (record.TenantId == ProtectionPolicyPublication.AllTenants)
                {
                    response.Scope = PublicationScopeEnum.All;
                    response.TenantIds.Clear();
                    return response;
                }

                response.Scope = PublicationScopeEnum.Tenants;
                response.TenantIds.Add(record.TenantId);
            }

            return response;
        }

        /// <summary>
        /// Replace who may choose a policy. Containers that follow the policy keep it.
        /// </summary>
        /// <param name="policyId">Policy.</param>
        /// <param name="request">What to set.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The publication. Never null.</returns>
        /// <exception cref="ArgumentException">The request is not valid.</exception>
        /// <exception cref="IdentityRuleException">PepperX has no such policy.</exception>
        /// <exception cref="BackendUnavailableException">PepperX did not answer.</exception>
        public async Task<ProtectionPolicyPublicationResponse> SetAsync(string policyId, ProtectionPolicyPublicationRequest request, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (request.Scope == null) throw new ArgumentException("Scope is required: None, All, or Tenants.");
            List<string> named = request.TenantIds ?? new List<string>();
            if (request.Scope != PublicationScopeEnum.Tenants && named.Count > 0) throw new ArgumentException("TenantIds applies only when Scope is Tenants.");
            ProtectionPolicy policy = await RequireAsync(policyId, token).ConfigureAwait(false);
            List<string> tenants = new List<string>();
            if (request.Scope == PublicationScopeEnum.All) tenants.Add(ProtectionPolicyPublication.AllTenants);
            if (request.Scope == PublicationScopeEnum.Tenants)
            {
                if (named.Count < 1 || named.Count > MaxTenants) throw new ArgumentException("TenantIds: name 1 to " + MaxTenants + " tenants. Use Scope All for every tenant, or None for nobody.");
                foreach (string tenantId in new HashSet<string>(named, StringComparer.Ordinal))
                {
                    Tenant? tenant = String.IsNullOrEmpty(tenantId) ? null : await _Database.Tenants.ReadAsync(tenantId, token).ConfigureAwait(false);
                    if (tenant == null) throw new ArgumentException("TenantIds: there is no tenant '" + tenantId + "'.");
                    tenants.Add(tenant.Id);
                }
            }

            await _Database.ProtectionPolicyPublications.ReplaceAsync(policy.Id, tenants, token).ConfigureAwait(false);
            return await ReadAsync(policy.Id, token).ConfigureAwait(false);
        }

        /// <summary>
        /// The policies a tenant may choose, by name.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="query">Page, and <c>Search</c> for a part of the name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="query"/> is null.</exception>
        /// <exception cref="ArgumentException">The continuation token is not valid.</exception>
        /// <exception cref="BackendUnavailableException">PepperX did not answer.</exception>
        public async Task<EnumerationResult<TenantProtectionPolicy>> ListAsync(string tenantId, EnumerationQuery query, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(query);
            int offset = Math.Max(0, query.Skip);
            if (query.ContinuationToken != null && (!Int32.TryParse(query.ContinuationToken, NumberStyles.None, CultureInfo.InvariantCulture, out offset)))
                throw new ArgumentException("The continuation token is not valid.");
            HashSet<string> published = new HashSet<string>(StringComparer.Ordinal);
            foreach (ProtectionPolicyPublication record in await _Database.ProtectionPolicyPublications.ListByTenantAsync(tenantId, token).ConfigureAwait(false))
            {
                if (record.Active) published.Add(record.PolicyId);
            }

            List<ProtectionPolicy> policies = published.Count == 0 ? new List<ProtectionPolicy>() : await _Backend.ListPoliciesAsync(token).ConfigureAwait(false);
            policies = policies.FindAll(policy => published.Contains(policy.Id)
                && (String.IsNullOrEmpty(query.Search) || policy.Name.Contains(query.Search, StringComparison.OrdinalIgnoreCase))
                && (query.CreatedAfterUtc == null || policy.CreatedUtc > query.CreatedAfterUtc)
                && (query.CreatedBeforeUtc == null || policy.CreatedUtc < query.CreatedBeforeUtc));
            policies.Sort((a, b) => String.CompareOrdinal(a.Name, b.Name));
            List<TenantProtectionPolicy> page = new List<TenantProtectionPolicy>();
            for (int i = offset; i < policies.Count && page.Count < query.MaxResults; i++) page.Add(TenantProtectionPolicy.From(policies[i]));
            long remaining = Math.Max(0, policies.Count - (long)offset - page.Count);
            return EnumerationResult<TenantProtectionPolicy>.Build(query, policies.Count, remaining, page, (offset + page.Count).ToString(CultureInfo.InvariantCulture));
        }

        private async Task<ProtectionPolicy> RequireAsync(string policyId, CancellationToken token)
        {
            ArgumentException.ThrowIfNullOrEmpty(policyId);
            List<ProtectionPolicy> policies = await _Backend.ListPoliciesAsync(token).ConfigureAwait(false);
            return policies.Find(policy => String.Equals(policy.Id, policyId, StringComparison.Ordinal)) ?? throw new IdentityRuleException(IdentityRuleEnum.NotFound, "Protection policy not found.");
        }
    }
}
