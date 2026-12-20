namespace PepperX.Warden.Server.Routes
{
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Backend;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using WatsonWebserver;
    using WatsonWebserver.Core;

    /// <summary>
    /// Protection policies published to tenants.
    /// </summary>
    public sealed class ProtectionPolicyRoutes
    {
        private const string _Tag = "Protection Policies";
        private readonly ManagementApi _Api;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="api">Shared services.</param>
        /// <exception cref="ArgumentNullException"><paramref name="api"/> is null.</exception>
        public ProtectionPolicyRoutes(ManagementApi api)
        {
            _Api = api ?? throw new ArgumentNullException(nameof(api));
        }

        /// <summary>
        /// Register the routes.
        /// </summary>
        /// <param name="server">Management server.</param>
        public void Register(Webserver server)
        {
            const string publication = "/v1.0/protection-policies/{policyId}/publication";
            const string offered = "/v1.0/tenants/{tenantGuid}/protection-policies";
            _Api.Get(server, publication, r => _Api.HandleAsync(r, c => RunAsync(() => ReadAsync(r))), o => ManagementOpenApi.Read(o, _Tag, "System administrators only. Which tenants may choose a protection policy for their containers.", "policyId", nameof(ProtectionPolicyPublicationResponse)));
            _Api.Put(server, publication, r => _Api.HandleAsync(r, c => RunAsync(() => SetAsync(c, r))), o => ManagementOpenApi.Write(ManagementOpenApi.Path(o, "policyId"), _Tag, "System administrators only. Publish a protection policy to no tenant (None), to every tenant, later ones included (All), or to 1 to 1000 named tenants (Tenants). Containers that follow the policy keep it.", nameof(ProtectionPolicyPublicationRequest), nameof(ProtectionPolicyPublicationResponse), 200));
            _Api.Get(server, offered, r => _Api.HandleAsync(r, c => RunAsync(() => ListAsync(r, QueryParameters.Enumeration(r)))), o => ManagementOpenApi.List(ManagementOpenApi.Tenant(o), _Tag, "The protection policies the tenant may choose for its containers, by name. The default policy may always be followed, by naming none, and is listed only when it is published.", nameof(TenantProtectionPolicy)));
            _Api.Post(server, offered + "/enumerate", r => _Api.HandleAsync(r, c => RunAsync(() => ListAsync(r, ManagementApi.ReadBody<EnumerationQuery>(r)))), o => ManagementOpenApi.Enumerate(ManagementOpenApi.Tenant(o), _Tag, "Same as the GET list with the EnumerationQuery in the body.", nameof(TenantProtectionPolicy)));
        }

        private static async Task<object> RunAsync(Func<Task<object>> body)
        {
            try
            {
                return await body().ConfigureAwait(false);
            }
            catch (BackendUnavailableException ex)
            {
                throw new ManagementException(503, "BackendUnavailable", ex.Message);
            }
        }

        private async Task<object> ReadAsync(ApiRequest request)
        {
            return await Service().ReadAsync(ManagementApi.Parameter(request, "policyId"), request.CancellationToken).ConfigureAwait(false);
        }

        private async Task<object> SetAsync(RequestContext context, ApiRequest request)
        {
            ProtectionPolicyPublicationRequest body = ManagementApi.ReadBody<ProtectionPolicyPublicationRequest>(request);
            ProtectionPolicyPublicationResponse now = await Service().SetAsync(ManagementApi.Parameter(request, "policyId"), body, request.CancellationToken).ConfigureAwait(false);
            string to = now.Scope == PublicationScopeEnum.All ? "all tenants" : now.Scope == PublicationScopeEnum.None ? "no tenant" : now.TenantIds.Count + " tenant(s)";
            await _Api.AuditAsync(AuditEventTypeEnum.ProtectionPolicyPublished, context, null, ResourceTypeEnum.Node, now.PolicyId, "protection policy " + now.PolicyName + " published to " + to, 200, request.CancellationToken).ConfigureAwait(false);
            return now;
        }

        private async Task<object> ListAsync(ApiRequest request, EnumerationQuery query)
        {
            return await Service().ListAsync(ManagementApi.Tenant(request), query, request.CancellationToken).ConfigureAwait(false);
        }

        private ProtectionPublicationService Service()
        {
            return _Api.Publications ?? throw new ManagementException(503, "BackendUnavailable", "The container services are not available.");
        }
    }
}
