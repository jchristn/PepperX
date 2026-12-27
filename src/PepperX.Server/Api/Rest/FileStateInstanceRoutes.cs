namespace PepperX.Server.Api.Rest
{
    using System;
    using System.Threading.Tasks;
    using PepperX.Core;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Services;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.OpenApi;

    /// <summary>
    /// File protocol state of servers outside the cluster under <c>/v1.0/fs/state/instances</c> (archive/FILE_PROTOCOLS_PLAN.md FP9.8,
    /// FP10.6): Warden registers its NFS and SMB servers here and keeps their opens, locks, and share modes in the cluster's state.
    /// </summary>
    public sealed class FileStateInstanceRoutes
    {
        #region Private-Members

        private const string _Tag = FileSystemOpenApi.Tag;
        private const string _Instance = "/v1.0/fs/state/instances/{instanceId}";
        private const string _StateText = " Internal: Warden refuses it to every tenant principal, and the SDKs do not offer it.";
        private const string _Fenced = "The token is not the instance's current one, or its lease ended (PreconditionFailed)";
        private readonly FileSystemApiService _Files;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="files">Filesystem API service.</param>
        /// <exception cref="ArgumentNullException"><paramref name="files"/> is null.</exception>
        public FileStateInstanceRoutes(FileSystemApiService files)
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
            if (server == null) throw new ArgumentNullException(nameof(server));

            server.Put<FileStateInstanceRequest>(_Instance, request => RouteHelpers.HandleAsync(request, async () =>
                (object)await _Files.RegisterInstanceAsync(Id(request), Body<FileStateInstanceRequest>(request), request.CancellationToken).ConfigureAwait(false)), openApi => openApi
                .WithTag(_Tag).WithDescription("Register a server outside the cluster that hosts NFS or SMB, or take its ID over after a restart. The ID starts with '" + FileSystemApiService.RemoteInstancePrefix + "'. The first registration sets the secret; later ones must present it. The answer has a new token, and earlier tokens stop working. NFS state the instance still held is kept for its clients to reclaim in a grace period; SMB state is released." + _StateText)
                .WithParameter(OpenApiParameterMetadata.Path("instanceId", "Instance ID"))
                .WithRequestBody(AdminOpenApi.Body("FileStateInstanceRequest", "Instance", true))
                .WithResponse(200, DataTypeOpenApi.Json("Registered", "FileStateInstance"))
                .WithResponse(409, DataTypeOpenApi.Error("The ID belongs to another server (Conflict)")));

            server.Post(_Instance + "/renew", request => RouteHelpers.HandleAsync(request, async () =>
                (object)await _Files.RenewInstanceAsync(Id(request), Protocol(request), Number(request, "leaseSeconds"), Token(request), request.CancellationToken).ConfigureAwait(false)), openApi => Common(openApi
                .WithTag(_Tag).WithDescription("Extend an instance's lease; answers the lease and the grace period. An instance that does not renew in time loses its state: SMB state is released, NFS state is held for reclaim in a grace period." + _StateText))
                .WithParameter(OpenApiParameterMetadata.Query("leaseSeconds", "Lease, 15 to 600; the default is Files.LockLeaseSeconds", false))
                .WithResponse(200, DataTypeOpenApi.Json("Renewed", "FileStateInstance")));

            server.Delete(_Instance, request => RouteHelpers.HandleAsync(request, async () =>
            {
                await _Files.RemoveInstanceAsync(Id(request), Protocol(request), Token(request), request.CancellationToken).ConfigureAwait(false);
                request.Http.Response.StatusCode = 204;
                return null!;
            }), openApi => Common(openApi
                .WithTag(_Tag).WithDescription("Release everything an instance holds and forget it." + _StateText))
                .WithResponse(204, OpenApiResponseMetadata.NoContent()));

            server.Post<FileNfsStateRequest>(_Instance + "/nfs", request => RouteHelpers.HandleAsync(request, async () =>
                (object)await _Files.NfsStateAsync(Id(request), Body<FileNfsStateRequest>(request), Token(request), request.CancellationToken).ConfigureAwait(false)), openApi => openApi
                .WithTag(_Tag).WithDescription("One operation on the cluster's NFS state: clients, opens, byte-range locks, and the grace period. A lock or an open is refused (Outcome Conflict) when any NFS or SMB client on any server holds one that conflicts. A change with a Sequence that is not higher than the last applied one of the same item changes nothing (Outcome Stale)." + _StateText)
                .WithParameter(OpenApiParameterMetadata.Path("instanceId", "Instance ID"))
                .WithParameter(OpenApiParameterMetadata.Header(Constants.FileStateTokenHeader, "Token from the registration", true))
                .WithRequestBody(AdminOpenApi.Body("FileNfsStateRequest", "Operation", true))
                .WithResponse(200, DataTypeOpenApi.Json("Outcome", "FileNfsStateResult"))
                .WithResponse(404, DataTypeOpenApi.Error("Container not found (NotFound)"))
                .WithResponse(412, DataTypeOpenApi.Error(_Fenced)));

            server.Post<FileSmbStateRequest>(_Instance + "/smb", request => RouteHelpers.HandleAsync(request, async () =>
                (object)await _Files.SmbStateAsync(Id(request), Body<FileSmbStateRequest>(request), Token(request), request.CancellationToken).ConfigureAwait(false)), openApi => openApi
                .WithTag(_Tag).WithDescription("One operation on the cluster's SMB state of a file: read it, replace the instance's own opens, locks, and delete mark on the version it read, wait for a change, or break an oplock or lease another server granted. NFS locks appear among the locks; an addition that conflicts with NFS state is refused (Outcome Changed or ShareConflict)." + _StateText)
                .WithParameter(OpenApiParameterMetadata.Path("instanceId", "Instance ID"))
                .WithParameter(OpenApiParameterMetadata.Header(Constants.FileStateTokenHeader, "Token from the registration", true))
                .WithRequestBody(AdminOpenApi.Body("FileSmbStateRequest", "Operation", true))
                .WithResponse(200, DataTypeOpenApi.Json("Outcome and state", "FileSmbStateResult"))
                .WithResponse(404, DataTypeOpenApi.Error("Container not found (NotFound)"))
                .WithResponse(412, DataTypeOpenApi.Error(_Fenced)));

            server.Get(_Instance + "/releases", request => RouteHelpers.HandleAsync(request, async () =>
                (object)await _Files.TakeReleasesAsync(Id(request), Protocol(request), Token(request), Number(request, "waitMs") ?? 0, request.CancellationToken).ConfigureAwait(false)), openApi => Common(openApi
                .WithTag(_Tag).WithDescription("What an administrator ordered this instance to release: opens and locks of its clients. Waits up to waitMs for an order. An order is repeated until it is answered." + _StateText))
                .WithParameter(OpenApiParameterMetadata.Query("waitMs", "Longest wait, 0 to 30000; the default is 0", false))
                .WithResponse(200, DataTypeOpenApi.Json("Orders", "FileHoldOrderList")));

            server.Post<FileHoldOrderAnswer>(_Instance + "/releases", request => RouteHelpers.HandleAsync(request, async () =>
            {
                await _Files.AnswerReleaseAsync(Id(request), Protocol(request), Body<FileHoldOrderAnswer>(request), Token(request), request.CancellationToken).ConfigureAwait(false);
                request.Http.Response.StatusCode = 204;
                return null!;
            }), openApi => Common(openApi
                .WithTag(_Tag).WithDescription("Say that an order was carried out, or why not." + _StateText))
                .WithRequestBody(AdminOpenApi.Body("FileHoldOrderAnswer", "OrderId, Released, Message", true))
                .WithResponse(204, OpenApiResponseMetadata.NoContent()));
        }

        #endregion

        #region Private-Methods

        private static OpenApiRouteMetadata Common(OpenApiRouteMetadata openApi)
        {
            return openApi
                .WithParameter(OpenApiParameterMetadata.Path("instanceId", "Instance ID"))
                .WithParameter(OpenApiParameterMetadata.Query("protocol", "Nfs or Smb", true))
                .WithParameter(OpenApiParameterMetadata.Header(Constants.FileStateTokenHeader, "Token from the registration", true))
                .WithResponse(412, DataTypeOpenApi.Error(_Fenced));
        }

        private static string Id(ApiRequest request)
        {
            return Uri.UnescapeDataString(request.Parameters["instanceId"] ?? String.Empty);
        }

        private static string? Token(ApiRequest request)
        {
            return request.Headers[Constants.FileStateTokenHeader];
        }

        private static FileStateProtocolEnum Protocol(ApiRequest request)
        {
            FileStateProtocolEnum protocol;
            if (!Enum.TryParse(RouteHelpers.OptionalQuery(request, "protocol"), true, out protocol) || !Enum.IsDefined(protocol)) throw new ArgumentException("protocol must be Nfs or Smb.");
            return protocol;
        }

        private static int? Number(ApiRequest request, string name)
        {
            string? text = RouteHelpers.OptionalQuery(request, name);
            if (String.IsNullOrEmpty(text)) return null;
            int value;
            return Int32.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out value) ? value : throw new ArgumentException(name + " must be a number.");
        }

        private static T Body<T>(ApiRequest request) where T : class
        {
            return request.GetData<T>() ?? throw new ArgumentException("A JSON request body is required.");
        }

        #endregion
    }
}
