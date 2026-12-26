namespace PepperX.Server.Api.Rest
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using System.Reflection;
    using PepperX.Core;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using PepperX.Core.Settings;
    using WatsonWebserver.Core.OpenApi;

    /// <summary>
    /// OpenAPI component schemas, with examples, for the admin, memory, settings, statistics, and backup routes
    /// (M13-05, M8A-09). Object schemas are built from the response and request types by reflection, so a new
    /// property shows up in the document without a second edit; each carries a description and an example.
    /// </summary>
    public static class AdminOpenApi
    {
        #region Public-Members

        /// <summary>
        /// The OpenAPI tag for the memory routes.
        /// </summary>
        public const string MemoryTag = "Memory";

        #endregion

        #region Private-Members

        private static readonly NullabilityInfoContext _Nullability = new NullabilityInfoContext();

        #endregion

        #region Public-Methods

        /// <summary>
        /// Register the memory tag and the component schemas.
        /// </summary>
        /// <param name="api">OpenAPI settings.</param>
        /// <exception cref="ArgumentNullException"><paramref name="api"/> is null.</exception>
        public static void Register(OpenApiSettings api)
        {
            if (api == null) throw new ArgumentNullException(nameof(api));
            api.Tags.Add(new OpenApiTag { Name = MemoryTag, Description = "Memory mode: memory report, largest keys, and live limit and eviction policy changes (Applicable false in Durable mode)" });
            if (api.Schemas == null) api.Schemas = new Dictionary<string, OpenApiSchemaMetadata>();
            Dictionary<string, OpenApiSchemaMetadata> s = api.Schemas;

            Add(s, typeof(StatisticsResponse), "Aggregate statistics (GET /v1.0/admin/stats).", new
            {
                Mode = "Durable",
                ContainerCount = 2,
                ObjectCount = 1520,
                TotalBytes = 48230400,
                KeysByType = new { String = 1200, Hash = 300, Stream = 20 },
                Snapshots = new { Applicable = true, DelaySeconds = 5, Dirty = 3, LagSeconds = 1.8, MaxLagSeconds = 6.2, Stale = 4, Written = 9120, Skipped = 12, Superseded = 2, Failed = 0 },
                Backups = new { Applicable = true, BackupCount = 1, CompletedBackups = 1, RetainedExtents = 12, RetainedBytes = 1048576 },
                StorageTotalBytes = 500107862016L,
                StorageFreeBytes = 312450000000L,
                StorageRawTotalBytes = 1500323586048L,
                StorageRawFreeBytes = 937350000000L,
                DatabaseSizeBytes = 21004288
            });
            Add(s, typeof(MemoryStatisticsResponse), "Memory report of a Memory-mode node (GET /v1.0/admin/memory, and the Memory section of the statistics). Applicable is false on a Durable node.", new
            {
                Applicable = true,
                Mode = "Memory",
                MaxMemoryBytes = 1073741824L,
                UsedBytes = 52428800L,
                EntryBytes = 52400000L,
                StagedBytes = 28800L,
                UsedMemoryRssBytes = 210763776L,
                EvictionPolicy = "allkeys-lru",
                EvictionSampleSize = 5,
                Keys = 1520,
                ExpiringKeys = 300,
                KeysByType = new { String = 1200, Hash = 300, Stream = 20 },
                BytesByType = new { String = 40000000, Hash = 12000000, Stream = 400000 },
                Containers = new object[] { new { Name = "default", RespDatabaseIndex = 0, Keys = 1520, AccountedBytes = 52400000L, KeysByType = new { String = 1200, Hash = 300, Stream = 20 } } },
                EvictedKeys = 42,
                OomRejections = 0,
                KeyspaceHits = 98012,
                KeyspaceMisses = 1201,
                RequestHistoryEntries = 812,
                RequestHistoryCapacity = 10000
            });
            Add(s, typeof(MemoryTopKeysResponse), "The largest keys by accounted bytes (GET /v1.0/admin/memory/top-keys). Applicable is false on a Durable node.", new
            {
                Applicable = true,
                Mode = "Memory",
                KeysScanned = 1520,
                Keys = new object[] { new { Container = "default", Key = "leaderboard", ValueType = "SortedSet", AccountedBytes = 8388608L, MemberCount = 100000, ExpiresUtc = (string?)null, IdleSeconds = 3 } }
            });
            Add(s, typeof(FunctionListResponse), "Function libraries (GET /v1.0/admin/functions). Code is null unless the request has withCode=true.", new
            {
                Enabled = true,
                Libraries = new object[]
                {
                    new
                    {
                        Name = "counters",
                        Engine = "LUA",
                        SizeBytes = 182,
                        Code = (string?)null,
                        Functions = new object[] { new { Name = "bump", Description = "Add to a counter", Flags = new string[0] }, new { Name = "peek", Description = (string?)null, Flags = new string[] { "no-writes" } } }
                    }
                }
            });
            Add(s, typeof(MemoryUpdateRequest), "A live memory change (PUT /v1.0/admin/memory). Every field is optional.", new { MaxMemoryBytes = 2147483648L, EvictionPolicy = "allkeys-lfu" });
            Add(s, typeof(ServerSettingsResponse), "Non-secret settings view (GET and PUT /v1.0/admin/settings). After a PUT, AppliedLive and RestartRequired name the changed settings and Warnings carries data-loss notices for a mode switch.", new
            {
                Mode = "Memory",
                StorageDriver = "Memory",
                DatabaseType = "Memory",
                MaxKeyBytes = 1024,
                Memory = new { MaxMemoryBytes = 2147483648L, EvictionPolicy = "allkeys-lfu", EvictionSampleSize = 5, MaxObjectBytes = 536870912L, ActiveExpiryIntervalMs = 100, ActiveExpirySampleSize = 20, LockStripes = 4096 },
                Distributed = new { Seeds = new string[] { "storage-1", "storage-2", "storage-3" }, ClusterKeySet = true, WriteTimeoutMs = 30000, HedgeAfterMs = 0, StorageNodeHealthIntervalSeconds = 5, StorageNodeSuspectAfterSeconds = 15, StorageNodeDownAfterSeconds = 60, RepairDelaySeconds = 600, RepairConcurrency = 4, RepairBytesPerSecond = 104857600L, OrphanGraceSeconds = 86400, RebalanceTolerancePercent = 10, VolumeErrorLimit = 10, RunBackgroundJobs = true },
                StructuredValues = new { StructuredSnapshotDelaySeconds = 5, MaxStructuredWriteBytes = 67108864L, MaxRenderMembers = 100000, MaxJsonDocumentBytes = 67108864L, VectorExactScanThreshold = 1000 },
                RespDataTypes = new { NotifyKeyspaceEvents = "KEA", MaxTransactionCommands = 10000, MaxSubscriptionsPerConnection = 10000, PubSubOutputBufferBytes = 33554432L, StreamNodeMaxEntries = 100, StreamNodeMaxBytes = 4096L },
                Scripting = new { Enabled = true, BusyReplyThresholdMs = 5000, MaxDurationMs = 30000, MaxMemoryBytes = 67108864L, MaxTotalMemoryBytes = 536870912L, MaxConcurrent = 0, MaxCommandsPerScript = 100000, MaxScriptBytes = 1048576, MaxReplyDepth = 128, MaxCachedScripts = 500, MaxCacheBytes = 67108864L, AllowOnCommandInterface = false, AllowOnMcp = false, SharedPathEnabled = false, FunctionDirectory = "" },
                RequestHistoryMemoryMaxEntries = 10000,
                AppliedLive = new string[] { "Storage.Memory.EvictionPolicy", "Storage.Memory.MaxMemoryBytes" },
                RestartRequired = new string[] { "Storage.Memory.LockStripes" },
                Warnings = new string[0]
            });
            Add(s, typeof(ClusterSettingsResponse), "Settings with one value for the whole cluster, and which controllers and storage nodes use them.", new
            {
                Revision = 3,
                Settings = new { DistributedRepairConcurrency = 8, LogMinimumSeverity = "Info" },
                UpdatedUtc = "2026-12-19T10:15:00Z",
                UpdatedBy = "node_1",
                Controllers = new object[]
                {
                    new { NodeId = "node_1", Hostname = "controller-1", State = "Applied", RestartRequired = new string[0], Error = (string?)null },
                    new { NodeId = "node_2", Hostname = "controller-2", State = "Offline", RestartRequired = new string[0], Error = (string?)null }
                },
                StorageNodes = new object[0]
            });
            Add(s, typeof(UpdateSettingsRequest), "A partial settings update (PUT /v1.0/admin/settings). Every field is optional; out-of-range values are refused with 400 naming the field.", new { MemoryEvictionPolicy = "allkeys-lru", MemoryMaxMemoryBytes = 1073741824L, RespNotifyKeyspaceEvents = "KEA", StructuredSnapshotDelaySeconds = 2 });
            Add(s, typeof(RehydrationRequest), "A rehydration request (POST /v1.0/admin/rehydrate).", new { Mode = "Verify" });
            Add(s, typeof(NodeResponse), "A cluster node and its liveness.", null);
            Add(s, typeof(ClusterMember), "A controller, which serves clients, or a storage node, which holds their data.", null);
            Add(s, typeof(StorageHealth), "Whether stored data is safe. Status is Healthy, Degraded (a shard is missing and another can still be lost), AtRisk (some data can lose no more), or Unavailable (some data cannot be read).", null);
            Add(s, typeof(StorageNodeRecord), "A storage node.", null, "StorageNode");
            Add(s, typeof(StorageVolumeRecord), "A volume of a storage node. State is set by operators, Health is measured.", null, "StorageVolume");
            Add(s, typeof(UnreadableObject), "Data that cannot be read, and the object that it belongs to.", null);
            Add(s, typeof(OrphanShard), "A file on a storage node that no database row names.", null);
            Add(s, typeof(ProtectionPolicy), "A protection policy: how many copies, or data and parity shards, and what they must not share.", null);
            Add(s, typeof(ContainerProtection), "Which policy a container follows, and how much of it is stored that way.", null);
            Add(s, typeof(StorageJob), "Background work on stored data. Progress runs from 0 to 100.", null);
            Add(s, typeof(RebalancePlan), "A plan to even out volumes.", null);
            Add(s, typeof(RebalanceMove), "One move of a rebalance plan.", null);
            Add(s, typeof(EnumerationResult<ClusterMember>), "A page of cluster members.", null, "ClusterMemberList");
            Add(s, typeof(EnumerationResult<StorageNodeRecord>), "A page of storage nodes.", null, "StorageNodeList");
            Add(s, typeof(EnumerationResult<StorageVolumeRecord>), "A page of volumes.", null, "StorageVolumeList");
            Add(s, typeof(EnumerationResult<UnreadableObject>), "A page of objects that cannot be read.", null, "UnreadableObjectList");
            Add(s, typeof(EnumerationResult<OrphanShard>), "A page of files without a database row.", null, "OrphanShardList");
            Add(s, typeof(EnumerationResult<ProtectionPolicy>), "A page of protection policies.", null, "ProtectionPolicyList");
            Add(s, typeof(EnumerationResult<StorageJob>), "A page of storage jobs.", null, "StorageJobList");
            Add(s, typeof(EnumerationResult<RebalancePlan>), "A page of rebalance plans.", null, "RebalancePlanList");
            Add(s, typeof(EnumerationResult<RebalanceMove>), "A page of rebalance moves.", null, "RebalanceMoveList");
            Add(s, typeof(ClusterQuery), "A query of cluster members.", new { Role = "StorageNode", MaxResults = 100 });
            Add(s, typeof(StorageNodeQuery), "A query of storage nodes.", new { State = "Down", MaxResults = 100 });
            Add(s, typeof(StorageVolumeQuery), "A query of volumes.", new { MinFillPercent = 80, FullestFirst = true });
            Add(s, typeof(UnreadableObjectQuery), "A query of objects that cannot be read.", new { IsLost = true });
            Add(s, typeof(OrphanShardQuery), "A query of files without a database row.", new { MaxResults = 100 });
            Add(s, typeof(KeyRename), "A key the 0.7.0 migration renamed because it could not be a file path.", null);
            Add(s, typeof(EnumerationResult<KeyRename>), "A page of key renames, ordered by container then old key.", null, "KeyRenameList");
            Add(s, typeof(KeyRenameQuery), "A query of key renames.", new { MaxResults = 100 });
            Add(s, typeof(NfsExport), "An NFS export: a folder of a container that NFS clients mount as host:/{Name}, with the client networks allowed, read-only, and squash (FP7).", new
            {
                Id = "nfx_mz9k2a1b_T4qLw8ZpX2c",
                Name = "shop",
                ContainerName = "shop",
                ContainerId = "ctr_mry4fbo6_4XrvQxXgOey",
                Path = "",
                ObjectId = 0,
                ClientNetworks = new[] { "10.0.4.0/24" },
                ReadOnly = false,
                Squash = "Root",
                AnonymousUid = 65534,
                AnonymousGid = 65534,
                RequireTls = false,
                CreatedUtc = "2026-12-23T10:20:00.0000000Z",
                LastUpdateUtc = "2026-12-23T10:20:00.0000000Z"
            });
            Add(s, typeof(EnumerationResult<NfsExport>), "A page of NFS exports, ordered by name.", null, "NfsExportList");
            Add(s, typeof(NfsExportQuery), "A query of NFS exports.", new { ContainerName = "shop", MaxResults = 100 });
            Add(s, typeof(NfsExportRequest), "An NFS export to create, or the full replacement of one.", new
            {
                Name = "shop",
                ContainerName = "shop",
                Path = "",
                ClientNetworks = new[] { "10.0.4.0/24" },
                ReadOnly = false,
                Squash = "Root"
            });
            Add(s, typeof(SmbShare), "An SMB share (FILE_PROTOCOLS_PLAN.md FP8.2): a container, or a folder in it, offered to SMB clients on given networks. Warnings appears on create and update only.", new
            {
                Id = "shr_mz9k3c4d_Hq2Lm9XvB7e",
                Name = "shop",
                ContainerName = "shop",
                ContainerId = "ctr_mry4fbo6_4XrvQxXgOey",
                Path = "",
                FolderObjectId = 4096,
                ClientNetworks = new string[] { "10.0.4.0/24" },
                ReadOnly = false,
                Accounts = new string[] { "alice", "bob" },
                GuestAccess = "ReadWrite",
                Encryption = "Preferred",
                WriteThroughAlways = false,
                LastClientAddress = "10.0.4.17",
                LastClientUtc = "2026-12-23T10:40:00.0000000Z",
                CreatedUtc = "2026-12-23T10:21:00.0000000Z",
                LastUpdateUtc = "2026-12-23T10:21:00.0000000Z"
            });
            Add(s, typeof(EnumerationResult<SmbShare>), "A page of SMB shares, ordered by name ignoring case.", null, "SmbShareList");
            Add(s, typeof(SmbShareRequest), "Create or replace an SMB share. A field left out takes its default.", new { Name = "shop", ContainerName = "shop", Path = "", ClientNetworks = new string[] { "10.0.4.0/24" }, ReadOnly = false, Accounts = new string[] { "alice", "bob" }, GuestAccess = "None", Encryption = "Preferred", WriteThroughAlways = false });
            Add(s, typeof(SmbShareQuery), "A query of SMB shares.", new { Container = "shop", MaxResults = 100 });
            Add(s, typeof(SmbAccount), "An SMB account. Neither the password nor its NT one-way function value is returned.", new { Name = "alice", Uid = 1000, Gid = 1000, Groups = new long[] { 2000 }, HasPassword = true, PasswordSetUtc = "2026-12-23T10:22:00.0000000Z", Source = "Api", CreatedUtc = "2026-12-23T10:22:00.0000000Z", LastUpdateUtc = "2026-12-23T10:22:00.0000000Z" });
            Add(s, typeof(EnumerationResult<SmbAccount>), "A page of SMB accounts, ordered by name ignoring case.", null, "SmbAccountList");
            Add(s, typeof(SmbAccountRequest), "Create or replace an SMB account. Password is taken on create only.", new { Name = "alice", Uid = 1000, Gid = 1000, Groups = new long[] { 2000 }, Password = "correct horse battery" });
            Add(s, typeof(SmbAccountQuery), "A query of SMB accounts.", new { Source = "Api", MaxResults = 100 });
            Add(s, typeof(SmbAccountPasswordRequest), "Set an SMB account's password: Password, or Generate true.", new { Generate = true });
            Add(s, typeof(SmbAccountPasswordResult), "When the password was set; Password only when it was generated.", new { Name = "alice", Password = "q7Vt-mN4c-Zr8w-Kd2p", PasswordSetUtc = "2026-12-23T10:23:00.0000000Z" });
            Add(s, typeof(FileHold), "A file an NFS or SMB client has open, or the byte ranges a lock owner has locked in a file.", new
            {
                Id = "5b1f0c7a9d3e42668c0a4f7be2d19c35", Kind = "Lock", Protocol = "Nfs", ClientProtocol = "nfs3", ClientId = "node-1|build07", ClientName = "build07", Container = "shop", ObjectId = 4711, Path = "reports/2026.csv", Owner = "4182",
                Access = "None", Deny = "None", Ranges = new object[] { new { Offset = 0, Length = 0, Exclusive = true } }, InstanceId = "node-1", NodeId = "node-1", InstanceLive = true, SinceUtc = "2026-12-25T07:02:00.0000000Z", AgeSeconds = 9300, Detached = false
            });
            Add(s, typeof(EnumerationResult<FileHold>), "A page of open files and locks, the oldest first.", null, "FileHoldList");
            Add(s, typeof(FileHoldQuery), "A query of open files and locks.", new { Kind = "Lock", Protocol = "Nfs", Containers = new string[] { "shop" }, MaxResults = 100 });
            Add(s, typeof(FileHoldReleaseRequest), "Release one open file or lock (Id), or everything a client holds (ClientId).", new { ClientId = "node-1|build07", Reason = "build07 was decommissioned" });
            Add(s, typeof(FileHoldReleaseResult), "The outcome of each open and lock: Released, Pending, or Failed.", null);
            Add(s, typeof(FileHoldOrderList), "What an instance is to release (internal).", null);
            Add(s, typeof(FileHoldOrderAnswer), "The answer to an order to release (internal).", null);
            Add(s, typeof(ProtectionPolicyQuery), "A query of protection policies.", new { Scheme = "ErasureCoding" });
            Add(s, typeof(StorageJobQuery), "A query of storage jobs.", new { Kind = "Repair", State = "Running" });
            Add(s, typeof(RebalancePlanQuery), "A query of rebalance plans.", new { State = "Ready" });
            Add(s, typeof(RebalanceMoveQuery), "A query of rebalance moves.", new { State = "Failed" });
            Add(s, typeof(Job), "A background job of any kind (F27). Progress counts UnitsDone of UnitsTotal in Unit, and bytes where the kind knows them; Progress is the fraction done, from 0 to 1 (0 while the total is not known). OwnerNodeId holds the lease until LeaseExpiresUtc, and LeaseEpoch grows with each claim. Cancellable says whether a cancel applies now.", new { Id = "job_mz1kj7u1_Rn4Mv5Fo6Ld", Kind = "Rename", State = "Running", Priority = 0, ParentJobId = (string?)null, ScheduleId = (string?)null, PurposeKey = "rename:ctr_mz1kj7u0_Ab3Cd4Ef5Gh:4211", TenantId = (string?)null, ContainerId = "ctr_mz1kj7u0_Ab3Cd4Ef5Gh", ContainerName = "projects", ObjectId = 4211L, NodeId = (string?)null, Payload = new { OldPrefix = "drafts/", NewPrefix = "final/" }, Cursor = "chapter-07.md", Unit = "keys", UnitsDone = 7012L, UnitsTotal = 0L, BytesDone = 0L, BytesTotal = 0L, Progress = 0.0, OwnerNodeId = "node_1", LeaseExpiresUtc = "2026-12-25T10:00:30Z", LeaseEpoch = 1L, Attempts = 0, NextAttemptUtc = "2026-12-25T09:59:58Z", Error = (string?)null, ErrorCode = (string?)null, CancelRequested = false, Cancellable = false, CreatedUtc = "2026-12-25T09:59:58Z", StartedUtc = "2026-12-25T09:59:58Z", LastUpdateUtc = "2026-12-25T10:00:00Z", CompletedUtc = (string?)null });
            Add(s, typeof(EnumerationResult<Job>), "A page of background jobs.", null, "JobList");
            Add(s, typeof(JobQuery), "A query of background jobs. Container is a container name.", new { Kind = "Rename", State = "Failed", Container = "projects", MaxResults = 100 });
            Add(s, typeof(JobKindSummary), "Open jobs of one kind. LagSeconds is the age of the oldest open job (0 when there is none); UnitsPerSecond is measured on this controller.", new { Kind = "Rename", Queued = 1L, Running = 2L, Failed = 0L, LagSeconds = 3.4, UnitsPerSecond = 1850.5 });
            Add(s, typeof(JobSummary), "Open jobs at a glance. Pending counts Queued, Running, and Failed jobs; LagSeconds is the largest lag of any kind.", new { Pending = 3L, Failed = 0L, LagSeconds = 3.4, Kinds = new object[] { new { Kind = "ExpirySweep", Queued = 0L, Running = 0L, Failed = 0L, LagSeconds = 0.0, UnitsPerSecond = 0.0 }, new { Kind = "Rename", Queued = 1L, Running = 2L, Failed = 0L, LagSeconds = 3.4, UnitsPerSecond = 1850.5 } }, TimestampUtc = "2026-12-25T10:00:00Z" });
            Add(s, typeof(JobKindInfo), "A job kind: what it does, the unit its progress counts, whether its jobs can be cancelled or retried, and how many run at once on a controller. Storage is true for the data protection kinds, which also have routes under /v1.0/admin/storage/jobs.", new { Kind = "Rename", Description = "Rewrites the stored keys under a renamed folder, so that readers of stored keys need no catch-up (F25).", Unit = "keys", Cancellable = false, Retryable = true, Concurrency = 2, Storage = false });
            Add(s, typeof(JobSchedule), "Recurring work: it enqueues an ordinary job once for the cluster, on an interval or a cron expression (one of the two). Overridden is true when it differs from its defaults.", new { Id = "jsc_mz1kj7u1_Sc7Hd8Ul9Ex", Name = "expiry-sweep", Kind = "ExpirySweep", Description = "Removes expired objects, hash fields, set members, and time series samples outside retention.", Enabled = true, IntervalSeconds = 60, Cron = (string?)null, Overridden = false, Payload = (object?)null, NextRunUtc = "2026-12-25T10:01:00Z", LastRunUtc = "2026-12-25T10:00:00Z", LastJobId = "job_mz1kj7u1_Ex2Sw3Ep4Jb", LastResult = "Completed", LastError = (string?)null, LastCompletedUtc = "2026-12-25T10:00:01Z", Runs = 1440L, Failures = 0L, Skipped = 2L, CreatedUtc = "2026-12-24T10:00:00Z", LastUpdateUtc = "2026-12-25T10:00:01Z" });
            Add(s, typeof(JobScheduleUpdateRequest), "A change to a schedule. Give Enabled, IntervalSeconds (1 to 2592000) or Cron (five fields: minute, hour, day of month, month, day of week; not both), or Reset alone to return the schedule to its defaults.", new { Enabled = true, IntervalSeconds = 300 });
            Add(s, typeof(LivenessLoop), "An in-process loop of this controller and its health. State is Healthy, Degraded (its last tick failed, or no tick for more than two expected intervals), Stalled (no tick for three expected intervals or more), or Stopped. A loop whose ExpectedIntervalMs is 0 waits for events and never stalls.", new { Name = "jobs.scheduler", Description = "Fires due job schedules (once for the cluster).", State = "Healthy", ExpectedIntervalMs = 1000L, RegisteredUtc = "2026-12-25T09:00:00Z", LastTickUtc = "2026-12-25T10:00:00Z", SecondsSinceTick = 0.4, Ticks = 3600L, Failures = 0L, LastError = (string?)null });
            Add(s, typeof(OrphanPurgeRequest), "Which files without a database row to delete. OlderThanHours is required; without Confirm true nothing is deleted.", new { OlderThanHours = 48, Confirm = true });
            Add(s, typeof(ProtectionPolicyRequest), "A protection policy to create, or the fields to change.", new { Name = "archive", Scheme = "ErasureCoding", DataShards = 4, ParityShards = 2, FailureDomainLevel = "Host" });
            Add(s, typeof(ContainerProtectionRequest), "What replaces the protection of a container.", new { PolicyId = "pol_default", Volatile = false, Reprotect = true });
            Add(s, typeof(RebalancePlanRequest), "How even the volumes should become.", new { TolerancePercent = 5 });
            Add(s, typeof(ContainerCacheResponse), "A container's cache settings and statistics. Applicable is false in Memory mode, where values already live in memory (D21).", null);
            Add(s, typeof(Backup), "A backup (D37).", new { Id = "bkp_01JEXAMPLE", Name = "nightly", ContainerName = "orders", State = "Completed", ObjectCount = 1520, TotalBytes = 48230400L, ExtentCount = 1520 });
            Add(s, typeof(BackupCreateRequest), "A backup request: a container (Container) or the whole node. IncludeVersions true keeps every version and delete marker of a versioned container (default false: current objects only).", new { Name = "nightly", Container = "orders", RetentionDays = 7, IncludeVersions = false });
            Add(s, typeof(BackupRestoreRequest), "A restore request: into the original containers or TargetContainer.", new { TargetContainer = "orders-restored", ClearTarget = false });
            Add(s, typeof(BackupRestoreResult), "The result of a restore.", null);
            Add(s, typeof(BackupListRequest), "A backup list query: a page of backups, optionally only those of some containers.", new { MaxResults = 100, Containers = new string[] { "orders", "users" } });
            Add(s, typeof(EnumerationResult<Backup>), "A page of backups, newest first.", null, "BackupList");

            // Object versioning (S3_VERSIONING_PLAN.md V9).
            Add(s, typeof(VersioningStateBody), "A container's versioning state (GET and PUT /v1.0/containers/{container}/versioning): Unversioned, Enabled, or Suspended. A container that has been versioned can be suspended but never returned to Unversioned (400 InvalidVersioningTransition).", new { State = "Enabled" }, "VersioningState");
            Add(s, typeof(RetentionBody), "A container's version retention (GET and PUT /v1.0/containers/{container}/retention). A PUT replaces all three values; null clears a number. NoncurrentVersionExpirationDays 1 to 36500, NewerNoncurrentVersions 1 to 100; out of range is 400.", new { NoncurrentVersionExpirationDays = 30, NewerNoncurrentVersions = 5, ExpiredObjectDeleteMarkerCleanup = true }, "Retention");
            Add(s, typeof(VersionListRequest), "A version listing query (POST /v1.0/containers/{container}/versions/enumerate). Every field is optional; MaxResults is 1 to 1000 (default 1000), and VersionIdMarker needs KeyMarker.", new { Prefix = "logs/", Delimiter = "/", MaxResults = 100 });
            Add(s, typeof(VersionPage), "A page of object versions and delete markers in key order (byte order of the UTF-8 key), newest first within a key. Versions and CommonPrefixes together count toward MaxResults. Page with NextKeyMarker and NextVersionIdMarker.", new
            {
                Prefix = "logs/",
                Delimiter = "/",
                KeyMarker = (string?)null,
                VersionIdMarker = (string?)null,
                NextKeyMarker = "logs/b.txt",
                NextVersionIdMarker = "0mj2b6z5k0a1b2c3d4e5f6g7h8i9j0k1",
                MaxResults = 2,
                IsTruncated = true,
                CommonPrefixes = new string[] { "logs/2026/" },
                Versions = new object[]
                {
                    new { Key = "logs/a.txt", VersionId = "0mj2b6z5k1a1b2c3d4e5f6g7h8i9j0k1", IsLatest = true, IsDeleteMarker = false, SizeBytes = 12, Etag = "9e107d9d372bb6826bd81d3542a419d6", ContentType = "text/plain", ValueType = "String", CreatedUtc = "2026-12-11T18:00:00Z", NoncurrentSinceUtc = (string?)null }
                }
            });
            Add(s, typeof(RestoreVersionResult), "The result of a restore (POST /v1.0/containers/{container}/object/restore): version SourceVersionId was copied to the new current version VersionId.", new { Key = "logs/a.txt", SourceVersionId = "0mj2b6z5k0a1b2c3d4e5f6g7h8i9j0k1", VersionId = "0mj2b6z5k2a1b2c3d4e5f6g7h8i9j0k1" });
        }

        /// <summary>
        /// A JSON request body referencing a component schema.
        /// </summary>
        /// <param name="schema">Component schema name.</param>
        /// <param name="description">Description.</param>
        /// <param name="required">Whether a body is required.</param>
        /// <returns>Body metadata.</returns>
        public static OpenApiRequestBodyMetadata Body(string schema, string description, bool required = false)
        {
            return OpenApiRequestBodyMetadata.Json(OpenApiSchemaMetadata.CreateRef(schema), description, required);
        }

        /// <summary>
        /// Attach an example to every media type of a response.
        /// </summary>
        /// <param name="response">Response.</param>
        /// <param name="example">Example value.</param>
        /// <returns>The response.</returns>
        public static OpenApiResponseMetadata Example(OpenApiResponseMetadata response, object example)
        {
            if (response?.Content == null) return response!;
            foreach (OpenApiMediaTypeMetadata media in response.Content.Values)
            {
                if (media != null) media.Example = example;
            }
            return response;
        }

        #endregion

        #region Private-Methods

        /// <summary>
        /// Add a schema built from a type's public properties (shared with <c>AnalyticsOpenApi</c>).
        /// </summary>
        /// <param name="schemas">Schemas.</param>
        /// <param name="type">Type.</param>
        /// <param name="description">Description.</param>
        /// <param name="example">Example, or null.</param>
        /// <param name="name">Schema name; the type name when null.</param>
        internal static void Add(Dictionary<string, OpenApiSchemaMetadata> schemas, Type type, string description, object? example, string? name = null)
        {
            string key = name ?? type.Name;
            OpenApiSchemaMetadata schema = ObjectSchema(schemas, type, new HashSet<Type>());
            schema.Description = description;
            if (example != null) schema.Example = example;
            schemas[key] = schema;
        }

        private static OpenApiSchemaMetadata ObjectSchema(Dictionary<string, OpenApiSchemaMetadata> schemas, Type type, HashSet<Type> visiting)
        {
            OpenApiSchemaMetadata schema = new OpenApiSchemaMetadata { Type = "object", Properties = new Dictionary<string, OpenApiSchemaMetadata>() };
            visiting.Add(type);
            foreach (PropertyInfo p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!p.CanRead || p.GetIndexParameters().Length > 0) continue;
                System.Text.Json.Serialization.JsonIgnoreAttribute? ignore = p.GetCustomAttribute<System.Text.Json.Serialization.JsonIgnoreAttribute>();
                if (ignore != null && ignore.Condition == System.Text.Json.Serialization.JsonIgnoreCondition.Always) continue;
                OpenApiSchemaMetadata property = PropertySchema(schemas, p.PropertyType, visiting);
                NullabilityInfo nullability = _Nullability.Create(p);
                if (nullability.ReadState == NullabilityState.Nullable || Nullable.GetUnderlyingType(p.PropertyType) != null) property.Nullable = true;
                // M24.6: a key written through RedisKeyJsonConverter is null when it is not valid UTF-8.
                System.Text.Json.Serialization.JsonConverterAttribute? converter = p.GetCustomAttribute<System.Text.Json.Serialization.JsonConverterAttribute>();
                if (converter != null && converter.ConverterType == typeof(PepperX.Core.Serialization.RedisKeyJsonConverter))
                {
                    property.Nullable = true;
                    property.Description = "Key; null when the key is not valid UTF-8, and then " + p.Name + "Base64 holds its bytes";
                }
                else if (p.Name.EndsWith("Base64", StringComparison.Ordinal) && type.GetProperty(p.Name.Substring(0, p.Name.Length - 6)) != null)
                {
                    property.Description = "The key bytes in standard base64; present only when the key is not valid UTF-8";
                }
                schema.Properties[p.Name] = property;
            }
            visiting.Remove(type);
            return schema;
        }

        private static OpenApiSchemaMetadata PropertySchema(Dictionary<string, OpenApiSchemaMetadata> schemas, Type type, HashSet<Type> visiting)
        {
            Type t = Nullable.GetUnderlyingType(type) ?? type;
            if (t == typeof(string)) return new OpenApiSchemaMetadata { Type = "string" };
            if (t == typeof(bool)) return new OpenApiSchemaMetadata { Type = "boolean" };
            if (t == typeof(int) || t == typeof(short) || t == typeof(byte)) return new OpenApiSchemaMetadata { Type = "integer", Format = "int32" };
            if (t == typeof(long) || t == typeof(uint) || t == typeof(ulong)) return new OpenApiSchemaMetadata { Type = "integer", Format = "int64" };
            if (t == typeof(double) || t == typeof(float) || t == typeof(decimal)) return new OpenApiSchemaMetadata { Type = "number", Format = "double" };
            if (t == typeof(DateTime) || t == typeof(DateTimeOffset)) return new OpenApiSchemaMetadata { Type = "string", Format = "date-time" };
            if (t == typeof(TimeSpan)) return new OpenApiSchemaMetadata { Type = "string", Description = "Duration (hh:mm:ss)" };
            if (t == typeof(Guid)) return new OpenApiSchemaMetadata { Type = "string", Format = "uuid" };
            if (t.IsEnum)
            {
                OpenApiSchemaMetadata e = new OpenApiSchemaMetadata { Type = "string", Enum = new List<object>() };
                foreach (string n in Enum.GetNames(t)) e.Enum.Add(n);
                return e;
            }

            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Dictionary<,>) || typeof(IDictionary).IsAssignableFrom(t))
            {
                Type? valueType = t.IsGenericType && t.GetGenericArguments().Length == 2 ? t.GetGenericArguments()[1] : null;
                string shape = valueType == null ? "values" : TypeLabel(valueType);
                return new OpenApiSchemaMetadata { Type = "object", Description = "Map of string to " + shape };
            }

            if (t.IsArray) return OpenApiSchemaMetadata.CreateArray(PropertySchema(schemas, t.GetElementType()!, visiting));
            if (t.IsGenericType && typeof(IEnumerable).IsAssignableFrom(t))
            {
                return OpenApiSchemaMetadata.CreateArray(PropertySchema(schemas, t.GetGenericArguments()[0], visiting));
            }

            if (t == typeof(object)) return new OpenApiSchemaMetadata { Description = "Any JSON value" };

            if (t.IsClass && t.Namespace != null && t.Namespace.StartsWith("PepperX", StringComparison.Ordinal))
            {
                // Nested PepperX types become component schemas of their own, referenced by name.
                if (!schemas.ContainsKey(t.Name) && !visiting.Contains(t))
                {
                    schemas[t.Name] = ObjectSchema(schemas, t, visiting);
                }
                return OpenApiSchemaMetadata.CreateRef(t.Name);
            }

            return new OpenApiSchemaMetadata { Type = "object" };
        }

        private static string TypeLabel(Type t)
        {
            Type u = Nullable.GetUnderlyingType(t) ?? t;
            if (u == typeof(string)) return "string";
            if (u == typeof(long) || u == typeof(int)) return "integer";
            if (u == typeof(double)) return "number";
            if (u == typeof(bool)) return "boolean";
            return u.Name;
        }

        #endregion
    }
}
