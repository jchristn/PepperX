namespace PepperX.Server.Api.Rest
{
    using System;
    using System.Threading.Tasks;
    using PepperX.Core.Models;
    using PepperX.Core.Services;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.OpenApi;

    /// <summary>
    /// The files and locks NFS and SMB clients hold, and their release by an administrator (archive/FILE_PROTOCOLS_PLAN.md FP16.6), under
    /// <c>/v1.0/admin/files/holds</c>.
    /// </summary>
    public sealed class FileHoldRoutes
    {
        #region Private-Members

        private const string _Holds = "/v1.0/admin/files/holds";
        private const string _Text = "A hold is a file a client has open (Kind Open), or the byte ranges one lock owner has locked in a file (Kind Lock). The list covers every controller, and Warden's NFS and SMB servers.";
        private readonly FileSystemApiService _Files;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="files">Filesystem API service.</param>
        /// <exception cref="ArgumentNullException"><paramref name="files"/> is null.</exception>
        public FileHoldRoutes(FileSystemApiService files)
        {
            _Files = files ?? throw new ArgumentNullException(nameof(files));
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
            ArgumentNullException.ThrowIfNull(server);

            server.Get(_Holds, request => RouteHelpers.HandleAsync(request, async () =>
                await _Files.EnumerateHoldsAsync(FileHoldQuery.FromQuery(RouteHelpers.QueryToNvc(request)), request.CancellationToken).ConfigureAwait(false)), openApi => openApi
                .WithTag(SmbRoutes.Tag).WithDescription("List the open files and locks of NFS and SMB clients, the oldest first. " + _Text)
                .WithParameter(OpenApiParameterMetadata.Query("kind", "Only Open or Lock", false))
                .WithParameter(OpenApiParameterMetadata.Query("protocol", "Only Nfs or Smb", false))
                .WithParameter(OpenApiParameterMetadata.Query("clientId", "Only what this client holds (ClientId)", false))
                .WithParameter(OpenApiParameterMetadata.Query("nodeId", "Only state recorded by this controller", false))
                .WithParameter(OpenApiParameterMetadata.Query("container", "Only files of this container (name)", false))
                .WithParameter(OpenApiParameterMetadata.Query("maxResults", "Maximum results (1-1000, default 100)", false))
                .WithParameter(OpenApiParameterMetadata.Query("skip", "Records to skip; not with continuationToken", false))
                .WithParameter(OpenApiParameterMetadata.Query("continuationToken", "Token from the previous page", false))
                .WithResponse(200, DataTypeOpenApi.Json("Page", "FileHoldList"))
                .WithResponse(400, DataTypeOpenApi.Error("A filter is not valid (BadRequest)")));

            server.Post<FileHoldQuery>(_Holds + "/enumerate", request => RouteHelpers.HandleAsync(request, async () =>
                await _Files.EnumerateHoldsAsync(request.GetData<FileHoldQuery>(), request.CancellationToken).ConfigureAwait(false)), openApi => openApi
                .WithTag(SmbRoutes.Tag).WithDescription("List open files and locks with the query in the body (Kind, Protocol, ClientId, NodeId, Containers, MaxResults, Skip, ContinuationToken).")
                .WithRequestBody(AdminOpenApi.Body("FileHoldQuery", "Query; every field is optional"))
                .WithResponse(200, DataTypeOpenApi.Json("Page", "FileHoldList")));

            server.Post<FileHoldReleaseRequest>(_Holds + "/release", request => RouteHelpers.HandleAsync(request, async () =>
                await _Files.ReleaseHoldsAsync(request.GetData<FileHoldReleaseRequest>() ?? throw new ArgumentException("A JSON body is required."),
                    "REST client " + request.Http.Request.Source.IpAddress, request.CancellationToken).ConfigureAwait(false)), openApi => openApi
                .WithTag(SmbRoutes.Tag).WithDescription("Release one open file or lock (Id), or everything a client holds (ClientId). Meant for a client that is gone: nothing checks that it is. A client that is still there loses what it held, its next request on it fails, and another client may already have changed the file. "
                    + "An open takes its locks along. The server that serves the client does the release; the answer waits up to 10 seconds for it. Outcome Pending means that the server has not answered and does it when it can.")
                .WithRequestBody(AdminOpenApi.Body("FileHoldReleaseRequest", "Id or ClientId, not both; Containers limits the release to these; Reason goes to the log", true))
                .WithResponse(200, DataTypeOpenApi.Json("The outcome of each open and lock", "FileHoldReleaseResult"))
                .WithResponse(400, DataTypeOpenApi.Error("Neither or both of Id and ClientId, or the client ID that clients without one share (BadRequest)"))
                .WithResponse(404, DataTypeOpenApi.Error("No client holds it any more (NotFound)")));
        }

        #endregion
    }
}
