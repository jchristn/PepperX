namespace PepperX.Server.Api.Rest
{
    using System;
    using System.Collections.Generic;
    using System.Reflection;
    using System.Threading;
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
    /// Storage routes: members of the cluster, storage nodes, volumes, protection policies, storage jobs, files without a database
    /// row, and rebalance plans; and background jobs of every kind with their schedules and liveness loops (F27). In Memory mode
    /// everything can be read and every storage change answers 409 NotSupportedInMode; the job routes work in both modes.
    /// </summary>
    public sealed class StorageRoutes
    {
        #region Private-Members

        private const string _Tag = "Storage";
        private const string _Base = "/v1.0/admin/storage/";
        private const string _Policy = "/v1.0/containers/{container}/protection";
        private const string _JobTag = "Jobs";
        private const string _Jobs = "/v1.0/admin/jobs";
        private readonly StorageAdminServices _Storage;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate storage routes.
        /// </summary>
        /// <param name="storage">Storage administration.</param>
        /// <exception cref="ArgumentNullException"><paramref name="storage"/> is null.</exception>
        public StorageRoutes(StorageAdminServices storage)
        {
            _Storage = storage ?? throw new ArgumentNullException(nameof(storage));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Register the storage routes.
        /// </summary>
        /// <param name="server">Web server.</param>
        /// <exception cref="ArgumentNullException"><paramref name="server"/> is null.</exception>
        public void Register(Webserver server)
        {
            ArgumentNullException.ThrowIfNull(server);

            List<ClusterQuery, ClusterMember>(server, "/v1.0/admin/cluster", "Admin", "ClusterMember", "List controllers and storage nodes together, with version, liveness, and for storage nodes state and capacity.", (query, request) => _Storage.Topology.EnumerateMembersAsync(query, request.CancellationToken));
            server.Get(_Base + "health", request => RouteHelpers.HandleAsync(request, async () => await _Storage.Health.ReadAsync(request.CancellationToken).ConfigureAwait(false)), openApi => openApi
                .WithTag(_Tag).WithDescription("Whether stored data is safe: Status and Summary, then the numbers behind them. Computed at most once per health interval; ComputedUtc says when.")
                .WithResponse(200, DataTypeOpenApi.Json("Health", "StorageHealth")));

            List<UnreadableObjectQuery, UnreadableObject>(server, _Base + "unreadable", _Tag, "UnreadableObject", "List the objects that cannot be read now, because too few of their shards are available. IsLost says which of them cannot return. Restore those from a copy, or delete them.", (query, request) => _Storage.Health.EnumerateUnreadableAsync(query, request.CancellationToken));
            List<OrphanShardQuery, OrphanShard>(server, _Base + "orphans", _Tag, "OrphanShard", "List files on storage nodes that no database row names. Nothing deletes them by itself: after the database was restored from a backup they may be data.", (query, request) => _Storage.Jobs.EnumerateOrphansAsync(query, request.CancellationToken));
            Post<OrphanPurgeRequest>(server, _Base + "orphans/purge", 202, "StorageJob", "Delete files that no database row names. This cannot be undone. After a database restore, run POST /v1.0/admin/rehydrate with Mode Repair first. Without Confirm true it answers 409 DataLossConfirmationRequired with the number of files.",
                "OrphanPurgeRequest", async (body, request) => await _Storage.Jobs.PurgeOrphansAsync(body, request.CancellationToken).ConfigureAwait(false));

            List<StorageNodeQuery, StorageNodeRecord>(server, _Base + "nodes", _Tag, "StorageNode", "List storage nodes. Retired ones are left out unless state=Retired.", (query, request) => _Storage.Topology.EnumerateStorageNodesAsync(query, request.CancellationToken));
            Read(server, _Base + "nodes/{id}", "StorageNode", "Read a storage node.", async (id, token) => await _Storage.Topology.ReadStorageNodeAsync(id, token).ConfigureAwait(false));
            Act(server, _Base + "nodes/{id}/drain", 202, "StorageJob", "Stop placing data on a storage node and move what it has to others. Refused with 409 PolicyUnsatisfiable when the others could not hold the policies in use.", async (id, token) => await _Storage.Topology.DrainStorageNodeAsync(id, token).ConfigureAwait(false));
            Act(server, _Base + "nodes/{id}/undrain", 200, "StorageNode", "Take a storage node back into use and cancel its drain.", async (id, token) => await _Storage.Topology.UndrainStorageNodeAsync(id, token).ConfigureAwait(false));
            Retire(server, _Base + "nodes/{id}/retire", "StorageNode", "Remove a storage node from the cluster for good: one that is Drained, or one that is Down.", async (id, confirm, token) => await _Storage.Topology.RetireStorageNodeAsync(id, confirm, token).ConfigureAwait(false));

            List<StorageVolumeQuery, StorageVolumeRecord>(server, _Base + "volumes", _Tag, "StorageVolume", "List volumes. Retired ones are left out unless state=Retired.", (query, request) => _Storage.Topology.EnumerateVolumesAsync(query, request.CancellationToken));
            Read(server, _Base + "volumes/{id}", "StorageVolume", "Read a volume.", async (id, token) => await _Storage.Topology.ReadVolumeAsync(id, token).ConfigureAwait(false));
            Act(server, _Base + "volumes/{id}/drain", 202, "StorageJob", "Stop placing data on a volume and move what it has to others.", async (id, token) => await _Storage.Topology.DrainVolumeAsync(id, token).ConfigureAwait(false));
            Act(server, _Base + "volumes/{id}/undrain", 200, "StorageVolume", "Take a volume back into use and cancel its drain.", async (id, token) => await _Storage.Topology.UndrainVolumeAsync(id, token).ConfigureAwait(false));
            Retire(server, _Base + "volumes/{id}/retire", "StorageVolume", "Remove a volume from the cluster for good: one that is Drained, or one that failed or whose storage node is Down.", async (id, confirm, token) => await _Storage.Topology.RetireVolumeAsync(id, confirm, token).ConfigureAwait(false));

            List<ProtectionPolicyQuery, ProtectionPolicy>(server, _Base + "policies", _Tag, "ProtectionPolicy", "List protection policies with what uses them.", (query, request) => _Storage.Policies.EnumerateAsync(query, request.CancellationToken));
            Post<ProtectionPolicyRequest>(server, _Base + "policies", 201, "ProtectionPolicy", "Create a protection policy: copies, or erasure coding. Refused with 409 PolicyUnsatisfiable when there are fewer failure domains than shards.", "ProtectionPolicyRequest",
                async (body, request) => await _Storage.Policies.CreateAsync(body, request.CancellationToken).ConfigureAwait(false));
            Read(server, _Base + "policies/{id}", "ProtectionPolicy", "Read a protection policy.", async (id, token) => await _Storage.Policies.ReadAsync(id, token).ConfigureAwait(false));
            server.Put<ProtectionPolicyRequest>(_Base + "policies/{id}", request => RouteHelpers.HandleAsync(request, async () => await _Storage.Policies.UpdateAsync(Id(request), request.GetData<ProtectionPolicyRequest>() ?? new ProtectionPolicyRequest(), request.CancellationToken).ConfigureAwait(false)), openApi => openApi
                .WithTag(_Tag).WithDescription("Change the fields of a protection policy that the body gives. New writes follow it at once. Data that is there keeps its protection unless Reprotect is true.")
                .WithParameter(OpenApiParameterMetadata.Path("id", "Policy"))
                .WithRequestBody(AdminOpenApi.Body("ProtectionPolicyRequest", "Fields to change; every field is optional"))
                .WithResponse(200, DataTypeOpenApi.Json("Policy after the change", "ProtectionPolicy"))
                .WithResponse(400, DataTypeOpenApi.Error("A field is out of range or belongs to the other scheme (BadRequest)"))
                .WithResponse(404, DataTypeOpenApi.Error("Policy not found (NotFound)"))
                .WithResponse(409, DataTypeOpenApi.Error("PolicyUnsatisfiable, name taken (Conflict), or Memory mode (NotSupportedInMode)")));
            server.Delete(_Base + "policies/{id}", request => RouteHelpers.HandleAsync(request, async () =>
            {
                await _Storage.Policies.DeleteAsync(Id(request), request.CancellationToken).ConfigureAwait(false);
                request.Http.Response.StatusCode = 204;
                return null!;
            }), openApi => openApi
                .WithTag(_Tag).WithDescription("Delete a protection policy that nothing uses.")
                .WithParameter(OpenApiParameterMetadata.Path("id", "Policy"))
                .WithResponse(204, OpenApiResponseMetadata.Create("Deleted"))
                .WithResponse(404, DataTypeOpenApi.Error("Policy not found (NotFound)"))
                .WithResponse(409, DataTypeOpenApi.Error("It is the default policy or in use (Conflict), or Memory mode (NotSupportedInMode)")));

            server.Get(_Policy, request => RouteHelpers.HandleAsync(request, async () => await _Storage.Policies.ReadContainerAsync(RouteHelpers.Container(request), request.CancellationToken).ConfigureAwait(false)), openApi => openApi
                .WithTag("Containers").WithDescription("Read which protection policy a container follows, and how much of it is stored that way.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithResponse(200, DataTypeOpenApi.Json("Protection", "ContainerProtection"))
                .WithResponse(404, DataTypeOpenApi.Error("Container not found (NotFound)")));
            server.Put<ContainerProtectionRequest>(_Policy, request => RouteHelpers.HandleAsync(request, async () => await _Storage.Policies.SetContainerAsync(RouteHelpers.Container(request), request.GetData<ContainerProtectionRequest>() ?? throw new ArgumentException(ProtectionPolicyService.ContainerBodyRequired), request.CancellationToken).ConfigureAwait(false)), openApi => openApi
                .WithTag("Containers").WithDescription("Replace the protection of a container. A null PolicyId returns it to the default policy. Objects that are there keep their protection unless Reprotect is true.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithRequestBody(AdminOpenApi.Body("ContainerProtectionRequest", "PolicyId, Volatile, Reprotect"))
                .WithResponse(200, DataTypeOpenApi.Json("Protection after the change", "ContainerProtection"))
                .WithResponse(404, DataTypeOpenApi.Error("Container or policy not found (NotFound)"))
                .WithResponse(409, DataTypeOpenApi.Error("PolicyUnsatisfiable, or Memory mode (NotSupportedInMode)")));

            List<StorageJobQuery, StorageJob>(server, _Base + "jobs", _Tag, "StorageJob", "List background work on stored data. Without parentJobId it lists jobs that belong to no other one; with it, the single extents of that job.", (query, request) => _Storage.Jobs.EnumerateAsync(query, request.CancellationToken));
            Read(server, _Base + "jobs/{id}", "StorageJob", "Read a job with its progress.", async (id, token) => await _Storage.Jobs.ReadAsync(id, token).ConfigureAwait(false));
            Act(server, _Base + "jobs/{id}/retry", 202, "StorageJob", "Queue what a Failed or Cancelled job did not finish.", async (id, token) => await _Storage.Jobs.RetryAsync(id, token).ConfigureAwait(false));
            Act(server, _Base + "jobs/{id}/cancel", 200, "StorageJob", "Stop a Reprotect or OrphanPurge job. A drain is stopped with undrain, a rebalance through its plan, and a repair not at all.", async (id, token) => await _Storage.Jobs.CancelAsync(id, token).ConfigureAwait(false));

            RegisterJobs(server);

            List<RebalancePlanQuery, RebalancePlan>(server, _Base + "rebalance/plans", _Tag, "RebalancePlan", "List rebalance plans.", (query, request) => _Storage.Jobs.EnumeratePlansAsync(query, request.CancellationToken));
            Post<RebalancePlanRequest>(server, _Base + "rebalance/plans", 202, "RebalancePlan", "Work out how to even out the volumes. Nothing moves. Read the plan until it is Ready, then execute it.", "RebalancePlanRequest",
                async (body, request) => await _Storage.Jobs.CreatePlanAsync(body, request.CancellationToken).ConfigureAwait(false));
            Read(server, _Base + "rebalance/plans/{id}", "RebalancePlan", "Read a rebalance plan.", async (id, token) => await _Storage.Jobs.ReadPlanAsync(id, token).ConfigureAwait(false));
            Act(server, _Base + "rebalance/plans/{id}/execute", 202, "RebalancePlan", "Start the moves of a Ready plan.", async (id, token) => await _Storage.Jobs.ExecutePlanAsync(id, token).ConfigureAwait(false));
            Act(server, _Base + "rebalance/plans/{id}/pause", 200, "RebalancePlan", "Pause a Running plan. Moves in progress finish.", async (id, token) => await _Storage.Jobs.PausePlanAsync(id, token).ConfigureAwait(false));
            Act(server, _Base + "rebalance/plans/{id}/resume", 202, "RebalancePlan", "Go on with a Paused plan.", async (id, token) => await _Storage.Jobs.ResumePlanAsync(id, token).ConfigureAwait(false));
            Act(server, _Base + "rebalance/plans/{id}/cancel", 200, "RebalancePlan", "Give up a plan. Completed moves stay.", async (id, token) => await _Storage.Jobs.CancelPlanAsync(id, token).ConfigureAwait(false));
            Act(server, _Base + "rebalance/plans/{id}/retry", 202, "RebalancePlan", "Try the failed moves of a plan again.", async (id, token) => await _Storage.Jobs.RetryPlanAsync(id, token).ConfigureAwait(false));
            List<RebalanceMoveQuery, RebalanceMove>(server, _Base + "rebalance/plans/{id}/moves", _Tag, "RebalanceMove", "List the moves of a rebalance plan.", (query, request) => _Storage.Jobs.EnumerateMovesAsync(Id(request), query, request.CancellationToken));
        }

        #endregion

        #region Private-Methods

        private void RegisterJobs(Webserver server)
        {
            // F27: every background job, whatever its kind. The fixed segments come before {id}, so that summary, kinds, schedules,
            // and liveness are never taken as an identifier.
            List<JobQuery, Job>(server, _Jobs, _JobTag, "Job", "List background jobs of every kind, newest first: backups, restores, clones, container and snapshot deletes, folder renames, sweeps, compaction, cleanup and retention passes (GET /v1.0/admin/jobs/kinds lists every kind), and the data protection kinds (Repair, Drain, Reprotect, Rebalance, OrphanPurge), which keep their own routes under /v1.0/admin/storage/jobs. A finished job is kept for Jobs.RetentionHours.", (query, request) => _Storage.JobAdmin.EnumerateAsync(query, request.CancellationToken));
            server.Get(_Jobs + "/summary", request => RouteHelpers.HandleAsync(request, async () => await _Storage.JobAdmin.SummaryAsync(request.CancellationToken).ConfigureAwait(false)), openApi => openApi
                .WithTag(_JobTag).WithDescription("Open jobs at a glance: per kind the Queued, Running, and Failed counts, LagSeconds (the age of the oldest open job), and UnitsPerSecond on this controller; then Pending, Failed, and the largest lag over every kind.")
                .WithResponse(200, DataTypeOpenApi.Json("Summary", "JobSummary")));
            server.Get(_Jobs + "/kinds", request => RouteHelpers.HandleAsync(request, () => Task.FromResult<object>(_Storage.JobAdmin.ListKinds())), openApi => openApi
                .WithTag(_JobTag).WithDescription("The job kinds this controller knows: what each does, the unit its progress counts, whether a job of it can be cancelled or retried, and how many run at once on a controller.")
                .WithResponse(200, OpenApiResponseMetadata.Json("Kinds", OpenApiSchemaMetadata.CreateArray(OpenApiSchemaMetadata.CreateRef("JobKindInfo")))));
            server.Get(_Jobs + "/schedules", request => RouteHelpers.HandleAsync(request, async () => await _Storage.JobAdmin.ListSchedulesAsync(request.CancellationToken).ConfigureAwait(false)), openApi => openApi
                .WithTag(_JobTag).WithDescription("List the schedules: recurring work that enqueues an ordinary job once for the cluster, on an interval or a cron expression, with the next and last run, the last result, and counters.")
                .WithResponse(200, OpenApiResponseMetadata.Json("Schedules", OpenApiSchemaMetadata.CreateArray(OpenApiSchemaMetadata.CreateRef("JobSchedule")))));
            server.Get(_Jobs + "/liveness", request => RouteHelpers.HandleAsync(request, () => Task.FromResult<object>(_Storage.JobAdmin.ListLiveness())), openApi => openApi
                .WithTag(_JobTag).WithDescription("The loops this controller runs all the time (heartbeat, leases, job scheduler, event delivery, flushing) with their health, last tick, and failures. A loop is Stalled when it has not ticked for three of its expected intervals; one whose ExpectedIntervalMs is 0 waits for events and never stalls.")
                .WithResponse(200, OpenApiResponseMetadata.Json("Loops", OpenApiSchemaMetadata.CreateArray(OpenApiSchemaMetadata.CreateRef("LivenessLoop")))));
            server.Get(_Jobs + "/schedules/{idOrName}", request => RouteHelpers.HandleAsync(request, async () => await _Storage.JobAdmin.ReadScheduleAsync(Schedule(request), request.CancellationToken).ConfigureAwait(false)), openApi => openApi
                .WithTag(_JobTag).WithDescription("Read a schedule by its identifier or its name, such as expiry-sweep.")
                .WithParameter(OpenApiParameterMetadata.Path("idOrName", "Schedule identifier or name"))
                .WithResponse(200, DataTypeOpenApi.Json("Found", "JobSchedule"))
                .WithResponse(404, DataTypeOpenApi.Error("Schedule not found (NotFound)")));
            server.Put<JobScheduleUpdateRequest>(_Jobs + "/schedules/{idOrName}", request => RouteHelpers.HandleAsync(request, async () => await _Storage.JobAdmin.UpdateScheduleAsync(Schedule(request), request.GetData<JobScheduleUpdateRequest>() ?? new JobScheduleUpdateRequest(), request.CancellationToken).ConfigureAwait(false)), openApi => openApi
                .WithTag(_JobTag).WithDescription("Change a schedule for the whole cluster: Enabled, IntervalSeconds or Cron (not both), or Reset alone to return it to its defaults. The next run follows from the new timing.")
                .WithParameter(OpenApiParameterMetadata.Path("idOrName", "Schedule identifier or name"))
                .WithRequestBody(AdminOpenApi.Body("JobScheduleUpdateRequest", "Enabled, IntervalSeconds, Cron, or Reset", true))
                .WithResponse(200, DataTypeOpenApi.Json("Schedule after the change", "JobSchedule"))
                .WithResponse(400, DataTypeOpenApi.Error("Nothing to change, an interval out of range, a malformed cron expression, or interval and cron together (BadRequest)"))
                .WithResponse(404, DataTypeOpenApi.Error("Schedule not found (NotFound)")));
            server.Post(_Jobs + "/schedules/{idOrName}/run", request => RouteHelpers.HandleAsync(request, () => AnswerAsync(request, 202, RunScheduleAsync(request))), openApi => openApi
                .WithTag(_JobTag).WithDescription("Enqueue the schedule's job now, outside its timing. The job carries the schedule's identifier in ScheduleId. When its last job is still open, that job is answered instead of a second one.")
                .WithParameter(OpenApiParameterMetadata.Path("idOrName", "Schedule identifier or name"))
                .WithResponse(202, DataTypeOpenApi.Json("Accepted; poll the job", "Job"))
                .WithResponse(404, DataTypeOpenApi.Error("Schedule not found (NotFound)")));
            Read(server, _JobTag, _Jobs + "/{id}", "Job", "Read a job with its progress (UnitsDone of UnitsTotal, in Unit, and bytes), its payload, lease, attempts, and last error.", async (id, token) => await _Storage.JobAdmin.ReadAsync(id, token).ConfigureAwait(false));
            Act(server, _JobTag, _Jobs + "/{id}/cancel", 200, "Job", "Cancel a job whose kind allows it (Cancellable). Some kinds, such as Rename and BackupDelete, cannot be cancelled (409 Conflict): that would leave their work half done. A data protection job follows the rules of POST /v1.0/admin/storage/jobs/{id}/cancel.", async (id, token) => await _Storage.JobAdmin.CancelAsync(id, token).ConfigureAwait(false));
            Act(server, _JobTag, _Jobs + "/{id}/retry", 202, "Job", "Queue a Failed job again, from the last step it committed. A Queued or Running job answers 409 Conflict: it goes on by itself.", async (id, token) => await _Storage.JobAdmin.RetryAsync(id, token).ConfigureAwait(false));
        }

        private async Task<object> RunScheduleAsync(ApiRequest request)
        {
            return await _Storage.JobAdmin.RunScheduleNowAsync(Schedule(request), request.CancellationToken).ConfigureAwait(false);
        }

        private static string Schedule(ApiRequest request)
        {
            string? value = request.Parameters["idOrName"];
            if (String.IsNullOrEmpty(value)) throw new ArgumentException("Schedule identifier or name is required.");
            return value;
        }

        private static string Id(ApiRequest request)
        {
            string? value = request.Parameters["id"];
            if (String.IsNullOrEmpty(value)) throw new ArgumentException("Identifier is required.");
            return value;
        }

        private static void List<TQuery, T>(Webserver server, string path, string tag, string schema, string description, Func<TQuery, ApiRequest, Task<EnumerationResult<T>>> enumerate) where TQuery : EnumerationQuery, new()
        {
            server.Get(path, request => RouteHelpers.HandleAsync(request, async () => await enumerate(StorageQueryReader.Read<TQuery>(RouteHelpers.QueryToNvc(request)), request).ConfigureAwait(false)), openApi =>
            {
                openApi.WithTag(tag).WithDescription(description);
                if (path.Contains("{id}", StringComparison.Ordinal)) openApi.WithParameter(OpenApiParameterMetadata.Path("id", "Identifier"));
                openApi.WithParameter(OpenApiParameterMetadata.Query("maxResults", "Maximum results (1-1000, default 100)", false))
                    .WithParameter(OpenApiParameterMetadata.Query("skip", "Records to skip; not with continuationToken", false))
                    .WithParameter(OpenApiParameterMetadata.Query("continuationToken", "Token from the previous page", false))
                    .WithParameter(OpenApiParameterMetadata.Query("ordering", "CreatedDescending (default) or CreatedAscending; lists of things with names also KeyAscending and KeyDescending", false))
                    .WithParameter(OpenApiParameterMetadata.Query("createdAfterUtc", "Only what is newer", false))
                    .WithParameter(OpenApiParameterMetadata.Query("createdBeforeUtc", "Only what is older", false));
                foreach (PropertyInfo property in typeof(TQuery).GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    Type type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
                    openApi.WithParameter(OpenApiParameterMetadata.Query(StorageQueryReader.NameOf(property), "Filter" + (type.IsEnum ? ": " + String.Join(", ", Enum.GetNames(type)) : String.Empty), false));
                }
                openApi.WithResponse(200, DataTypeOpenApi.Json("Page", schema + "List")).WithResponse(400, DataTypeOpenApi.Error("A filter or order is malformed or does not apply (BadRequest)"));
                if (path.Contains("{id}", StringComparison.Ordinal)) openApi.WithResponse(404, DataTypeOpenApi.Error("Not found (NotFound)"));
            });
            server.Post<TQuery>(path + "/enumerate", request => RouteHelpers.HandleAsync(request, async () => await enumerate(request.GetData<TQuery>() ?? new TQuery(), request).ConfigureAwait(false)), openApi =>
            {
                openApi.WithTag(tag).WithDescription(description + " The query is in the body, with the same names in PascalCase.");
                if (path.Contains("{id}", StringComparison.Ordinal)) openApi.WithParameter(OpenApiParameterMetadata.Path("id", "Identifier"));
                openApi.WithRequestBody(AdminOpenApi.Body(typeof(TQuery).Name, "Query; every field is optional"))
                    .WithResponse(200, DataTypeOpenApi.Json("Page", schema + "List")).WithResponse(400, DataTypeOpenApi.Error("A filter or order is malformed or does not apply (BadRequest)"));
                if (path.Contains("{id}", StringComparison.Ordinal)) openApi.WithResponse(404, DataTypeOpenApi.Error("Not found (NotFound)"));
            });
        }

        private static void Read(Webserver server, string path, string schema, string description, Func<string, CancellationToken, Task<object>> read)
        {
            Read(server, _Tag, path, schema, description, read);
        }

        private static void Read(Webserver server, string tag, string path, string schema, string description, Func<string, CancellationToken, Task<object>> read)
        {
            server.Get(path, request => RouteHelpers.HandleAsync(request, () => read(Id(request), request.CancellationToken)), openApi => openApi
                .WithTag(tag).WithDescription(description)
                .WithParameter(OpenApiParameterMetadata.Path("id", "Identifier"))
                .WithResponse(200, DataTypeOpenApi.Json("Found", schema))
                .WithResponse(404, DataTypeOpenApi.Error("Not found (NotFound)")));
        }

        private static void Act(Webserver server, string path, int status, string schema, string description, Func<string, CancellationToken, Task<object>> act)
        {
            Act(server, _Tag, path, status, schema, description, act);
        }

        private static void Act(Webserver server, string tag, string path, int status, string schema, string description, Func<string, CancellationToken, Task<object>> act)
        {
            server.Post(path, request => RouteHelpers.HandleAsync(request, () => AnswerAsync(request, status, act(Id(request), request.CancellationToken))), openApi => openApi
                .WithTag(tag).WithDescription(description)
                .WithParameter(OpenApiParameterMetadata.Path("id", "Identifier"))
                .WithResponse(status, DataTypeOpenApi.Json(status == 202 ? "Accepted; poll the record" : "Done", schema))
                .WithResponse(404, DataTypeOpenApi.Error("Not found (NotFound)"))
                .WithResponse(409, DataTypeOpenApi.Error("Not in this state (Conflict), or Memory mode (NotSupportedInMode)")));
        }

        private static void Retire(Webserver server, string path, string schema, string description, Func<string, bool, CancellationToken, Task<object>> retire)
        {
            server.Post(path, request => RouteHelpers.HandleAsync(request, () => retire(Id(request), RouteHelpers.BoolQuery(request, "confirmDataLoss"), request.CancellationToken)), openApi => openApi
                .WithTag(_Tag).WithDescription(description + " When data on it is not rebuilt elsewhere it answers 409 DataLossConfirmationRequired with UnrebuiltShards, LostExtents, and LostBytes, until repeated with confirmDataLoss=true.")
                .WithParameter(OpenApiParameterMetadata.Path("id", "Identifier"))
                .WithParameter(OpenApiParameterMetadata.Query("confirmDataLoss", "true gives up what only it holds", false))
                .WithResponse(200, DataTypeOpenApi.Json("Retired", schema))
                .WithResponse(404, DataTypeOpenApi.Error("Not found (NotFound)"))
                .WithResponse(409, DataTypeOpenApi.Error("In use (Conflict), DataLossConfirmationRequired, or Memory mode (NotSupportedInMode)")));
        }

        private static void Post<TBody>(Webserver server, string path, int status, string schema, string description, string bodySchema, Func<TBody, ApiRequest, Task<object>> run) where TBody : class, new()
        {
            server.Post<TBody>(path, request => RouteHelpers.HandleAsync(request, () => AnswerAsync(request, status, run(request.GetData<TBody>() ?? new TBody(), request))), openApi => openApi
                .WithTag(_Tag).WithDescription(description)
                .WithRequestBody(AdminOpenApi.Body(bodySchema, "Request"))
                .WithResponse(status, DataTypeOpenApi.Json(status == 202 ? "Accepted; poll the record" : "Created", schema))
                .WithResponse(400, DataTypeOpenApi.Error("A field is missing, malformed, or out of range (BadRequest)"))
                .WithResponse(409, DataTypeOpenApi.Error("Conflict, PolicyUnsatisfiable, DataLossConfirmationRequired, or Memory mode (NotSupportedInMode)")));
        }

        private static async Task<object> AnswerAsync(ApiRequest request, int status, Task<object> work)
        {
            object result = await work.ConfigureAwait(false);
            request.Http.Response.StatusCode = status;
            return result;
        }

        #endregion
    }
}
