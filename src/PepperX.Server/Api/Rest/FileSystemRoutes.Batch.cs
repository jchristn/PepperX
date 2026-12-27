namespace PepperX.Server.Api.Rest
{
    using System;
    using System.Text;
    using System.Threading.Tasks;
    using PepperX.Core;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Services;
    using PepperX.Core.Telemetry;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.OpenApi;

    /// <summary>
    /// The routes that take several files and folders at once (archive/FILE_PROTOCOLS_PLAN.md FP28): delete them with everything in them, and
    /// read them as one zip archive.
    /// </summary>
    public sealed partial class FileSystemRoutes
    {
        #region Private-Members

        private const string _ZipType = "application/zip";
        private const string _Entry = "Each entry is a Path, or a ParentId (folder object ID, left out for the root) with a Name; PathBase64 and NameBase64 are for bytes that are not valid UTF-8, and ExpectKind (File or Directory) refuses the other kind.";

        #endregion

        #region Private-Methods

        private void RegisterBatch(Webserver server)
        {
            server.Post<FileDeleteRequest>(_Base + "/delete", request => RouteHelpers.HandleAsync(request, () => DeleteAsync(request)), openApi => openApi
                .WithTag(_Tag).WithDescription("Delete files, links, and folders with everything in them. " + _Entry + " 1 to 1000 entries. The delete is a job: the answer comes when it has ended (200) or after 2 seconds while it goes on (202); read it with GET .../fs/delete/{jobId} and stop it with DELETE. A name that cannot be deleted (open in another client without sharing deletes, moved meanwhile, not there, or of the other kind) is left and listed in Failures, and everything else goes, so 200 with State Completed can still have Failed above 0. A malformed entry is 400 and nothing is deleted. Links are deleted, never followed. In a versioned container each file gets a delete marker. A stopped or failed delete keeps what it had not reached; nothing is brought back.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Header(Constants.FileClientHeader, RouteHelpers.ShareText, false))
                .WithRequestBody(AdminOpenApi.Body("FileDeleteRequest", "What to delete", true))
                .WithResponse(200, DataTypeOpenApi.Json("It has ended", "FileDeleteStatus"))
                .WithResponse(202, DataTypeOpenApi.Json("It goes on", "FileDeleteStatus"))
                .WithResponse(400, DataTypeOpenApi.Error("A malformed entry, no entry, or the root folder (BadRequest), or a path that cannot be a key (InvalidKey)"))
                .WithResponse(404, DataTypeOpenApi.Error("Container not found (NotFound)")));

            server.Get(_Base + "/delete/{jobId}", request => RouteHelpers.HandleAsync(request, () => ReadDeleteAsync(request)), openApi => openApi
                .WithTag(_Tag).WithDescription("How far a delete is: State, names Deleted and Failed, and the first 100 Failures. A finished delete can be read as long as its job is kept (Jobs.RetentionDays); in Memory mode, until the node stops.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("jobId", "JobId of the delete"))
                .WithResponse(200, DataTypeOpenApi.Json("Status", "FileDeleteStatus"))
                .WithResponse(404, DataTypeOpenApi.Error("The container has no such delete (NotFound)")));

            server.Delete(_Base + "/delete/{jobId}", request => RouteHelpers.HandleAsync(request, () => CancelDeleteAsync(request)), openApi => openApi
                .WithTag(_Tag).WithDescription("Stop a delete. What is deleted stays deleted, the rest stays. It stops within about a second: CancelRequested is true until State is Cancelled. One that has ended is answered as it is.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("jobId", "JobId of the delete"))
                .WithResponse(200, DataTypeOpenApi.Json("Status", "FileDeleteStatus"))
                .WithResponse(404, DataTypeOpenApi.Error("The container has no such delete (NotFound)")));

            server.Post<FileZipRequest>(_Base + "/zip", ZipAsync, openApi => openApi
                .WithTag(_Tag).WithDescription("Read files and folders, with everything in them, as one zip archive, written while it is read: no Content-Length, no size limit. " + _Entry + " 1 to 1000 entries; an empty Path is the whole container. Each entry is at the top of the archive under its own name. Files are read as they were last saved, each when its turn comes. Links stay links when they point inside the archive. Links that do not, structured values, FIFOs, devices, sockets, and files that cannot be read are left out and listed in 'NOT INCLUDED.txt' in the archive. Bytes of a name that are not valid UTF-8, control characters, and '\\' are written as %XX. When reading fails after the first byte, the connection is closed without the end of the body, and what arrived is not an archive.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Header(Constants.FileClientHeader, RouteHelpers.ShareText, false))
                .WithRequestBody(AdminOpenApi.Body("FileZipRequest", "What to read", true))
                .WithResponse(200, FileSystemOpenApi.ZipResponse(_ZipType))
                .WithResponse(400, DataTypeOpenApi.Error("A malformed entry or no entry (BadRequest), or a path that cannot be a key (InvalidKey)"))
                .WithResponse(404, DataTypeOpenApi.Error("Container or an entry not found (NotFound), or a ParentId names nothing (StaleObject)"))
                .WithResponse(409, DataTypeOpenApi.Error("An entry is of the kind ExpectKind refuses (IsADirectory, NotADirectory)")));
        }

        private async Task<object> DeleteAsync(ApiRequest request)
        {
            FileDeleteStatus status = await _Files.DeleteAsync(RouteHelpers.Container(request), Body<FileDeleteRequest>(request), request.CancellationToken, ShareClient(request)).ConfigureAwait(false);
            request.Http.Response.StatusCode = FileSystemApiService.IsRunning(status) ? 202 : 200;
            return status;
        }

        private async Task<object> ReadDeleteAsync(ApiRequest request)
        {
            return await _Files.ReadDeleteAsync(RouteHelpers.Container(request), request.Parameters["jobId"], request.CancellationToken).ConfigureAwait(false);
        }

        private async Task<object> CancelDeleteAsync(ApiRequest request)
        {
            return await _Files.CancelDeleteAsync(RouteHelpers.Container(request), request.Parameters["jobId"], request.CancellationToken).ConfigureAwait(false);
        }

        // Everything that can be answered with an error is found first. Once the archive has begun, an error can only cut it short: a
        // cancellation is the one way to leave a route that makes the web server end nothing and close the connection.
        private async Task<object> ZipAsync(ApiRequest request)
        {
            FileZipArchive? archive = null;
            object refused = await RouteHelpers.HandleAsync(request, async () =>
            {
                archive = await _Files.PrepareZipAsync(RouteHelpers.Container(request), Body<FileZipRequest>(request), request.CancellationToken, ShareClient(request)).ConfigureAwait(false);
                return null!;
            }).ConfigureAwait(false);
            if (archive == null) return refused;

            HttpResponseBase response = request.Http.Response;
            response.StatusCode = 200;
            response.ContentType = _ZipType;
            response.Headers.Add("Content-Disposition", Attachment(archive.FileName));
            try
            {
                await using (ChunkedResponseStream body = new ChunkedResponseStream(response))
                {
                    await _Files.WriteZipAsync(archive, body, request.CancellationToken).ConfigureAwait(false);
                    await body.EndAsync(request.CancellationToken).ConfigureAwait(false);
                }
                return null!;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PepperXTelemetry.RecordException(null, ex);
                throw new OperationCanceledException("The archive was cut short: " + ex.Message, ex);
            }
        }

        // RFC 6266: the name in ASCII for old clients, and as it is.
        private static string Attachment(string fileName)
        {
            StringBuilder ascii = new StringBuilder(fileName.Length);
            foreach (Rune rune in fileName.EnumerateRunes()) ascii.Append(rune.IsAscii && rune.Value >= ' ' && rune.Value != '"' && rune.Value != '\\' && rune.Value != 0x7F ? (char)rune.Value : '_');
            return "attachment; filename=\"" + ascii + "\"; filename*=UTF-8''" + Uri.EscapeDataString(fileName);
        }

        #endregion
    }
}
