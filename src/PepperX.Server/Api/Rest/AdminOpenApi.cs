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
                StructuredValues = new { StructuredSnapshotDelaySeconds = 5, MaxStructuredWriteBytes = 67108864L, MaxRenderMembers = 100000, MaxJsonDocumentBytes = 67108864L, VectorExactScanThreshold = 1000 },
                RespDataTypes = new { NotifyKeyspaceEvents = "KEA", MaxTransactionCommands = 10000, MaxSubscriptionsPerConnection = 10000, PubSubOutputBufferBytes = 33554432L, StreamNodeMaxEntries = 100, StreamNodeMaxBytes = 4096L },
                Scripting = new { Enabled = true, BusyReplyThresholdMs = 5000, MaxDurationMs = 30000, MaxMemoryBytes = 67108864L, MaxTotalMemoryBytes = 536870912L, MaxConcurrent = 0, MaxCommandsPerScript = 100000, MaxScriptBytes = 1048576, MaxReplyDepth = 128, MaxCachedScripts = 500, MaxCacheBytes = 67108864L, AllowOnCommandInterface = false, AllowOnMcp = false, SharedPathEnabled = false, FunctionDirectory = "" },
                RequestHistoryMemoryMaxEntries = 10000,
                AppliedLive = new string[] { "Storage.Memory.EvictionPolicy", "Storage.Memory.MaxMemoryBytes" },
                RestartRequired = new string[] { "Storage.Memory.LockStripes" },
                Warnings = new string[0]
            });
            Add(s, typeof(UpdateSettingsRequest), "A partial settings update (PUT /v1.0/admin/settings). Every field is optional; out-of-range values are refused with 400 naming the field.", new { MemoryEvictionPolicy = "allkeys-lru", MemoryMaxMemoryBytes = 1073741824L, RespNotifyKeyspaceEvents = "KEA", StructuredSnapshotDelaySeconds = 2 });
            Add(s, typeof(RehydrationRequest), "A rehydration request (POST /v1.0/admin/rehydrate).", new { Mode = "Verify" });
            Add(s, typeof(NodeResponse), "A cluster node and its liveness.", null);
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
