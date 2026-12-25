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
    /// A tenant's file-protocol settings (FILE_PROTOCOLS_PLAN.md F7, F8): whether the tenant offers NFS and SMB and how its
    /// clients authenticate. Tenant administrators decide within the system's limits (<c>Files</c> in <c>warden.json</c>).
    /// Every change publishes the tenant's authorization version and is audited.
    /// </summary>
    public sealed class FileProtocolRoutes
    {
        private const string _Tag = "File Protocols";
        private readonly ManagementApi _Api;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="api">Shared route services.</param>
        /// <exception cref="ArgumentNullException"><paramref name="api"/> is null.</exception>
        public FileProtocolRoutes(ManagementApi api)
        {
            _Api = api ?? throw new ArgumentNullException(nameof(api));
        }

        /// <summary>
        /// Register the routes.
        /// </summary>
        /// <param name="server">Server.</param>
        public void Register(Webserver server)
        {
            const string path = "/v1.0/tenants/{tenantGuid}/file-protocols";
            _Api.Get(server, path, r => _Api.HandleAsync(r, c => ReadAsync(r)), o => ManagementOpenApi.Read(ManagementOpenApi.Tenant(o), _Tag, "The tenant's file-protocol settings and the system's limits (system). Everything is off until a tenant administrator turns it on. Admin on Tenant.", null, nameof(TenantFileProtocols)));
            _Api.Put(server, path, r => _Api.HandleAsync(r, c => UpdateAsync(c, r)), o => ManagementOpenApi.Write(ManagementOpenApi.Tenant(o), _Tag, "Change the tenant's file-protocol settings; fields left out keep their values. nfs.enabled needs tls or kerberos Allowed or Required (AUTH_SYS alone is never accepted), and a method can be turned on only when the system allows it (Files.AllowedNfsMethods). smb.enabled needs accessKey or password (Files.AllowedSmbMethods); smb.kerberos cannot be turned on yet, and smb.encryption is Off, Preferred, or Required for SMB 3 and later. Admin on Tenant.", nameof(TenantFileProtocolsRequest), nameof(TenantFileProtocols), 200));
        }

        private async Task<object> ReadAsync(ApiRequest request)
        {
            return await Service().ReadAsync(ManagementApi.Tenant(request), request.CancellationToken).ConfigureAwait(false);
        }

        private async Task<object> UpdateAsync(RequestContext context, ApiRequest request)
        {
            string tenantId = ManagementApi.Tenant(request);
            TenantFileProtocolsRequest body = ManagementApi.ReadBody<TenantFileProtocolsRequest>(request);
            TenantFileProtocols saved = await Service().UpdateAsync(tenantId, body, request.CancellationToken).ConfigureAwait(false);
            await _Api.NotifyAsync(tenantId, request.CancellationToken).ConfigureAwait(false);
            await _Api.AuditAsync(AuditEventTypeEnum.FileProtocolsUpdated, context, tenantId, ResourceTypeEnum.Tenant, tenantId, "file protocols: " + saved.Nfs.ToString() + "; " + saved.Smb.ToString(), 200, request.CancellationToken).ConfigureAwait(false);
            return saved;
        }

        private FileProtocolService Service()
        {
            return _Api.FileProtocols ?? throw new ManagementException(503, "Unavailable", "The file-protocol settings are not available.");
        }
    }
}
