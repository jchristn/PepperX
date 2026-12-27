namespace PepperX.Server.Api.Rest
{
    using System;
    using System.Threading.Tasks;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Services;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.OpenApi;

    /// <summary>
    /// NFS exports (archive/FILE_PROTOCOLS_PLAN.md FP7, design/files/DX.md): <c>/v1.0/admin/nfs/exports</c>. Exports are stored and
    /// served cluster-wide; a node serves them when <c>Nfs.Enabled</c> is true.
    /// </summary>
    public sealed class NfsExportRoutes
    {
        #region Private-Members

        private const string _Path = "/v1.0/admin/nfs/exports";
        private const string _Tag = "File sharing";
        private const string _RequestText = " Name: 1 to 64 letters, digits, '.', '_', '-' with single '/' between parts, unique ignoring case, mounted as host:/{Name}. "
            + "ContainerName must exist (404). Path is a folder of the container (\"\" for the root; missing 404, a file 409 NotADirectory). "
            + "ClientNetworks: 1 to 64 CIDR ranges (a bare address means one host). Squash Root (default), All, or None. "
            + "RequireTls needs Nfs.Tls (409 Conflict). Warnings in the answer name risky choices and NFS being off.";

        private readonly NfsExportService _Exports;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="exports">NFS export service.</param>
        /// <exception cref="ArgumentNullException"><paramref name="exports"/> is null.</exception>
        public NfsExportRoutes(NfsExportService exports)
        {
            _Exports = exports ?? throw new ArgumentNullException(nameof(exports));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Register the routes.
        /// </summary>
        /// <param name="server">Web server.</param>
        /// <exception cref="ArgumentNullException"><paramref name="server"/> is null.</exception>
        public void Register(Webserver server)
        {
            if (server == null) throw new ArgumentNullException(nameof(server));

            server.Get(_Path, request => RouteHelpers.HandleAsync(request, async () =>
            {
                NfsExportQuery query = new NfsExportQuery
                {
                    ContainerName = RouteHelpers.OptionalQuery(request, "container"),
                    Prefix = RouteHelpers.OptionalQuery(request, "prefix"),
                    ContinuationToken = RouteHelpers.OptionalQuery(request, "continuationToken")
                };
                string? max = RouteHelpers.OptionalQuery(request, "maxResults");
                if (max != null) query.MaxResults = Int32.TryParse(max, out int parsedMax) ? parsedMax : throw new ArgumentException("maxResults must be a number from 1 to 1000.");
                string? skip = RouteHelpers.OptionalQuery(request, "skip");
                if (skip != null) query.Skip = Int32.TryParse(skip, out int parsedSkip) ? parsedSkip : throw new ArgumentException("skip must be a number.");
                return await _Exports.EnumerateAsync(query, request.CancellationToken).ConfigureAwait(false);
            }), openApi => openApi
                .WithTag(_Tag).WithDescription("List NFS exports, ordered by name.")
                .WithParameter(OpenApiParameterMetadata.Query("container", "Only exports of this container (name)", false))
                .WithParameter(OpenApiParameterMetadata.Query("prefix", "Only exports whose name starts with this", false))
                .WithParameter(OpenApiParameterMetadata.Query("maxResults", "Maximum results (1-1000, default 100)", false))
                .WithParameter(OpenApiParameterMetadata.Query("skip", "Records to skip; not with continuationToken", false))
                .WithParameter(OpenApiParameterMetadata.Query("continuationToken", "Token from the previous page", false))
                .WithResponse(200, DataTypeOpenApi.Json("Page", "NfsExportList"))
                .WithResponse(400, DataTypeOpenApi.Error("A filter is malformed (BadRequest)")));

            server.Post<NfsExportQuery>(_Path + "/enumerate", request => RouteHelpers.HandleAsync(request, async () =>
                await _Exports.EnumerateAsync(request.GetData<NfsExportQuery>() ?? new NfsExportQuery(), request.CancellationToken).ConfigureAwait(false)), openApi => openApi
                .WithTag(_Tag).WithDescription("List NFS exports with the query in the body.")
                .WithRequestBody(AdminOpenApi.Body("NfsExportQuery", "Query; every field is optional"))
                .WithResponse(200, DataTypeOpenApi.Json("Page", "NfsExportList"))
                .WithResponse(400, DataTypeOpenApi.Error("A field is malformed (BadRequest)")));

            server.Post<NfsExportRequest>(_Path, request => RouteHelpers.HandleAsync(request, async () =>
            {
                NfsExport created = await _Exports.CreateAsync(Body(request), request.CancellationToken).ConfigureAwait(false);
                request.Http.Response.StatusCode = 201;
                return created;
            }), openApi => openApi
                .WithTag(_Tag).WithDescription("Create an NFS export." + _RequestText)
                .WithRequestBody(AdminOpenApi.Body("NfsExportRequest", "Export", true))
                .WithResponse(201, DataTypeOpenApi.Json("Created", "NfsExport"))
                .WithResponse(400, DataTypeOpenApi.Error("A field is invalid (BadRequest, Context.Field names it)"))
                .WithResponse(404, DataTypeOpenApi.Error("The container or folder does not exist (NotFound)"))
                .WithResponse(409, DataTypeOpenApi.Error("The name is taken or nests in another export, RequireTls without a certificate (Conflict), or Path is a file (NotADirectory)")));

            server.Get(_Path + "/{id}", request => RouteHelpers.HandleAsync(request, async () =>
                (object)await _Exports.ReadAsync(Id(request), request.CancellationToken).ConfigureAwait(false)), openApi => openApi
                .WithTag(_Tag).WithDescription("Read an NFS export.")
                .WithParameter(OpenApiParameterMetadata.Path("id", "Export ID (nfx_...)"))
                .WithResponse(200, DataTypeOpenApi.Json("Export", "NfsExport"))
                .WithResponse(404, DataTypeOpenApi.Error("No such export (NotFound)")));

            server.Put<NfsExportRequest>(_Path + "/{id}", request => RouteHelpers.HandleAsync(request, async () =>
                (object)await _Exports.UpdateAsync(Id(request), Body(request), request.CancellationToken).ConfigureAwait(false)), openApi => openApi
                .WithTag(_Tag).WithDescription("Replace an NFS export (every field). Clients that mounted it see the change within seconds; a client whose network is no longer allowed is refused on its next request." + _RequestText)
                .WithParameter(OpenApiParameterMetadata.Path("id", "Export ID (nfx_...)"))
                .WithRequestBody(AdminOpenApi.Body("NfsExportRequest", "Export", true))
                .WithResponse(200, DataTypeOpenApi.Json("Replaced", "NfsExport"))
                .WithResponse(400, DataTypeOpenApi.Error("A field is invalid (BadRequest, Context.Field names it)"))
                .WithResponse(404, DataTypeOpenApi.Error("No such export, container, or folder (NotFound)"))
                .WithResponse(409, DataTypeOpenApi.Error("The name is taken or nests in another export, RequireTls without a certificate (Conflict), or Path is a file (NotADirectory)")));

            server.Delete(_Path + "/{id}", request => RouteHelpers.HandleAsync(request, async () =>
            {
                await _Exports.DeleteAsync(Id(request), request.CancellationToken).ConfigureAwait(false);
                request.Http.Response.StatusCode = 204;
                return null!;
            }), openApi => openApi
                .WithTag(_Tag).WithDescription("Delete an NFS export. Clients that mounted it get stale file handles; the data stays in the container.")
                .WithParameter(OpenApiParameterMetadata.Path("id", "Export ID (nfx_...)"))
                .WithResponse(204, OpenApiResponseMetadata.NoContent())
                .WithResponse(404, DataTypeOpenApi.Error("No such export (NotFound)")));
        }

        #endregion

        #region Private-Methods

        private static string Id(ApiRequest request)
        {
            string? id = request.Parameters["id"];
            if (String.IsNullOrEmpty(id)) throw new ArgumentException("An export ID is required.");
            return id;
        }

        private static NfsExportRequest Body(ApiRequest request)
        {
            return request.GetData<NfsExportRequest>() ?? throw new ArgumentException("A JSON body is required.");
        }

        #endregion
    }
}
