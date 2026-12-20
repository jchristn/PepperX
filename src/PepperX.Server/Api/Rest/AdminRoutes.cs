namespace PepperX.Server.Api.Rest
{
    using System;
    using System.IO;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Memory;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using PepperX.Core.Serialization;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using SyslogLogging;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.OpenApi;

    /// <summary>
    /// Administrative routes: statistics, nodes, and rehydration.
    /// </summary>
    public sealed class AdminRoutes
    {
        #region Private-Members

        private readonly StatisticsService _Statistics;
        private readonly RehydrationService _Rehydration;
        private readonly PepperXSettings _Settings;
        private readonly string _NodeId;
        private readonly LoggingModule _Logging;
        private readonly PepperXSerializer _Serializer = new PepperXSerializer(true);
        private readonly string _Header = "[AdminRoutes] ";
        private readonly ServerModeEnum _Mode;
        private readonly MemoryStore? _MemoryStore;
        private readonly Action<int> _Exit = Environment.Exit;

        #endregion

        #region Public-Members

        /// <summary>
        /// Backup service used by a rehydrate request naming <c>FromBackup</c> (D37), or null.
        /// </summary>
        public BackupService? Backups { get; set; } = null;

        /// <summary>
        /// Settings update service (M13-04). When null, one is created over the node settings on first use.
        /// </summary>
        public SettingsUpdateService? SettingsUpdates { get; set; } = null;

        /// <summary>
        /// Settings with one value for the whole cluster. Null in Memory mode.
        /// </summary>
        public ClusterSettingsService? ClusterWideSettings { get; set; } = null;

        /// <summary>
        /// Memory surface (M13-03). When null, one is created over the Memory store (or none) on first use.
        /// </summary>
        public MemoryAdminService? MemoryAdmin { get; set; } = null;

        /// <summary>
        /// Data types, which list the function libraries. Null when the node has no data-type engine.
        /// </summary>
        public DataTypeService? DataTypes { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate admin routes.
        /// </summary>
        /// <param name="statistics">Statistics service.</param>
        /// <param name="rehydration">Rehydration service.</param>
        /// <param name="settings">Node settings.</param>
        /// <param name="nodeId">Resolved node identifier.</param>
        /// <param name="logging">Logging module.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public AdminRoutes(StatisticsService statistics, RehydrationService rehydration, PepperXSettings settings, string nodeId, LoggingModule logging)
        {
            _Statistics = statistics ?? throw new ArgumentNullException(nameof(statistics));
            _Rehydration = rehydration ?? throw new ArgumentNullException(nameof(rehydration));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _NodeId = nodeId ?? throw new ArgumentNullException(nameof(nodeId));
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));
            _Mode = settings.GetMode();
        }

        /// <summary>
        /// Instantiate admin routes for a node that may run in Memory mode: rehydrate is refused, restart needs
        /// <c>?confirmDataLoss=true</c> (D14), and Memory settings changes apply live to the store.
        /// </summary>
        /// <param name="statistics">Statistics service.</param>
        /// <param name="rehydration">Rehydration service.</param>
        /// <param name="settings">Node settings.</param>
        /// <param name="nodeId">Resolved node identifier.</param>
        /// <param name="logging">Logging module.</param>
        /// <param name="memoryStore">The Memory store, or null in Durable mode.</param>
        /// <param name="exit">Process exit used by the restart route, or null for <see cref="Environment.Exit"/>.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public AdminRoutes(StatisticsService statistics, RehydrationService rehydration, PepperXSettings settings, string nodeId, LoggingModule logging, MemoryStore? memoryStore, Action<int>? exit = null)
            : this(statistics, rehydration, settings, nodeId, logging)
        {
            if (exit != null) _Exit = exit;
            _MemoryStore = memoryStore;
            if (memoryStore != null) _Mode = ServerModeEnum.Memory;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Register the admin routes.
        /// </summary>
        /// <param name="server">Web server.</param>
        /// <exception cref="ArgumentNullException"><paramref name="server"/> is null.</exception>
        public void Register(Webserver server)
        {
            if (server == null) throw new ArgumentNullException(nameof(server));

            server.Get("/v1.0/admin/stats", StatsAsync, openApi => openApi
                .WithTag("Admin").WithDescription("Aggregate statistics: Mode (Durable or Memory), container, object, and byte totals, KeysByType, storage and database size, nodes, the Memory section (Memory mode), the Snapshots section (Durable mode; Applicable false in Memory mode), and the Backups section (Applicable false in Memory mode).")
                .WithResponse(200, DataTypeOpenApi.Json("Statistics", "StatisticsResponse")));

            server.Get("/v1.0/admin/nodes", NodesAsync, openApi => openApi
                .WithTag("Admin").WithDescription("List cluster nodes and their liveness. A Memory-mode node lists itself only.")
                .WithResponse(200, OpenApiResponseMetadata.Json("Nodes", OpenApiSchemaMetadata.CreateArray(OpenApiSchemaMetadata.CreateRef("NodeResponse")))));

            server.Get("/v1.0/admin/functions", FunctionsAsync, openApi => openApi
                .WithTag("Admin").WithDescription("List the function libraries that FUNCTION LOAD stored, with their functions, descriptions, and flags. Read only: load and delete libraries over RESP. Enabled is false when the node runs no scripts.")
                .WithParameter(OpenApiParameterMetadata.Query("withCode", "true includes the source of each library in Code", false))
                .WithResponse(200, DataTypeOpenApi.Json("Function libraries", "FunctionListResponse")));

            server.Get("/v1.0/admin/memory", MemoryAsync, openApi => openApi
                .WithTags("Admin", "Memory").WithDescription("Memory report of a Memory-mode node (M13-03): limit, accounted and resident bytes, eviction policy and sampling, keys and bytes by value type, per-container usage, request history ring size (never counted against the limit), and the eviction, expiry, OOM, and keyspace counters. A Durable node answers 200 with Applicable false: Durable mode has no memory limit.")
                .WithResponse(200, DataTypeOpenApi.Json("Memory report", "MemoryStatisticsResponse")));

            server.Put<MemoryUpdateRequest>("/v1.0/admin/memory", UpdateMemoryAsync, openApi => openApi
                .WithTags("Admin", "Memory").WithDescription("Change the memory limit, eviction policy, or sampling of a Memory-mode node at once, as CONFIG SET does, and save it to the settings file. Lowering the limit evicts in the background or, under noeviction, refuses growth until usage falls. Out-of-range values are refused with 400 naming the field.")
                .WithRequestBody(AdminOpenApi.Body("MemoryUpdateRequest", "Memory change; every field optional"))
                .WithResponse(200, DataTypeOpenApi.Json("Memory report after the change", "MemoryStatisticsResponse"))
                .WithResponse(400, DataTypeOpenApi.Error("A field is out of range or the policy is unknown (BadRequest)"))
                .WithResponse(409, DataTypeOpenApi.Error("Durable mode (NotSupportedInMode)")));

            server.Get("/v1.0/admin/memory/top-keys", TopKeysAsync, openApi => openApi
                .WithTags("Admin", "Memory").WithDescription("The largest keys of a Memory-mode node by accounted bytes (what MEMORY USAGE reports), largest first, with type, member count, expiry, and idle time. Scans every key once. A Durable node answers 200 with Applicable false and no keys.")
                .WithParameter(OpenApiParameterMetadata.Query("count", "Keys to return, 1 to 1000 (default 20)", false))
                .WithParameter(OpenApiParameterMetadata.Query("container", "Only keys of this container", false))
                .WithParameter(OpenApiParameterMetadata.Query("valueType", "Only keys of this type (String, Hash, List, Set, SortedSet, Stream, Json, ...)", false))
                .WithResponse(200, DataTypeOpenApi.Json("Largest keys", "MemoryTopKeysResponse"))
                .WithResponse(400, DataTypeOpenApi.Error("count or valueType is invalid (BadRequest)"))
                .WithResponse(404, DataTypeOpenApi.Error("Container not found (NotFound)")));

            server.Get("/v1.0/admin/settings", SettingsAsync, openApi => openApi
                .WithTag("Admin").WithDescription("Non-secret view of this node's configuration and protocol listeners, with the Memory, StructuredValues, and RespDataTypes blocks of version 0.2.0.")
                .WithResponse(200, DataTypeOpenApi.Json("Settings", "ServerSettingsResponse")));

            server.Put<UpdateSettingsRequest>("/v1.0/admin/settings", UpdateSettingsAsync, openApi => openApi
                .WithTag("Admin").WithDescription("Apply a partial settings update and save it to the settings file. AppliedLive lists the settings that took effect at once (eviction policy, memory limit and sampling, active expiry, keyspace notification flags, snapshot delay, structured-value caps); RestartRequired lists the ones that apply at the next start. A change of Mode carries a data-loss warning (D14). Out-of-range values are refused with 400 naming the field. With scope=cluster the settings get one value for the whole cluster: every controller uses them at once, when it starts, and when it returns, and the answer lists the controllers under Cluster. One controller alone cannot change such a setting (409) until it is released.")
                .WithParameter(OpenApiParameterMetadata.Query("scope", "controller (default): this controller only. cluster: every controller", false))
                .WithRequestBody(AdminOpenApi.Body("UpdateSettingsRequest", "Settings update; every field optional"))
                .WithResponse(200, DataTypeOpenApi.Json("Settings after the update", "ServerSettingsResponse"))
                .WithResponse(400, DataTypeOpenApi.Error("A field is out of range or invalid, or scope is (BadRequest)"))
                .WithResponse(409, DataTypeOpenApi.Error("A field is set for the whole cluster (Conflict), or scope=cluster in Memory mode (NotSupportedInMode)")));

            server.Get("/v1.0/admin/settings/cluster", ClusterSettingsAsync, openApi => openApi
                .WithTag("Admin").WithDescription("The settings that have one value for the whole cluster, and which controllers use them: Applied, Pending, Failed with the reason, or Offline. RestartRequired lists what a controller uses only after its next start. StorageNodes shows the separate storage nodes when the interval or the speed of scrubbing is set.")
                .WithResponse(200, DataTypeOpenApi.Json("Settings of the cluster", "ClusterSettingsResponse"))
                .WithResponse(409, DataTypeOpenApi.Error("Memory mode (NotSupportedInMode)")));

            server.Delete("/v1.0/admin/settings/cluster/{name}", ReleaseSettingAsync, openApi => openApi
                .WithTag("Admin").WithDescription("Release a setting, so that each controller can have its own value again. Each keeps the value that it has until it is changed there.")
                .WithParameter(OpenApiParameterMetadata.Path("name", "Name of the setting, as PUT /v1.0/admin/settings spells it"))
                .WithResponse(200, DataTypeOpenApi.Json("Settings that the cluster still has", "ClusterSettingsResponse"))
                .WithResponse(404, DataTypeOpenApi.Error("The setting is not set for the whole cluster (NotFound)"))
                .WithResponse(409, DataTypeOpenApi.Error("Memory mode (NotSupportedInMode)")));

            server.Get("/v1.0/admin/settings/raw", RawSettingsAsync, openApi => openApi
                .WithTag("Admin").WithDescription("The complete settings file, every field, for full editing. Includes credentials -- there is no authentication on this node. Request history never captures this body.")
                .WithResponse(200, OpenApiResponseMetadata.Json("Full settings", null)));

            server.Put("/v1.0/admin/settings/raw", UpdateRawSettingsAsync, openApi => openApi
                .WithTag("Admin").WithDescription("Replace the entire settings file. The body is a complete settings document. Changes take effect after a restart. Request history never captures this body.")
                .WithRequestBody(OpenApiRequestBodyMetadata.Json(null, "Complete settings document", true))
                .WithResponse(200, OpenApiResponseMetadata.Create("Saved"))
                .WithResponse(400, DataTypeOpenApi.Error("The body is empty or not a settings document (BadRequest)"))
                .WithResponse(409, DataTypeOpenApi.Error("It changes a setting that is set for the whole cluster (Conflict)")));

            server.Post("/v1.0/admin/restart", RestartAsync, openApi => openApi
                .WithTag("Admin").WithDescription("Exit the process so a container restart policy brings it back up on the current settings file. No effect when not run under such a policy. A Memory-mode node keeps nothing across a restart, so it requires ?confirmDataLoss=true and otherwise answers 409 DataLossConfirmationRequired with the keys and bytes it would discard (D14).")
                .WithParameter(OpenApiParameterMetadata.Query("confirmDataLoss", "Memory mode: true to restart and discard every key", false))
                .WithResponse(202, AdminOpenApi.Example(OpenApiResponseMetadata.Json("Restart scheduled", null), new { Restarting = true }))
                .WithResponse(409, DataTypeOpenApi.Error("Memory mode without confirmDataLoss=true (DataLossConfirmationRequired)")));

            server.Post<RehydrationRequest>("/v1.0/admin/rehydrate", RehydrateAsync, openApi => openApi
                .WithTag("Admin").WithDescription("Reconcile the database with raw extent storage (Verify, Repair, or Rebuild), or with FromBackup restore a backup (registered from its export when the database has never seen it). Refused in Memory mode (409 NotSupportedInMode, D14): there are no extent files to rebuild from.")
                .WithRequestBody(AdminOpenApi.Body("RehydrationRequest", "Rehydration request"))
                .WithResponse(200, OpenApiResponseMetadata.Json("Rehydration report, or the restore result with FromBackup", null))
                .WithResponse(409, DataTypeOpenApi.Error("Memory mode (NotSupportedInMode)")));
        }

        #endregion

        #region Private-Methods

        private Task<object> FunctionsAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                if (DataTypes == null) return new FunctionListResponse();
                return await DataTypes.FunctionsAsync(RouteHelpers.BoolQuery(request, "withCode"), request.CancellationToken).ConfigureAwait(false);
            });
        }

        private Task<object> StatsAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                return await _Statistics.GetAsync(request.CancellationToken).ConfigureAwait(false);
            });
        }

        private Task<object> NodesAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                return await _Statistics.GetNodesAsync(request.CancellationToken).ConfigureAwait(false);
            });
        }

        private Task<object> SettingsAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, () =>
            {
                return Task.FromResult<object>(Updates().Read());
            });
        }

        private Task<object> MemoryAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, () =>
            {
                return Task.FromResult<object>(Memory().GetMemory());
            });
        }

        private Task<object> UpdateMemoryAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, () =>
            {
                MemoryUpdateRequest body = request.GetData<MemoryUpdateRequest>() ?? new MemoryUpdateRequest();
                return Task.FromResult<object>(Memory().Update(body));
            });
        }

        private Task<object> TopKeysAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, () =>
            {
                int? count = null;
                string? countText = RouteHelpers.OptionalQuery(request, "count");
                if (!String.IsNullOrEmpty(countText))
                {
                    int parsed;
                    if (!Int32.TryParse(countText, out parsed)) throw new ArgumentException("count must be an integer from 1 to 1000.");
                    count = parsed;
                }

                ValueTypeEnum? valueType = null;
                string? typeText = RouteHelpers.OptionalQuery(request, "valueType");
                if (!String.IsNullOrEmpty(typeText))
                {
                    ValueTypeEnum parsedType;
                    if (!Enum.TryParse(typeText, true, out parsedType) || !Enum.IsDefined(parsedType)) throw new ArgumentException("valueType '" + typeText + "' is not a value type.");
                    valueType = parsedType;
                }

                return Task.FromResult<object>(Memory().GetTopKeys(count, RouteHelpers.OptionalQuery(request, "container"), valueType));
            });
        }

        private SettingsUpdateService Updates()
        {
            if (SettingsUpdates == null) SettingsUpdates = new SettingsUpdateService(_Settings, _NodeId, _Logging, _MemoryStore);
            return SettingsUpdates;
        }

        private MemoryAdminService Memory()
        {
            if (MemoryAdmin == null) MemoryAdmin = new MemoryAdminService(_MemoryStore, null, Updates());
            return MemoryAdmin;
        }

        private Task<object> UpdateSettingsAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                UpdateSettingsRequest body = request.GetData<UpdateSettingsRequest>() ?? new UpdateSettingsRequest();
                string scope = RouteHelpers.OptionalQuery(request, "scope") ?? "controller";
                if (String.Equals(scope, "cluster", StringComparison.OrdinalIgnoreCase)) return await ClusterWide().UpdateAsync(body, request.CancellationToken).ConfigureAwait(false);
                if (!String.Equals(scope, "controller", StringComparison.OrdinalIgnoreCase)) throw new PepperXException(ApiErrorEnum.BadRequest, 400, "scope must be controller (this controller only) or cluster (every controller).");
                return Updates().Apply(body);
            });
        }

        private ClusterSettingsService ClusterWide()
        {
            return ClusterWideSettings ?? throw new NotSupportedInModeException(_Mode, "Settings for the whole cluster are not supported in Memory mode: such a server works alone. Leave out scope=cluster.");
        }

        private Task<object> ClusterSettingsAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () => await ClusterWide().ReadAsync(request.CancellationToken).ConfigureAwait(false));
        }

        private Task<object> ReleaseSettingAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () => await ClusterWide().ReleaseAsync(request.Parameters["name"] ?? String.Empty, request.CancellationToken).ConfigureAwait(false));
        }

        private Task<object> RawSettingsAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, () =>
            {
                // The full file, every field, so the dashboard can edit the entire configuration --
                // not the redacted view. This does return the database password and S3 keys. That is a
                // deliberate consequence of the node being unauthenticated: anything reachable here is
                // reachable by anyone who can reach the port, and full editability was the explicit ask.
                string path = SettingsManager.ResolveSettingsPath();
                PepperXSettings full = _Settings;
                if (File.Exists(path))
                {
                    PepperXSettings? fromFile = _Serializer.DeserializeJson<PepperXSettings>(File.ReadAllText(path));
                    if (fromFile != null) full = fromFile;
                }

                return Task.FromResult<object>(full);
            });
        }

        private Task<object> UpdateRawSettingsAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, () =>
            {
                // Replace the whole file. Deserializing first is the validation: a body that does not
                // parse into settings is rejected before anything is written, so a typo cannot leave
                // the node with a settings file it can no longer start from.
                string raw = request.Http.Request.DataAsString ?? String.Empty;
                if (String.IsNullOrWhiteSpace(raw)) throw new PepperXException(ApiErrorEnum.BadRequest, 400, "The settings body is empty.");

                PepperXSettings incoming;
                try
                {
                    incoming = _Serializer.DeserializeJson<PepperXSettings>(raw) ?? throw new PepperXException(ApiErrorEnum.BadRequest, 400, "The settings body did not parse into a settings document.");
                }
                catch (PepperXException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    throw new PepperXException(ApiErrorEnum.BadRequest, 400, "The settings body is not valid: " + ex.Message);
                }

                string path = SettingsManager.ResolveSettingsPath();
                Updates().CheckFile(incoming);
                SettingsManager.Save(incoming, path);
                _Logging.Info(_Header + "full settings document persisted to " + path + " (restart required to apply)");

                return Task.FromResult<object>(new { Saved = true });
            });
        }

        private Task<object> RestartAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, () =>
            {
                if (_Mode == ServerModeEnum.Memory && !RouteHelpers.BoolQuery(request, "confirmDataLoss"))
                {
                    string discards = _MemoryStore != null
                        ? " This node holds " + _MemoryStore.Keys.Count + " keys (" + _MemoryStore.Accountant.UsedBytes + " bytes)."
                        : String.Empty;
                    throw new DataLossConfirmationRequiredException("Restarting a Memory-mode node discards every key it holds." + discards + " Repeat with ?confirmDataLoss=true to restart.");
                }

                request.Http.Response.StatusCode = 202;

                // Exit shortly after the response flushes. A container restart policy (unless-stopped
                // or always) restarts on the exit and the fresh process reads the updated settings
                // file. Run without such a policy, this simply stops the node -- documented on the
                // dashboard's Restart button.
                _Logging.Info(_Header + "restart requested; exiting so the container restart policy applies updated settings");
                _ = Task.Run(async () =>
                {
                    await Task.Delay(750).ConfigureAwait(false);
                    _Exit(0);
                });

                return Task.FromResult<object>(new { Restarting = true });
            });
        }

        private Task<object> RehydrateAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                if (_Mode == ServerModeEnum.Memory)
                {
                    throw new NotSupportedInModeException(ServerModeEnum.Memory, "Rehydrate is not supported in Memory mode: a Memory-mode node keeps no extent files or database to rebuild from.");
                }

                RehydrationRequest body = request.GetData<RehydrationRequest>() ?? new RehydrationRequest();
                if (!String.IsNullOrEmpty(body.FromBackup))
                {
                    // D37: rehydrate from a backup restores it (registering it from its export when needed).
                    if (Backups == null) throw new NotSupportedInModeException(_Mode, "Backups are not available on this node.");
                    BackupRestoreRequest restore = new BackupRestoreRequest { ClearTarget = body.ClearTarget };
                    return await Backups.RestoreAsync(body.FromBackup, restore, request.CancellationToken).ConfigureAwait(false);
                }
                RehydrationReport report = await _Rehydration.RehydrateAsync(body.Mode, request.CancellationToken).ConfigureAwait(false);
                return report;
            });
        }

        #endregion
    }
}
