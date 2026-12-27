namespace PepperX.Server.Api.Mcp
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Net;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Exceptions;
    using PepperX.Core.FileState;
    using PepperX.Core.Helpers;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Serialization;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using PepperX.Core.Telemetry;
    using PepperX.Server.Analytics;
    using SyslogLogging;
    using Voltaic.Core;
    using Voltaic.Mcp;

    /// <summary>
    /// Hosts the MCP protocol surface over Streamable HTTP (<c>/mcp</c>) and TCP JSON-RPC, exposing
    /// REST-equivalent operations as MCP tools built on Voltaic.
    /// </summary>
    public sealed partial class McpProtocolHandler
    {
        #region Public-Members

        /// <summary>
        /// Backup service for the backup tools (D37), set by the host before <see cref="Start"/>; null answers
        /// them with an error.
        /// </summary>
        public BackupService? Backups { get; set; } = null;

        /// <summary>
        /// Snapshot service for the snapshot tools (archive/SNAPSHOTS_AND_CLONES_PLAN.md SN4.3), set by the host before <c>Start</c>;
        /// null answers them with NotImplemented.
        /// </summary>
        public SnapshotService? Snapshots { get; set; } = null;

        /// <summary>
        /// Storage administration, set by the host.
        /// </summary>
        public StorageAdminServices? Storage { get; set; } = null;

        /// <summary>
        /// Memory surface for the memory tools (M14-03), set by the host before <c>Start</c>; null answers them with
        /// an error.
        /// </summary>
        public MemoryAdminService? Memory { get; set; } = null;

        /// <summary>
        /// The node filesystem API for the file tools (FP6.5), or null: the tools then answer an error.
        /// </summary>
        public FileSystemApiService? Files { get; set; } = null;

        /// <summary>
        /// The 0.7.0 key renames for <c>pepperx_key_renames</c> (F20), or null when the driver keeps none (Memory mode lists none).
        /// </summary>
        public PepperX.Core.Database.Interfaces.IKeyRenameMethods? KeyRenames { get; set; } = null;

        #endregion

        #region Private-Members

        /*
         * MCP arguments arrive camelCase -- that is what the published tool schemas declare and what
         * every client emits -- while McpToolArgs is PascalCase like the rest of the codebase. The
         * default case-sensitive binding silently left every property null, so a tool call arrived
         * with no container and no key and failed deep inside a service. Schema validation now
         * rejects off-schema names before they reach here, but binding stays case-insensitive so the
         * two casings can never drift apart again.
         */
        private static readonly JsonSerializerOptions _ArgumentOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            // As for commands over REST (CommandBody): a gateway may check the first of two and the node use the second.
            AllowDuplicateProperties = false
        };

        private readonly ContainerService _Containers;
        private readonly ObjectWriteService _Writes;
        private readonly ObjectReadService _Reads;
        private readonly ObjectDeleteService _Deletes;
        private readonly ObjectExpiryService _Expiry;
        private readonly SearchService _Search;
        private readonly StatisticsService _Statistics;
        private readonly McpSettings _Settings;
        private readonly ForwardedClientResolver _Forwarded;
        private static readonly string _ForwardedClientClaim = "pepperx.forwardedClient";
        private readonly string _Header = "[McpProtocolHandler] ";
        private readonly LoggingModule? _Logging;
        private readonly DataTypeService? _DataTypes;

        private static readonly JsonSerializerOptions _ResultOptions = new JsonSerializerOptions
        {
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
        };

        private McpHttpServer? _Http;
        private McpTcpServer? _Tcp;
        private AnalyticsHost? _Analytics = null;
        private CancellationTokenSource? _Cts;
        private static readonly AsyncLocal<string?> _CurrentClientName = new AsyncLocal<string?>();
        private readonly System.Runtime.CompilerServices.ConditionalWeakTable<ClientConnection, string> _ClientNames = new System.Runtime.CompilerServices.ConditionalWeakTable<ClientConnection, string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the MCP protocol handler.
        /// </summary>
        /// <param name="containers">Container service.</param>
        /// <param name="writes">Write service.</param>
        /// <param name="reads">Read service.</param>
        /// <param name="deletes">Delete service.</param>
        /// <param name="expiry">Expiry service.</param>
        /// <param name="search">Search service.</param>
        /// <param name="statistics">Statistics service.</param>
        /// <param name="settings">MCP settings.</param>
        /// <param name="logging">Optional logging module.</param>
        /// <param name="dataTypes">Data-type service for structured values and the command interface (D12, D13), or null.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public McpProtocolHandler(ContainerService containers, ObjectWriteService writes, ObjectReadService reads, ObjectDeleteService deletes, ObjectExpiryService expiry, SearchService search, StatisticsService statistics, McpSettings settings, LoggingModule? logging, DataTypeService? dataTypes = null)
        {
            _DataTypes = dataTypes;
            _Expiry = expiry ?? throw new ArgumentNullException(nameof(expiry));
            _Containers = containers ?? throw new ArgumentNullException(nameof(containers));
            _Writes = writes ?? throw new ArgumentNullException(nameof(writes));
            _Reads = reads ?? throw new ArgumentNullException(nameof(reads));
            _Deletes = deletes ?? throw new ArgumentNullException(nameof(deletes));
            _Search = search ?? throw new ArgumentNullException(nameof(search));
            _Statistics = statistics ?? throw new ArgumentNullException(nameof(statistics));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Forwarded = new ForwardedClientResolver(_Settings.HttpTrustedProxies);
            _Logging = logging;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Attach analytics before <see cref="Start"/> (M25-03, M25-08): every tool call is recorded, and the
        /// <c>pepperx_analytics</c> tool is registered.
        /// </summary>
        /// <param name="analytics">Analytics host.</param>
        public void AttachAnalytics(AnalyticsHost analytics)
        {
            _Analytics = analytics ?? throw new ArgumentNullException(nameof(analytics));
        }

        /// <summary>
        /// MCP HTTP sessions open on this node.
        /// </summary>
        internal int HttpSessionCount
        {
            get
            {
                try { return _Http != null ? _Http.GetActiveSessions().Count : 0; } catch (Exception) { return 0; }
            }
        }

        /// <summary>
        /// MCP TCP clients connected to this node.
        /// </summary>
        internal int TcpClientCount
        {
            get
            {
                try { return _Tcp != null ? _Tcp.GetConnectedClients().Count : 0; } catch (Exception) { return 0; }
            }
        }

        /// <summary>
        /// Start the MCP HTTP and TCP listeners.
        /// </summary>
        public void Start()
        {
            _Cts = new CancellationTokenSource();

            // A wildcard hostname has to bind every interface, not loopback. Binding loopback made MCP
            // unreachable from outside a container while every other protocol on the node worked --
            // the port was published but nothing listened on the interface Docker forwards to.
            //
            // HttpListener spells "all interfaces" as "+", but on Windows that prefix needs a urlacl
            // reservation or an elevated process. The listener is started fire-and-forget below, so a
            // failed bind would surface as nothing listening rather than as an exception; probing
            // first turns that silent failure into a deliberate fallback.
            bool bindAll = _Settings.Hostname == "*";
            string httpHost = _Settings.Hostname;

            if (bindAll)
            {
                if (CanBindWildcard(_Settings.HttpPort))
                {
                    httpHost = "+";
                }
                else
                {
                    httpHost = "localhost";
                    bindAll = false;
                    _Logging?.Warn(
                        _Header + "cannot bind all interfaces on port " + _Settings.HttpPort +
                        "; MCP will listen on loopback only. To bind every interface, reserve the prefix: " +
                        "netsh http add urlacl url=http://+:" + _Settings.HttpPort + "/ user=Everyone");
                }
            }

            // Voltaic's diagnostic tools (echo, getTime) stay off so tools/list carries only PepperX tools.
            _Http = new McpHttpServer(httpHost, _Settings.HttpPort, "/rpc", "/events", includeDiagnosticTools: false, mcpPath: "/mcp");
            _Tcp = new McpTcpServer(bindAll ? IPAddress.Any : IPAddress.Loopback, _Settings.TcpPort, includeDiagnosticTools: false);
            _Tcp.ProxyProtocol = new Voltaic.Core.ProxyProtocolSettings
            {
                Enabled = _Settings.ProxyProtocol.Enabled,
                TrustedProxies = new System.Collections.Generic.List<string>(_Settings.ProxyProtocol.TrustedProxies),
                HeaderTimeoutMs = _Settings.ProxyProtocol.HeaderTimeoutMs
            };
            if (_Forwarded.Enabled) ApplyForwardedClient(_Http, _Forwarded);
            _Http.ServerName = Constants.ProductName;
            _Tcp.ServerName = Constants.ProductName;
            _Http.ServerVersion = Constants.ProductVersion;
            _Tcp.ServerVersion = Constants.ProductVersion;

            // Advertise only what PepperX serves (tools): no prompts, resources, completions, or logging.
            if (!McpCapabilityFilter.Apply(_Http) || !McpCapabilityFilter.Apply(_Tcp))
                _Logging?.Warn(_Header + "could not restrict the advertised MCP capabilities to tools; initialize may list prompts, resources, completions, and logging");

            RegisterTools();
            RegisterBackupTools();
            RegisterSnapshotTools();
            RegisterStorageTools();
            RegisterMemoryTools();
            RegisterFileTools();
            RegisterHoldTools();
            if (_Analytics != null)
            {
                RegisterAnalyticsTool();
                _Http.RequestReceived += OnRequestReceived;
                _Tcp.RequestReceived += OnRequestReceived;
            }

            _ = _Http.StartAsync(_Cts.Token);
            _ = _Tcp.StartAsync(_Cts.Token);
        }

        /// <summary>
        /// Stop the MCP listeners.
        /// </summary>
        public void Stop()
        {
            try { _Cts?.Cancel(); } catch (Exception) { }
            try { _Http?.Stop(); } catch (Exception) { }
            try { _Tcp?.Stop(); } catch (Exception) { }
            _Http?.Dispose();
            _Tcp?.Dispose();
            _Cts?.Dispose();
        }

        #endregion

        #region Private-Methods

        private void RegisterTools()
        {
            Reg("pepperx_container_create", "Create a container.", SchemaContainerCreate(), async (a, ct) =>
            {
                ContainerCreateRequest req = new ContainerCreateRequest { Name = a.Name ?? a.Container ?? string.Empty, Tags = a.Tags, DefaultTtlSeconds = a.DefaultTtlSeconds };
                return Ok(await _Containers.CreateAsync(req, ct).ConfigureAwait(false));
            });

            Reg("pepperx_container_read", "Read a container by name: its tags, counters, default TTL, and object versioning: VersioningState (Unversioned, Enabled, or Suspended), the version retention (NoncurrentVersionExpirationDays, NewerNoncurrentVersions, ExpiredObjectDeleteMarkerCleanup), and NoncurrentVersionCount, NoncurrentBytes, and DeleteMarkerCount.", SchemaContainer(), async (a, ct) =>
            {
                object? c = await _Containers.ReadAsync(a.Container ?? string.Empty, ct).ConfigureAwait(false);
                return c == null ? Err("Container not found.") : Ok(c);
            });

            Reg("pepperx_container_list", "List containers.", SchemaContainerEnumerate(), async (a, ct) =>
                Ok(await _Containers.EnumerateAsync(BuildQuery(a), ct).ConfigureAwait(false)));

            Reg("pepperx_container_enumerate", "Enumerate containers by name prefix or by a list of names. To search objects, use pepperx_object_enumerate or pepperx_search.", SchemaContainerEnumerate(), async (a, ct) =>
                Ok(await _Containers.EnumerateAsync(BuildQuery(a), ct).ConfigureAwait(false)));

            Reg("pepperx_container_update_tags", "Replace a container's tags.", SchemaContainerTags(), async (a, ct) =>
                Ok(await _Containers.UpdateTagsAsync(a.Container ?? string.Empty, a.Tags ?? new System.Collections.Generic.Dictionary<string, string>(), ct).ConfigureAwait(false)));

            Reg("pepperx_container_set_default_ttl", "Set or clear a container's default object time-to-live, in seconds. Applies to writes made after the change that give no expiry of their own.", SchemaContainerDefaultTtl(), async (a, ct) =>
                Ok(await _Containers.SetDefaultTtlAsync(a.Container ?? string.Empty, a.DefaultTtlSeconds, ct).ConfigureAwait(false)));

            Reg("pepperx_container_set_versioning", "Enable or suspend object versioning on a container. Enabled: every overwrite and delete keeps the previous version (a delete leaves a delete marker), readable and restorable by version ID. Suspended: new writes replace the null version; versions already kept stay. A container that has been versioned can never return to Unversioned. Returns {\"State\"}.", SchemaContainerVersioning(), async (a, ct) =>
                Ok(VersioningStateBody.From(await _Containers.SetVersioningAsync(a.Container ?? string.Empty, ObjectVersions.ParseState(a.State), ct).ConfigureAwait(false))));

            Reg("pepperx_container_set_retention", "Replace a container's version retention: noncurrentVersionExpirationDays (remove noncurrent versions this many days after they became noncurrent, 1 to 36500), newerNoncurrentVersions (always keep this many newest noncurrent versions of each key, 1 to 100), and expiredObjectDeleteMarkerCleanup (remove a delete marker that is the only version left of its key). All three are replaced: an omitted or null number is cleared. Returns the stored values.", SchemaContainerRetention(), async (a, ct) =>
            {
                RetentionBody body = new RetentionBody { NoncurrentVersionExpirationDays = a.NoncurrentVersionExpirationDays, NewerNoncurrentVersions = a.NewerNoncurrentVersions, ExpiredObjectDeleteMarkerCleanup = a.ExpiredObjectDeleteMarkerCleanup };
                return Ok(RetentionBody.From(await _Containers.SetRetentionAsync(a.Container ?? string.Empty, body.ToSettings(), ct).ConfigureAwait(false)));
            });

            Reg("pepperx_container_delete", "Delete a container.", SchemaContainerDelete(), async (a, ct) =>
            {
                await _Containers.DeleteAsync(a.Container ?? string.Empty, a.Force, ct).ConfigureAwait(false);
                return Ok(new { Deleted = true });
            });

            Reg("pepperx_object_write", "Write an object. A string: dataBase64 holds the bytes (any content type, including application/json, stores a string); a string also takes userMetadata (the S3 x-amz-meta-* entries) and the contentDisposition, contentEncoding, contentLanguage, cacheControl, and expiresHeader content headers, which S3 and REST reads return (a structured value refuses them). A structured value (Redis data type): give value, either the whole envelope as pepperx_object_read returns it ({\"Type\":\"Hash\",\"Value\":{\"name\":\"Ada\"}}) or, with valueType, only its inner value ({\"name\":\"Ada\"}); this replaces any value at the key, like Redis SET, and an envelope with no members deletes the key. Value shapes: Hash an object of field to value; List an array of strings; Set an array of strings; SortedSet an array of {\"Member\",\"Score\"}; Stream an array of {\"Id\",\"Fields\":[field,value,...]} (ids increasing). Optional ttlSeconds, expiresUtc, or noExpiry set the expiry; with none, the container's default TTL applies. To change part of a structured value, use pepperx_command (HSET, RPUSH, ZADD, ...).", SchemaObjectWrite(), async (a, ct) =>
            {
                // S07: user metadata and content headers (S06 fields), strings only (D9).
                ObjectAttributes? attributes = ObjectAttributeFields.FromFields(a.UserMetadata, a.ContentDisposition, a.ContentEncoding, a.ContentLanguage, a.CacheControl, a.ExpiresHeader);
                if (a.Value != null)
                {
                    ObjectAttributeFields.RefuseForStructured(attributes, false);
                    DataTypeService dataTypes = RequireDataTypes();
                    ObjectExpiry structuredExpiry = ObjectExpiry.FromRequest(a.TtlSeconds, a.ExpiresUtc, a.NoExpiry);
                    using (MemoryStream es = new MemoryStream(DataTypeService.EnvelopeJson(a.ValueType, a.Value), false))
                    {
                        return Ok(await dataTypes.WriteValueAsync(a.Container ?? string.Empty, ObjectKey(a), es, a.Labels, a.Tags, a.Object, a.NoOverwrite, structuredExpiry, CommandSourceEnum.Mcp, ct).ConfigureAwait(false));
                    }
                }

                byte[] payload = string.IsNullOrEmpty(a.DataBase64) ? Array.Empty<byte>() : Convert.FromBase64String(a.DataBase64);
                ObjectExpiry expiry = ObjectExpiry.FromRequest(a.TtlSeconds, a.ExpiresUtc, a.NoExpiry);
                using (MemoryStream ms = new MemoryStream(payload))
                {
                    // S10.6: the default full-object checksum, as an S3 PutObject and a REST write store it.
                    return Ok(await _Writes.WriteAsync(a.Container ?? string.Empty, ObjectKey(a), ms, a.ContentType, a.Labels, a.Tags, a.Object, a.NoOverwrite, ct, null, expiry, attributes, null, _Writes.DefaultChecksum()).ConfigureAwait(false));
                }
            });

            Reg("pepperx_object_set_expiry", "Set, change, or clear an object's expiry without rewriting it. Give expiresUtc or ttlSeconds to set it, or neither to clear it. A time at or before now expires the object immediately. condition (Always, IfNoExpiry, IfHasExpiry, IfGreater, IfLess) mirrors Redis EXPIRE NX/XX/GT/LT.", SchemaObjectExpiry(), async (a, ct) =>
            {
                ExpiryConditionEnum condition = ExpiryConditionEnum.Always;
                if (!string.IsNullOrEmpty(a.Condition) && !Enum.TryParse(a.Condition, true, out condition))
                    return Err("Unknown condition '" + a.Condition + "'. Use Always, IfNoExpiry, IfHasExpiry, IfGreater, or IfLess.");
                UpdateExpiryRequest req = new UpdateExpiryRequest { ExpiresUtc = a.ExpiresUtc, TtlSeconds = a.TtlSeconds, Condition = condition };
                return Ok(await _Expiry.UpdateAsync(a.Container ?? string.Empty, ObjectKey(a), req, ct).ConfigureAwait(false));
            });

            Reg("pepperx_object_read", "Read an object, or with versionId one version of it (from pepperx_object_versions; a delete marker has no content and is an error). A string returns its bytes as dataBase64 (size-capped) with valueType String, its VersionId, its Etag (the entity tag S3 and REST report), and its FileAttributes (ObjectId, Mode, Uid, Gid, LinkCount, times, ChangeCounter). A structured value (hash, list, set, sorted set, stream) returns valueType and value, its JSON envelope: {\"Type\",\"Encoding\",\"Count\",\"Value\",...}, members in a stable order, Count the total even when paged. Page a large value with offset and count. Encoding Base64 means every string in Value is base64. Send the same envelope back with pepperx_object_write to replace the value.", SchemaObjectRead(), async (a, ct) =>
            {
                string container = a.Container ?? string.Empty;
                string key = ObjectKey(a);
                string? versionId = ObjectVersions.Parse(a.VersionId);
                if (versionId != null)
                {
                    // A structured version (D10, V25) reads as its envelope, exactly as the current value does.
                    if (a.Offset.HasValue && a.Offset.Value < 0) return Err("offset must be zero or greater.");
                    if (a.Count.HasValue && a.Count.Value < 0) return Err("count must be zero or greater.");
                    StructuredValueRead? version = await ObjectVersions.ReadStructuredAsync(_Reads, _DataTypes, container, key, versionId, a.Offset ?? 0, a.Count, CommandSourceEnum.Mcp, ct).ConfigureAwait(false);
                    if (version != null) return StructuredRead(key, version, version.VersionId);
                }
                ObjectReadHandle? opened = versionId != null
                    ? await ObjectVersions.OpenAsync(_Reads, container, key, versionId, null, null, ct).ConfigureAwait(false)
                    : await _Reads.ReadAsync(container, key, null, null, ct).ConfigureAwait(false);
                await using (ObjectReadHandle? handle = opened)
                {
                    if (handle == null) return Err("Object not found.");
                    if (handle.Extent.ValueType != ValueTypeEnum.String)
                    {
                        if (a.Offset.HasValue && a.Offset.Value < 0) return Err("offset must be zero or greater.");
                        if (a.Count.HasValue && a.Count.Value < 0) return Err("count must be zero or greater.");
                        StructuredValueRead? value = await RequireDataTypes().ReadValueAsync(container, key, a.Offset ?? 0, a.Count, CommandSourceEnum.Mcp, ct).ConfigureAwait(false);
                        if (value == null) return Err("Object not found.");
                        if (value.Body == null) return Err("The value changed type during the read; retry.");
                        return StructuredRead(key, value, handle.Extent.VersionId);
                    }
                    if (handle.Extent.SizeBytes > _Settings.MaxInlineBytes) return Err("Object exceeds the MCP inline limit; read it via the REST API.");
                    using (MemoryStream ms = new MemoryStream())
                    {
                        await handle.Payload.CopyToAsync(ms, ct).ConfigureAwait(false);
                        ObjectAttributes? attrs = handle.Extent.Attributes;
                        return Ok(KeyJson.WithKey(new { Key = KeyJson.Text(handle.Extent.Key), ExtentId = handle.Extent.Id, handle.Extent.SizeBytes, handle.Extent.Sha256, handle.Extent.ContentType, ValueType = ValueTypeEnum.String.ToString(), handle.Extent.Version, handle.Extent.VersionId, UserMetadata = attrs?.UserMetadata, ContentDisposition = attrs?.ContentDisposition, ContentEncoding = attrs?.ContentEncoding, ContentLanguage = attrs?.ContentLanguage, CacheControl = attrs?.CacheControl, ExpiresHeader = attrs?.ExpiresHeader, Etag = S3.S3ProtocolHandler.ResolveEtag(handle.Extent.Etag, handle.Extent.Md5, handle.Extent.Sha256), FileAttributes = PepperX.Core.Models.FileAttributes.From(handle.Extent), DataBase64 = Convert.ToBase64String(ms.ToArray()) }, handle.Extent.Key));
                    }
                }
            });

            Reg("pepperx_object_read_metadata", "Read an object's metadata (labels, tags, content type, size, expiry, VersionId, IsLatest, IsDeleteMarker, and when set UserMetadata, ContentDisposition, ContentEncoding, ContentLanguage, CacheControl, ExpiresHeader, ChecksumAlgorithm, ChecksumValue, ChecksumType, and PartCount, and for a string its FileAttributes), or with versionId the metadata of that version or delete marker.", SchemaObjectVersioned("Version to describe, from pepperx_object_versions, or null for the null version. Omit for the current version."), async (a, ct) =>
            {
                string? versionId = ObjectVersions.Parse(a.VersionId);
                ObjectMetadata? meta = versionId != null
                    ? await ObjectVersions.MetadataAsync(_Reads, a.Container ?? string.Empty, ObjectKey(a), versionId, ct).ConfigureAwait(false)
                    : await _Reads.ReadMetadataAsync(a.Container ?? string.Empty, ObjectKey(a), ct).ConfigureAwait(false);
                return meta == null ? Err("Object not found.") : Ok(meta);
            });

            Reg("pepperx_object_update_metadata", "Update an object's metadata, or with versionId the metadata of one version. A noncurrent version takes labels and tags only; a delete marker has no metadata (an error).", SchemaObjectMetadata(), async (a, ct) =>
                Ok(await ObjectVersions.UpdateMetadataAsync(_Reads, _Writes, a.Container ?? string.Empty, ObjectKey(a), new UpdateMetadataRequest { Labels = a.Labels, Tags = a.Tags, Object = a.Object, FileAttributes = a.FileAttributes }, ObjectVersions.Parse(a.VersionId), ct).ConfigureAwait(false)));

            Reg("pepperx_object_delete", "Delete an object. In a versioned container this leaves a delete marker and keeps the previous version (restore it with pepperx_object_restore_version). With versionId it permanently removes that version or delete marker; removing the latest delete marker undeletes the key. Returns Deleted, VersionId (the marker created or the version removed), IsDeleteMarker, DeleteMarkerCreated, DeleteMarkerVersionId, and PromotedVersionId.", SchemaObjectVersioned("Version or delete marker to remove permanently, from pepperx_object_versions, or null for the null version. Omit to delete the current version."), async (a, ct) =>
            {
                string key = ObjectKey(a);
                string? versionId = ObjectVersions.Parse(a.VersionId);
                ObjectDeleteResult result = versionId != null
                    ? await _Deletes.DeleteVersionAsync(a.Container ?? string.Empty, key, versionId, ct).ConfigureAwait(false)
                    : await _Deletes.DeleteWithResultAsync(a.Container ?? string.Empty, key, ct).ConfigureAwait(false);
                if (result.Deleted) return Ok(result);
                return versionId != null ? Err("NoSuchVersion: " + VersionNotReadableException.Unknown(key, versionId).Message) : Err("Object not found.");
            });

            Reg("pepperx_object_versions", "List object versions and delete markers in a container (S3 ListObjectVersions), in key order and newest first within a key, with VersionId, IsLatest, IsDeleteMarker, SizeBytes, Etag, CreatedUtc, and NoncurrentSinceUtc. Give key for one key's history, or prefix and delimiter for a folder. An unversioned container lists each current object as its only version, null. When IsTruncated is true, call again with keyMarker and versionIdMarker set to NextKeyMarker and NextVersionIdMarker.", SchemaObjectVersions(), async (a, ct) =>
            {
                string? onlyKey = RequestKeys.Resolve(a.Key, a.KeyBase64);
                VersionListRequest list = new VersionListRequest { Prefix = a.Prefix, Delimiter = a.Delimiter, KeyMarker = a.KeyMarker, VersionIdMarker = a.VersionIdMarker, MaxResults = a.MaxResults };
                if (onlyKey != null)
                {
                    if (onlyKey.Length == 0) throw new ArgumentException(ObjectWriteService.EmptyKeyMessage);
                    list.Prefix = onlyKey;
                    list.Delimiter = null;
                }
                ObjectVersionEnumerationResult page = await _Reads.EnumerateVersionsAsync(a.Container ?? string.Empty, list.ToQuery(), ct).ConfigureAwait(false);
                return Ok(ObjectVersions.ToPage(page, onlyKey));
            });

            Reg("pepperx_object_restore_version", "Restore an older version of an object: copy version versionId (from pepperx_object_versions) to a new current version, undoing an overwrite or a delete. The older version stays. Returns Key, SourceVersionId, and VersionId (the new current version).", SchemaObjectRestoreVersion(), async (a, ct) =>
            {
                string container = a.Container ?? string.Empty;
                string key = ObjectKey(a);
                string? versionId = ObjectVersions.Parse(a.VersionId);
                if (versionId == null) return Err("versionId is required: the version to restore, or null for the null version.");
                ObjectMetadata source = await ObjectVersions.MetadataAsync(_Reads, container, key, versionId, ct).ConfigureAwait(false);
                if (source.IsDeleteMarker) throw VersionNotReadableException.Marker(key, versionId);
                string restored = await _Writes.RestoreVersionAsync(container, key, versionId, ct).ConfigureAwait(false);
                return Ok(RestoreVersionResult.Create(key, versionId, restored));
            });

            Reg("pepperx_object_exists", "Check object existence.", SchemaObject(), async (a, ct) =>
                Ok(new { Exists = await _Reads.ExistsAsync(a.Container ?? string.Empty, ObjectKey(a), ct).ConfigureAwait(false) }));

            Reg("pepperx_object_enumerate", "Search objects in a container by labels, tags, and prefix.", SchemaObjectEnumerate(), async (a, ct) =>
                Ok(await _Search.EnumerateContainerAsync(a.Container ?? string.Empty, BuildQuery(a), ct).ConfigureAwait(false)));

            Reg("pepperx_search", "Search objects across containers.", SchemaSearch(), async (a, ct) =>
                Ok(await _Search.SearchAllAsync(BuildQuery(a), ct).ConfigureAwait(false)));

            if (_DataTypes != null)
            {
                string mode = _DataTypes.Engine.Mode == ServerModeEnum.Memory
                    ? "This node runs in Memory mode: data lives in process memory, is not persisted, and a write can fail with InsufficientStorage when the memory limit is reached."
                    : "This node runs in Durable mode: every committed command is persisted in PostgreSQL and visible on every node.";

                Reg("pepperx_command", "Run one Redis data-type command against one key, atomically, and get its reply as JSON. PepperX stores native Redis types (strings, hashes, lists, sets, sorted sets, streams, geospatial indexes, HyperLogLog, bitmaps) and runs the same commands Redis does, for example HSET, HGETALL, HINCRBY, LPUSH, LRANGE, SADD, SMEMBERS, ZADD, ZRANGE, XADD, XRANGE, INCR, GET, SET, EXPIRE, TTL, TYPE, DEL. Give the key in key and the remaining arguments in arguments, in Redis order (for HSET user:1 name Ada: key \"user:1\", command \"HSET\", arguments [\"name\",\"Ada\"]). Extra keys of multi-key commands (SMOVE, LMOVE, RENAME, ZUNIONSTORE) are arguments in the same container. Keyless commands (KEYS, SCAN, DBSIZE, FT.*, TS.MRANGE) omit key. Replies: strings, numbers, null, arrays, and objects (maps); a Redis error is returned as an error with the Redis text, for example WRONGTYPE. Blocking (BLPOP), pub/sub, connection, and MULTI/EXEC commands are refused; use pepperx_transaction for atomic groups. Lua scripts (EVAL, FCALL) are refused unless the administrator of the node allows them for MCP. The container is created if it does not exist. " + mode, SchemaCommand(), async (a, ct) =>
                {
                    CommandRequest request = new CommandRequest { Key = a.Key, KeyBase64 = a.KeyBase64, Command = a.Command, Arguments = a.Arguments, ArgumentEncoding = a.ArgumentEncoding };
                    using (CommandJson reply = await _DataTypes.ExecuteJsonAsync(a.Container ?? string.Empty, request, CommandSourceEnum.Mcp, ct).ConfigureAwait(false))
                    {
                        return Ok(DataTypeService.ToElement(reply.Json));
                    }
                });

                Reg("pepperx_transaction", "Run several Redis data-type commands (on strings, hashes, lists, sets, sorted sets, streams, and the other native Redis types) atomically and isolated, like MULTI/EXEC: no other client sees a partial result. Each entry of commands has key, command, and arguments as in pepperx_command. With watch ([{\"key\",\"version\"}], the version from pepperx_object_read or pepperx_object_read_metadata, 0 for a key that did not exist), the commands run only if no watched key changed; otherwise executed is false and nothing ran, so read again and retry. A command's runtime error (for example WRONGTYPE) is returned in its place and the others still run, as in Redis; a command that does not parse cancels the whole transaction (EXECABORT). The container is created if it does not exist. " + mode, SchemaTransaction(), async (a, ct) =>
                {
                    TransactionRequest request = new TransactionRequest { Watch = a.Watch, Commands = a.Commands };
                    using (CommandJson result = await _DataTypes.TransactionJsonAsync(a.Container ?? string.Empty, request, CommandSourceEnum.Mcp, ct).ConfigureAwait(false))
                    {
                        return Ok(DataTypeService.ToElement(result.Json));
                    }
                });
            }

            Reg("pepperx_stats", "Aggregate statistics of this node: mode (Durable, where everything persists in PostgreSQL and extent files and is shared by every node; or Memory, where data lives only in this process and is lost when it stops), container, object, and byte totals, keysByType (keys per Redis data type), the memory section in Memory mode, the snapshot section in Durable mode, backups, storage and database size, and nodes.", SchemaNoArgs(), async (a, ct) =>
                Ok(await _Statistics.GetAsync(ct).ConfigureAwait(false)));

            Reg("pepperx_nodes", "List cluster nodes.", SchemaNoArgs(), async (a, ct) =>
                Ok(await _Statistics.GetNodesAsync(ct).ConfigureAwait(false)));
        }

        private void RegisterMemoryTools()
        {
            // M14-03: the memory surface. A Durable node answers the reports with applicable false (it has no
            // memory limit) and refuses an update with NotSupportedInMode.
            Reg("pepperx_memory_stats", "Memory report of this node. In Memory mode (data held only in process memory, lost when the process stops) it returns the memory limit (maxMemoryBytes), accounted bytes in use (usedBytes), the process working set, the eviction policy (Redis names: noeviction refuses writes at the limit with InsufficientStorage; allkeys-lru, allkeys-lfu, allkeys-random, volatile-lru, volatile-lfu, volatile-random, volatile-ttl evict keys to make room), keys and bytes by data type, per-container usage, and the eviction, expiry, out-of-memory, and keyspace hit and miss counters. In Durable mode applicable is false: Durable nodes keep data on disk and in PostgreSQL and have no memory limit.", SchemaNoArgs(), async (a, ct) =>
                Ok(RequireMemory().GetMemory()));

            Reg("pepperx_memory_top_keys", "The largest keys of a Memory-mode node by the memory they use (what Redis MEMORY USAGE reports), largest first, with data type, member count, expiry, and idle seconds. Use it to find what fills memory before raising the limit or changing the eviction policy. In Durable mode applicable is false and keys is empty.", Schema(new
            {
                count = Prop("integer", "Keys to return, 1 to 1000. Defaults to 20."),
                container = Prop("string", "Only keys of this container."),
                valueType = Prop("string", "Only keys of this data type: String, Hash, List, Set, SortedSet, Stream, Json, TimeSeries, VectorSet, BloomFilter, CuckooFilter, CountMinSketch, TopK, TDigest.")
            }), async (a, ct) =>
            {
                ValueTypeEnum? type = null;
                if (!string.IsNullOrEmpty(a.ValueType))
                {
                    ValueTypeEnum parsed;
                    if (!Enum.TryParse(a.ValueType, true, out parsed) || !Enum.IsDefined(parsed)) return Err("valueType '" + a.ValueType + "' is not a data type.");
                    type = parsed;
                }
                long? count = a.Count;
                if (count.HasValue && (count.Value < 1 || count.Value > 1000)) return Err("count must be from 1 to 1000.");
                return Ok(RequireMemory().GetTopKeys(count.HasValue ? (int)count.Value : null, a.Container, type));
            });

            Reg("pepperx_memory_update", "Change the memory limit, eviction policy, or eviction sampling of a Memory-mode node at once (like Redis CONFIG SET maxmemory and maxmemory-policy) and save it to the settings file. Lowering the limit evicts keys in the background under an evicting policy, or refuses growth under noeviction. Returns the memory report after the change. Refused in Durable mode.", Schema(new
            {
                maxMemoryBytes = Prop("integer", "Memory limit in bytes: 0 for 75% of available memory, or 16 MiB to 1 TiB."),
                evictionPolicy = Prop("string", "noeviction, allkeys-lru, allkeys-lfu, allkeys-random, volatile-lru, volatile-lfu, volatile-random, or volatile-ttl."),
                evictionSampleSize = Prop("integer", "Keys sampled per eviction, 1 to 64 (Redis maxmemory-samples).")
            }), async (a, ct) =>
                Ok(RequireMemory().Update(new MemoryUpdateRequest { MaxMemoryBytes = a.MaxMemoryBytes, EvictionPolicy = a.EvictionPolicy, EvictionSampleSize = a.EvictionSampleSize })));
        }

        private void RegisterAnalyticsTool()
        {
            // M25-08: one read-only tool over every analytics view; the result is the REST body of the view
            // (PascalCase). No reset tool.
            string description = "Request analytics of this PepperX cluster, built from per-minute rollups of every request on every protocol (REST, S3, RESP per command, WebSockets, MCP over HTTP and TCP). "
                + "Pick a view: series (requests, errors, latency, or throughput over time; metric, groupBy, top), breakdown (one row per protocol, operation, container, node, statusClass, statusCode, client, errorKind, or scriptCommand with counts, error rate 0 to 1, share percent 0 to 100, bytes, and latency percentiles; orderBy count, errors, errorRate, p99, or bytes; limit), "
                + "histogram (distribution of ttfb, total, requestBytes, or responseBytes), gauges (sampled values such as Connections, MultipartUploadsActive, ContainerBytes, KeysByType, DiskFreeBytes, MemoryUsedBytes, KeyspaceHits; groupBy protocol, container, node, or valueType; capacity gauges carry a growth projection), "
                + "live (connections, RESP clients, open multipart uploads, capacity now; maxUploads), slowRequests (requests slower than Analytics.SlowRequestThresholdMs, newest first), topKeys (most accessed keys per container, sampled), and catalog (protocols, operations seen, containers, nodes, tiers, settings). "
                + "Ranges: hour (1-minute buckets), day (15-minute), week (hour), month (6-hour); or fromUtc and toUtc (ISO 8601) with an optional bucketMinutes of 1, 15, 60, or 360. "
                + "Time to first byte means: REST and S3, status line and headers written; RESP and WebSockets, the reply ready to send; MCP, the tool handler finished (MCP total time and sizes are not observable separately). Blocking RESP commands are left out of latency percentiles unless excludeBlocking is false. "
                + "Keys appear only while Analytics.CaptureKeys is on, as Key, with KeyBase64 when the key is not valid UTF-8.";
            object schema = Schema(new
            {
                view = Prop("string", "series, breakdown, histogram, gauges, live, slowRequests, topKeys, or catalog."),
                range = Prop("string", "hour, day, week, or month. Defaults to day. Not with fromUtc and toUtc."),
                fromUtc = Prop("string", "Window start, ISO 8601."),
                toUtc = Prop("string", "Window end, ISO 8601."),
                bucketMinutes = Prop("integer", "Bucket width: 1, 15, 60, or 360."),
                metric = Prop("string", "series: requests, errors, latency, or throughput. gauges: gauge names, comma-separated (for example Connections,ConnectionsPeak)."),
                measure = Prop("string", "histogram: ttfb, total, requestBytes, or responseBytes."),
                latency = Prop("string", "series latency: total (default) or ttfb."),
                protocol = Prop("string", "Rest, S3, Resp, Websocket, McpHttp, McpTcp, Nfs, Smb; comma-separated."),
                operation = Prop("string", "Operation names, comma-separated (GET /v1.0/containers/{container}/object, ObjectRead, GET, HSET)."),
                container = Prop("string", "Container name."),
                containers = StringArray("Only these containers, at most 1000 names; names that match no container are skipped. Applies to series, breakdown, histogram, gauges (per-container gauges), slowRequests, topKeys, live (multipart uploads), and catalog (container list)."),
                node = Prop("string", "Node id."),
                statusClass = Prop("string", "Success, ClientError, or ServerError."),
                excludeStatus = Prop("string", "Status codes to leave out, comma-separated (for example 404)."),
                groupBy = Prop("string", "none, protocol, operation, container, node, statusClass, commandFamily, statusCode, client, errorKind, scriptCommand, or (gauges) valueType."),
                orderBy = Prop("string", "breakdown order: count, errors, errorRate, p99, or bytes."),
                top = Prop("integer", "series groups shown before the rest merge into (other), 1 to 50. Defaults to 8."),
                limit = Prop("integer", "Rows of breakdown, slowRequests, and topKeys, 1 to 1000."),
                excludeBlocking = Prop("boolean", "Leave blocking RESP commands out of latency percentiles. Defaults to true."),
                maxUploads = Prop("integer", "live: uploads listed, 1 to 100. Defaults to 20.")
            }, "view");
            _Http?.RegisterTool("pepperx_analytics", description, schema, WrapAnalytics());
            _Tcp?.RegisterTool("pepperx_analytics", description, schema, WrapAnalytics());
        }

        private Func<RpcParameters?, CancellationToken, Task<object>> WrapAnalytics()
        {
            return async (RpcParameters? input, CancellationToken ct) =>
            {
                long startTs = Stopwatch.GetTimestamp();
                bool ok = true;
                try
                {
                    AnalyticsHost analytics = _Analytics ?? throw new PepperXException(ApiErrorEnum.NotImplemented, 501, "Analytics is not available on this node.");
                    object? body = null;
                    if (input != null && input.HasValue && !String.IsNullOrEmpty(input.RawJson))
                    {
                        using (JsonDocument doc = JsonDocument.Parse(input.RawJson))
                        {
                            body = doc.RootElement.Clone();
                        }
                    }
                    return Ok(await analytics.Query.QueryAsync(AnalyticsArguments.ToQuery(body), ct).ConfigureAwait(false));
                }
                catch (Exception ex)
                {
                    ok = false;
                    return Err(ex is PepperXException typed ? typed.ErrorType + ": " + Rest.RouteHelpers.MessageOf(typed) : ex is ArgumentException ? "BadRequest: " + ex.Message : ex.Message);
                }
                finally
                {
                    PepperXTelemetry.RecordMcp("pepperx_analytics", "any", Stopwatch.GetElapsedTime(startTs).TotalSeconds, ok);
                }
            };
        }

        private MemoryAdminService RequireMemory()
        {
            if (Memory == null) throw new PepperXException(ApiErrorEnum.NotImplemented, 501, "The memory surface is not available on this node.");
            return Memory;
        }

        private void RegisterStorageTools()
        {
            Reg("pepperx_storage_health", "Answer whether stored data is safe right now. Status is Healthy, Degraded (a copy is missing, but everything is readable and can lose another), AtRisk (some data has no spare copy left), or Unavailable (some data cannot be read). Summary explains it in a sentence; quote it. Also returns storage nodes by health, extents by protection, repair progress and when repair starts, scrub, OrphanShards (files without a database row; after a database restore they may be data, so never advise purging them before a rehydrate), and capacity. Extents.SingleCopy counts data kept as one copy by policy: it is lost if its disk is lost, even when Status is Healthy. In Memory mode all data is lost when the node stops.", SchemaNoArgs(), async (a, ct) =>
                Ok(await RequireStorage().Health.ReadAsync(ct).ConfigureAwait(false)));

            Reg("pepperx_cluster", "List the cluster's members: controllers (which serve clients) and storage nodes (which hold object bytes), with version, liveness, failure domain, state, capacity, and last error. Use it to find which storage node is down or draining.", Schema(new
            {
                role = EnumProp<NodeRoleEnum>("Only members with this role. Omit for both."),
                maxResults = Prop("integer", "Maximum results to return (1-1000). Defaults to 100."),
                skip = Prop("integer", "Records to skip. Not with continuationToken."),
                continuationToken = Prop("string", "ContinuationToken from the previous page, to fetch the next one.")
            }), async (a, ct) =>
                Ok(await RequireStorage().Topology.EnumerateMembersAsync(Page(a, new ClusterQuery { Role = ParseEnum<NodeRoleEnum>("role", a.Role) }), ct).ConfigureAwait(false)));

            Reg("pepperx_storage_policy_list", "List protection policies: replication (Copies) or erasure coding (DataShards, ParityShards), the failure domain they spread over, whether the cluster can satisfy them, and how many containers use them. One has IsDefault true.", Schema(new
            {
                maxResults = Prop("integer", "Maximum results to return (1-1000). Defaults to 100."),
                skip = Prop("integer", "Records to skip. Not with continuationToken."),
                continuationToken = Prop("string", "ContinuationToken from the previous page, to fetch the next one.")
            }), async (a, ct) =>
                Ok(await RequireStorage().Policies.EnumerateAsync(Page(a, new ProtectionPolicyQuery()), ct).ConfigureAwait(false)));

            Reg("pepperx_storage_job_list", "List storage background jobs, newest first, with Progress from 0 to 100: repair, drain, re-protection, rebalance, and orphan purges. Use it after pepperx_storage_health reports Degraded or AtRisk to see whether repair is moving.", Schema(new
            {
                kind = EnumProp<StorageJobKindEnum>("Only jobs of this kind."),
                state = EnumProp<StorageJobStateEnum>("Only jobs in this state."),
                maxResults = Prop("integer", "Maximum results to return (1-1000). Defaults to 100."),
                skip = Prop("integer", "Records to skip. Not with continuationToken."),
                continuationToken = Prop("string", "ContinuationToken from the previous page, to fetch the next one.")
            }), async (a, ct) =>
                Ok(await RequireStorage().Jobs.EnumerateAsync(Page(a, new StorageJobQuery { Kind = ParseEnum<StorageJobKindEnum>("kind", a.Kind), State = ParseEnum<StorageJobStateEnum>("state", a.State) }), ct).ConfigureAwait(false)));

            Reg("pepperx_job_list", "List background jobs of every kind, newest first: backups, restores, clones, container and snapshot deletes, folder renames, sweeps, compaction, cleanup and retention passes, and the data protection kinds. pepperx_job_kinds lists them all. Progress is UnitsDone of UnitsTotal in Unit. A Failed job stopped after repeated errors (Error and ErrorCode say why) and needs pepperx_job_retry. Finished jobs are kept for Jobs.RetentionHours.", Schema(new
            {
                kind = Prop("string", "Only jobs of this kind (pepperx_job_kinds lists them)."),
                state = EnumProp<JobStateEnum>("Only jobs in this state."),
                container = Prop("string", "Only jobs of this container (its name)."),
                parentJobId = Prop("string", "Only the jobs that this job started."),
                scheduleId = Prop("string", "Only the jobs that this schedule enqueued."),
                maxResults = Prop("integer", "Maximum results to return (1-1000). Defaults to 100."),
                skip = Prop("integer", "Records to skip. Not with continuationToken."),
                continuationToken = Prop("string", "ContinuationToken from the previous page, to fetch the next one.")
            }), async (a, ct) =>
                Ok(await RequireStorage().JobAdmin.EnumerateAsync(Page(a, new JobQuery { Kind = String.IsNullOrEmpty(a.Kind) ? null : a.Kind, State = ParseEnum<JobStateEnum>("state", a.State), Container = String.IsNullOrEmpty(a.Container) ? null : a.Container, ParentJobId = String.IsNullOrEmpty(a.ParentJobId) ? null : a.ParentJobId, ScheduleId = String.IsNullOrEmpty(a.ScheduleId) ? null : a.ScheduleId }), ct).ConfigureAwait(false)));

            Reg("pepperx_job_get", "Read one background job: its state, progress (UnitsDone of UnitsTotal in Unit, bytes), payload, lease owner and epoch, attempts, and last error. Cancellable says whether pepperx_job_cancel applies now.", Schema(new
            {
                id = Prop("string", "Job identifier (job_...).")
            }, "id"), async (a, ct) =>
                Ok(await RequireStorage().JobAdmin.ReadAsync(RequireNonEmptyArg(a.Id, "id"), ct).ConfigureAwait(false)));

            Reg("pepperx_job_cancel", "Cancel a background job whose kind allows it. Some kinds cannot be cancelled (Rename, BackupDelete, and others: pepperx_job_kinds says which), because that would leave their work half done; they answer Conflict. A Completed or Cancelled job answers Conflict too.", Schema(new
            {
                id = Prop("string", "Job identifier (job_...).")
            }, "id"), async (a, ct) =>
                Ok(await RequireStorage().JobAdmin.CancelAsync(RequireNonEmptyArg(a.Id, "id"), ct).ConfigureAwait(false)));

            Reg("pepperx_job_retry", "Queue a Failed background job again, from the last step it committed. A Queued or Running job answers Conflict: it goes on by itself.", Schema(new
            {
                id = Prop("string", "Job identifier (job_...).")
            }, "id"), async (a, ct) =>
                Ok(await RequireStorage().JobAdmin.RetryAsync(RequireNonEmptyArg(a.Id, "id"), ct).ConfigureAwait(false)));

            Reg("pepperx_job_summary", "Open background jobs at a glance: per kind the Queued, Running, and Failed counts, LagSeconds (the age of the oldest open job), and UnitsPerSecond; then Pending, Failed, and the largest lag over every kind.", SchemaNoArgs(), async (a, ct) =>
                Ok(await RequireStorage().JobAdmin.SummaryAsync(ct).ConfigureAwait(false)));

            Reg("pepperx_job_kinds", "List the background job kinds: what each does, the unit its progress counts, whether its jobs can be cancelled or retried, and how many run at once on a controller.", SchemaNoArgs(), (a, ct) =>
                Task.FromResult(Ok(RequireStorage().JobAdmin.ListKinds())));

            Reg("pepperx_job_schedule_list", "List the job schedules: recurring work (such as expiry-sweep) that enqueues an ordinary job once for the cluster, on an interval or a cron expression, with Enabled, the next and last run, the last result, and the counters Runs, Failures, and Skipped.", SchemaNoArgs(), async (a, ct) =>
                Ok(await RequireStorage().JobAdmin.ListSchedulesAsync(ct).ConfigureAwait(false)));

            Reg("pepperx_job_schedule_update", "Change a job schedule for the whole cluster: enabled, intervalSeconds or cron (not both), or reset alone to return it to its defaults. Returns the schedule after the change.", Schema(new
            {
                schedule = Prop("string", "Schedule identifier (jsc_...) or name, such as expiry-sweep."),
                enabled = Prop("boolean", "Turn the schedule on or off."),
                intervalSeconds = Prop("integer", "Run every this many seconds (1-2592000). Not with cron."),
                cron = Prop("string", "Five-field cron expression (minute hour day-of-month month day-of-week), in UTC. Not with intervalSeconds."),
                reset = Prop("boolean", "Return the schedule to its defaults. Alone.")
            }, "schedule"), async (a, ct) =>
                Ok(await RequireStorage().JobAdmin.UpdateScheduleAsync(RequireNonEmptyArg(a.Schedule, "schedule"), new JobScheduleUpdateRequest { Enabled = a.Enabled, IntervalSeconds = a.IntervalSeconds, Cron = a.Cron, Reset = a.Reset }, ct).ConfigureAwait(false)));

            Reg("pepperx_job_schedule_run", "Enqueue a job schedule's job now, outside its timing. Returns the job (its ScheduleId names the schedule); when the schedule's last job is still open, that job is returned instead of a second one.", Schema(new
            {
                schedule = Prop("string", "Schedule identifier (jsc_...) or name, such as expiry-sweep.")
            }, "schedule"), async (a, ct) =>
                Ok(await RequireStorage().JobAdmin.RunScheduleNowAsync(RequireNonEmptyArg(a.Schedule, "schedule"), ct).ConfigureAwait(false)));

            Reg("pepperx_liveness_list", "List the in-process loops of this controller (jobs.scheduler, jobs.monitor, files.handle-lease) with State (Healthy, Degraded, Stalled, Stopped), the last tick, seconds since it, ticks, failures, and the last error. Use it when jobs or schedules seem not to move.", SchemaNoArgs(), (a, ct) =>
                Task.FromResult(Ok(RequireStorage().JobAdmin.ListLiveness())));
        }

        private StorageAdminServices RequireStorage()
        {
            return Storage ?? throw new PepperXException(ApiErrorEnum.NotImplemented, 501, "Storage administration is not wired on this listener.");
        }

        private static T Page<T>(McpToolArgs args, T query) where T : EnumerationQuery
        {
            query.MaxResults = args.MaxResults ?? query.MaxResults;
            query.Skip = args.Skip ?? 0;
            query.ContinuationToken = args.ContinuationToken;
            return query;
        }

        private static T? ParseEnum<T>(string name, string? value) where T : struct, Enum
        {
            if (String.IsNullOrEmpty(value)) return null;
            if (!Char.IsLetter(value[0]) || !Enum.TryParse(value, true, out T parsed)) throw new ArgumentException(name + " must be one of " + String.Join(", ", Enum.GetNames<T>()) + ".");
            return parsed;
        }

        private static string RequireNonEmptyArg(string? value, string name)
        {
            if (String.IsNullOrEmpty(value)) throw new ArgumentException(name + " is required.");
            return value;
        }

        private static object EnumProp<T>(string description) where T : struct, Enum
        {
            return new { type = "string", @enum = Enum.GetNames<T>(), description };
        }

        private void RegisterBackupTools()
        {
            // Backups (D37). Durable mode only: a Memory-mode node answers each with a NotSupportedInMode error.
            Reg("pepperx_backup_create", "Take a backup of one container (container) or of the whole node. No payload is copied: the backup references every object's extents at one point in time. Waits for completion and returns the backup.", Schema(new
            {
                name = Prop("string", "Backup name. Defaults to the backup identifier."),
                container = Prop("string", "Container to back up. Omit for the whole node."),
                retentionDays = Prop("integer", "Days to keep the backup; 0 keeps it until deleted. Defaults to the node's Backups.RetentionDays."),
                includeVersions = Prop("boolean", "Keep every version and delete marker of a versioned container, not only its current objects. Defaults to false.")
            }), async (a, ct) =>
                Ok(await RequireBackups().CreateAsync(new BackupCreateRequest { Name = a.Name, Container = a.Container, RetentionDays = a.RetentionDays, IncludeVersions = a.IncludeVersions }, ct).ConfigureAwait(false)));

            Reg("pepperx_backup_list", "List backups, newest first.", Schema(new
            {
                container = Prop("string", "Only backups of this container."),
                containers = StringArray("Only backups of these containers, at most 1000 names."),
                maxResults = Prop("integer", "Maximum results to return (1-1000). Defaults to 100."),
                continuationToken = Prop("string", "ContinuationToken from the previous page, to fetch the next one.")
            }), async (a, ct) =>
            {
                int max = a.MaxResults ?? 100;
                if (max < 1 || max > 1000) return Err("maxResults must be from 1 to 1000.");
                return Ok(await RequireBackups().ListAsync(max, a.ContinuationToken, a.Container, a.Containers, ct).ConfigureAwait(false));
            });

            Reg("pepperx_backup_read", "Read a backup, with its state and progress.", Schema(new
            {
                backupId = Prop("string", "Backup identifier.")
            }, "backupId"), async (a, ct) =>
                Ok(await RequireBackups().ReadAsync(a.BackupId ?? string.Empty, ct).ConfigureAwait(false)));

            Reg("pepperx_backup_delete", "Delete a backup. Extents only it kept are reclaimed.", Schema(new
            {
                backupId = Prop("string", "Backup identifier.")
            }, "backupId"), async (a, ct) =>
            {
                await RequireBackups().DeleteAsync(a.BackupId ?? string.Empty, ct).ConfigureAwait(false);
                return Ok(new { Deleted = true });
            });

            Reg("pepperx_backup_restore", "Restore a backup into its original containers, or into targetContainer (created when missing). Restored objects share the backup's extents; no payload is copied.", Schema(new
            {
                backupId = Prop("string", "Backup identifier."),
                targetContainer = Prop("string", "Container to restore into. Omit to restore into the original containers."),
                sourceContainer = Prop("string", "For a whole-node backup, restore only this container."),
                clearTarget = Prop("boolean", "Delete every object in each restored container first. Defaults to false.")
            }, "backupId"), async (a, ct) =>
                Ok(await RequireBackups().RestoreAsync(a.BackupId ?? string.Empty, new BackupRestoreRequest { TargetContainer = a.TargetContainer, SourceContainer = a.SourceContainer, ClearTarget = a.ClearTarget }, ct).ConfigureAwait(false)));
        }

        private BackupService RequireBackups()
        {
            if (Backups == null) throw new PepperXException(ApiErrorEnum.NotImplemented, 501, "Backups are not wired on this listener.");
            return Backups;
        }

        private void RegisterSnapshotTools()
        {
            // Snapshots (SN4.3): take, list, read, delete, and restore from them (delete and restore as the backup tools
            // have them); clones; space, lineage, and schedule reads. Rollback and schedule changes are REST operations.
            Reg("pepperx_snapshot_create", "Take a snapshot of a container: a read-only view of every object, version, and delete marker at one instant, held by reference (no payload is copied). Returns the ready snapshot.", Schema(new
            {
                container = Prop("string", "Container to snapshot."),
                name = Prop("string", "Snapshot name: 1 to 128 letters, digits, '.', '_', or '-', unique in the container. Defaults to snap-<time>."),
                description = Prop("string", "Free text."),
                retentionDays = Prop("integer", "Days to keep the snapshot. Omit (and omit expiresUtc) to keep it until deleted."),
                expiresUtc = Prop("string", "Absolute UTC time the snapshot expires (ISO 8601). Not with retentionDays.")
            }, "container"), async (a, ct) =>
                Ok(await RequireSnapshots().CreateAsync(a.Container ?? string.Empty, new SnapshotCreateRequest { Name = a.Name, Description = a.Description, RetentionDays = a.RetentionDays, ExpiresUtc = a.ExpiresUtc }, ct).ConfigureAwait(false)));

            Reg("pepperx_snapshot_list", "List snapshots, newest first: of one container (container), of several (containers), or of every container.", Schema(new
            {
                container = Prop("string", "Only snapshots of the container with this name, including one deleted since."),
                containers = StringArray("Only snapshots of these containers, at most 1000 names."),
                kind = EnumProp<SnapshotKindEnum>("Only snapshots of this kind."),
                maxResults = Prop("integer", "Maximum results to return (1-1000). Defaults to 100."),
                continuationToken = Prop("string", "ContinuationToken from the previous page, to fetch the next one.")
            }), async (a, ct) =>
            {
                int max = a.MaxResults ?? 100;
                if (max < 1 || max > 1000) return Err("maxResults must be from 1 to 1000.");
                SnapshotListRequest list = new SnapshotListRequest { MaxResults = max, ContinuationToken = a.ContinuationToken, Kind = ParseEnum<SnapshotKindEnum>("kind", a.Kind) };
                return Ok(await RequireSnapshots().ListAsync(String.IsNullOrEmpty(a.Container) ? null : a.Container, list, a.Containers, ct).ConfigureAwait(false));
            });

            Reg("pepperx_snapshot_read", "Read a snapshot: state, instant (AsOfUtc), object and version counts, expiry, and exclusive bytes.", Schema(new
            {
                container = Prop("string", "Container the snapshot was taken of."),
                snapshot = Prop("string", "Snapshot name or identifier (snp_...).")
            }, "container", "snapshot"), async (a, ct) =>
                Ok(await RequireSnapshots().ReadAsync(a.Container ?? string.Empty, a.Snapshot ?? string.Empty, ct).ConfigureAwait(false)));

            Reg("pepperx_snapshot_object_list", "List a snapshot's objects in key order, as records (key, size, value type, labels, tags, version).", Schema(new
            {
                container = Prop("string", "Container the snapshot was taken of."),
                snapshot = Prop("string", "Snapshot name or identifier (snp_...)."),
                prefix = Prop("string", "Only keys with this prefix."),
                includeVersions = Prop("boolean", "List noncurrent versions and delete markers too. Defaults to false."),
                maxResults = Prop("integer", "Maximum results to return (1-1000). Defaults to 100."),
                continuationToken = Prop("string", "ContinuationToken from the previous page, to fetch the next one.")
            }, "container", "snapshot"), async (a, ct) =>
            {
                int max = a.MaxResults ?? 100;
                if (max < 1 || max > 1000) return Err("maxResults must be from 1 to 1000.");
                SnapshotObjectListRequest list = new SnapshotObjectListRequest { MaxResults = max, ContinuationToken = a.ContinuationToken, Prefix = a.Prefix, IncludeVersions = a.IncludeVersions };
                return Ok(await RequireSnapshots().ListObjectsAsync(a.Container ?? string.Empty, a.Snapshot ?? string.Empty, list, ct).ConfigureAwait(false));
            });

            Reg("pepperx_snapshot_object_read", "Read an object as a snapshot holds it, or with versionId one of its versions. A string returns dataBase64 (size-capped); a structured value its JSON envelope, paged by offset and count.", Schema(new
            {
                container = Prop("string", "Container the snapshot was taken of."),
                snapshot = Prop("string", "Snapshot name or identifier (snp_...)."),
                key = Prop("string", "Object key (UTF-8)."),
                keyBase64 = Prop("string", "Object key as base64, for a key that is not UTF-8. Not with key."),
                versionId = Prop("string", "Version to read. Omit for the version current at the snapshot."),
                offset = Prop("integer", "Structured values: members to skip."),
                count = Prop("integer", "Structured values: members to return.")
            }, "container", "snapshot"), async (a, ct) =>
            {
                SnapshotService snapshots = RequireSnapshots();
                string key = ObjectKey(a);
                (Snapshot snapshot, BackupObjectRecord record) = await snapshots.ReadObjectAsync(a.Container ?? string.Empty, a.Snapshot ?? string.Empty, key, ObjectVersions.Parse(a.VersionId), ct).ConfigureAwait(false);
                if (record.IsDeleteMarker) return Err("That version is a delete marker, which has no content.");
                if (record.ValueType != ValueTypeEnum.String)
                {
                    if (a.Offset.HasValue && a.Offset.Value < 0) return Err("offset must be zero or greater.");
                    if (a.Count.HasValue && a.Count.Value < 0) return Err("count must be zero or greater.");
                    StructuredValueRead value = await snapshots.RenderValueAsync(record, a.Offset ?? 0, a.Count, ct).ConfigureAwait(false);
                    return StructuredRead(key, value, record.VersionId);
                }
                if (record.SizeBytes > _Settings.MaxInlineBytes) return Err("Object exceeds the MCP inline limit; read it via the REST API.");
                await using (ObjectReadHandle handle = await snapshots.OpenStringAsync(record, ct).ConfigureAwait(false))
                using (MemoryStream ms = new MemoryStream())
                {
                    await handle.Payload.CopyToAsync(ms, ct).ConfigureAwait(false);
                    return Ok(KeyJson.WithKey(new { Key = KeyJson.Text(record.Key), SnapshotId = snapshot.Id, record.SizeBytes, record.Sha256, record.ContentType, ValueType = ValueTypeEnum.String.ToString(), record.Version, record.VersionId, DataBase64 = Convert.ToBase64String(ms.ToArray()) }, record.Key));
                }
            });

            Reg("pepperx_snapshot_delete", "Delete a snapshot. Payloads only it held are reclaimed.", Schema(new
            {
                container = Prop("string", "Container the snapshot was taken of."),
                snapshot = Prop("string", "Snapshot name or identifier (snp_...).")
            }, "container", "snapshot"), async (a, ct) =>
            {
                await RequireSnapshots().DeleteAsync(a.Container ?? string.Empty, a.Snapshot ?? string.Empty, ct).ConfigureAwait(false);
                return Ok(new { Deleted = true });
            });

            Reg("pepperx_snapshot_restore", "Copy objects from a snapshot into its container, or into targetContainer (created when missing). Name what to restore: keys, keysBase64, prefix, or all: true for every object. Returns the counts restored, skipped, not found, and failed; check failed.", Schema(new
            {
                container = Prop("string", "Container the snapshot was taken of."),
                snapshot = Prop("string", "Snapshot name or identifier (snp_...)."),
                keys = StringArray("Keys to restore, as UTF-8 text; with keysBase64 at most 1000."),
                keysBase64 = StringArray("Keys to restore, base64-encoded, for keys that are not UTF-8."),
                prefix = Prop("string", "Restore every key that starts with this prefix. Ignored when keys are given."),
                all = Prop("boolean", "Restore every object of the snapshot. Needed when neither keys nor prefix is given."),
                targetContainer = Prop("string", "Container to restore into, created when missing. Omit for the snapshot's own container."),
                overwrite = Prop("boolean", "Replace keys that exist in the target. Defaults to true; false skips them.")
            }, "container", "snapshot"), async (a, ct) =>
            {
                SnapshotRestoreRequest body = new SnapshotRestoreRequest { Keys = a.Keys, KeysBase64 = a.KeysBase64, Prefix = a.Prefix, All = a.All, TargetContainer = a.TargetContainer, Overwrite = a.Overwrite ?? true };
                return Ok(await RequireSnapshots().RestoreAsync(a.Container ?? string.Empty, a.Snapshot ?? string.Empty, body, ct).ConfigureAwait(false));
            });

            Reg("pepperx_snapshot_space", "How a container's bytes split between live data, bytes only its snapshots hold (what deleting them would free), and bytes they share with live data.", Schema(new
            {
                container = Prop("string", "Container name.")
            }, "container"), async (a, ct) =>
                Ok(await RequireSnapshots().ReadSpaceAsync(a.Container ?? string.Empty, ct).ConfigureAwait(false)));

            Reg("pepperx_snapshot_schedule_list", "List a container's snapshot schedules by name: cron (UTC), keep rules, next and last run.", Schema(new
            {
                container = Prop("string", "Container name."),
                maxResults = Prop("integer", "Maximum results to return (1-1000). Defaults to 100."),
                continuationToken = Prop("string", "ContinuationToken from the previous page, to fetch the next one.")
            }, "container"), async (a, ct) =>
            {
                int max = a.MaxResults ?? 100;
                if (max < 1 || max > 1000) return Err("maxResults must be from 1 to 1000.");
                return Ok(await RequireSnapshots().ListSchedulesAsync(a.Container ?? string.Empty, max, a.ContinuationToken, 0, ct).ConfigureAwait(false));
            });

            Reg("pepperx_snapshot_schedule_read", "Read a snapshot schedule: cron (UTC), keep rules, whether it is enabled, next and last run, and the last error.", Schema(new
            {
                container = Prop("string", "Container name."),
                schedule = Prop("string", "Schedule name or identifier (sch_...).")
            }, "container", "schedule"), async (a, ct) =>
                Ok(await RequireSnapshots().ReadScheduleAsync(a.Container ?? string.Empty, a.Schedule ?? string.Empty, ct).ConfigureAwait(false)));

            Reg("pepperx_clone_create", "Create a new container as an independent full copy of a snapshot, or (without snapshot) of the container as it is now through an implicit snapshot. Returns the clone record; State is Copying until the copy finishes (or with wait, Ready).", Schema(new
            {
                container = Prop("string", "Container to clone."),
                snapshot = Prop("string", "Snapshot name or identifier (snp_...) to clone. Omit to clone the container as it is now."),
                name = Prop("string", "Name of the new container; it must not exist."),
                keepSnapshot = Prop("boolean", "Without snapshot: keep the implicit snapshot after the copy instead of deleting it. Defaults to false."),
                wait = Prop("boolean", "Return once the copy has finished instead of once it has started. Defaults to false; read progress with pepperx_clone_read.")
            }, "container", "name"), async (a, ct) =>
                Ok(await RequireSnapshots().CloneAsync(a.Container ?? string.Empty, String.IsNullOrEmpty(a.Snapshot) ? null : a.Snapshot, new CloneCreateRequest { Name = a.Name, KeepSnapshot = a.KeepSnapshot, Wait = a.Wait }, ct).ConfigureAwait(false)));

            Reg("pepperx_clone_read", "Read the clone record of a container made by a clone: its source, State (Copying, Ready, Failed), progress, and error.", Schema(new
            {
                container = Prop("string", "The clone's container name.")
            }, "container"), async (a, ct) =>
            {
                string container = a.Container ?? string.Empty;
                CloneRecord? clone = await RequireSnapshots().ReadCloneAsync(container, ct).ConfigureAwait(false);
                if (clone == null) throw new PepperXException(ApiErrorEnum.NotFound, 404, "Container '" + container + "' was not made by a clone.");
                return Ok(clone);
            });

            Reg("pepperx_container_lineage", "A container's lineage: the clone record it came from (ClonedFrom, or null) and the clones made from it (Clones).", Schema(new
            {
                container = Prop("string", "Container name.")
            }, "container"), async (a, ct) =>
                Ok(await RequireSnapshots().ReadLineageAsync(a.Container ?? string.Empty, ct).ConfigureAwait(false)));
        }

        // FP6.8: tools that read, write, or delete an object. The file tools check share modes themselves.
        private static bool ChecksShareModes(string name)
        {
            return name.StartsWith("pepperx_object_", StringComparison.Ordinal) || String.Equals(name, "pepperx_command", StringComparison.Ordinal)
                || String.Equals(name, "pepperx_transaction", StringComparison.Ordinal);
        }

        private static bool IsSnapshotTool(string name)
        {
            return name.StartsWith("pepperx_snapshot_", StringComparison.Ordinal) || name.StartsWith("pepperx_clone_", StringComparison.Ordinal)
                || String.Equals(name, "pepperx_container_lineage", StringComparison.Ordinal);
        }

        private SnapshotService RequireSnapshots()
        {
            if (Snapshots == null) throw new PepperXException(ApiErrorEnum.NotImplemented, 501, "Snapshots are not available on this node.");
            return Snapshots;
        }

        /*
         * Per-tool JSON Schemas.
         *
         * These are the only description an MCP client gets of what a tool accepts. A shared
         * "additionalProperties: true" schema type-checks fine and is useless in practice: an agent
         * calling pepperx_object_write has no way to learn that the payload goes in "dataBase64" and
         * would have to guess. Every argument is therefore named and described here.
         *
         * Property names are camelCase because that is what MCP clients emit; McpToolArgs binds them
         * case-insensitively.
         *
         * Every schema sets "additionalProperties": false, which Voltaic 2.x enforces before the handler
         * runs: an argument the schema does not declare -- a typo, the wrong casing, or a filter the tool
         * does not support -- is refused with -32602 instead of being dropped silently. Tag maps declare
         * "additionalProperties": { "type": "string" }, so a non-string tag value is refused the same way.
         */

        private static string ObjectKey(McpToolArgs a)
        {
            // key or keyBase64 (M24.6); the empty key is refused on every protocol (F15), and the object tools refuse it
            // here with the message every object surface uses.
            string? key = RequestKeys.Resolve(a.Key, a.KeyBase64);
            if (key == null) throw new ArgumentException("key or keyBase64 is required.");
            if (key.Length == 0) throw new ArgumentException(ObjectWriteService.EmptyKeyMessage);
            return key;
        }

        private static object Prop(string type, string description)
        {
            return new { type, description };
        }

        // M24.6 and clarification 9: key is optional and may be null; keyBase64 names a key that is not valid UTF-8.
        private static object KeyProp(string description)
        {
            return new { type = new[] { "string", "null" }, description };
        }

        private static object KeyBase64Prop()
        {
            return new { type = new[] { "string", "null" }, description = "The key bytes in standard or URL-safe base64, in place of key, for a key that is not valid UTF-8. With key as well, both must name the same bytes." };
        }

        private static object StringArray(string description)
        {
            return new { type = "array", items = new { type = "string" }, description };
        }

        private static object StringMap(string description)
        {
            return new { type = "object", additionalProperties = new { type = "string" }, description };
        }

        private static object Schema(object properties, params string[] required)
        {
            return new { type = "object", properties, required, additionalProperties = false };
        }

        private static object SchemaNoArgs()
        {
            return new { type = "object", properties = new { }, additionalProperties = false };
        }

        private static object SchemaContainer()
        {
            return Schema(new { container = Prop("string", "Container name.") }, "container");
        }

        private static object SchemaContainerCreate()
        {
            return Schema(
                new
                {
                    name = Prop("string", "Container name: 3-63 characters, lowercase letters, digits, and hyphens, starting and ending with a letter or digit."),
                    tags = StringMap("Optional tags to attach to the container."),
                    defaultTtlSeconds = Prop("integer", "Optional default time-to-live in seconds for objects written without an explicit expiry.")
                },
                "name");
        }

        private static object SchemaContainerDefaultTtl()
        {
            return Schema(
                new
                {
                    container = Prop("string", "Container name."),
                    defaultTtlSeconds = Prop("integer", "Default time-to-live in seconds. Omit or null to clear the default.")
                },
                "container");
        }

        private static object SchemaContainerTags()
        {
            return Schema(
                new
                {
                    container = Prop("string", "Container name."),
                    tags = StringMap("Complete replacement tag map. An empty object clears all tags.")
                },
                "container", "tags");
        }

        private static object SchemaContainerDelete()
        {
            return Schema(
                new
                {
                    container = Prop("string", "Container name."),
                    force = Prop("boolean", "Delete the container's objects along with it. Without this, deleting a non-empty container fails. This is not recoverable.")
                },
                "container");
        }

        private static object SchemaObject()
        {
            return Schema(
                new
                {
                    container = Prop("string", "Container name."),
                    key = KeyProp("Object key (or keyBase64): a file path such as 'a/b.txt'. The empty key is refused on every protocol."),
                    keyBase64 = KeyBase64Prop()
                },
                "container");
        }

        private static object SchemaObjectVersioned(string versionIdDescription)
        {
            return Schema(
                new
                {
                    container = Prop("string", "Container name."),
                    key = KeyProp("Object key (or keyBase64): a file path such as 'a/b.txt'. The empty key is refused on every protocol."),
                    keyBase64 = KeyBase64Prop(),
                    versionId = new { type = new[] { "string", "null" }, description = versionIdDescription }
                },
                "container");
        }

        private static object SchemaContainerVersioning()
        {
            return Schema(
                new
                {
                    container = Prop("string", "Container name."),
                    state = new { type = "string", @enum = new[] { "Enabled", "Suspended" }, description = "Enabled to keep every version; Suspended to stop keeping new ones (existing versions stay)." }
                },
                "container", "state");
        }

        private static object SchemaContainerRetention()
        {
            return Schema(
                new
                {
                    container = Prop("string", "Container name."),
                    noncurrentVersionExpirationDays = new { type = new[] { "integer", "null" }, minimum = 1, maximum = 36500, description = "Remove a noncurrent version this many days after it became noncurrent (1 to 36500). Omit or null to keep noncurrent versions." },
                    newerNoncurrentVersions = new { type = new[] { "integer", "null" }, minimum = 1, maximum = 100, description = "Always keep this many newest noncurrent versions of each key (1 to 100). Omit or null for none." },
                    expiredObjectDeleteMarkerCleanup = Prop("boolean", "Remove a delete marker that is the only version left of its key. Defaults to false.")
                },
                "container");
        }

        private static object SchemaObjectVersions()
        {
            return Schema(
                new
                {
                    container = Prop("string", "Container name."),
                    key = KeyProp("Only this key's versions (or keyBase64). Replaces prefix and delimiter."),
                    keyBase64 = KeyBase64Prop(),
                    prefix = Prop("string", "Only keys that start with this prefix."),
                    delimiter = Prop("string", "Roll keys up to the first delimiter after the prefix into CommonPrefixes, for example /."),
                    keyMarker = Prop("string", "Start after this key: NextKeyMarker of the previous page."),
                    versionIdMarker = Prop("string", "With keyMarker, start after this version: NextVersionIdMarker of the previous page."),
                    maxResults = new { type = "integer", minimum = 1, maximum = 1000, description = "Versions and common prefixes per page, 1 to 1000. Defaults to 1000." }
                },
                "container");
        }

        private static object SchemaObjectRestoreVersion()
        {
            return Schema(
                new
                {
                    container = Prop("string", "Container name."),
                    key = KeyProp("Object key (or keyBase64)."),
                    keyBase64 = KeyBase64Prop(),
                    versionId = Prop("string", "The version to restore, from pepperx_object_versions, or null for the null version.")
                },
                "container", "versionId");
        }

        private static object SchemaObjectWrite()
        {
            return Schema(
                new
                {
                    container = Prop("string", "Container name."),
                    key = KeyProp("Object key (or keyBase64): a file path such as 'a/b.txt'. The empty key is refused on every protocol."),
                    keyBase64 = KeyBase64Prop(),
                    dataBase64 = Prop("string", "Payload, base64-encoded. Omit for an empty object."),
                    contentType = Prop("string", "MIME type of the payload, for example application/json."),
                    labels = StringArray("Flat list of labels to attach. Searchable."),
                    tags = StringMap("Key-value tags to attach. Searchable."),
                    @object = new { description = "Freeform JSON metadata of any shape. Stored alongside the object but not searchable field-by-field." },
                    noOverwrite = Prop("boolean", "Fail instead of replacing an existing object at this key."),
                    ttlSeconds = Prop("integer", "Expire the object this many seconds after the write (greater than zero)."),
                    expiresUtc = Prop("string", "Expire the object at this ISO 8601 UTC time, for example 2026-12-31T23:59:59Z. Must be in the future."),
                    noExpiry = Prop("boolean", "Never expire the object, even if the container has a default TTL."),
                    userMetadata = StringMap("String only: user metadata, the entries S3 returns as x-amz-meta-<name>. Names are stored lowercase; the pepperx- prefix is reserved; at most 2048 bytes of names and values by default."),
                    contentDisposition = Prop("string", "String only: Content-Disposition returned on S3 and REST reads, for example attachment; filename=\"report.pdf\"."),
                    contentEncoding = Prop("string", "String only: Content-Encoding returned on reads, for example gzip. The bytes are stored as sent, not decoded."),
                    contentLanguage = Prop("string", "String only: Content-Language returned on reads."),
                    cacheControl = Prop("string", "String only: Cache-Control returned on reads."),
                    expiresHeader = Prop("string", "String only: the Expires header returned on reads, stored verbatim. It does not expire the object; use ttlSeconds or expiresUtc for that."),
                    valueType = new { type = "string", @enum = new[] { "Hash", "List", "Set", "SortedSet", "Stream", "Json" }, description = "Structured value type. With value, makes value the envelope's inner Value. Omit when value is the whole envelope." },
                    value = new { description = "Structured value: the whole envelope as pepperx_object_read returns it, or with valueType only its inner value (Hash: object of field to string; List and Set: array of strings; SortedSet: array of {Member, Score}; Stream: array of {Id, Fields}). Replaces dataBase64." }
                },
                "container");
        }

        private static object SchemaObjectRead()
        {
            return Schema(
                new
                {
                    container = Prop("string", "Container name."),
                    key = KeyProp("Object key (or keyBase64): a file path such as 'a/b.txt'. The empty key is refused on every protocol."),
                    keyBase64 = KeyBase64Prop(),
                    offset = new { type = "integer", minimum = 0, description = "Structured values: members to skip. Ignored for strings." },
                    count = new { type = "integer", minimum = 0, description = "Structured values: members to return. Ignored for strings." },
                    versionId = new { type = new[] { "string", "null" }, description = "Version to read, from pepperx_object_versions, or null for the null version. Omit for the current version. A delete marker has no content (an error)." }
                },
                "container");
        }

        private static object CommandArgumentsSchema()
        {
            return new { type = "array", items = new { type = new[] { "string", "number" } }, description = "The command's remaining arguments after the key, in Redis order: strings or numbers." };
        }

        private static object ArgumentEncodingSchema()
        {
            return new { type = "string", @enum = new[] { "Utf8", "Base64" }, description = "Base64 when every string argument is base64 of binary bytes. Default Utf8." };
        }

        private static object SchemaCommand()
        {
            return Schema(
                new
                {
                    container = Prop("string", "Container name (created if it does not exist). Keys of one container are one Redis database."),
                    key = KeyProp("The key the command addresses; \"\" is the empty key. Omit (or null) for keyless commands (KEYS, SCAN, DBSIZE, RANDOMKEY, FLUSHDB, FT.*, TS.MGET, TS.MRANGE, TS.MREVRANGE, TS.QUERYINDEX)."),
                    keyBase64 = KeyBase64Prop(),
                    command = Prop("string", "Redis command name, for example HSET, ZADD, XADD, INCR, or \"XGROUP CREATE\" for a subcommand."),
                    arguments = CommandArgumentsSchema(),
                    argumentEncoding = ArgumentEncodingSchema()
                },
                "container", "command");
        }

        private static object SchemaTransaction()
        {
            object entry = new
            {
                type = "object",
                properties = new
                {
                    key = KeyProp("The key the command addresses; \"\" is the empty key; omit or null for a keyless command."),
                    keyBase64 = KeyBase64Prop(),
                    command = Prop("string", "Redis command name."),
                    arguments = CommandArgumentsSchema(),
                    argumentEncoding = ArgumentEncodingSchema()
                },
                required = new[] { "command" },
                additionalProperties = false
            };
            object watch = new
            {
                type = "object",
                properties = new
                {
                    key = KeyProp("Watched key; \"\" is the empty key. Give key or keyBase64."),
                    keyBase64 = KeyBase64Prop(),
                    version = new { type = "integer", minimum = 0, description = "The key's version when it was read (version from pepperx_object_read or pepperx_object_read_metadata); 0 when it did not exist." }
                },
                required = new[] { "version" },
                additionalProperties = false
            };
            return Schema(
                new
                {
                    container = Prop("string", "Container name (created if it does not exist)."),
                    watch = new { type = "array", items = watch, description = "Keys that must be unchanged for the commands to run." },
                    commands = new { type = "array", items = entry, minItems = 1, description = "Commands to run atomically, in order." }
                },
                "container", "commands");
        }

        private static object SchemaObjectExpiry()
        {
            return Schema(
                new
                {
                    container = Prop("string", "Container name."),
                    key = KeyProp("Object key (or keyBase64): a file path. The empty key is refused on every protocol."),
                    keyBase64 = KeyBase64Prop(),
                    ttlSeconds = Prop("integer", "Expire the object this many seconds from now. Zero or less expires it immediately."),
                    expiresUtc = Prop("string", "Expire the object at this ISO 8601 UTC time. A past time expires it immediately."),
                    condition = Prop("string", "Always (default), IfNoExpiry, IfHasExpiry, IfGreater, or IfLess.")
                },
                "container");
        }

        private static object SchemaObjectMetadata()
        {
            return Schema(
                new
                {
                    container = Prop("string", "Container name."),
                    key = KeyProp("Object key (or keyBase64): a file path. The empty key is refused on every protocol."),
                    keyBase64 = KeyBase64Prop(),
                    labels = StringArray("Complete replacement label list. Omit to leave labels unchanged."),
                    tags = StringMap("Complete replacement tag map. Omit to leave tags unchanged."),
                    @object = new { description = "Replacement freeform JSON metadata. Omit to leave it unchanged. A noncurrent version's cannot change." },
                    fileAttributes = new
                    {
                        type = "object",
                        description = "File attributes to change in place (they belong to the object, so not with versionId); a field left out keeps its value. pepperx_object_read_metadata returns them in FileAttributes.",
                        properties = new
                        {
                            mode = Prop("string", "Permission bits in octal, for example 0640."),
                            uid = Prop("integer", "Owner, 0 to 4294967294."),
                            gid = Prop("integer", "Group, 0 to 4294967294."),
                            accessedUtc = Prop("string", "Last access time, ISO 8601 UTC."),
                            modifiedUtc = Prop("string", "Last modification time, ISO 8601 UTC."),
                            dosAttributes = StringArray("Windows attributes: ReadOnly, Hidden, System, Archive, Temporary, Offline, NotContentIndexed.")
                        }
                    },
                    versionId = new { type = new[] { "string", "null" }, description = "Version to update, from pepperx_object_versions, or null for the null version. Omit for the current version." }
                },
                "container");
        }

        /*
         * Container enumeration filters on name prefix only. It used to share the object schema, which
         * advertised container, labelsFilter, and tagsFilter; a live agent asked to find labelled objects
         * reasonably picked it, passed those filters, and got back an unfiltered container list. Declaring
         * only what is honoured lets schema validation refuse the mistake instead.
         */
        private static object SchemaContainerEnumerate()
        {
            return Schema(new
            {
                prefix = Prop("string", "Return only containers whose name starts with this prefix."),
                names = StringArray("Return only containers with these exact names, at most 1000. Names that match no container are ignored."),
                maxResults = Prop("integer", "Maximum results to return. Defaults to 100."),
                continuationToken = Prop("string", "ContinuationToken from the previous page, to fetch the next one.")
            });
        }

        private static object SchemaObjectEnumerate()
        {
            return Schema(
                new
                {
                    container = Prop("string", "Container name."),
                    prefix = Prop("string", "Return only keys starting with this prefix."),
                    labelsFilter = StringArray("Return only objects carrying all of these labels."),
                    tagsFilter = StringMap("Return only objects matching all of these tag pairs."),
                    maxResults = Prop("integer", "Maximum results to return. Defaults to 100."),
                    continuationToken = Prop("string", "ContinuationToken from the previous page, to fetch the next one.")
                },
                "container");
        }

        private static object SchemaSearch()
        {
            return Schema(new
            {
                containers = StringArray("Limit the search to these containers. Omit to search all of them."),
                prefix = Prop("string", "Return only keys starting with this prefix."),
                labelsFilter = StringArray("Return only objects carrying all of these labels."),
                tagsFilter = StringMap("Return only objects matching all of these tag pairs."),
                maxResults = Prop("integer", "Maximum results to return. Defaults to 100."),
                continuationToken = Prop("string", "ContinuationToken from the previous page, to fetch the next one.")
            });
        }

        private void Reg(string name, string description, object schema, Func<McpToolArgs, CancellationToken, Task<McpToolCallResult>> handler)
        {
            _Http?.RegisterTool(name, description, schema, Wrap(name, "http", handler));
            _Tcp?.RegisterTool(name, description, schema, Wrap(name, "tcp", handler));
        }

        // MCP over HTTP behind trusted proxies (Mcp.HttpTrustedProxies). Voltaic hands a tool handler no request, so
        // the client address resolved from X-Forwarded-For rides in on the ambient call context: an authentication
        // handler that admits every request (as no handler does) carries it as a claim. The same address names the
        // client for Voltaic's per-client rate limits and session caps. Applied only when trusted proxies are
        // configured, so a default node keeps Voltaic's defaults.
        private static void ApplyForwardedClient(McpHttpServer http, ForwardedClientResolver forwarded)
        {
            http.ClientIdentifier = request => forwarded.Resolve(request);
            http.AuthenticationHandler = request =>
            {
                Dictionary<string, string> claims = new Dictionary<string, string>(StringComparer.Ordinal);
                string? client = forwarded.Resolve(request);
                if (!String.IsNullOrEmpty(client)) claims[_ForwardedClientClaim] = client;
                return Task.FromResult(new AuthenticationResult { IsAuthenticated = true, Claims = claims });
            };
        }

        private static string? ForwardedClient()
        {
            RpcCallContext? call = RpcCallContext.Current;
            if (call == null) return null;
            string? client;
            return call.Claims.TryGetValue(_ForwardedClientClaim, out client) ? client : null;
        }

        private Func<RpcParameters?, CancellationToken, Task<object>> Wrap(string name, string transport, Func<McpToolArgs, CancellationToken, Task<McpToolCallResult>> handler)
        {
            return async (RpcParameters? input, CancellationToken ct) =>
            {
                long startTs = Stopwatch.GetTimestamp();
                Activity? activity = PepperXTelemetry.StartActivity("mcp " + name, ActivityKind.Server);
                activity?.SetTag("pepperx.protocol", "mcp");
                activity?.SetTag("pepperx.operation", name);
                activity?.SetTag("pepperx.transport", transport);
                bool ok = true;
                int status = 200;
                McpToolArgs? parsed = null;
                try
                {
                    McpToolArgs args = Parse(input);
                    parsed = args;
                    using ShareModeScope? shares = ChecksShareModes(name) ? ShareModeScope.Begin() : null;
                    McpToolCallResult result = await handler(args, ct).ConfigureAwait(false);
                    if (result.IsError == true) status = 400;
                    return result;
                }
                catch (Exception ex)
                {
                    ok = false;
                    status = ex is PepperXException failed ? failed.StatusCode : ex is ArgumentException || ex is JsonException ? 400 : ex is NotSupportedException ? 501 : 500;
                    PepperXTelemetry.RecordException(activity, ex);
                    if (ex is NotSupportedException) return Err(ApiErrorEnum.NotImplemented + ": " + ex.Message);
                    if (ex is PepperXException typed)
                    {
                        // A snapshot error's message may point at a REST route; an MCP client gets the plain sentence.
                        string text = Rest.RouteHelpers.MessageOf(typed);
                        if (IsSnapshotTool(name)) text = RestHint.Strip(text);
                        return Err(typed.ErrorType + ": " + text);
                    }

                    return Err(ClientErrorText.Of(ex));
                }
                finally
                {
                    activity?.Dispose();
                    PepperXTelemetry.RecordMcp(name, transport, Stopwatch.GetElapsedTime(startTs).TotalSeconds, ok);
                    // Analytics (M25.2): Voltaic serializes after the handler, so first byte and total are both the
                    // handler's completion (TotalMeasured and BytesMeasured false for MCP).
                    AnalyticsHost? analytics = _Analytics;
                    if (analytics != null && analytics.Recorder.Enabled)
                    {
                        long end = Stopwatch.GetTimestamp();
                        AnalyticsProtocolEnum protocol = transport == "tcp" ? AnalyticsProtocolEnum.McpTcp : AnalyticsProtocolEnum.McpHttp;
                        analytics.RecordRequest(protocol, name, status, startTs, end, end, 0, 0, parsed?.Container, parsed?.Key, transport == "http" ? ForwardedClient() : null);
                        if (analytics.Recorder.CaptureClients) analytics.Recorder.RecordDimension(AnalyticsDimensionKindEnum.Client, protocol, _CurrentClientName.Value ?? McpClientName(input));
                    }
                }
            };
        }

        /// <summary>
        /// Test whether this process may bind every interface on a port.
        /// <para>
        /// Opening and immediately closing a listener is the only reliable way to know: the answer
        /// depends on platform and privilege, not on anything inspectable. The port is free again by
        /// the time the real listener claims it.
        /// </para>
        /// </summary>
        private static bool CanBindWildcard(int port)
        {
            HttpListener probe = new HttpListener();
            try
            {
                probe.Prefixes.Add("http://+:" + port + "/");
                probe.Start();
                probe.Stop();
                return true;
            }
            catch (HttpListenerException)
            {
                return false;
            }
            catch (PlatformNotSupportedException)
            {
                return false;
            }
            finally
            {
                probe.Close();
            }
        }

        /// <summary>
        /// The <c>pepperx_object_read</c> result of a structured value (D12), current or a version (D10): valueType and
        /// value, its envelope, within the MCP inline limit.
        /// </summary>
        private McpToolCallResult StructuredRead(string key, StructuredValueRead value, string? versionId)
        {
            if (value.Body!.LongLength > _Settings.MaxInlineBytes)
                return Err("The value's envelope is " + value.Body.LongLength + " bytes, over the MCP inline limit of " + _Settings.MaxInlineBytes + "; page it with offset and count (it has " + value.MemberCount + " members).");
            return Ok(KeyJson.WithKey(new
            {
                Key = KeyJson.Text(key),
                value.ExtentId,
                VersionId = versionId,
                ValueType = value.ValueType.ToString(),
                value.Version,
                value.MemberCount,
                value.Truncated,
                value.ExpiresUtc,
                ContentType = PepperX.Core.Constants.ValueEnvelopeContentType,
                Value = DataTypeService.ToElement(value.Body)
            }, key));
        }

        private DataTypeService RequireDataTypes()
        {
            if (_DataTypes == null) throw new PepperXException(ApiErrorEnum.NotImplemented, 501, "Data types are not available on this node.");
            return _DataTypes;
        }

        private void OnRequestReceived(object? sender, JsonRpcRequestEventArgs e)
        {
            // Analytics client names (M25 E7): the clientInfo name of an initialize request is kept per
            // connection, and a stateless request carries its own in _meta. The name flows to the tool handler
            // through an AsyncLocal set here, before Voltaic dispatches the call.
            try
            {
                AnalyticsHost? analytics = _Analytics;
                if (analytics == null || !analytics.Recorder.CaptureClients) return;
                string? name = null;
                if (e.Request?.Params != null)
                {
                    JsonElement p = JsonSerializer.SerializeToElement(e.Request.Params, e.Request.Params.GetType());
                    if (p.ValueKind == JsonValueKind.Object)
                    {
                        JsonElement info;
                        if (String.Equals(e.Request.Method, "initialize", StringComparison.Ordinal) && p.TryGetProperty("clientInfo", out info)) name = InfoName(info);
                        JsonElement meta;
                        if (name == null && p.TryGetProperty("_meta", out meta) && meta.ValueKind == JsonValueKind.Object)
                        {
                            foreach (JsonProperty property in meta.EnumerateObject())
                            {
                                if (property.Name.EndsWith("clientInfo", StringComparison.Ordinal)) name = InfoName(property.Value);
                            }
                        }
                    }
                }
                if (e.Client != null)
                {
                    if (name != null) _ClientNames.AddOrUpdate(e.Client, name);
                    else if (_ClientNames.TryGetValue(e.Client, out string? known)) name = known;
                }
                _CurrentClientName.Value = name;
            }
            catch (Exception ex)
            {
                _Logging?.Debug("[McpProtocolHandler] client name: " + ex.Message);
            }
        }

        private static string? InfoName(JsonElement info)
        {
            if (info.ValueKind != JsonValueKind.Object) return null;
            JsonElement n;
            if (!info.TryGetProperty("name", out n) || n.ValueKind != JsonValueKind.String) return null;
            string? value = n.GetString();
            if (String.IsNullOrWhiteSpace(value)) return null;
            return value.Length > 64 ? value.Substring(0, 64) : value;
        }

        private static string McpClientName(RpcParameters? input)
        {
            // The client name an MCP request carries in _meta (stateless 2026-07-28 requests), else unknown.
            if (input == null || !input.HasValue || input.RawJson == null || input.RawJson.IndexOf("clientInfo", StringComparison.Ordinal) < 0) return "unknown";
            try
            {
                using (JsonDocument doc = JsonDocument.Parse(input.RawJson))
                {
                    JsonElement meta;
                    if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("_meta", out meta) || meta.ValueKind != JsonValueKind.Object) return "unknown";
                    foreach (JsonProperty property in meta.EnumerateObject())
                    {
                        if (!property.Name.EndsWith("clientInfo", StringComparison.Ordinal) || property.Value.ValueKind != JsonValueKind.Object) continue;
                        JsonElement clientName;
                        if (property.Value.TryGetProperty("name", out clientName) && clientName.ValueKind == JsonValueKind.String && !String.IsNullOrWhiteSpace(clientName.GetString()))
                        {
                            string value = clientName.GetString()!;
                            return value.Length > 64 ? value.Substring(0, 64) : value;
                        }
                    }
                }
            }
            catch (JsonException)
            {
            }
            return "unknown";
        }

        private static McpToolArgs Parse(RpcParameters? input)
        {
            if (input == null || !input.HasValue) return new McpToolArgs();
            return JsonSerializer.Deserialize<McpToolArgs>(input.RawJson!, _ArgumentOptions) ?? new McpToolArgs();
        }

        private EnumerationQuery BuildQuery(McpToolArgs a)
        {
            EnumerationQuery query = new EnumerationQuery();
            if (a.MaxResults.HasValue) query.MaxResults = a.MaxResults.Value;
            if (!string.IsNullOrEmpty(a.ContinuationToken)) query.ContinuationToken = a.ContinuationToken;
            if (!string.IsNullOrEmpty(a.Prefix)) query.Prefix = a.Prefix;
            if (a.LabelsFilter != null && a.LabelsFilter.Count > 0) query.Labels = a.LabelsFilter;
            if (a.TagsFilter != null && a.TagsFilter.Count > 0) query.Tags = a.TagsFilter;
            if (a.Containers != null && a.Containers.Count > 0) query.Containers = a.Containers;
            if (a.Names != null && a.Names.Count > 0) query.Names = a.Names;
            if (!query.Validate(out string? error)) throw new ArgumentException(error);
            return query;
        }

        private McpToolCallResult Ok(object result)
        {
            // Enums render as their names (ValueType "Hash", not 1), as they do on REST, so an agent can read them.
            if (result is JsonElement) return McpToolCallResult.FromStructured(result);
            return McpToolCallResult.FromStructured(JsonSerializer.SerializeToElement(result, result.GetType(), _ResultOptions));
        }

        private static McpToolCallResult Err(string message)
        {
            McpToolCallResult result = McpToolCallResult.FromText(message);
            result.IsError = true;
            return result;
        }

        #endregion
    }
}
