namespace PepperX.Server.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Analytics;
    using PepperX.Core.Caching;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Memory.Implementations;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.Database.Postgresql.Implementations;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Memory;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using SyslogLogging;

    /// <summary>
    /// Builds the analytics host of a node and connects it to the services it reads (kept out of
    /// <c>PepperXServer</c> so the host's wiring stays additive there).
    /// </summary>
    public static class AnalyticsComposition
    {
        #region Public-Methods

        /// <summary>
        /// Create the host and the gauge collector: the store of the mode (Memory: bounded in-process store outside
        /// <c>MaxMemoryBytes</c>; Durable: PostgreSQL), the query service's providers, and the sampler's source.
        /// Protocol handlers are attached by the caller as they start.
        /// </summary>
        /// <param name="settings">Settings.</param>
        /// <param name="mode">Server mode.</param>
        /// <param name="nodeId">Node id.</param>
        /// <param name="db">Metadata driver.</param>
        /// <param name="statistics">Statistics service.</param>
        /// <param name="multipart">Multipart upload service.</param>
        /// <param name="cache">Container cache manager, or null.</param>
        /// <param name="memoryStore">Memory store in Memory mode, else null.</param>
        /// <param name="memoryAdmin">Memory admin service, or null.</param>
        /// <param name="logging">Logging module.</param>
        /// <param name="collector">The gauge collector, to receive the protocol handlers.</param>
        /// <returns>Host.</returns>
        public static AnalyticsHost Create(PepperXSettings settings, ServerModeEnum mode, string nodeId, IMetadataDatabaseDriver db, StatisticsService statistics, MultipartUploadService multipart, ContainerCacheManager? cache, MemoryStore? memoryStore, MemoryAdminService? memoryAdmin, LoggingModule logging, out AnalyticsGaugeCollector collector)
        {
            ArgumentNullException.ThrowIfNull(settings);
            ArgumentNullException.ThrowIfNull(db);

            IAnalyticsStore store;
            PostgresqlMetadataDatabaseDriver? pg = db as PostgresqlMetadataDatabaseDriver;
            bool durable = mode == ServerModeEnum.Durable && pg != null;
            if (durable) store = new PostgresqlAnalyticsStore(pg!.DataSource);
            else store = new MemoryAnalyticsStore(settings.Analytics.MemoryMaxBytes);

            Func<string, CancellationToken, Task<string?>> resolveId = async (name, token) =>
            {
                // RESP records by container id (the connection's resolved database); REST, S3, WebSocket, and MCP
                // record by name. Container names cannot contain '_', so an id passes through unchanged.
                if (name.StartsWith(PepperX.Core.Constants.ContainerIdPrefix, StringComparison.Ordinal)) return name;
                Container? container = await db.Containers.ReadByNameAsync(name, token).ConfigureAwait(false);
                return container?.Id;
            };
            AnalyticsHost host = new AnalyticsHost(settings, durable ? ServerModeEnum.Durable : ServerModeEnum.Memory, nodeId, store, resolveId, logging);
            AnalyticsGaugeCollector gauges = new AnalyticsGaugeCollector(statistics, db, cache, multipart, host.Recorder, settings.Analytics, memoryStore);
            collector = gauges;

            AnalyticsQueryService query = host.Query;
            query.ResolveContainerName = async (id, token) =>
            {
                Container? container = await db.Containers.ReadByIdAsync(id, token).ConfigureAwait(false);
                return container?.Name;
            };
            query.ListContainers = async token =>
            {
                List<AnalyticsContainerRef> result = new List<AnalyticsContainerRef>();
                string? continuation = null;
                do
                {
                    EnumerationResult<Container> page = await db.Containers.EnumerateAsync(new EnumerationQuery { MaxResults = 1000, ContinuationToken = continuation, Ordering = EnumerationOrderEnum.CreatedAscending }, token).ConfigureAwait(false);
                    foreach (Container c in page.Objects) result.Add(new AnalyticsContainerRef { Id = c.Id, Name = c.Name });
                    continuation = page.EndOfResults ? null : page.ContinuationToken;
                }
                while (continuation != null && result.Count < 100000);
                return result;
            };
            query.ResolveContainers = async (names, token) =>
            {
                // One enumeration filtered by name in the data layer (at most 1000 names, one page).
                List<AnalyticsContainerRef> result = new List<AnalyticsContainerRef>();
                if (names.Count == 0) return result;
                EnumerationQuery byName = new EnumerationQuery { MaxResults = 1000, Ordering = EnumerationOrderEnum.KeyAscending, Names = new List<string>(names) };
                EnumerationResult<Container> page = await db.Containers.EnumerateAsync(byName, token).ConfigureAwait(false);
                foreach (Container c in page.Objects) result.Add(new AnalyticsContainerRef { Id = c.Id, Name = c.Name });
                return result;
            };
            if (durable) query.ListNodes = token => db.Nodes.ListAsync(token);
            query.LiveConnections = gauges.LiveConnections;
            query.LiveWebsocketSubscriptions = () => gauges.Websocket != null ? gauges.Websocket.SubscriptionCount : 0;
            query.LiveRespClients = gauges.RespClients;
            query.LiveUploads = gauges.LiveUploadsAsync;
            query.LiveCapacity = gauges.LiveCapacityAsync;
            if (db.RequestHistory is MemoryRequestHistoryMethods history) query.RequestHistoryBytes = () => history.EstimatedBytes;

            host.GaugeSource = gauges.CollectAsync;
            if (durable)
            {
                // The cluster-scope gauges are sampled by one node: the live node with the lowest id.
                int deadAfter = Math.Max(1, settings.Cluster.NodeDeadAfterSeconds);
                host.IsClusterSampler = async token =>
                {
                    IReadOnlyList<NodeRecord> nodes = await db.Nodes.ListAsync(token).ConfigureAwait(false);
                    DateTime cutoff = DateTime.UtcNow.AddSeconds(-deadAfter);
                    string? lowest = null;
                    foreach (NodeRecord n in nodes)
                    {
                        if (n.LastHeartbeatUtc < cutoff) continue;
                        if (lowest == null || String.CompareOrdinal(n.Id, lowest) < 0) lowest = n.Id;
                    }
                    return lowest == null || String.Equals(lowest, nodeId, StringComparison.Ordinal);
                };
            }

            if (memoryAdmin != null && store is MemoryAnalyticsStore memory)
            {
                memoryAdmin.AnalyticsBytes = () => memory.UsedBytes;
                memoryAdmin.AnalyticsMaxBytes = () => memory.MaxBytes ?? 0;
            }
            return host;
        }

        #endregion
    }
}
