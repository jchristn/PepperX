namespace PepperX.Server.Api.Rest
{
    using System;
    using System.Globalization;
    using System.Threading.Tasks;
    using PepperX.Core;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.Services;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.OpenApi;

    /// <summary>
    /// Snapshots as folders and files (archive/FILE_PROTOCOLS_PLAN.md FP25).
    /// </summary>
    public sealed partial class FileSystemRoutes
    {
        #region Private-Members

        private const string _SnapshotFiles = "/v1.0/containers/{container}/snapshots/{snapshot}/fs";
        private const string _SnapshotText = "Snapshot name or identifier (snp_...)";
        private const string _NodeText = "NodeId of an entry, in place of path";
        private const string _PathText = "Path as it was in the snapshot; empty or left out for the root folder";
        private const string _MissingText = "No such container, or the snapshot does not hold the path (NotFound), no such snapshot (SnapshotNotFound), or the NodeId names nothing in it (StaleObject)";
        private const int _DefaultPage = 100;

        #endregion

        #region Private-Methods

        private void RegisterSnapshots(Webserver server)
        {
            server.Get(_Object + "/snapshots", request => RouteHelpers.HandleAsync(request, () => FolderSnapshotsAsync(request)), openApi => openApi
                .WithTag(_Tag).WithDescription("The snapshots that hold a live folder, newest first, with the path it had in each: what NFS shows in the folder's .snapshot and SMB as its previous versions. A folder is found by its object ID, so one renamed since is found under its old path, and another folder that had the same name then is not listed. Snapshots that expired, and those a clone keeps for itself, are left out. A change shows within a second.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("id", _IdText))
                .WithResponse(200, DataTypeOpenApi.Json("Snapshots, a JSON array", "FolderSnapshot"))
                .WithResponse(404, DataTypeOpenApi.Error("Container not found (NotFound), or the ID names nothing (StaleObject)"))
                .WithResponse(409, DataTypeOpenApi.Error("Not a folder (NotADirectory)")));

            server.Get(_SnapshotFiles + "/entry", request => RouteHelpers.HandleAsync(request, () => SnapshotFileAsync(request)), openApi => openApi
                .WithTag(_Tag).WithDescription("Read what a snapshot holds at a path: kind, size, and attributes as they were, and a symbolic link's target. Its NodeId names it in this snapshot for good.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("snapshot", _SnapshotText))
                .WithParameter(OpenApiParameterMetadata.Query("path", _PathText, false))
                .WithParameter(OpenApiParameterMetadata.Query("pathBase64", "The path's bytes in base64, for one that is not valid UTF-8", false))
                .WithParameter(OpenApiParameterMetadata.Query("node", _NodeText, false))
                .WithResponse(200, DataTypeOpenApi.Json("The file or folder", "SnapshotFile"))
                .WithResponse(400, DataTypeOpenApi.Error("Both path and node, or not a NodeId (BadRequest)"))
                .WithResponse(404, DataTypeOpenApi.Error(_MissingText))
                .WithResponse(409, DataTypeOpenApi.Error("The snapshot is not ready (SnapshotNotReady)")));

            server.Get(_SnapshotFiles + "/entries", request => RouteHelpers.HandleAsync(request, () => SnapshotFilesAsync(request)), openApi => openApi
                .WithTag(_Tag).WithDescription("List a folder of a snapshot by page, in byte order of the keys, with attributes as they were (a symbolic link's target is left out; read the entry for it). The page does not count the folder. MaxResults is clamped to 1 to 1000.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("snapshot", _SnapshotText))
                .WithParameter(OpenApiParameterMetadata.Query("path", _PathText, false))
                .WithParameter(OpenApiParameterMetadata.Query("pathBase64", "The path's bytes in base64, for one that is not valid UTF-8", false))
                .WithParameter(OpenApiParameterMetadata.Query("node", _NodeText, false))
                .WithParameter(OpenApiParameterMetadata.Query("maxResults", "Maximum results (default 100)", false))
                .WithParameter(OpenApiParameterMetadata.Query("continuationToken", "Token from the previous page", false))
                .WithResponse(200, DataTypeOpenApi.Json("A page", "SnapshotFileList"))
                .WithResponse(400, DataTypeOpenApi.Error("Both path and node, not a NodeId, or a continuation token this listing did not return (BadRequest)"))
                .WithResponse(404, DataTypeOpenApi.Error(_MissingText))
                .WithResponse(409, DataTypeOpenApi.Error("Not a folder (NotADirectory), or the snapshot is not ready (SnapshotNotReady)")));

            server.Get(_SnapshotFiles + "/data", request => RouteHelpers.HandleAsync(request, () => SnapshotDataAsync(request)), openApi => openApi
                .WithTag(_Tag).WithDescription("Read bytes of a file as a snapshot holds it. It never fails at the end of the file: 200 with up to count bytes, and x-pepperx-eof: true when the read reached the end.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("snapshot", _SnapshotText))
                .WithParameter(OpenApiParameterMetadata.Query("path", _PathText, false))
                .WithParameter(OpenApiParameterMetadata.Query("pathBase64", "The path's bytes in base64, for one that is not valid UTF-8", false))
                .WithParameter(OpenApiParameterMetadata.Query("node", _NodeText, false))
                .WithParameter(OpenApiParameterMetadata.Query("offset", "First byte (default 0)", false))
                .WithParameter(OpenApiParameterMetadata.Query("count", "Most bytes (default and limit " + FileSystemApiService.MaxRangeBytes.ToString(CultureInfo.InvariantCulture) + ")", false))
                .WithResponse(200, FileSystemOpenApi.DataResponse("The bytes, with x-pepperx-eof"))
                .WithResponse(400, DataTypeOpenApi.Error("Both path and node, not a NodeId, or a bad offset or count (BadRequest)"))
                .WithResponse(404, DataTypeOpenApi.Error(_MissingText + ", also when the snapshot is deleted during the read (StaleObject)"))
                .WithResponse(409, DataTypeOpenApi.Error("A folder (IsADirectory), anything else that is not a file (NotAFile), or the snapshot is not ready (SnapshotNotReady)")));
        }

        private async Task<object> FolderSnapshotsAsync(ApiRequest request)
        {
            return await _Files.ListFolderSnapshotsAsync(RouteHelpers.Container(request), ObjectId(request), request.CancellationToken).ConfigureAwait(false);
        }

        private async Task<object> SnapshotFileAsync(ApiRequest request)
        {
            string? path = SnapshotPath(request, out string? node);
            return await _Files.ReadSnapshotFileAsync(RouteHelpers.Container(request), Parameter(request, "snapshot"), path, node, request.CancellationToken).ConfigureAwait(false);
        }

        private async Task<object> SnapshotFilesAsync(ApiRequest request)
        {
            string? path = SnapshotPath(request, out string? node);
            long max = LongQuery(request, "maxResults") ?? _DefaultPage;
            return await _Files.ListSnapshotFilesAsync(RouteHelpers.Container(request), Parameter(request, "snapshot"), path, node, (int)Math.Clamp(max, 1, SnapshotTreeService.MaxPage), RouteHelpers.OptionalQuery(request, "continuationToken"), request.CancellationToken).ConfigureAwait(false);
        }

        private async Task<object> SnapshotDataAsync(ApiRequest request)
        {
            string? path = SnapshotPath(request, out string? node);
            long offset = LongQuery(request, "offset") ?? 0;
            long count = LongQuery(request, "count") ?? FileSystemApiService.MaxRangeBytes;
            if (offset < 0) throw new ArgumentException("offset must be 0 or more.");
            if (count < 0 || count > FileSystemApiService.MaxRangeBytes) throw new ArgumentException("count must be 0 to " + FileSystemApiService.MaxRangeBytes.ToString(CultureInfo.InvariantCulture) + ".");
            FileReadResult read = await _Files.ReadSnapshotDataAsync(RouteHelpers.Container(request), Parameter(request, "snapshot"), path, node, offset, (int)count, request.CancellationToken).ConfigureAwait(false);
            HttpResponseBase response = request.Http.Response;
            response.ContentType = Constants.OctetStreamContentType;
            response.Headers.Add(Constants.FileEofHeader, read.Eof ? "true" : "false");
            response.StatusCode = 200;
            await response.Send(read.Data, request.CancellationToken).ConfigureAwait(false);
            return null!;
        }

        private static string? SnapshotPath(ApiRequest request, out string? node)
        {
            node = RouteHelpers.OptionalQuery(request, "node");
            string? path = RequestKeys.Merge(QueryText(request, "path"), Base64Query(request, "pathBase64"));
            if (node != null && path != null) throw new ArgumentException("Give path or node, not both.");
            return path;
        }

        #endregion
    }
}
