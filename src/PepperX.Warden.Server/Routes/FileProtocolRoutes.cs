namespace PepperX.Warden.Server.Routes
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Models;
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
    /// A tenant's file-protocol settings (archive/FILE_PROTOCOLS_PLAN.md F7, F8): whether the tenant offers NFS and SMB and how its
    /// clients authenticate. Tenant administrators decide within the system's limits (<c>Files</c> in <c>warden.json</c>).
    /// Every change publishes the tenant's authorization version and is audited.
    /// </summary>
    public sealed class FileProtocolRoutes
    {
        private const string _Tag = "File Protocols";
        private const string _HoldText = "Only files in the tenant's containers are seen and released, whatever the client holds elsewhere. Admin on Tenant.";
        private const string _HoldList = "FileHold";
        private const int _MaxAudited = 10;
        private static readonly Dictionary<string, string> _HoldFilters = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "kind", "Only Open or Lock" },
            { "protocol", "Only Nfs or Smb" },
            { "clientId", "Only what this client holds" },
            { "nodeId", "Only state recorded by this node" },
            { "container", "Only files of this container (name)" },
            { "maxResults", "Page size, 1 to 1000 (default 100)" },
            { "skip", "Records to skip" },
            { "continuationToken", "Token from the previous page" }
        };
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
            _Api.Put(server, path, r => _Api.HandleAsync(r, c => UpdateAsync(c, r)), o => ManagementOpenApi.Write(ManagementOpenApi.Tenant(o), _Tag, "Change the tenant's file-protocol settings; fields left out keep their values. nfs.enabled needs tls or kerberos Allowed or Required (AUTH_SYS alone is never accepted), and a method can be turned on only when the system allows it (Files.AllowedNfsMethods). smb.enabled needs accessKey, password, or kerberos (Files.AllowedSmbMethods), and smb.encryption is Off, Preferred (the default), or Required for SMB 3 and later. Admin on Tenant.", nameof(TenantFileProtocolsRequest), nameof(TenantFileProtocols), 200));
            _Api.Get(server, path + "/connect", r => _Api.HandleAsync(r, c => ConnectAsync(r)), o => ManagementOpenApi.Read(ManagementOpenApi.Tenant(o), _Tag, "What a client needs to connect: whether NFS and SMB are on for the tenant now, the methods it accepts, encryption, host names, and ports. For anyone who is signed in to the tenant.", null, nameof(FileProtocolsConnect)));

            const string holds = path + "/holds";
            _Api.Get(server, holds, r => _Api.HandleAsync(r, c => ListHoldsAsync(r, HoldQuery(r))), o => ManagementOpenApi.Filters(ManagementOpenApi.Read(ManagementOpenApi.Tenant(o), _Tag, "The files NFS and SMB clients have open in the tenant's containers and the byte ranges they have locked, the oldest first. " + _HoldText, null, _HoldList + "EnumerationResult"), _HoldFilters));
            _Api.Post(server, holds + "/enumerate", r => _Api.HandleAsync(r, c => ListHoldsAsync(r, ManagementApi.ReadBody<FileHoldQuery>(r))), o => ManagementOpenApi.Enumerate(ManagementOpenApi.Tenant(o), _Tag, "Same as the GET list with the query in the body (Kind, Protocol, ClientId, NodeId, Containers, MaxResults, Skip, ContinuationToken). Admin on Tenant.", _HoldList, nameof(FileHoldQuery)));
            _Api.Post(server, holds + "/release", r => _Api.HandleAsync(r, c => ReleaseHoldsAsync(c, r)), o => ManagementOpenApi.Write(ManagementOpenApi.Tenant(o), _Tag, "Release one open file or lock (Id), or everything a client holds in the tenant's containers (ClientId). Meant for a client that is gone: nothing checks that it is. A client that is still there loses what it held, and its next request on it fails. Outcome Pending means that the server that serves the client has not answered within 10 seconds. Audited as FileHoldsReleased. " + _HoldText, nameof(FileHoldReleaseRequest), nameof(FileHoldReleaseResult), 200));
        }

        private async Task<object> ReadAsync(ApiRequest request)
        {
            return await Service().ReadAsync(ManagementApi.Tenant(request), request.CancellationToken).ConfigureAwait(false);
        }

        private async Task<object> ConnectAsync(ApiRequest request)
        {
            return await Service().ConnectAsync(ManagementApi.Tenant(request), request.CancellationToken).ConfigureAwait(false);
        }

        private async Task<object> UpdateAsync(RequestContext context, ApiRequest request)
        {
            string tenantId = ManagementApi.Tenant(request);
            TenantFileProtocolsRequest body = ManagementApi.ReadBody<TenantFileProtocolsRequest, TenantFileProtocols>(request);
            TenantFileProtocols saved = await Service().UpdateAsync(tenantId, body, request.CancellationToken).ConfigureAwait(false);
            await _Api.NotifyAsync(tenantId, request.CancellationToken).ConfigureAwait(false);
            await _Api.AuditAsync(AuditEventTypeEnum.FileProtocolsUpdated, context, tenantId, ResourceTypeEnum.Tenant, tenantId, "file protocols: " + saved.Nfs.ToString() + "; " + saved.Smb.ToString(), 200, request.CancellationToken).ConfigureAwait(false);
            return saved;
        }

        private static FileHoldQuery HoldQuery(ApiRequest request)
        {
            NameValueCollection values = new NameValueCollection();
            foreach (string name in new string[] { "kind", "protocol", "clientId", "nodeId", "container", "maxResults", "skip", "continuationToken" })
            {
                string? value = QueryParameters.Text(request, name);
                if (value != null) values[name] = value;
            }

            return FileHoldQuery.FromQuery(values);
        }

        private async Task<object> ListHoldsAsync(ApiRequest request, FileHoldQuery query)
        {
            try
            {
                return await Holds().ListAsync(ManagementApi.Tenant(request), query, request.CancellationToken).ConfigureAwait(false);
            }
            catch (BackendUnavailableException ex)
            {
                throw new ManagementException(503, "BackendUnavailable", ex.Message);
            }
        }

        private async Task<object> ReleaseHoldsAsync(RequestContext context, ApiRequest request)
        {
            string tenantId = ManagementApi.Tenant(request);
            FileHoldReleaseRequest body = ManagementApi.ReadBody<FileHoldReleaseRequest>(request);
            string what = !String.IsNullOrEmpty(body.Id) ? "hold " + body.Id : "everything of client " + body.ClientId;
            string why = String.IsNullOrEmpty(body.Reason) ? String.Empty : "; reason: " + body.Reason;
            FileHoldReleaseResult? result;
            try
            {
                result = await Holds().ReleaseAsync(tenantId, body, request.CancellationToken).ConfigureAwait(false);
            }
            catch (BackendUnavailableException ex)
            {
                // The nodes may have done it before the answer was lost.
                await AuditAsync(503, "outcome unknown: " + what + why).ConfigureAwait(false);
                throw new ManagementException(503, "BackendUnavailable", ex.Message);
            }

            if (result == null) throw new ManagementException(404, "NotFound", "No client holds that in this tenant's containers any more.");
            List<string> files = new List<string>();
            foreach (FileHoldReleaseItem item in result.Items)
            {
                if (files.Count == _MaxAudited)
                {
                    files.Add("and " + (result.Items.Count - _MaxAudited) + " more");
                    break;
                }

                FileHold hold = item.Hold;
                files.Add(hold.Protocol + " " + hold.Kind + " of " + (hold.ClientName ?? hold.ClientId) + " on " + hold.Container + "/" + (hold.Path ?? "#" + hold.ObjectId) + " " + item.Outcome);
            }

            await AuditAsync(200, what + ": " + result.Released + " released, " + result.Pending + " pending, " + result.Failed + " failed (" + String.Join("; ", files) + ")" + why).ConfigureAwait(false);
            return result;

            Task AuditAsync(int status, string description)
            {
                return _Api.AuditAsync(AuditEventTypeEnum.FileHoldsReleased, context, tenantId, ResourceTypeEnum.Tenant, tenantId, description, status, CancellationToken.None);
            }
        }

        private FileHoldService Holds()
        {
            return _Api.FileHolds ?? throw new ManagementException(503, "BackendUnavailable", "The nodes are not available.");
        }

        private FileProtocolService Service()
        {
            return _Api.FileProtocols ?? throw new ManagementException(503, "Unavailable", "The file-protocol settings are not available.");
        }
    }
}
