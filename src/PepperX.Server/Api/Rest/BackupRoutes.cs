namespace PepperX.Server.Api.Rest
{
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using PepperX.Core.Services;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.OpenApi;

    /// <summary>
    /// Backup routes (D37): take, list, read, delete, and restore backups. Durable mode only; a Memory-mode node
    /// answers every route with 409 <c>NotSupportedInMode</c>.
    /// </summary>
    public sealed class BackupRoutes
    {
        #region Private-Members

        private readonly BackupService _Backups;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate backup routes.
        /// </summary>
        /// <param name="backups">Backup service.</param>
        /// <exception cref="ArgumentNullException"><paramref name="backups"/> is null.</exception>
        public BackupRoutes(BackupService backups)
        {
            _Backups = backups ?? throw new ArgumentNullException(nameof(backups));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Register the backup routes.
        /// </summary>
        /// <param name="server">Web server.</param>
        /// <exception cref="ArgumentNullException"><paramref name="server"/> is null.</exception>
        public void Register(Webserver server)
        {
            if (server == null) throw new ArgumentNullException(nameof(server));

            server.Post<BackupCreateRequest>("/v1.0/backups", CreateAsync, openApi => openApi
                .WithTag("Backups").WithDescription("Take a backup of one container (Container) or of the whole node. No payload is copied: the backup references the extents of every object at one point in time. With ?async=true it returns 202 at once with the record (state Creating); read it to follow progress.")
                .WithParameter(OpenApiParameterMetadata.Query("async", "Return at once (202) instead of waiting for completion", false))
                .WithRequestBody(AdminOpenApi.Body("BackupCreateRequest", "Backup request: Name, Container, RetentionDays, IncludeVersions (all optional). IncludeVersions true keeps every version and delete marker of a versioned container, not only its current objects"))
                .WithResponse(201, DataTypeOpenApi.Json("Completed backup", "Backup"))
                .WithResponse(202, DataTypeOpenApi.Json("Backup started (state Creating)", "Backup"))
                .WithResponse(404, DataTypeOpenApi.Error("Container not found (NotFound)"))
                .WithResponse(409, DataTypeOpenApi.Error("Not supported in Memory mode (NotSupportedInMode)")));

            server.Get("/v1.0/backups", ListAsync, openApi => openApi
                .WithTag("Backups").WithDescription("List backups, newest first, with pagination.")
                .WithParameter(OpenApiParameterMetadata.Query("maxResults", "Maximum results (1-1000, default 100)", false))
                .WithParameter(OpenApiParameterMetadata.Query("continuationToken", "Token from the previous page", false))
                .WithParameter(OpenApiParameterMetadata.Query("container", "Only backups of this container", false))
                .WithParameter(OpenApiParameterMetadata.Query("containers", "Only backups of these containers: names, comma-separated, at most 1000", false))
                .WithResponse(200, DataTypeOpenApi.Json("Paginated backups", "BackupList"))
                .WithResponse(400, DataTypeOpenApi.Error("Invalid maxResults, or more than 1000 container names (BadRequest)"))
                .WithResponse(409, DataTypeOpenApi.Error("Not supported in Memory mode (NotSupportedInMode)")));

            server.Post<BackupListRequest>("/v1.0/backups/enumerate", EnumerateAsync, openApi => openApi
                .WithTag("Backups").WithDescription("List backups, newest first, with the query in a JSON body: MaxResults (1-1000, default 100), ContinuationToken, Container, and Containers (at most 1000 names). The form to use when the container list is too long for a URL.")
                .WithRequestBody(AdminOpenApi.Body("BackupListRequest", "Backup list query: MaxResults, ContinuationToken, Container, Containers (all optional)"))
                .WithResponse(200, DataTypeOpenApi.Json("Paginated backups", "BackupList"))
                .WithResponse(400, DataTypeOpenApi.Error("Invalid MaxResults, or more than 1000 container names (BadRequest)"))
                .WithResponse(409, DataTypeOpenApi.Error("Not supported in Memory mode (NotSupportedInMode)")));

            server.Get("/v1.0/backups/{id}", ReadAsync, openApi => openApi
                .WithTag("Backups").WithDescription("Read a backup, with its state and progress.")
                .WithParameter(OpenApiParameterMetadata.Path("id", "Backup identifier"))
                .WithResponse(200, DataTypeOpenApi.Json("Backup", "Backup"))
                .WithResponse(404, DataTypeOpenApi.Error("Backup not found (NotFound)"))
                .WithResponse(409, DataTypeOpenApi.Error("Not supported in Memory mode (NotSupportedInMode)")));

            server.Delete("/v1.0/backups/{id}", DeleteAsync, openApi => openApi
                .WithTag("Backups").WithDescription("Delete a backup. Extents only it kept are reclaimed.")
                .WithParameter(OpenApiParameterMetadata.Path("id", "Backup identifier"))
                .WithResponse(204, OpenApiResponseMetadata.Create("Deleted"))
                .WithResponse(404, DataTypeOpenApi.Error("Backup not found (NotFound)"))
                .WithResponse(409, DataTypeOpenApi.Error("Backup still being taken, or not supported in Memory mode (NotSupportedInMode)")));

            server.Post<BackupRestoreRequest>("/v1.0/backups/{id}/restore", RestoreAsync, openApi => openApi
                .WithTag("Backups").WithDescription("Restore a backup into its original containers or into TargetContainer (created when missing). Restored objects share the backup's extents; no payload is copied.")
                .WithParameter(OpenApiParameterMetadata.Path("id", "Backup identifier"))
                .WithRequestBody(AdminOpenApi.Body("BackupRestoreRequest", "Restore request: TargetContainer, SourceContainer, ClearTarget (all optional)"))
                .WithResponse(200, DataTypeOpenApi.Json("Restore result", "BackupRestoreResult"))
                .WithResponse(400, DataTypeOpenApi.Error("Invalid request (BadRequest)"))
                .WithResponse(404, DataTypeOpenApi.Error("Backup not found (NotFound)"))
                .WithResponse(409, DataTypeOpenApi.Error("Backup not completed, or not supported in Memory mode")));
        }

        #endregion

        #region Private-Methods

        private Task<object> CreateAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                BackupCreateRequest body = request.GetData<BackupCreateRequest>() ?? new BackupCreateRequest();
                if (RouteHelpers.BoolQuery(request, "async"))
                {
                    Backup started = await _Backups.StartAsync(body, request.CancellationToken).ConfigureAwait(false);
                    request.Http.Response.StatusCode = 202;
                    return started;
                }

                Backup backup = await _Backups.CreateAsync(body, request.CancellationToken).ConfigureAwait(false);
                request.Http.Response.StatusCode = 201;
                return backup;
            });
        }

        private Task<object> ListAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                int maxResults = 100;
                string? raw = RouteHelpers.OptionalQuery(request, "maxResults");
                if (raw != null && (!Int32.TryParse(raw, out maxResults) || maxResults < 1 || maxResults > 1000))
                {
                    throw new ArgumentException("maxResults must be an integer from 1 to 1000.");
                }
                string? continuation = RouteHelpers.OptionalQuery(request, "continuationToken");
                string? container = RouteHelpers.OptionalQuery(request, "container");
                string? containers = RouteHelpers.OptionalQuery(request, "containers");
                List<string>? names = null;
                if (containers != null)
                {
                    names = new List<string>();
                    foreach (string part in containers.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) names.Add(part);
                }
                EnumerationResult<Backup> page = await _Backups.ListAsync(maxResults, continuation, container, names, request.CancellationToken).ConfigureAwait(false);
                return page;
            });
        }

        private Task<object> EnumerateAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                BackupListRequest body = request.GetData<BackupListRequest>() ?? new BackupListRequest();
                if (body.MaxResults < 1 || body.MaxResults > 1000) throw new ArgumentException("MaxResults must be from 1 to 1000.");
                EnumerationResult<Backup> page = await _Backups.ListAsync(body.MaxResults, body.ContinuationToken, body.Container, body.Containers, request.CancellationToken).ConfigureAwait(false);
                return page;
            });
        }

        private Task<object> ReadAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                return await _Backups.ReadAsync(Id(request), request.CancellationToken).ConfigureAwait(false);
            });
        }

        private Task<object> DeleteAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                await _Backups.DeleteAsync(Id(request), request.CancellationToken).ConfigureAwait(false);
                request.Http.Response.StatusCode = 204;
                return null!;
            });
        }

        private Task<object> RestoreAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                BackupRestoreRequest body = request.GetData<BackupRestoreRequest>() ?? new BackupRestoreRequest();
                BackupRestoreResult result = await _Backups.RestoreAsync(Id(request), body, request.CancellationToken).ConfigureAwait(false);
                return result;
            });
        }

        private static string Id(ApiRequest request)
        {
            string? value = request.Parameters["id"];
            if (String.IsNullOrEmpty(value)) throw new ArgumentException("Backup identifier is required.");
            return value;
        }

        #endregion
    }
}
