namespace PepperX.Warden.Server.Routes
{
    using System;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using WatsonWebserver;
    using WatsonWebserver.Core;

    /// <summary>
    /// Client certificates registered on credentials (archive/FILE_PROTOCOLS_PLAN.md FP9.2), for NFS over RPC-with-TLS. Admin-class
    /// on Credential, with the credential owner rule of the credential routes (only a system administrator changes a system
    /// administrator's credentials). Every change publishes the tenant's authorization version and is audited.
    /// </summary>
    public sealed class ClientCertificateRoutes
    {
        private const string _Tag = "Credentials";
        private readonly ManagementApi _Api;
        private readonly ClientCertificateService _Certificates;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="api">Shared route services.</param>
        /// <exception cref="ArgumentNullException"><paramref name="api"/> is null.</exception>
        public ClientCertificateRoutes(ManagementApi api)
        {
            _Api = api ?? throw new ArgumentNullException(nameof(api));
            _Certificates = new ClientCertificateService(api.Database);
        }

        /// <summary>
        /// Register the routes.
        /// </summary>
        /// <param name="server">Server.</param>
        public void Register(Webserver server)
        {
            _Api.Collection(server, "/v1.0/tenants/{tenantGuid}/credentials/{credentialGuid}/certificates", "certificateGuid", _Tag, nameof(ClientCertificate), nameof(ClientCertificateRequest),
                async (c, r, q) => await _Certificates.EnumerateAsync(ManagementApi.Tenant(r), Credential(r), q, r.CancellationToken).ConfigureAwait(false),
                RegisterAsync,
                async (c, r, id) => await _Certificates.ReadAsync(ManagementApi.Tenant(r), Credential(r), id, r.CancellationToken).ConfigureAwait(false),
                UpdateAsync,
                DeleteAsync,
                writeNotes: "An NFS client presenting the certificate over RPC-with-TLS acts as the credential. Send the certificate only (PEM), never its key; it is pinned by its SHA-256 thumbprint, which is unique in the system. At most " + ClientCertificateService.MaxPerCredential + " per credential.");
        }

        private async Task<object> RegisterAsync(RequestContext context, ApiRequest request)
        {
            string tenantId = ManagementApi.Tenant(request);
            string credentialId = Credential(request);
            await CheckOwnerAsync(context, tenantId, credentialId, request).ConfigureAwait(false);
            ClientCertificate created = await _Certificates.RegisterAsync(tenantId, credentialId, ManagementApi.ReadBody<ClientCertificateRequest>(request), request.CancellationToken).ConfigureAwait(false);
            await _Api.NotifyAsync(tenantId, request.CancellationToken).ConfigureAwait(false);
            await _Api.AuditAsync(AuditEventTypeEnum.ClientCertificateRegistered, context, tenantId, ResourceTypeEnum.Credential, credentialId, "client certificate " + created.Name + " (" + created.Thumbprint + ", " + created.Subject + ") registered", 201, request.CancellationToken).ConfigureAwait(false);
            return ManagementApi.Created(request, created);
        }

        private async Task<object> UpdateAsync(RequestContext context, ApiRequest request, string id)
        {
            string tenantId = ManagementApi.Tenant(request);
            string credentialId = Credential(request);
            await CheckOwnerAsync(context, tenantId, credentialId, request).ConfigureAwait(false);
            ClientCertificate updated = await _Certificates.UpdateAsync(tenantId, credentialId, id, ManagementApi.ReadBody<ClientCertificateRequest>(request), request.CancellationToken).ConfigureAwait(false);
            await _Api.NotifyAsync(tenantId, request.CancellationToken).ConfigureAwait(false);
            await _Api.AuditAsync(AuditEventTypeEnum.ClientCertificateUpdated, context, tenantId, ResourceTypeEnum.Credential, credentialId, "client certificate " + updated.Name + " (" + updated.Thumbprint + ") " + (updated.Active ? "active" : "inactive"), 200, request.CancellationToken).ConfigureAwait(false);
            return updated;
        }

        private async Task<object> DeleteAsync(RequestContext context, ApiRequest request, string id)
        {
            string tenantId = ManagementApi.Tenant(request);
            string credentialId = Credential(request);
            await CheckOwnerAsync(context, tenantId, credentialId, request).ConfigureAwait(false);
            ClientCertificate removed = await _Certificates.DeleteAsync(tenantId, credentialId, id, request.CancellationToken).ConfigureAwait(false);
            await _Api.NotifyAsync(tenantId, request.CancellationToken).ConfigureAwait(false);
            await _Api.AuditAsync(AuditEventTypeEnum.ClientCertificateRemoved, context, tenantId, ResourceTypeEnum.Credential, credentialId, "client certificate " + removed.Name + " (" + removed.Thumbprint + ") removed", 204, request.CancellationToken).ConfigureAwait(false);
            return ManagementApi.NoContent(request);
        }

        private async Task CheckOwnerAsync(RequestContext context, string tenantId, string credentialId, ApiRequest request)
        {
            Credential credential = await _Api.Database.Credentials.ReadAsync(tenantId, credentialId, request.CancellationToken).ConfigureAwait(false) ?? throw new IdentityRuleException(IdentityRuleEnum.NotFound, "Credential not found.");
            User? owner = await _Api.Database.Users.ReadAsync(tenantId, credential.UserId, request.CancellationToken).ConfigureAwait(false);
            if (owner == null) return;
            if (AdminFlagPolicy.CheckChange(context, owner) != null) throw new IdentityRuleException(IdentityRuleEnum.Forbidden, "Only a system administrator may change a system administrator's credentials.");
        }

        private static string Credential(ApiRequest request)
        {
            return ManagementApi.Parameter(request, "credentialGuid");
        }
    }
}
