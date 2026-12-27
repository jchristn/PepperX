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
    /// Kerberos realms of a tenant (archive/FILE_PROTOCOLS_PLAN.md FP9.2a): registration, the service keytab, and principal
    /// mappings. Admin-class on Tenant. Every change publishes the tenant's authorization version and is audited; the keytab
    /// is never returned.
    /// </summary>
    public sealed class KerberosRoutes
    {
        private const string _Tag = "File Protocols";
        private readonly ManagementApi _Api;
        private readonly KerberosRealmService _Realms;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="api">Shared route services.</param>
        /// <exception cref="ArgumentNullException"><paramref name="api"/> is null.</exception>
        public KerberosRoutes(ManagementApi api)
        {
            _Api = api ?? throw new ArgumentNullException(nameof(api));
            _Realms = new KerberosRealmService(api.Database, api.Secrets);
        }

        /// <summary>
        /// Register the routes.
        /// </summary>
        /// <param name="server">Server.</param>
        public void Register(Webserver server)
        {
            const string realms = "/v1.0/tenants/{tenantGuid}/kerberos-realms";
            const string keytab = realms + "/{realmGuid}/keytab";
            _Api.Put(server, keytab, r => _Api.HandleAsync(r, c => UploadAsync(c, r)), o => ManagementOpenApi.Write(ManagementOpenApi.Path(ManagementOpenApi.Tenant(o), "realmGuid"), _Tag, "Store the realm's service keytab (MIT format, base64), replacing any before it. It must hold an AES key of an nfs/ principal of the realm for each host name clients mount. Encrypted at rest and never returned; the answer lists its entries without keys.", nameof(KerberosKeytabRequest), nameof(KerberosRealm), 200));
            _Api.Delete(server, keytab, r => _Api.HandleAsync(r, c => RemoveAsync(c, r)), o => ManagementOpenApi.NoContent(ManagementOpenApi.Path(ManagementOpenApi.Tenant(o), "realmGuid"), _Tag, "Remove the realm's keytab; its tickets are refused until a new one is stored."));

            _Api.Collection(server, realms + "/{realmGuid}/principals", "mapGuid", _Tag, nameof(KerberosPrincipalMap), nameof(KerberosPrincipalMapRequest),
                async (c, r, q) => await _Realms.EnumerateMapsAsync(ManagementApi.Tenant(r), Realm(r), q, r.CancellationToken).ConfigureAwait(false),
                MapAsync,
                async (c, r, id) => await _Realms.ReadMapAsync(ManagementApi.Tenant(r), Realm(r), id, r.CancellationToken).ConfigureAwait(false),
                null,
                UnmapAsync,
                writeNotes: "An explicit mapping wins over the realm's mapping rule; machine principals (host/..., nfs/...) are mapped only this way. A principal is mapped at most once per realm.");

            _Api.Collection(server, realms, "realmGuid", _Tag, nameof(KerberosRealm), nameof(KerberosRealmRequest),
                async (c, r, q) => await _Realms.EnumerateAsync(ManagementApi.Tenant(r), q, r.CancellationToken).ConfigureAwait(false),
                CreateAsync,
                async (c, r, id) => await _Realms.ReadAsync(ManagementApi.Tenant(r), id, r.CancellationToken).ConfigureAwait(false),
                UpdateAsync,
                DeleteAsync,
                writeNotes: "A realm belongs to one tenant in the whole system, so a ticket's realm names its tenant. Its name never changes.");
        }

        private async Task<object> CreateAsync(RequestContext context, ApiRequest request)
        {
            string tenantId = ManagementApi.Tenant(request);
            KerberosRealm realm = await _Realms.CreateAsync(tenantId, ManagementApi.ReadBody<KerberosRealmRequest, KerberosRealm>(request), request.CancellationToken).ConfigureAwait(false);
            await _Api.NotifyAsync(tenantId, request.CancellationToken).ConfigureAwait(false);
            await _Api.AuditAsync(AuditEventTypeEnum.KerberosRealmCreated, context, tenantId, ResourceTypeEnum.Tenant, realm.Id, "Kerberos realm " + realm.Realm + " registered (mapping " + realm.MappingRule + ")", 201, request.CancellationToken).ConfigureAwait(false);
            return ManagementApi.Created(request, realm);
        }

        private async Task<object> UpdateAsync(RequestContext context, ApiRequest request, string id)
        {
            string tenantId = ManagementApi.Tenant(request);
            KerberosRealm realm = await _Realms.UpdateAsync(tenantId, id, ManagementApi.ReadBody<KerberosRealmRequest, KerberosRealm>(request), request.CancellationToken).ConfigureAwait(false);
            await _Api.NotifyAsync(tenantId, request.CancellationToken).ConfigureAwait(false);
            await _Api.AuditAsync(AuditEventTypeEnum.KerberosRealmUpdated, context, tenantId, ResourceTypeEnum.Tenant, realm.Id, "Kerberos realm " + realm.Realm + " updated (mapping " + realm.MappingRule + ", " + (realm.Active ? "active" : "inactive") + ")", 200, request.CancellationToken).ConfigureAwait(false);
            return realm;
        }

        private async Task<object> DeleteAsync(RequestContext context, ApiRequest request, string id)
        {
            string tenantId = ManagementApi.Tenant(request);
            KerberosRealm realm = await _Realms.DeleteAsync(tenantId, id, request.CancellationToken).ConfigureAwait(false);
            await _Api.NotifyAsync(tenantId, request.CancellationToken).ConfigureAwait(false);
            await _Api.AuditAsync(AuditEventTypeEnum.KerberosRealmDeleted, context, tenantId, ResourceTypeEnum.Tenant, realm.Id, "Kerberos realm " + realm.Realm + " deleted with its keytab and mappings", 204, request.CancellationToken).ConfigureAwait(false);
            return ManagementApi.NoContent(request);
        }

        private async Task<object> UploadAsync(RequestContext context, ApiRequest request)
        {
            string tenantId = ManagementApi.Tenant(request);
            KerberosRealm realm = await _Realms.UploadKeytabAsync(tenantId, Realm(request), ManagementApi.ReadBody<KerberosKeytabRequest>(request), request.CancellationToken).ConfigureAwait(false);
            await _Api.NotifyAsync(tenantId, request.CancellationToken).ConfigureAwait(false);
            await _Api.AuditAsync(AuditEventTypeEnum.KerberosKeytabUploaded, context, tenantId, ResourceTypeEnum.Tenant, realm.Id, "keytab of Kerberos realm " + realm.Realm + " stored (" + realm.KeytabEntries.Count + " key(s))", 200, request.CancellationToken).ConfigureAwait(false);
            return realm;
        }

        private async Task<object> RemoveAsync(RequestContext context, ApiRequest request)
        {
            string tenantId = ManagementApi.Tenant(request);
            KerberosRealm realm = await _Realms.RemoveKeytabAsync(tenantId, Realm(request), request.CancellationToken).ConfigureAwait(false);
            await _Api.NotifyAsync(tenantId, request.CancellationToken).ConfigureAwait(false);
            await _Api.AuditAsync(AuditEventTypeEnum.KerberosKeytabRemoved, context, tenantId, ResourceTypeEnum.Tenant, realm.Id, "keytab of Kerberos realm " + realm.Realm + " removed", 204, request.CancellationToken).ConfigureAwait(false);
            return ManagementApi.NoContent(request);
        }

        private async Task<object> MapAsync(RequestContext context, ApiRequest request)
        {
            string tenantId = ManagementApi.Tenant(request);
            KerberosPrincipalMap map = await _Realms.MapAsync(tenantId, Realm(request), ManagementApi.ReadBody<KerberosPrincipalMapRequest>(request), request.CancellationToken).ConfigureAwait(false);
            await _Api.NotifyAsync(tenantId, request.CancellationToken).ConfigureAwait(false);
            await _Api.AuditAsync(AuditEventTypeEnum.KerberosPrincipalMapped, context, tenantId, ResourceTypeEnum.User, map.UserId, "Kerberos principal " + map.Principal + " mapped to user " + map.UserId, 201, request.CancellationToken).ConfigureAwait(false);
            return ManagementApi.Created(request, map);
        }

        private async Task<object> UnmapAsync(RequestContext context, ApiRequest request, string id)
        {
            string tenantId = ManagementApi.Tenant(request);
            KerberosPrincipalMap map = await _Realms.UnmapAsync(tenantId, Realm(request), id, request.CancellationToken).ConfigureAwait(false);
            await _Api.NotifyAsync(tenantId, request.CancellationToken).ConfigureAwait(false);
            await _Api.AuditAsync(AuditEventTypeEnum.KerberosPrincipalUnmapped, context, tenantId, ResourceTypeEnum.User, map.UserId, "Kerberos principal " + map.Principal + " unmapped from user " + map.UserId, 204, request.CancellationToken).ConfigureAwait(false);
            return ManagementApi.NoContent(request);
        }

        private static string Realm(ApiRequest request)
        {
            return ManagementApi.Parameter(request, "realmGuid");
        }
    }
}
