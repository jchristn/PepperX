namespace PepperX.Warden.Core.Security
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Resp;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// The one operation scope map (W5.6; <c>AUTHENTICATION.md</c>, Operation Scope Mapping): every management route,
    /// REST data route, S3 operation, WebSocket operation, MCP method and tool, and RESP command maps to a request type
    /// and a <c>(ResourceType, OperationType)</c> pair with a gate. Anything the map does not know classifies as
    /// <see cref="Unmapped"/> (<see cref="OperationTypeEnum.Write"/>, <see cref="OperationScope.IsMapped"/> false), which
    /// authorization denies (D6). RESP and payload commands classify from PepperX's command catalog (P3, D8):
    /// <c>ReadOnly</c> is Read, <c>Write</c> is Update, except <c>DEL</c> and <c>UNLINK</c> (Delete on Object) and
    /// container-wide writes such as <c>FLUSHDB</c> (Delete on Container, admin-class). Thread-safe; the tables are
    /// built once and never change.
    /// </summary>
    public static class OperationScopeMap
    {
        #region Public-Members

        /// <summary>
        /// The fail-closed classification of anything unknown or unparseable. Never null.
        /// </summary>
        public static OperationScope Unmapped { get; } = new OperationScope("Unmapped", ResourceTypeEnum.Object, OperationTypeEnum.Write, OperationGateEnum.Authorized, false, false, null, false);

        /// <summary>
        /// Resource types that take resource-scoped grants (a container ID). For other types a resource ID plays no
        /// part in matching. Never null.
        /// </summary>
        public static IReadOnlySet<ResourceTypeEnum> ResourceScopable { get; } = new HashSet<ResourceTypeEnum>
        {
            ResourceTypeEnum.Container,
            ResourceTypeEnum.Object,
            ResourceTypeEnum.ObjectVersion,
            ResourceTypeEnum.SearchIndex,
            ResourceTypeEnum.Backup,
            ResourceTypeEnum.Analytics,
            ResourceTypeEnum.Snapshot,
            ResourceTypeEnum.SnapshotContent
        };

        /// <summary>
        /// Warden's management routes (W15), most literal template first. Never null.
        /// </summary>
        public static IReadOnlyList<RouteTemplate> ManagementRoutes => _Management.Value;

        /// <summary>
        /// PepperX's REST data routes as Warden serves them on the REST data port, most literal template first. Never
        /// null. This is also Warden's copy of PepperX's REST route table: the W21.1 coverage gate
        /// (<c>WardenCoverageSuite</c>) checks it against a running node's <c>/openapi.json</c> in both directions, so
        /// every PepperX route has a row and every row except Warden's own token routes names a PepperX route. A method
        /// and path that matches no row is therefore one PepperX does not serve, and the REST data plane answers it
        /// <c>404 NotFound</c> (UT-13).
        /// </summary>
        public static IReadOnlyList<RouteTemplate> RestRoutes => _Rest.Value;

        /// <summary>
        /// The operations Warden's NFS frontend asks of its file system (FP9.4), by name (<c>READ</c>, <c>MKDIR</c>), for every
        /// NFS version and for MOUNT: reads and lookups are <c>Object:Read</c>; creating a name or a link is
        /// <c>Object:Create</c>; writes, commits, attribute and owner changes, and renames are <c>Object:Update</c>; removing a
        /// name is <c>Object:Delete</c>, and so is a rename onto an existing name (<see cref="NfsRenameReplace"/>); mounting a
        /// container is <c>Container:Read</c>. Taking a byte-range lock is <c>Object:Update</c>, because it can hold up writers;
        /// testing and releasing one is <c>Object:Read</c>. Opens, delegations, and sessions are protocol state that OpenNFS
        /// keeps without asking the file system, on objects the caller already reached through these operations. Never null.
        /// </summary>
        public static IReadOnlyDictionary<string, OperationScope> NfsOperations => _Nfs.Value;

        /// <summary>
        /// The extra scope of an NFS rename onto a name that exists: it removes that name (<c>Object:Delete</c>).
        /// </summary>
        public static OperationScope NfsRenameReplace { get; } = Authorized("Nfs:RENAME", ResourceTypeEnum.Object, OperationTypeEnum.Delete, "container");

        /// <summary>
        /// The operations Warden's SMB frontend asks for (FP10.3), by SMB command and, where one command does several things, what
        /// it does (<c>CREATE:Open</c>, <c>SET_INFO:Rename</c>). Connecting to a share is <c>Container:Read</c>. Opening, looking
        /// up, listing, and reading are <c>Object:Read</c>; creating a file or folder is <c>Object:Create</c>; writes, flushes,
        /// size, time, and attribute changes, opens that ask for write access or truncate, and renames are <c>Object:Update</c>;
        /// deleting is <c>Object:Delete</c>, and so is a rename onto an existing name. A byte-range lock and an open that takes
        /// part in share modes are <c>Object:Update</c>, because they can hold up writers. Never null.
        /// </summary>
        public static IReadOnlyDictionary<string, OperationScope> SmbOperations => _Smb.Value;

        /// <summary>
        /// Script and function commands that <see cref="ClassifyResp"/> answers with <see cref="Unmapped"/>, so every surface
        /// denies them to every caller. Only the RESP listener accepts them, when scripting is enabled, through
        /// <see cref="ClassifyScript"/> and after it has sent the node the caller's permissions for the commands inside a
        /// script. The payload surfaces (<c>/command</c>, WebSocket, MCP) cannot send those, so they always deny them.
        /// Never null.
        /// </summary>
        public static IReadOnlySet<string> DeniedRespCommands { get; } = new HashSet<string>(StringComparer.Ordinal)
        {
            "eval", "eval_ro", "evalsha", "evalsha_ro", "script|load", "script|exists", "script|flush", "script|kill", "script|debug",
            "fcall", "fcall_ro", "function|load", "function|delete", "function|list", "function|stats", "function|kill", "function|flush", "function|dump", "function|restore",

            // Warden sends these itself; from a client they would replace the rules for its scripts.
            "pepperx.scriptcontext", "pepperx.scriptdenials"
        };

        /// <summary>
        /// S3 operations by name (<c>GetObject</c>, <c>ListObjectsV2</c>). Never null.
        /// </summary>
        public static IReadOnlyDictionary<string, OperationScope> S3Operations => _S3.Value;

        /// <summary>
        /// WebSocket operations by name (PepperX's <c>WsOperationEnum</c> names). Never null.
        /// </summary>
        public static IReadOnlyDictionary<string, OperationScope> WebSocketOperations => _WebSocket.Value;

        /// <summary>
        /// MCP JSON-RPC methods other than <c>tools/call</c>, by name. Never null.
        /// </summary>
        public static IReadOnlyDictionary<string, OperationScope> McpMethods => _McpMethods.Value;

        /// <summary>
        /// MCP tools by name (<c>pepperx_object_read</c>). Never null.
        /// </summary>
        public static IReadOnlyDictionary<string, OperationScope> McpTools => _McpTools.Value;

        /// <summary>
        /// RESP connection and server commands that PepperX's catalog flags cannot classify, by lower-case name or
        /// <c>parent|subcommand</c>. Never null.
        /// </summary>
        public static IReadOnlyDictionary<string, OperationScope> RespServerCommands => _RespServer.Value;

        /// <summary>
        /// Script and function commands by lower-case name or <c>parent|subcommand</c>, for a RESP connection on which
        /// scripting is enabled (<see cref="ClassifyScript"/>). The commands that run a script also need
        /// <see cref="ScriptContainer"/>. <c>script|debug</c> is absent: it is always denied. Never null.
        /// </summary>
        public static IReadOnlyDictionary<string, OperationScope> ScriptCommands => _Scripts.Value;

        /// <summary>
        /// What running a script needs on the selected container, besides <c>Script:Read</c>: <c>Container:Read</c>.
        /// Never null.
        /// </summary>
        public static OperationScope ScriptContainer { get; } = Authorized("Resp:ScriptContainer", ResourceTypeEnum.Container, OperationTypeEnum.Read, "container");

        /// <summary>
        /// The scope an S3 <c>DeleteObjects</c> request needs in addition to its own (<c>Object:Delete</c>) when its body
        /// names a version ID in any entry, or cannot be inspected: <c>ObjectVersion:Delete</c> on the bucket, request type
        /// <c>ObjectVersionDelete</c>. Never null.
        /// </summary>
        public static OperationScope S3VersionDelete { get; } = Authorized(VersionDeleteRequestType, ResourceTypeEnum.ObjectVersion, OperationTypeEnum.Delete, "bucket");

        /// <summary>
        /// The request type of a permanent version delete on every surface: <c>ObjectVersionDelete</c>.
        /// </summary>
        public const string VersionDeleteRequestType = "ObjectVersionDelete";

        /// <summary>
        /// The request type of a clone of a snapshot (<c>POST .../snapshots/{snapshot}/clone</c>): <c>SnapshotContent:Read</c>
        /// on the source, and <c>Container:Create</c> for the new container.
        /// </summary>
        public const string CloneFromSnapshotRequestType = "CloneFromSnapshot";

        /// <summary>
        /// The request type of a clone of a container as it is now (<c>POST .../clone</c>): <c>Snapshot:Create</c> on the
        /// source (an implicit snapshot fixes the instant), and <c>Container:Create</c> for the new container.
        /// </summary>
        public const string CloneFromContainerRequestType = "CloneFromContainer";

        /// <summary>
        /// The S3 header that names a snapshot to read from (archive/SNAPSHOTS_AND_CLONES_PLAN.md SN4); the query parameter is
        /// <see cref="S3SnapshotQuery"/>.
        /// </summary>
        public const string S3SnapshotHeader = "x-pepperx-snapshot";

        /// <summary>
        /// The S3 query parameter that names a snapshot to read from.
        /// </summary>
        public const string S3SnapshotQuery = "snapshot";

        /// <summary>
        /// The S3 operations that read from a snapshot when the request names one. Every other operation naming a
        /// snapshot is refused with 405, as the node refuses it. Never null.
        /// </summary>
        public static IReadOnlySet<string> S3SnapshotReads { get; } = new HashSet<string>(StringComparer.Ordinal) { "GetObject", "HeadObject", "ListObjects", "ListObjectsV2" };

        /// <summary>
        /// What one read inside a RESP snapshot session (<c>PEPPERX.SNAPSHOT.SELECT</c>) needs on the snapshot's
        /// container: <c>SnapshotContent:Read</c>. Never null.
        /// </summary>
        public static OperationScope RespSnapshotRead { get; } = Authorized("Resp:SnapshotRead", ResourceTypeEnum.SnapshotContent, OperationTypeEnum.Read, "container");

        /// <summary>
        /// Request type of the filesystem API's rename (FP6).
        /// </summary>
        public const string FileRenameRequestType = "FileRename";

        /// <summary>
        /// Request type of the filesystem API's zip archive (FP28): its answer is relayed as it arrives.
        /// </summary>
        public const string FileZipRequestType = "FileZip";

        /// <summary>
        /// The extra scope a filesystem rename with <c>Replace: true</c> needs: it removes the name it replaces (Object:Delete).
        /// </summary>
        public static OperationScope FileRenameReplace { get; } = Authorized(FileRenameRequestType, ResourceTypeEnum.Object, OperationTypeEnum.Delete, "container");

        /// <summary>
        /// The scope of a WebSocket <c>CloneCreate</c> or MCP <c>pepperx_clone_create</c> that names a snapshot: as
        /// <c>POST .../snapshots/{snapshot}/clone</c> (<see cref="CloneFromSnapshotRequestType"/>). Their map rows are the
        /// clone of the live container (<see cref="CloneFromContainerRequestType"/>), what they are without a snapshot.
        /// Never null.
        /// </summary>
        public static OperationScope CloneFromSnapshot { get; } = Authorized(CloneFromSnapshotRequestType, ResourceTypeEnum.SnapshotContent, OperationTypeEnum.Read, "container");

        #endregion

        #region Private-Members

        private const string _Tenant = "/v1.0/tenants/{tenantGuid}";

        private static readonly Lazy<List<RouteTemplate>> _Management = new Lazy<List<RouteTemplate>>(BuildManagement);
        private static readonly Lazy<List<RouteTemplate>> _Rest = new Lazy<List<RouteTemplate>>(BuildRest);
        private static readonly Lazy<Dictionary<string, OperationScope>> _S3 = new Lazy<Dictionary<string, OperationScope>>(BuildS3);
        private static readonly Lazy<Dictionary<string, OperationScope>> _WebSocket = new Lazy<Dictionary<string, OperationScope>>(BuildWebSocket);
        private static readonly Lazy<Dictionary<string, OperationScope>> _McpMethods = new Lazy<Dictionary<string, OperationScope>>(BuildMcpMethods);
        private static readonly Lazy<Dictionary<string, OperationScope>> _McpTools = new Lazy<Dictionary<string, OperationScope>>(BuildMcpTools);
        private static readonly Lazy<Dictionary<string, OperationScope>> _RespServer = new Lazy<Dictionary<string, OperationScope>>(BuildRespServer);
        private static readonly Lazy<Dictionary<string, OperationScope>> _Scripts = new Lazy<Dictionary<string, OperationScope>>(BuildScripts);
        private static readonly Lazy<Dictionary<string, OperationScope>> _Nfs = new Lazy<Dictionary<string, OperationScope>>(BuildNfs);
        private static readonly Lazy<Dictionary<string, OperationScope>> _Smb = new Lazy<Dictionary<string, OperationScope>>(BuildSmb);
        private static readonly Lazy<Dictionary<string, OperationScope>> _AnalyticsViews = new Lazy<Dictionary<string, OperationScope>>(BuildAnalyticsViews);

        private static readonly OperationScope _TransactionBaseline = Authorized("Transaction", ResourceTypeEnum.Object, OperationTypeEnum.Update, "container");

        #endregion

        #region Public-Methods

        /// <summary>
        /// Classify a management request.
        /// </summary>
        /// <param name="method">HTTP method.</param>
        /// <param name="path">Path, with or without a query string.</param>
        /// <param name="parameters">The matched template's parameters, or null when unmapped.</param>
        /// <returns>The scope; <see cref="Unmapped"/> when no route matches. Never null.</returns>
        public static OperationScope ClassifyManagement(string method, string path, out Dictionary<string, string>? parameters)
        {
            return Match(_Management.Value, method, path, out parameters);
        }

        /// <summary>
        /// Classify a REST data-plane request. Payload-dependent routes (<see cref="OperationScope.IsPayloadDependent"/>)
        /// still need <see cref="ClassifyCommand"/> or <see cref="ClassifyTransaction"/>.
        /// </summary>
        /// <param name="method">HTTP method.</param>
        /// <param name="path">Path, with or without a query string.</param>
        /// <param name="parameters">The matched template's parameters, or null when unmapped.</param>
        /// <returns>The scope; <see cref="Unmapped"/> when no route matches. Never null.</returns>
        public static OperationScope ClassifyRest(string method, string path, out Dictionary<string, string>? parameters)
        {
            return Match(_Rest.Value, method, path, out parameters);
        }

        /// <summary>
        /// Classify an S3 operation by name.
        /// </summary>
        /// <param name="operation">Operation name, such as <c>GetObject</c>.</param>
        /// <returns>The scope; <see cref="Unmapped"/> when unknown. Never null.</returns>
        public static OperationScope ClassifyS3(string? operation)
        {
            return Lookup(_S3.Value, operation);
        }

        /// <summary>
        /// Classify a WebSocket operation by name. Payload-dependent operations still need their payload classified.
        /// </summary>
        /// <param name="operation">Operation name, such as <c>ObjectRead</c>.</param>
        /// <returns>The scope; <see cref="Unmapped"/> when unknown. Never null.</returns>
        public static OperationScope ClassifyWebSocket(string? operation)
        {
            return Lookup(_WebSocket.Value, operation);
        }

        /// <summary>
        /// Classify an MCP request: a JSON-RPC method, or for <c>tools/call</c> the tool.
        /// </summary>
        /// <param name="method">JSON-RPC method.</param>
        /// <param name="tool">Tool name for <c>tools/call</c>, otherwise ignored.</param>
        /// <returns>The scope; <see cref="Unmapped"/> when unknown. Never null.</returns>
        public static OperationScope ClassifyMcp(string? method, string? tool)
        {
            if (String.Equals(method, "tools/call", StringComparison.Ordinal)) return Lookup(_McpTools.Value, tool);
            return Lookup(_McpMethods.Value, method);
        }

        /// <summary>
        /// Classify an operation of Warden's NFS frontend (FP9.4) by name, as <see cref="NfsOperations"/> lists them.
        /// </summary>
        /// <param name="operation">Operation name, such as <c>READ</c> or <c>MOUNT</c>.</param>
        /// <returns>The scope; <see cref="Unmapped"/> when unknown. Never null.</returns>
        public static OperationScope ClassifyNfs(string? operation)
        {
            return Lookup(_Nfs.Value, operation);
        }

        /// <summary>
        /// Classify an operation of Warden's SMB frontend (FP10.3) by name, as <see cref="SmbOperations"/> lists them.
        /// </summary>
        /// <param name="operation">Operation name, such as <c>READ</c> or <c>CREATE:Open</c>.</param>
        /// <returns>The scope; <see cref="Unmapped"/> when unknown. Never null.</returns>
        public static OperationScope ClassifySmb(string? operation)
        {
            return Lookup(_Smb.Value, operation);
        }

        /// <summary>
        /// Classify an analytics view (<c>series</c>, <c>breakdown</c>, <c>histogram</c>, <c>slowRequests</c>,
        /// <c>topKeys</c> are per-container; <c>gauges</c>, <c>live</c>, and <c>catalog</c> are node-wide and system
        /// only). Used by MCP <c>pepperx_analytics</c> and WebSocket <c>Analytics</c>.
        /// </summary>
        /// <param name="view">View name, ignoring case and dashes.</param>
        /// <returns>The scope; <see cref="Unmapped"/> when unknown. Never null.</returns>
        public static OperationScope ClassifyAnalyticsView(string? view)
        {
            if (String.IsNullOrEmpty(view)) return Unmapped;
            return Lookup(_AnalyticsViews.Value, view.Replace("-", "", StringComparison.Ordinal));
        }

        /// <summary>
        /// Classify one RESP command (also the payload of <c>/command</c>, <c>pepperx_command</c>, and WebSocket
        /// <c>Command</c>). Unknown commands, container commands without a known subcommand, and commands PepperX's
        /// catalog flags as neither read-only nor write are <see cref="Unmapped"/>.
        /// </summary>
        /// <param name="command">Command name, any case.</param>
        /// <param name="subcommand">Second argument, or null. Used only by commands with subcommands.</param>
        /// <returns>The scope. Never null.</returns>
        public static OperationScope ClassifyResp(string? command, string? subcommand)
        {
            if (String.IsNullOrWhiteSpace(command)) return Unmapped;
            string name = command.Trim().ToLowerInvariant();
            string? sub = String.IsNullOrEmpty(subcommand) ? null : subcommand.ToLowerInvariant();
            if (DeniedRespCommands.Contains(name) || (sub != null && DeniedRespCommands.Contains(name + "|" + sub))) return Unmapped;
            Dictionary<string, OperationScope> server = _RespServer.Value;
            OperationScope? explicitScope;
            if (sub != null && server.TryGetValue(name + "|" + sub, out explicitScope)) return explicitScope;
            if (server.TryGetValue(name, out explicitScope)) return explicitScope;

            if (!DataTypeCommandCatalog.TryGet(name, out RespCommandSpec? spec) || spec == null) return Unmapped;
            if (spec.Subcommands.Count > 0)
            {
                RespCommandSpec? resolved = sub != null ? spec.FindSubcommand(sub) : null;
                if (resolved == null) return Unmapped;
                if (String.Equals(sub, "help", StringComparison.Ordinal)) return AuthenticatedOnly("Help");
                return FromFlags(resolved.Name, resolved.CommandFlags);
            }

            return FromFlags(spec.Name, spec.CommandFlags);
        }

        /// <summary>
        /// Classify a script or function command for a RESP connection on which scripting is enabled. Anything else,
        /// including <c>SCRIPT DEBUG</c> and the <c>HELP</c> subcommands, is <see cref="Unmapped"/> here; use
        /// <see cref="ClassifyResp"/> for those.
        /// </summary>
        /// <param name="command">Command name, any case.</param>
        /// <param name="subcommand">Second argument, or null. Used only by <c>SCRIPT</c> and <c>FUNCTION</c>.</param>
        /// <returns>The scope. Never null.</returns>
        public static OperationScope ClassifyScript(string? command, string? subcommand)
        {
            if (String.IsNullOrEmpty(command)) return Unmapped;
            string name = command.ToLowerInvariant();
            if (name == "script" || name == "function") return Lookup(_Scripts.Value, name + "|" + subcommand?.ToLowerInvariant());
            return Lookup(_Scripts.Value, name);
        }

        /// <summary>
        /// Classify a parsed command payload: the first element is the command, the second its subcommand or first
        /// argument. A null or empty payload is <see cref="Unmapped"/>.
        /// </summary>
        /// <param name="arguments">Command and arguments, or null.</param>
        /// <param name="scripts">Whether the surface accepts script and function calls, with their scope from
        /// <see cref="ClassifyScript"/>. <c>SCRIPT</c> and <c>FUNCTION</c> stay denied.</param>
        /// <returns>The scope. Never null.</returns>
        public static OperationScope ClassifyCommand(IReadOnlyList<string>? arguments, bool scripts = false)
        {
            if (arguments == null || arguments.Count == 0) return Unmapped;
            OperationScope script = scripts ? ClassifyScript(arguments[0], null) : Unmapped;
            if (script.IsMapped) return script;
            return ClassifyResp(arguments[0], arguments.Count > 1 ? arguments[1] : null);
        }

        /// <summary>
        /// Classify a transaction payload (<c>/transaction</c>, <c>pepperx_transaction</c>, WebSocket
        /// <c>Transaction</c>): every command's scope, plus Update on Object, because a transaction mutates even when
        /// its commands only read (<c>AUTHENTICATION.md</c>, Query And Transaction Scope). Every scope must be permitted.
        /// </summary>
        /// <param name="commands">Commands, each a command and its arguments, or null.</param>
        /// <param name="scripts">Whether the surface accepts script and function calls (<see cref="ClassifyCommand"/>).</param>
        /// <returns>The scopes; a single <see cref="Unmapped"/> when the payload is null or empty, or contains a null or
        /// empty command. Never null or empty.</returns>
        public static List<OperationScope> ClassifyTransaction(IEnumerable<IReadOnlyList<string>?>? commands, bool scripts = false)
        {
            List<OperationScope> scopes = new List<OperationScope>();
            if (commands == null) return new List<OperationScope> { Unmapped };
            foreach (IReadOnlyList<string>? c in commands)
            {
                if (c == null || c.Count == 0) return new List<OperationScope> { Unmapped };
                scopes.Add(ClassifyCommand(c, scripts));
            }

            if (scopes.Count == 0) return new List<OperationScope> { Unmapped };
            scopes.Add(_TransactionBaseline);
            return scopes;
        }

        /// <summary>
        /// The scope of a request that names a version ID (D3 in <c>S3_VERSIONING_PLAN.md</c>). An object delete with a
        /// version ID (REST <c>DELETE .../object?versionId=</c>, S3 <c>DeleteObject?versionId=</c>, WebSocket
        /// <c>ObjectDelete</c> with <c>VersionId</c>, MCP <c>pepperx_object_delete</c> with <c>versionId</c>) permanently
        /// removes that version or delete marker, so it needs <c>ObjectVersion:Delete</c> instead of
        /// <c>Object:Delete</c>; its request type is <c>ObjectVersionDelete</c> and it keeps the original's gate and
        /// resource parameter. Every other scope is returned unchanged: reads with a version ID stay <c>Object:Read</c>.
        /// </summary>
        /// <param name="scope">The scope classified without regard to a version ID.</param>
        /// <param name="hasVersionId">Whether the request names a version ID (any value, even empty).</param>
        /// <returns>The scope to authorize. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="scope"/> is null.</exception>
        public static OperationScope WithVersionId(OperationScope scope, bool hasVersionId)
        {
            ArgumentNullException.ThrowIfNull(scope);
            if (!hasVersionId || !scope.IsMapped) return scope;
            if (!String.Equals(scope.RequestType, "ObjectDelete", StringComparison.Ordinal)) return scope;
            return new OperationScope(VersionDeleteRequestType, ResourceTypeEnum.ObjectVersion, OperationTypeEnum.Delete, scope.Gate, scope.IsAdminClass, scope.AllowSelf, scope.ResourceParameter, true);
        }

        /// <summary>
        /// The scope of an S3 request that names a snapshot (header <see cref="S3SnapshotHeader"/> or query
        /// <see cref="S3SnapshotQuery"/>): for a read in <see cref="S3SnapshotReads"/>, <c>SnapshotContent:Read</c> on the bucket
        /// with the original request type prefixed by <c>Snapshot</c> (<c>SnapshotGetObject</c>); for anything else the
        /// original scope (the caller refuses it with 405). A request naming no snapshot keeps its scope.
        /// </summary>
        /// <param name="operation">S3 operation name, or null.</param>
        /// <param name="scope">The scope classified without regard to a snapshot.</param>
        /// <param name="namesSnapshot">Whether the request names a snapshot.</param>
        /// <returns>The scope to authorize. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="scope"/> is null.</exception>
        public static OperationScope WithSnapshot(string? operation, OperationScope scope, bool namesSnapshot)
        {
            ArgumentNullException.ThrowIfNull(scope);
            if (!namesSnapshot || !scope.IsMapped || operation == null || !S3SnapshotReads.Contains(operation)) return scope;
            return new OperationScope("Snapshot" + operation, ResourceTypeEnum.SnapshotContent, OperationTypeEnum.Read, scope.Gate, false, false, scope.ResourceParameter, true);
        }

        #endregion

        #region Private-Methods

        private static OperationScope FromFlags(string name, DataTypeCommandFlagsEnum flags)
        {
            string upper = name.ToUpperInvariant();
            bool write = (flags & DataTypeCommandFlagsEnum.Write) != 0;
            bool read = (flags & DataTypeCommandFlagsEnum.ReadOnly) != 0;
            bool wide = (flags & DataTypeCommandFlagsEnum.ContainerWide) != 0;
            ResourceTypeEnum resource = upper.StartsWith("FT.", StringComparison.Ordinal) && !upper.StartsWith("FT.SUG", StringComparison.Ordinal) ? ResourceTypeEnum.SearchIndex : ResourceTypeEnum.Object;
            string requestType = "Resp:" + upper;

            if (write && wide) return new OperationScope(requestType, ResourceTypeEnum.Container, OperationTypeEnum.Delete, OperationGateEnum.Authorized, true, false, "container", true);
            if (write)
            {
                OperationTypeEnum op = OperationTypeEnum.Update;
                if (upper == "DEL" || upper == "UNLINK" || upper == "FT.DROPINDEX" || upper == "FT.DROP") op = OperationTypeEnum.Delete;
                else if (upper == "FT.CREATE") op = OperationTypeEnum.Create;
                return new OperationScope(requestType, resource, op, OperationGateEnum.Authorized, false, false, "container", true);
            }

            if (read) return new OperationScope(requestType, resource, OperationTypeEnum.Read, OperationGateEnum.Authorized, false, false, "container", true);
            return Unmapped;
        }

        private static OperationScope Match(List<RouteTemplate> routes, string method, string path, out Dictionary<string, string>? parameters)
        {
            parameters = null;
            if (String.IsNullOrEmpty(method) || String.IsNullOrEmpty(path)) return Unmapped;
            foreach (RouteTemplate route in routes)
            {
                if (route.TryMatch(method, path, out parameters)) return route.Scope;
            }

            parameters = null;
            return Unmapped;
        }

        private static OperationScope Lookup(Dictionary<string, OperationScope> table, string? name)
        {
            if (String.IsNullOrEmpty(name)) return Unmapped;
            return table.TryGetValue(name, out OperationScope? scope) ? scope : Unmapped;
        }

        private static OperationScope Authorized(string? requestType, ResourceTypeEnum resource, OperationTypeEnum operation, string? parameter = null, bool adminClass = false, bool allowSelf = false)
        {
            return new OperationScope(requestType, resource, operation, OperationGateEnum.Authorized, adminClass, allowSelf, parameter, true);
        }

        private static OperationScope Admin(string? requestType, ResourceTypeEnum resource, OperationTypeEnum operation, string? parameter = null, bool allowSelf = false)
        {
            return new OperationScope(requestType, resource, operation, OperationGateEnum.Authorized, true, allowSelf, parameter, true);
        }

        private static OperationScope Listing(string requestType, ResourceTypeEnum resource, bool adminClass = false)
        {
            return new OperationScope(requestType, resource, OperationTypeEnum.Read, OperationGateEnum.Authorized, adminClass, false, null, true, false, true);
        }

        private static OperationScope SystemOnly(string? requestType, ResourceTypeEnum resource, OperationTypeEnum operation)
        {
            return new OperationScope(requestType, resource, operation, OperationGateEnum.SystemOnly, true, false, null, true);
        }

        private static OperationScope AuthenticatedOnly(string requestType)
        {
            return new OperationScope(requestType, ResourceTypeEnum.Session, OperationTypeEnum.Read, OperationGateEnum.Authenticated, false, false, null, true);
        }

        private static OperationScope Anonymous(string requestType)
        {
            return new OperationScope(requestType, ResourceTypeEnum.Session, OperationTypeEnum.Read, OperationGateEnum.Anonymous, false, false, null, true);
        }

        private static OperationScope Payload(string requestType, string? parameter)
        {
            return new OperationScope(requestType, ResourceTypeEnum.Object, OperationTypeEnum.Write, OperationGateEnum.Authorized, false, false, parameter, true, true);
        }

        private static List<RouteTemplate> Sort(List<RouteTemplate> routes)
        {
            List<RouteTemplate> sorted = new List<RouteTemplate>(routes);
            sorted.Sort((a, b) => b.LiteralCount.CompareTo(a.LiteralCount));
            return sorted;
        }

        private static void Collection(List<RouteTemplate> r, string basePath, string idParameter, ResourceTypeEnum resource, string noun, bool allowSelfRead)
        {
            r.Add(new RouteTemplate("GET", basePath, Admin(noun + "List", resource, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("POST", basePath + "/enumerate", Admin(noun + "Enumerate", resource, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("PUT", basePath, Admin(noun + "Create", resource, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("GET", basePath + "/{" + idParameter + "}", Admin(noun + "Read", resource, OperationTypeEnum.Read, allowSelfRead ? idParameter : null, allowSelfRead)));
            r.Add(new RouteTemplate("PUT", basePath + "/{" + idParameter + "}", Admin(noun + "Update", resource, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("DELETE", basePath + "/{" + idParameter + "}", Admin(noun + "Delete", resource, OperationTypeEnum.Admin)));
        }

        private static void SystemCollection(List<RouteTemplate> r, string basePath, string idParameter, ResourceTypeEnum resource, string noun)
        {
            r.Add(new RouteTemplate("GET", basePath, SystemOnly(noun + "List", resource, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("POST", basePath + "/enumerate", SystemOnly(noun + "Enumerate", resource, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("PUT", basePath, SystemOnly(noun + "Create", resource, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("GET", basePath + "/{" + idParameter + "}", SystemOnly(noun + "Read", resource, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("PUT", basePath + "/{" + idParameter + "}", SystemOnly(noun + "Update", resource, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("DELETE", basePath + "/{" + idParameter + "}", SystemOnly(noun + "Delete", resource, OperationTypeEnum.Admin)));
        }

        private static List<RouteTemplate> BuildManagement()
        {
            List<RouteTemplate> r = new List<RouteTemplate>();

            // Anonymous: probes, OpenAPI, and token issuance (which authenticates the email and password itself).
            r.Add(new RouteTemplate("GET", "/", Anonymous("Root")));
            r.Add(new RouteTemplate("HEAD", "/", Anonymous("Root")));
            r.Add(new RouteTemplate("GET", Constants.HealthPath, Anonymous("Health")));
            r.Add(new RouteTemplate("GET", Constants.ReadyPath, Anonymous("Ready")));
            r.Add(new RouteTemplate("GET", "/openapi.json", Anonymous("OpenApi")));
            r.Add(new RouteTemplate("GET", "/swagger", Anonymous("OpenApi")));
            r.Add(new RouteTemplate("POST", "/v1.0/token", Anonymous("TokenIssue")));

            // Authenticated: the caller's own token and identity.
            r.Add(new RouteTemplate("POST", "/v1.0/token/refresh", AuthenticatedOnly("TokenRefresh")));
            r.Add(new RouteTemplate("GET", "/v1.0/token", AuthenticatedOnly("TokenRead")));
            r.Add(new RouteTemplate("GET", "/v1.0/token/details", AuthenticatedOnly("TokenDetails")));
            r.Add(new RouteTemplate("DELETE", "/v1.0/token", AuthenticatedOnly("TokenRevoke")));
            r.Add(new RouteTemplate("GET", "/v1.0/whoami", AuthenticatedOnly("WhoAmI")));

            // System administrators only: accounts, administrators, the tenant list, proxy, settings, restart.
            SystemCollection(r, "/v1.0/accounts", "accountGuid", ResourceTypeEnum.Account, "Account");
            SystemCollection(r, "/v1.0/admins", "adminGuid", ResourceTypeEnum.Admin, "Admin");
            r.Add(new RouteTemplate("GET", "/v1.0/tenants", SystemOnly("TenantList", ResourceTypeEnum.Tenant, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("POST", "/v1.0/tenants/enumerate", SystemOnly("TenantEnumerate", ResourceTypeEnum.Tenant, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("PUT", "/v1.0/tenants", SystemOnly("TenantCreate", ResourceTypeEnum.Tenant, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("DELETE", _Tenant, SystemOnly("TenantDelete", ResourceTypeEnum.Tenant, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("DELETE", _Tenant + "/nuke", SystemOnly("TenantNuke", ResourceTypeEnum.Tenant, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("GET", "/v1.0/audit", SystemOnly("AuditListAll", ResourceTypeEnum.Audit, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("POST", "/v1.0/audit/enumerate", SystemOnly("AuditEnumerateAll", ResourceTypeEnum.Audit, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("GET", "/v1.0/audit/{auditGuid}", SystemOnly("AuditReadAll", ResourceTypeEnum.Audit, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("DELETE", "/v1.0/audit/{auditGuid}", SystemOnly("AuditDeleteAll", ResourceTypeEnum.Audit, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("POST", "/v1.0/audit/delete", SystemOnly("AuditDeleteManyAll", ResourceTypeEnum.Audit, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("POST", "/v1.0/audit/prune", SystemOnly("AuditPruneAll", ResourceTypeEnum.Audit, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("GET", "/v1.0/proxy/nodes", SystemOnly("ProxyNodes", ResourceTypeEnum.Proxy, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("GET", "/v1.0/proxy/instances", SystemOnly("ProxyInstances", ResourceTypeEnum.Proxy, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("POST", "/v1.0/proxy/nodes/{nodeId}/drain", SystemOnly("ProxyDrain", ResourceTypeEnum.Proxy, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("POST", "/v1.0/proxy/nodes/{nodeId}/undrain", SystemOnly("ProxyUndrain", ResourceTypeEnum.Proxy, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("GET", "/v1.0/settings", SystemOnly("SettingsRead", ResourceTypeEnum.Settings, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("PUT", "/v1.0/settings", SystemOnly("SettingsUpdate", ResourceTypeEnum.Settings, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("POST", "/v1.0/restart", SystemOnly("Restart", ResourceTypeEnum.Settings, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("GET", "/v1.0/containers/findings", SystemOnly("ContainerFindings", ResourceTypeEnum.Container, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("POST", _Tenant + "/containers/adopt", SystemOnly("ContainerAdopt", ResourceTypeEnum.Container, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("POST", _Tenant + "/containers/{containerGuid}/release", SystemOnly("ContainerRelease", ResourceTypeEnum.Container, OperationTypeEnum.Admin)));

            // Tenant metadata.
            r.Add(new RouteTemplate("GET", _Tenant, Authorized("TenantRead", ResourceTypeEnum.Tenant, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("PUT", _Tenant, Admin("TenantUpdate", ResourceTypeEnum.Tenant, OperationTypeEnum.Admin)));

            // Identity management: admin-class, never the unassigned fallback (W5.7).
            Collection(r, _Tenant + "/users", "userGuid", ResourceTypeEnum.User, "User", true);
            Collection(r, _Tenant + "/credentials", "credentialGuid", ResourceTypeEnum.Credential, "Credential", true);
            r.Add(new RouteTemplate("POST", _Tenant + "/credentials/{credentialGuid}/rotate", Admin("CredentialRotate", ResourceTypeEnum.Credential, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("GET", _Tenant + "/sessions", Admin("SessionList", ResourceTypeEnum.Session, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("POST", _Tenant + "/sessions/enumerate", Admin("SessionEnumerate", ResourceTypeEnum.Session, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("DELETE", _Tenant + "/sessions/{sessionGuid}", Admin("SessionRevoke", ResourceTypeEnum.Session, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("DELETE", _Tenant + "/users/{userGuid}/sessions", Admin("SessionRevokeUser", ResourceTypeEnum.Session, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("PUT", _Tenant + "/users/{userGuid}/smb-password", Admin("SmbPasswordSet", ResourceTypeEnum.User, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("DELETE", _Tenant + "/users/{userGuid}/smb-password", Admin("SmbPasswordRemove", ResourceTypeEnum.User, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("DELETE", _Tenant + "/users/{userGuid}/nuke", Admin("UserNuke", ResourceTypeEnum.User, OperationTypeEnum.Admin)));
            Collection(r, _Tenant + "/roles", "roleGuid", ResourceTypeEnum.Role, "Role", false);
            r.Add(new RouteTemplate("GET", _Tenant + "/roles/builtin", Admin("RoleListBuiltIn", ResourceTypeEnum.Role, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("POST", _Tenant + "/roles/{roleGuid}/clone", Admin("RoleClone", ResourceTypeEnum.Role, OperationTypeEnum.Admin)));
            Collection(r, _Tenant + "/permissions", "permissionGuid", ResourceTypeEnum.Permission, "Permission", false);
            Collection(r, _Tenant + "/rolepermissionmaps", "mapGuid", ResourceTypeEnum.Role, "RolePermissionMap", false);
            Collection(r, _Tenant + "/userroleassignments", "assignmentGuid", ResourceTypeEnum.Assignment, "UserRoleAssignment", false);
            Collection(r, _Tenant + "/userrolemaps", "mapGuid", ResourceTypeEnum.Assignment, "UserRoleMap", false);
            Collection(r, _Tenant + "/credentialscopeassignments", "assignmentGuid", ResourceTypeEnum.Assignment, "CredentialScopeAssignment", false);

            // Effective permission inspection: Admin on Admin, or the principal itself (AUTHENTICATION.md).
            r.Add(new RouteTemplate("GET", _Tenant + "/users/{userGuid}/permissions", Admin("UserEffectivePermissions", ResourceTypeEnum.Admin, OperationTypeEnum.Admin, "userGuid", true)));
            r.Add(new RouteTemplate("GET", _Tenant + "/credentials/{credentialGuid}/permissions", Admin("CredentialEffectivePermissions", ResourceTypeEnum.Admin, OperationTypeEnum.Admin, "credentialGuid", true)));

            // Audit, tenant-scoped.
            r.Add(new RouteTemplate("GET", _Tenant + "/audit", Admin("AuditList", ResourceTypeEnum.Audit, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("POST", _Tenant + "/audit/enumerate", Admin("AuditEnumerate", ResourceTypeEnum.Audit, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("GET", _Tenant + "/audit/{auditGuid}", Admin("AuditRead", ResourceTypeEnum.Audit, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("DELETE", _Tenant + "/audit/{auditGuid}", Admin("AuditDelete", ResourceTypeEnum.Audit, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("POST", _Tenant + "/audit/delete", Admin("AuditDeleteMany", ResourceTypeEnum.Audit, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("POST", _Tenant + "/audit/prune", Admin("AuditPrune", ResourceTypeEnum.Audit, OperationTypeEnum.Admin)));

            // Warden request history, filtered to the caller's tenant.
            r.Add(new RouteTemplate("GET", "/v1.0/api/request-history", Admin("RequestHistoryList", ResourceTypeEnum.RequestHistory, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("POST", "/v1.0/api/request-history/enumerate", Admin("RequestHistoryEnumerate", ResourceTypeEnum.RequestHistory, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("GET", "/v1.0/api/request-history/summary", Admin("RequestHistorySummary", ResourceTypeEnum.RequestHistory, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("GET", "/v1.0/api/request-history/{id}", Admin("RequestHistoryRead", ResourceTypeEnum.RequestHistory, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("DELETE", "/v1.0/api/request-history/{id}", Admin("RequestHistoryDelete", ResourceTypeEnum.RequestHistory, OperationTypeEnum.Delete)));
            r.Add(new RouteTemplate("DELETE", "/v1.0/api/request-history", Admin("RequestHistoryDeleteMany", ResourceTypeEnum.RequestHistory, OperationTypeEnum.Delete)));

            // The frontend container registry (W7), tenant view.
            r.Add(new RouteTemplate("GET", _Tenant + "/containers", Listing("ContainerRegistryList", ResourceTypeEnum.Container)));
            r.Add(new RouteTemplate("POST", _Tenant + "/containers/enumerate", Listing("ContainerRegistryEnumerate", ResourceTypeEnum.Container)));
            r.Add(new RouteTemplate("GET", _Tenant + "/containers/{containerGuid}", Authorized("ContainerRegistryRead", ResourceTypeEnum.Container, OperationTypeEnum.Read, "containerGuid")));
            r.Add(new RouteTemplate("PUT", _Tenant + "/containers/{containerGuid}/file-access", Admin("ContainerFileAccess", ResourceTypeEnum.Container, OperationTypeEnum.Update, "containerGuid")));
            r.Add(new RouteTemplate("PUT", _Tenant + "/containers/{containerGuid}/resp-index", Authorized("ContainerRegistryRespIndex", ResourceTypeEnum.Container, OperationTypeEnum.Update, "containerGuid")));

            // Protection policies published to tenants.
            r.Add(new RouteTemplate("GET", "/v1.0/protection-policies/{policyId}/publication", SystemOnly("ProtectionPolicyPublicationRead", ResourceTypeEnum.Node, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("PUT", "/v1.0/protection-policies/{policyId}/publication", SystemOnly("ProtectionPolicyPublicationUpdate", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("GET", _Tenant + "/protection-policies", Listing("TenantProtectionPolicyList", ResourceTypeEnum.Container)));
            r.Add(new RouteTemplate("POST", _Tenant + "/protection-policies/enumerate", Listing("TenantProtectionPolicyEnumerate", ResourceTypeEnum.Container)));

            // File protocols (FP9): tenant settings, client certificates on credentials, Kerberos realms. Admin-class.
            r.Add(new RouteTemplate("GET", _Tenant + "/file-protocols", Admin("FileProtocolsRead", ResourceTypeEnum.Tenant, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("GET", _Tenant + "/file-protocols/connect", AuthenticatedOnly("FileProtocolsConnect")));
            r.Add(new RouteTemplate("PUT", _Tenant + "/file-protocols", Admin("FileProtocolsUpdate", ResourceTypeEnum.Tenant, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("GET", _Tenant + "/file-protocols/holds", Admin("FileHoldsRead", ResourceTypeEnum.Tenant, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("POST", _Tenant + "/file-protocols/holds/enumerate", Admin("FileHoldsRead", ResourceTypeEnum.Tenant, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("POST", _Tenant + "/file-protocols/holds/release", Admin("FileHoldsRelease", ResourceTypeEnum.Tenant, OperationTypeEnum.Admin)));
            Collection(r, _Tenant + "/credentials/{credentialGuid}/certificates", "certificateGuid", ResourceTypeEnum.Credential, "ClientCertificate", false);
            Collection(r, _Tenant + "/kerberos-realms", "realmGuid", ResourceTypeEnum.Tenant, "KerberosRealm", false);
            r.Add(new RouteTemplate("PUT", _Tenant + "/kerberos-realms/{realmGuid}/keytab", Admin("KerberosKeytabUpload", ResourceTypeEnum.Tenant, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("DELETE", _Tenant + "/kerberos-realms/{realmGuid}/keytab", Admin("KerberosKeytabRemove", ResourceTypeEnum.Tenant, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("GET", _Tenant + "/kerberos-realms/{realmGuid}/principals", Admin("KerberosPrincipalMapList", ResourceTypeEnum.Tenant, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("POST", _Tenant + "/kerberos-realms/{realmGuid}/principals/enumerate", Admin("KerberosPrincipalMapEnumerate", ResourceTypeEnum.Tenant, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("PUT", _Tenant + "/kerberos-realms/{realmGuid}/principals", Admin("KerberosPrincipalMapCreate", ResourceTypeEnum.Tenant, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("GET", _Tenant + "/kerberos-realms/{realmGuid}/principals/{mapGuid}", Admin("KerberosPrincipalMapRead", ResourceTypeEnum.Tenant, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("DELETE", _Tenant + "/kerberos-realms/{realmGuid}/principals/{mapGuid}", Admin("KerberosPrincipalMapDelete", ResourceTypeEnum.Tenant, OperationTypeEnum.Admin)));

            return Sort(r);
        }

        private static List<RouteTemplate> BuildRest()
        {
            List<RouteTemplate> r = new List<RouteTemplate>();
            const string c = "/v1.0/containers/{container}";

            r.Add(new RouteTemplate("GET", "/", Anonymous("Root")));
            r.Add(new RouteTemplate("HEAD", "/", Anonymous("Root")));
            r.Add(new RouteTemplate("GET", "/v1.0/api/health", Anonymous("Health")));
            r.Add(new RouteTemplate("GET", "/openapi.json", Anonymous("OpenApi")));
            r.Add(new RouteTemplate("GET", "/swagger", Anonymous("OpenApi")));

            // Token routes are answered by Warden itself on the REST data port too (D7).
            r.Add(new RouteTemplate("POST", "/v1.0/token", Anonymous("TokenIssue")));
            r.Add(new RouteTemplate("POST", "/v1.0/token/refresh", AuthenticatedOnly("TokenRefresh")));
            r.Add(new RouteTemplate("GET", "/v1.0/token", AuthenticatedOnly("TokenRead")));
            r.Add(new RouteTemplate("GET", "/v1.0/token/details", AuthenticatedOnly("TokenDetails")));
            r.Add(new RouteTemplate("DELETE", "/v1.0/token", AuthenticatedOnly("TokenRevoke")));
            r.Add(new RouteTemplate("GET", "/v1.0/whoami", AuthenticatedOnly("WhoAmI")));

            // Containers.
            r.Add(new RouteTemplate("PUT", "/v1.0/containers", Authorized("ContainerCreate", ResourceTypeEnum.Container, OperationTypeEnum.Create)));
            r.Add(new RouteTemplate("GET", "/v1.0/containers", Listing("ContainerList", ResourceTypeEnum.Container)));
            r.Add(new RouteTemplate("POST", "/v1.0/containers/enumerate", Listing("ContainerEnumerate", ResourceTypeEnum.Container)));
            r.Add(new RouteTemplate("GET", c, Authorized("ContainerRead", ResourceTypeEnum.Container, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("HEAD", c, Authorized("ContainerExists", ResourceTypeEnum.Container, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("DELETE", c, Authorized("ContainerDelete", ResourceTypeEnum.Container, OperationTypeEnum.Delete, "container")));
            r.Add(new RouteTemplate("PUT", c + "/tags", Authorized("ContainerUpdateTags", ResourceTypeEnum.Container, OperationTypeEnum.Update, "container")));
            r.Add(new RouteTemplate("GET", c + "/cache", Authorized("ContainerReadCache", ResourceTypeEnum.Container, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("PUT", c + "/cache", Authorized("ContainerUpdateCache", ResourceTypeEnum.Container, OperationTypeEnum.Update, "container")));
            r.Add(new RouteTemplate("PUT", c + "/resp-index", Authorized("ContainerUpdateRespIndex", ResourceTypeEnum.Container, OperationTypeEnum.Update, "container")));
            r.Add(new RouteTemplate("PUT", c + "/multipart-expiry", Authorized("ContainerUpdateMultipartExpiry", ResourceTypeEnum.Container, OperationTypeEnum.Update, "container")));
            r.Add(new RouteTemplate("PUT", c + "/default-ttl", Authorized("ContainerUpdateDefaultTtl", ResourceTypeEnum.Container, OperationTypeEnum.Update, "container")));

            // Versioning and retention (S3_VERSIONING_PLAN.md V9, D3): configuration is the container's.
            r.Add(new RouteTemplate("GET", c + "/versioning", Authorized("ContainerVersioningRead", ResourceTypeEnum.Container, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("PUT", c + "/versioning", Authorized("ContainerVersioningUpdate", ResourceTypeEnum.Container, OperationTypeEnum.Update, "container")));
            r.Add(new RouteTemplate("GET", c + "/retention", Authorized("ContainerRetentionRead", ResourceTypeEnum.Container, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("PUT", c + "/retention", Authorized("ContainerRetentionUpdate", ResourceTypeEnum.Container, OperationTypeEnum.Update, "container")));

            // Multipart uploads write objects.
            r.Add(new RouteTemplate("GET", c + "/multipart-uploads", Authorized("MultipartList", ResourceTypeEnum.Object, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("POST", c + "/multipart-uploads", Authorized("MultipartInitiate", ResourceTypeEnum.Object, OperationTypeEnum.Update, "container")));
            r.Add(new RouteTemplate("DELETE", c + "/multipart-uploads/{uploadId}", Authorized("MultipartAbort", ResourceTypeEnum.Object, OperationTypeEnum.Update, "container")));
            r.Add(new RouteTemplate("PUT", c + "/multipart-uploads/{uploadId}/parts/{partNumber}", Authorized("MultipartUploadPart", ResourceTypeEnum.Object, OperationTypeEnum.Update, "container")));
            r.Add(new RouteTemplate("GET", c + "/multipart-uploads/{uploadId}/parts", Authorized("MultipartListParts", ResourceTypeEnum.Object, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("GET", c + "/multipart-uploads/{uploadId}/parts/{partNumber}", Authorized("MultipartReadPart", ResourceTypeEnum.Object, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("DELETE", c + "/multipart-uploads/{uploadId}/parts/{partNumber}", Authorized("MultipartDeletePart", ResourceTypeEnum.Object, OperationTypeEnum.Update, "container")));
            r.Add(new RouteTemplate("POST", c + "/multipart-uploads/{uploadId}/complete", Authorized("MultipartComplete", ResourceTypeEnum.Object, OperationTypeEnum.Update, "container")));

            // Objects.
            r.Add(new RouteTemplate("PUT", c + "/object", Authorized("ObjectWrite", ResourceTypeEnum.Object, OperationTypeEnum.Update, "container")));
            r.Add(new RouteTemplate("POST", c + "/object", Authorized("ObjectWriteEnvelope", ResourceTypeEnum.Object, OperationTypeEnum.Update, "container")));
            r.Add(new RouteTemplate("GET", c + "/object", Authorized("ObjectRead", ResourceTypeEnum.Object, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("HEAD", c + "/object", Authorized("ObjectExists", ResourceTypeEnum.Object, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("DELETE", c + "/object", Authorized("ObjectDelete", ResourceTypeEnum.Object, OperationTypeEnum.Delete, "container")));
            r.Add(new RouteTemplate("GET", c + "/object/metadata", Authorized("ObjectReadMetadata", ResourceTypeEnum.Object, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("PUT", c + "/object/metadata", Authorized("ObjectUpdateMetadata", ResourceTypeEnum.Object, OperationTypeEnum.Update, "container")));
            r.Add(new RouteTemplate("PUT", c + "/object/expiry", Authorized("ObjectUpdateExpiry", ResourceTypeEnum.Object, OperationTypeEnum.Update, "container")));
            r.Add(new RouteTemplate("GET", c + "/objects", Authorized("ObjectList", ResourceTypeEnum.Object, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("POST", c + "/objects/enumerate", Authorized("ObjectEnumerate", ResourceTypeEnum.Object, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("POST", "/v1.0/objects/enumerate", Listing("SearchEnumerate", ResourceTypeEnum.Object)));

            // Object versions: listing and restoring read and write objects; DELETE .../object with a versionId is
            // ObjectVersion:Delete through WithVersionId.
            r.Add(new RouteTemplate("GET", c + "/versions", Authorized("ObjectVersionList", ResourceTypeEnum.Object, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("POST", c + "/versions/enumerate", Authorized("ObjectVersionEnumerate", ResourceTypeEnum.Object, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("POST", c + "/object/restore", Authorized("ObjectVersionRestore", ResourceTypeEnum.Object, OperationTypeEnum.Update, "container")));

            // The node filesystem API (archive/FILE_PROTOCOLS_PLAN.md FP6, design/files/DX.md): reads are Object:Read, creating a name is
            // Object:Create, changing bytes, attributes, or a name is Object:Update, removing a name is Object:Delete, as are
            // reading and stopping a delete of several (FP28). The
            // protocol state routes are Warden's own (it keeps the NFS and SMB state it hosts there) and refused to tenants.
            string fs = c + "/fs";
            r.Add(new RouteTemplate("GET", fs + "/resolve", Authorized("FileResolve", ResourceTypeEnum.Object, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("GET", fs + "/objects/{id}", Authorized("FileObjectRead", ResourceTypeEnum.Object, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("PATCH", fs + "/objects/{id}", Authorized("FileAttributesUpdate", ResourceTypeEnum.Object, OperationTypeEnum.Update, "container")));
            r.Add(new RouteTemplate("GET", fs + "/objects/{id}/entries", Authorized("FileEntryList", ResourceTypeEnum.Object, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("POST", fs + "/objects/{id}/entries/enumerate", Authorized("FileEntryEnumerate", ResourceTypeEnum.Object, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("POST", fs + "/objects/{id}/entries", Authorized("FileEntryCreate", ResourceTypeEnum.Object, OperationTypeEnum.Create, "container")));
            r.Add(new RouteTemplate("DELETE", fs + "/objects/{id}/entries", Authorized("FileEntryDelete", ResourceTypeEnum.Object, OperationTypeEnum.Delete, "container")));
            r.Add(new RouteTemplate("GET", fs + "/objects/{id}/data", Authorized("FileDataRead", ResourceTypeEnum.Object, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("PUT", fs + "/objects/{id}/data", Authorized("FileDataWrite", ResourceTypeEnum.Object, OperationTypeEnum.Update, "container")));
            r.Add(new RouteTemplate("POST", fs + "/objects/{id}/commit", Authorized("FileCommit", ResourceTypeEnum.Object, OperationTypeEnum.Update, "container")));
            r.Add(new RouteTemplate("POST", fs + "/rename", Authorized(FileRenameRequestType, ResourceTypeEnum.Object, OperationTypeEnum.Update, "container")));
            r.Add(new RouteTemplate("POST", fs + "/delete", Authorized("FileDelete", ResourceTypeEnum.Object, OperationTypeEnum.Delete, "container")));
            r.Add(new RouteTemplate("GET", fs + "/delete/{jobId}", Authorized("FileDeleteRead", ResourceTypeEnum.Object, OperationTypeEnum.Delete, "container")));
            r.Add(new RouteTemplate("DELETE", fs + "/delete/{jobId}", Authorized("FileDeleteCancel", ResourceTypeEnum.Object, OperationTypeEnum.Delete, "container")));
            r.Add(new RouteTemplate("POST", fs + "/zip", Authorized(FileZipRequestType, ResourceTypeEnum.Object, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("POST", fs + "/link", Authorized("FileLink", ResourceTypeEnum.Object, OperationTypeEnum.Create, "container")));
            r.Add(new RouteTemplate("POST", fs + "/state/clients", SystemOnly("FileStateClientRegister", ResourceTypeEnum.Object, OperationTypeEnum.Write)));
            r.Add(new RouteTemplate("POST", fs + "/state/clients/{clientId}/renew", SystemOnly("FileStateClientRenew", ResourceTypeEnum.Object, OperationTypeEnum.Write)));
            r.Add(new RouteTemplate("POST", fs + "/state/locks", SystemOnly("FileStateLock", ResourceTypeEnum.Object, OperationTypeEnum.Write)));
            r.Add(new RouteTemplate("DELETE", fs + "/state/locks/{lockId}", SystemOnly("FileStateUnlock", ResourceTypeEnum.Object, OperationTypeEnum.Write)));
            r.Add(new RouteTemplate("POST", fs + "/state/opens", SystemOnly("FileStateOpen", ResourceTypeEnum.Object, OperationTypeEnum.Write)));
            r.Add(new RouteTemplate("DELETE", fs + "/state/opens/{openId}", SystemOnly("FileStateClose", ResourceTypeEnum.Object, OperationTypeEnum.Write)));
            r.Add(new RouteTemplate("POST", fs + "/state/grants", SystemOnly("FileStateGrant", ResourceTypeEnum.Object, OperationTypeEnum.Write)));
            r.Add(new RouteTemplate("GET", fs + "/state/grants", SystemOnly("FileStateGrantList", ResourceTypeEnum.Object, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("DELETE", fs + "/state/grants/{grantId}", SystemOnly("FileStateGrantReturn", ResourceTypeEnum.Object, OperationTypeEnum.Write)));
            string instances = "/v1.0/fs/state/instances/{instanceId}";
            r.Add(new RouteTemplate("PUT", instances, SystemOnly("FileStateInstanceRegister", ResourceTypeEnum.Object, OperationTypeEnum.Write)));
            r.Add(new RouteTemplate("POST", instances + "/renew", SystemOnly("FileStateInstanceRenew", ResourceTypeEnum.Object, OperationTypeEnum.Write)));
            r.Add(new RouteTemplate("DELETE", instances, SystemOnly("FileStateInstanceRemove", ResourceTypeEnum.Object, OperationTypeEnum.Write)));
            r.Add(new RouteTemplate("POST", instances + "/nfs", SystemOnly("FileStateNfs", ResourceTypeEnum.Object, OperationTypeEnum.Write)));
            r.Add(new RouteTemplate("GET", instances + "/releases", SystemOnly("FileStateReleases", ResourceTypeEnum.Object, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("POST", instances + "/releases", SystemOnly("FileStateReleaseAnswer", ResourceTypeEnum.Object, OperationTypeEnum.Write)));
            r.Add(new RouteTemplate("POST", instances + "/smb", SystemOnly("FileStateSmb", ResourceTypeEnum.Object, OperationTypeEnum.Write)));

            // Payload-classified commands and transactions.
            r.Add(new RouteTemplate("POST", c + "/command", Payload("Command", "container")));
            r.Add(new RouteTemplate("POST", c + "/transaction", Payload("Transaction", "container")));

            // Search indexes.
            r.Add(new RouteTemplate("GET", c + "/indexes", Authorized("SearchIndexList", ResourceTypeEnum.SearchIndex, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("GET", c + "/indexes/{name}", Authorized("SearchIndexRead", ResourceTypeEnum.SearchIndex, OperationTypeEnum.Read, "container")));

            // Backups and restores: admin-class (W5.7). The resource is the backup's container.
            r.Add(new RouteTemplate("GET", "/v1.0/backups", Listing("BackupList", ResourceTypeEnum.Backup, true)));
            r.Add(new RouteTemplate("POST", "/v1.0/backups/enumerate", Listing("BackupEnumerate", ResourceTypeEnum.Backup, true)));
            r.Add(new RouteTemplate("GET", "/v1.0/backups/{id}", Admin("BackupRead", ResourceTypeEnum.Backup, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("POST", "/v1.0/backups", Admin("BackupCreate", ResourceTypeEnum.Backup, OperationTypeEnum.Admin, "container")));
            r.Add(new RouteTemplate("DELETE", "/v1.0/backups/{id}", Admin("BackupDelete", ResourceTypeEnum.Backup, OperationTypeEnum.Admin, "container")));
            r.Add(new RouteTemplate("POST", "/v1.0/backups/{id}/restore", Admin("BackupRestore", ResourceTypeEnum.Backup, OperationTypeEnum.Admin, "container")));

            // Snapshots, clones, rollback, restore, and schedules (archive/SNAPSHOTS_AND_CLONES_PLAN.md SN13). The resource is the
            // container the snapshot was taken of; a clone also needs Container:Create, checked when it is provisioned.
            r.Add(new RouteTemplate("POST", c + "/snapshots", Authorized("SnapshotCreate", ResourceTypeEnum.Snapshot, OperationTypeEnum.Create, "container")));
            r.Add(new RouteTemplate("GET", c + "/snapshots", Authorized("SnapshotList", ResourceTypeEnum.Snapshot, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("POST", c + "/snapshots/enumerate", Authorized("SnapshotEnumerate", ResourceTypeEnum.Snapshot, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("GET", c + "/snapshots/{snapshot}", Authorized("SnapshotRead", ResourceTypeEnum.Snapshot, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("DELETE", c + "/snapshots/{snapshot}", Authorized("SnapshotDelete", ResourceTypeEnum.Snapshot, OperationTypeEnum.Delete, "container")));
            r.Add(new RouteTemplate("GET", c + "/snapshots/{snapshot}/objects", Authorized("SnapshotObjectList", ResourceTypeEnum.SnapshotContent, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("POST", c + "/snapshots/{snapshot}/objects/enumerate", Authorized("SnapshotObjectEnumerate", ResourceTypeEnum.SnapshotContent, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("GET", c + "/snapshots/{snapshot}/object", Authorized("SnapshotObjectRead", ResourceTypeEnum.SnapshotContent, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("HEAD", c + "/snapshots/{snapshot}/object", Authorized("SnapshotObjectHead", ResourceTypeEnum.SnapshotContent, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("GET", c + "/snapshots/{snapshot}/object/metadata", Authorized("SnapshotObjectReadMetadata", ResourceTypeEnum.SnapshotContent, OperationTypeEnum.Read, "container")));
            // Snapshots as folders and files (archive/FILE_PROTOCOLS_PLAN.md FP25); also what Warden's own NFS and SMB servers read.
            r.Add(new RouteTemplate("GET", c + "/snapshots/{snapshot}/fs/entry", Authorized("SnapshotFileRead", ResourceTypeEnum.SnapshotContent, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("GET", c + "/snapshots/{snapshot}/fs/entries", Authorized("SnapshotFileList", ResourceTypeEnum.SnapshotContent, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("GET", c + "/snapshots/{snapshot}/fs/data", Authorized("SnapshotFileDataRead", ResourceTypeEnum.SnapshotContent, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("GET", c + "/fs/objects/{id}/snapshots", Authorized("SnapshotFolderList", ResourceTypeEnum.Snapshot, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("POST", c + "/snapshots/{snapshot}/rollback", Admin("SnapshotRollback", ResourceTypeEnum.Snapshot, OperationTypeEnum.Admin, "container")));
            r.Add(new RouteTemplate("POST", c + "/snapshots/{snapshot}/rollback/preview", Admin("SnapshotRollbackPreview", ResourceTypeEnum.Snapshot, OperationTypeEnum.Admin, "container")));
            r.Add(new RouteTemplate("POST", c + "/snapshots/{snapshot}/restore", Admin("SnapshotRestore", ResourceTypeEnum.Snapshot, OperationTypeEnum.Admin, "container")));
            r.Add(new RouteTemplate("POST", c + "/snapshots/{snapshot}/clone", Authorized(CloneFromSnapshotRequestType, ResourceTypeEnum.SnapshotContent, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("POST", c + "/clone", Authorized(CloneFromContainerRequestType, ResourceTypeEnum.Snapshot, OperationTypeEnum.Create, "container")));
            r.Add(new RouteTemplate("GET", c + "/clone", Authorized("CloneRead", ResourceTypeEnum.Container, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("GET", c + "/snapshot-space", Authorized("SnapshotSpaceRead", ResourceTypeEnum.Snapshot, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("GET", c + "/lineage", Authorized("ContainerLineageRead", ResourceTypeEnum.Container, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("GET", c + "/snapshot-schedules", Authorized("SnapshotScheduleList", ResourceTypeEnum.Snapshot, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("POST", c + "/snapshot-schedules/enumerate", Authorized("SnapshotScheduleEnumerate", ResourceTypeEnum.Snapshot, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("POST", c + "/snapshot-schedules/{schedule}/preview", Authorized("SnapshotSchedulePreview", ResourceTypeEnum.Snapshot, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("GET", c + "/snapshot-schedules/{schedule}", Authorized("SnapshotScheduleRead", ResourceTypeEnum.Snapshot, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("PUT", c + "/snapshot-schedules/{schedule}", Admin("SnapshotScheduleUpdate", ResourceTypeEnum.Snapshot, OperationTypeEnum.Admin, "container")));
            r.Add(new RouteTemplate("DELETE", c + "/snapshot-schedules/{schedule}", Admin("SnapshotScheduleDelete", ResourceTypeEnum.Snapshot, OperationTypeEnum.Admin, "container")));
            r.Add(new RouteTemplate("GET", "/v1.0/snapshots", Listing("SnapshotListAll", ResourceTypeEnum.Snapshot)));
            r.Add(new RouteTemplate("POST", "/v1.0/snapshots/enumerate", Listing("SnapshotEnumerateAll", ResourceTypeEnum.Snapshot)));
            r.Add(new RouteTemplate("GET", "/v1.0/snapshots/{id}", Authorized("SnapshotReadById", ResourceTypeEnum.Snapshot, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("DELETE", "/v1.0/snapshots/{id}", Authorized("SnapshotDeleteById", ResourceTypeEnum.Snapshot, OperationTypeEnum.Delete, "container")));

            // Analytics: per-container views (P5's containers filter), node-wide views are system only.
            foreach (string view in new string[] { "series", "breakdown", "histogram", "slow-requests", "top-keys" })
            {
                r.Add(new RouteTemplate("GET", "/v1.0/admin/analytics/" + view, Authorized("Analytics", ResourceTypeEnum.Analytics, OperationTypeEnum.Read, "containers")));
            }

            foreach (string view in new string[] { "gauges", "live", "catalog" })
            {
                r.Add(new RouteTemplate("GET", "/v1.0/admin/analytics/" + view, SystemOnly("NodeAnalytics", ResourceTypeEnum.Node, OperationTypeEnum.Read)));
            }

            r.Add(new RouteTemplate("DELETE", "/v1.0/admin/analytics", SystemOnly("NodeAnalyticsReset", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));

            // PepperX node administration (Q9).
            foreach (string path in new string[] { "/v1.0/admin/stats", "/v1.0/admin/nodes", "/v1.0/admin/memory", "/v1.0/admin/memory/top-keys", "/v1.0/admin/settings", "/v1.0/admin/settings/cluster", "/v1.0/admin/settings/raw", "/v1.0/admin/functions" })
            {
                r.Add(new RouteTemplate("GET", path, SystemOnly("NodeRead", ResourceTypeEnum.Node, OperationTypeEnum.Read)));
            }

            r.Add(new RouteTemplate("PUT", "/v1.0/admin/memory", SystemOnly("NodeUpdateMemory", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("PUT", "/v1.0/admin/settings", SystemOnly("NodeUpdateSettings", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("DELETE", "/v1.0/admin/settings/cluster/{name}", SystemOnly("NodeReleaseClusterSetting", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("PUT", "/v1.0/admin/settings/raw", SystemOnly("NodeUpdateRawSettings", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("POST", "/v1.0/admin/restart", SystemOnly("NodeRestart", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("POST", "/v1.0/admin/rehydrate", SystemOnly("NodeRehydrate", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));
            // F20: the keys the namespace migration renamed, across every container (tenants are denied).
            r.Add(new RouteTemplate("GET", "/v1.0/admin/key-renames", SystemOnly("KeyRenameRead", ResourceTypeEnum.Node, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("POST", "/v1.0/admin/key-renames/enumerate", SystemOnly("KeyRenameRead", ResourceTypeEnum.Node, OperationTypeEnum.Read)));
            // FP8.2: SMB shares and accounts belong to the node operator (tenants are denied).
            r.Add(new RouteTemplate("GET", "/v1.0/admin/smb/shares", SystemOnly("SmbShareRead", ResourceTypeEnum.Node, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("POST", "/v1.0/admin/smb/shares/enumerate", SystemOnly("SmbShareRead", ResourceTypeEnum.Node, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("GET", "/v1.0/admin/smb/shares/{id}", SystemOnly("SmbShareRead", ResourceTypeEnum.Node, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("POST", "/v1.0/admin/smb/shares", SystemOnly("SmbShareWrite", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("PUT", "/v1.0/admin/smb/shares/{id}", SystemOnly("SmbShareWrite", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("DELETE", "/v1.0/admin/smb/shares/{id}", SystemOnly("SmbShareWrite", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("GET", "/v1.0/admin/smb/accounts", SystemOnly("SmbAccountRead", ResourceTypeEnum.Node, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("POST", "/v1.0/admin/smb/accounts/enumerate", SystemOnly("SmbAccountRead", ResourceTypeEnum.Node, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("GET", "/v1.0/admin/smb/accounts/{name}", SystemOnly("SmbAccountRead", ResourceTypeEnum.Node, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("POST", "/v1.0/admin/smb/accounts", SystemOnly("SmbAccountWrite", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("PUT", "/v1.0/admin/smb/accounts/{name}", SystemOnly("SmbAccountWrite", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("DELETE", "/v1.0/admin/smb/accounts/{name}", SystemOnly("SmbAccountWrite", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("PUT", "/v1.0/admin/smb/accounts/{name}/password", SystemOnly("SmbAccountWrite", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));

            // FP16.6: what clients of every tenant hold. Tenant administrators have /v1.0/tenants/{tenantGuid}/file-protocols/holds.
            r.Add(new RouteTemplate("GET", "/v1.0/admin/files/holds", SystemOnly("FileHoldRead", ResourceTypeEnum.Node, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("POST", "/v1.0/admin/files/holds/enumerate", SystemOnly("FileHoldRead", ResourceTypeEnum.Node, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("POST", "/v1.0/admin/files/holds/release", SystemOnly("FileHoldRelease", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));

            // FP7: NFS exports serve a container to the network under AUTH_SYS, outside Warden's credentials, so only the
            // system principal manages them (tenants are denied).
            r.Add(new RouteTemplate("GET", "/v1.0/admin/nfs/exports", SystemOnly("NfsExportRead", ResourceTypeEnum.Node, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("POST", "/v1.0/admin/nfs/exports/enumerate", SystemOnly("NfsExportRead", ResourceTypeEnum.Node, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("GET", "/v1.0/admin/nfs/exports/{id}", SystemOnly("NfsExportRead", ResourceTypeEnum.Node, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("POST", "/v1.0/admin/nfs/exports", SystemOnly("NfsExportCreate", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("PUT", "/v1.0/admin/nfs/exports/{id}", SystemOnly("NfsExportUpdate", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("DELETE", "/v1.0/admin/nfs/exports/{id}", SystemOnly("NfsExportDelete", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));

            // Storage administration. Tenants may read how their container is protected, and move it to a policy that is published to them.
            r.Add(new RouteTemplate("GET", c + "/protection", Authorized("ContainerProtectionRead", ResourceTypeEnum.Container, OperationTypeEnum.Read, "container")));
            r.Add(new RouteTemplate("PUT", c + "/protection", Authorized("ContainerProtectionUpdate", ResourceTypeEnum.Container, OperationTypeEnum.Update, "container")));
            r.Add(new RouteTemplate("GET", "/v1.0/admin/cluster", SystemOnly("ClusterRead", ResourceTypeEnum.Node, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("POST", "/v1.0/admin/cluster/enumerate", SystemOnly("ClusterRead", ResourceTypeEnum.Node, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("GET", "/v1.0/admin/storage/health", SystemOnly("StorageRead", ResourceTypeEnum.Node, OperationTypeEnum.Read)));
            foreach (string list in new string[] { "unreadable", "orphans", "nodes", "volumes", "policies", "jobs", "rebalance/plans", "rebalance/plans/{id}/moves" })
            {
                r.Add(new RouteTemplate("GET", "/v1.0/admin/storage/" + list, SystemOnly("StorageRead", ResourceTypeEnum.Node, OperationTypeEnum.Read)));
                r.Add(new RouteTemplate("POST", "/v1.0/admin/storage/" + list + "/enumerate", SystemOnly("StorageRead", ResourceTypeEnum.Node, OperationTypeEnum.Read)));
            }
            foreach (string one in new string[] { "nodes", "volumes", "policies", "jobs", "rebalance/plans" })
            {
                r.Add(new RouteTemplate("GET", "/v1.0/admin/storage/" + one + "/{id}", SystemOnly("StorageRead", ResourceTypeEnum.Node, OperationTypeEnum.Read)));
            }
            r.Add(new RouteTemplate("POST", "/v1.0/admin/storage/orphans/purge", SystemOnly("OrphanShardPurge", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("POST", "/v1.0/admin/storage/nodes/{id}/drain", SystemOnly("StorageNodeDrain", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("POST", "/v1.0/admin/storage/nodes/{id}/undrain", SystemOnly("StorageNodeUndrain", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("POST", "/v1.0/admin/storage/nodes/{id}/retire", SystemOnly("StorageNodeRetire", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("POST", "/v1.0/admin/storage/volumes/{id}/drain", SystemOnly("StorageVolumeDrain", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("POST", "/v1.0/admin/storage/volumes/{id}/undrain", SystemOnly("StorageVolumeUndrain", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("POST", "/v1.0/admin/storage/volumes/{id}/retire", SystemOnly("StorageVolumeRetire", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("POST", "/v1.0/admin/storage/policies", SystemOnly("ProtectionPolicyCreate", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("PUT", "/v1.0/admin/storage/policies/{id}", SystemOnly("ProtectionPolicyUpdate", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("DELETE", "/v1.0/admin/storage/policies/{id}", SystemOnly("ProtectionPolicyDelete", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("POST", "/v1.0/admin/storage/jobs/{id}/retry", SystemOnly("StorageJobRetry", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("POST", "/v1.0/admin/storage/jobs/{id}/cancel", SystemOnly("StorageJobCancel", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));
            // F27: background jobs of every kind, their schedules, and the liveness loops. No job is tenant-scoped.
            foreach (string read in new string[] { "/v1.0/admin/jobs", "/v1.0/admin/jobs/summary", "/v1.0/admin/jobs/kinds", "/v1.0/admin/jobs/schedules", "/v1.0/admin/jobs/schedules/{idOrName}", "/v1.0/admin/jobs/liveness", "/v1.0/admin/jobs/{id}" })
            {
                r.Add(new RouteTemplate("GET", read, SystemOnly("StorageRead", ResourceTypeEnum.Node, OperationTypeEnum.Read)));
            }
            r.Add(new RouteTemplate("POST", "/v1.0/admin/jobs/enumerate", SystemOnly("StorageRead", ResourceTypeEnum.Node, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("POST", "/v1.0/admin/jobs/{id}/cancel", SystemOnly("JobCancel", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("POST", "/v1.0/admin/jobs/{id}/retry", SystemOnly("JobRetry", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("PUT", "/v1.0/admin/jobs/schedules/{idOrName}", SystemOnly("JobScheduleUpdate", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("POST", "/v1.0/admin/jobs/schedules/{idOrName}/run", SystemOnly("JobScheduleRun", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("POST", "/v1.0/admin/storage/rebalance/plans", SystemOnly("RebalancePlanCreate", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("POST", "/v1.0/admin/storage/rebalance/plans/{id}/execute", SystemOnly("RebalancePlanExecute", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("POST", "/v1.0/admin/storage/rebalance/plans/{id}/pause", SystemOnly("RebalancePlanPause", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("POST", "/v1.0/admin/storage/rebalance/plans/{id}/resume", SystemOnly("RebalancePlanResume", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("POST", "/v1.0/admin/storage/rebalance/plans/{id}/cancel", SystemOnly("RebalancePlanCancel", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("POST", "/v1.0/admin/storage/rebalance/plans/{id}/retry", SystemOnly("RebalancePlanRetry", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));

            // PepperX's own request history is node-wide; tenants use Warden's (W6).
            r.Add(new RouteTemplate("GET", "/v1.0/api/request-history", SystemOnly("NodeRequestHistory", ResourceTypeEnum.Node, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("GET", "/v1.0/api/request-history/summary", SystemOnly("NodeRequestHistory", ResourceTypeEnum.Node, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("GET", "/v1.0/api/request-history/{id}", SystemOnly("NodeRequestHistory", ResourceTypeEnum.Node, OperationTypeEnum.Read)));
            r.Add(new RouteTemplate("DELETE", "/v1.0/api/request-history/{id}", SystemOnly("NodeRequestHistoryDelete", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));
            r.Add(new RouteTemplate("DELETE", "/v1.0/api/request-history", SystemOnly("NodeRequestHistoryDelete", ResourceTypeEnum.Node, OperationTypeEnum.Admin)));

            return Sort(r);
        }

        private static Dictionary<string, OperationScope> BuildS3()
        {
            Dictionary<string, OperationScope> d = new Dictionary<string, OperationScope>(StringComparer.Ordinal);
            d["ListBuckets"] = Listing("ContainerList", ResourceTypeEnum.Container);
            d["CreateBucket"] = Authorized("ContainerCreate", ResourceTypeEnum.Container, OperationTypeEnum.Create);
            d["HeadBucket"] = Authorized("ContainerExists", ResourceTypeEnum.Container, OperationTypeEnum.Read, "bucket");
            d["GetBucketLocation"] = Authorized("ContainerRead", ResourceTypeEnum.Container, OperationTypeEnum.Read, "bucket");
            d["DeleteBucket"] = Authorized("ContainerDelete", ResourceTypeEnum.Container, OperationTypeEnum.Delete, "bucket");
            d["GetBucketTagging"] = Authorized("ContainerRead", ResourceTypeEnum.Container, OperationTypeEnum.Read, "bucket");
            d["PutBucketTagging"] = Authorized("ContainerUpdateTags", ResourceTypeEnum.Container, OperationTypeEnum.Update, "bucket");
            d["DeleteBucketTagging"] = Authorized("ContainerUpdateTags", ResourceTypeEnum.Container, OperationTypeEnum.Update, "bucket");
            d["ListObjects"] = Authorized("ObjectList", ResourceTypeEnum.Object, OperationTypeEnum.Read, "bucket");
            d["ListObjectsV2"] = Authorized("ObjectList", ResourceTypeEnum.Object, OperationTypeEnum.Read, "bucket");
            d["PutObject"] = Authorized("ObjectWrite", ResourceTypeEnum.Object, OperationTypeEnum.Update, "bucket");
            d["PostObject"] = Authorized("ObjectWrite", ResourceTypeEnum.Object, OperationTypeEnum.Update, "bucket");
            d["CopyObject"] = Authorized("ObjectCopy", ResourceTypeEnum.Object, OperationTypeEnum.Update, "bucket");
            d["GetObject"] = Authorized("ObjectRead", ResourceTypeEnum.Object, OperationTypeEnum.Read, "bucket");
            d["HeadObject"] = Authorized("ObjectExists", ResourceTypeEnum.Object, OperationTypeEnum.Read, "bucket");
            d["DeleteObject"] = Authorized("ObjectDelete", ResourceTypeEnum.Object, OperationTypeEnum.Delete, "bucket");
            d["DeleteObjects"] = Authorized("ObjectDelete", ResourceTypeEnum.Object, OperationTypeEnum.Delete, "bucket");
            d["GetObjectTagging"] = Authorized("ObjectReadMetadata", ResourceTypeEnum.Object, OperationTypeEnum.Read, "bucket");
            d["PutObjectTagging"] = Authorized("ObjectUpdateMetadata", ResourceTypeEnum.Object, OperationTypeEnum.Update, "bucket");
            d["DeleteObjectTagging"] = Authorized("ObjectUpdateMetadata", ResourceTypeEnum.Object, OperationTypeEnum.Update, "bucket");
            d["CreateMultipartUpload"] = Authorized("MultipartInitiate", ResourceTypeEnum.Object, OperationTypeEnum.Update, "bucket");
            d["UploadPart"] = Authorized("MultipartUploadPart", ResourceTypeEnum.Object, OperationTypeEnum.Update, "bucket");
            d["UploadPartCopy"] = Authorized("MultipartUploadPartCopy", ResourceTypeEnum.Object, OperationTypeEnum.Update, "bucket");
            d["CompleteMultipartUpload"] = Authorized("MultipartComplete", ResourceTypeEnum.Object, OperationTypeEnum.Update, "bucket");
            d["AbortMultipartUpload"] = Authorized("MultipartAbort", ResourceTypeEnum.Object, OperationTypeEnum.Update, "bucket");
            d["ListParts"] = Authorized("MultipartListParts", ResourceTypeEnum.Object, OperationTypeEnum.Read, "bucket");
            d["ListMultipartUploads"] = Authorized("MultipartList", ResourceTypeEnum.Object, OperationTypeEnum.Read, "bucket");

            // Versioning (S3_VERSIONING_PLAN.md V6 to V8, D3). DeleteObject with a versionId is ObjectVersion:Delete
            // through WithVersionId; DeleteObjects adds S3VersionDelete when its body names a version.
            d["GetBucketVersioning"] = Authorized("ContainerVersioningRead", ResourceTypeEnum.Container, OperationTypeEnum.Read, "bucket");
            d["PutBucketVersioning"] = Authorized("ContainerVersioningUpdate", ResourceTypeEnum.Container, OperationTypeEnum.Update, "bucket");
            d["ListObjectVersions"] = Authorized("ObjectVersionList", ResourceTypeEnum.Object, OperationTypeEnum.Read, "bucket");
            d["GetBucketLifecycleConfiguration"] = Authorized("ContainerRetentionRead", ResourceTypeEnum.Container, OperationTypeEnum.Read, "bucket");
            d["PutBucketLifecycleConfiguration"] = Authorized("ContainerRetentionUpdate", ResourceTypeEnum.Container, OperationTypeEnum.Update, "bucket");
            d["DeleteBucketLifecycle"] = Authorized("ContainerRetentionUpdate", ResourceTypeEnum.Container, OperationTypeEnum.Update, "bucket");

            // ACLs and Object Ownership (S3_IMPROVEMENTS_PLAN.md S16): every bucket answers as BucketOwnerEnforced, so
            // a write succeeds only when it changes nothing, but it is still authorized as the write it is.
            d["GetBucketAcl"] = Authorized("ContainerAclRead", ResourceTypeEnum.Container, OperationTypeEnum.Read, "bucket");
            d["PutBucketAcl"] = Authorized("ContainerAclUpdate", ResourceTypeEnum.Container, OperationTypeEnum.Update, "bucket");
            d["GetBucketOwnershipControls"] = Authorized("ContainerOwnershipRead", ResourceTypeEnum.Container, OperationTypeEnum.Read, "bucket");
            d["PutBucketOwnershipControls"] = Authorized("ContainerOwnershipUpdate", ResourceTypeEnum.Container, OperationTypeEnum.Update, "bucket");
            d["GetObjectAcl"] = Authorized("ObjectAclRead", ResourceTypeEnum.Object, OperationTypeEnum.Read, "bucket");
            d["PutObjectAcl"] = Authorized("ObjectAclUpdate", ResourceTypeEnum.Object, OperationTypeEnum.Update, "bucket");

            // The short names of the same lifecycle operations (V12's analytics names), should S3Operations use them.
            d["GetBucketLifecycle"] = d["GetBucketLifecycleConfiguration"];
            d["PutBucketLifecycle"] = d["PutBucketLifecycleConfiguration"];
            return d;
        }

        private static Dictionary<string, OperationScope> BuildWebSocket()
        {
            Dictionary<string, OperationScope> d = new Dictionary<string, OperationScope>(StringComparer.Ordinal);
            d["Health"] = AuthenticatedOnly("Health");
            d["ContainerCreate"] = Authorized("ContainerCreate", ResourceTypeEnum.Container, OperationTypeEnum.Create);
            d["ContainerRead"] = Authorized("ContainerRead", ResourceTypeEnum.Container, OperationTypeEnum.Read, "container");
            d["ContainerList"] = Listing("ContainerList", ResourceTypeEnum.Container);
            d["ContainerEnumerate"] = Listing("ContainerEnumerate", ResourceTypeEnum.Container);
            d["ContainerUpdateTags"] = Authorized("ContainerUpdateTags", ResourceTypeEnum.Container, OperationTypeEnum.Update, "container");
            d["ContainerDelete"] = Authorized("ContainerDelete", ResourceTypeEnum.Container, OperationTypeEnum.Delete, "container");
            d["ContainerExists"] = Authorized("ContainerExists", ResourceTypeEnum.Container, OperationTypeEnum.Read, "container");
            d["ObjectWrite"] = Authorized("ObjectWrite", ResourceTypeEnum.Object, OperationTypeEnum.Update, "container");
            d["ObjectRead"] = Authorized("ObjectRead", ResourceTypeEnum.Object, OperationTypeEnum.Read, "container");
            d["ObjectReadMetadata"] = Authorized("ObjectReadMetadata", ResourceTypeEnum.Object, OperationTypeEnum.Read, "container");
            d["ObjectUpdateMetadata"] = Authorized("ObjectUpdateMetadata", ResourceTypeEnum.Object, OperationTypeEnum.Update, "container");
            d["ObjectDelete"] = Authorized("ObjectDelete", ResourceTypeEnum.Object, OperationTypeEnum.Delete, "container");
            d["ObjectExists"] = Authorized("ObjectExists", ResourceTypeEnum.Object, OperationTypeEnum.Read, "container");
            d["ObjectList"] = Authorized("ObjectList", ResourceTypeEnum.Object, OperationTypeEnum.Read, "container");
            d["ObjectEnumerate"] = Authorized("ObjectEnumerate", ResourceTypeEnum.Object, OperationTypeEnum.Read, "container");
            d["SearchEnumerate"] = Listing("SearchEnumerate", ResourceTypeEnum.Object);
            d["AdminStats"] = SystemOnly("NodeRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["AdminNodes"] = SystemOnly("NodeRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["ObjectUpdateExpiry"] = Authorized("ObjectUpdateExpiry", ResourceTypeEnum.Object, OperationTypeEnum.Update, "container");
            d["ContainerVersioningRead"] = Authorized("ContainerVersioningRead", ResourceTypeEnum.Container, OperationTypeEnum.Read, "container");
            d["ContainerVersioningUpdate"] = Authorized("ContainerVersioningUpdate", ResourceTypeEnum.Container, OperationTypeEnum.Update, "container");
            d["ContainerRetentionRead"] = Authorized("ContainerRetentionRead", ResourceTypeEnum.Container, OperationTypeEnum.Read, "container");
            d["ContainerRetentionUpdate"] = Authorized("ContainerRetentionUpdate", ResourceTypeEnum.Container, OperationTypeEnum.Update, "container");
            d["ObjectVersionList"] = Authorized("ObjectVersionList", ResourceTypeEnum.Object, OperationTypeEnum.Read, "container");
            d["ObjectVersionRestore"] = Authorized("ObjectVersionRestore", ResourceTypeEnum.Object, OperationTypeEnum.Update, "container");
            d["AdminCluster"] = SystemOnly("ClusterRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["StorageHealth"] = SystemOnly("StorageRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["NfsExportList"] = SystemOnly("NfsExportRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["NfsExportRead"] = SystemOnly("NfsExportRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["NfsExportCreate"] = SystemOnly("NfsExportCreate", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["NfsExportUpdate"] = SystemOnly("NfsExportUpdate", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["NfsExportDelete"] = SystemOnly("NfsExportDelete", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["UnreadableObjectList"] = SystemOnly("StorageRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["OrphanShardList"] = SystemOnly("StorageRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["OrphanShardPurge"] = SystemOnly("OrphanShardPurge", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["StorageNodeList"] = SystemOnly("StorageRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["StorageNodeRead"] = SystemOnly("StorageRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["StorageNodeDrain"] = SystemOnly("StorageNodeDrain", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["StorageNodeUndrain"] = SystemOnly("StorageNodeUndrain", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["StorageNodeRetire"] = SystemOnly("StorageNodeRetire", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["StorageVolumeList"] = SystemOnly("StorageRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["StorageVolumeRead"] = SystemOnly("StorageRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["StorageVolumeDrain"] = SystemOnly("StorageVolumeDrain", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["StorageVolumeUndrain"] = SystemOnly("StorageVolumeUndrain", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["StorageVolumeRetire"] = SystemOnly("StorageVolumeRetire", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["ProtectionPolicyList"] = SystemOnly("StorageRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["ProtectionPolicyCreate"] = SystemOnly("ProtectionPolicyCreate", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["ProtectionPolicyRead"] = SystemOnly("StorageRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["ProtectionPolicyDelete"] = SystemOnly("ProtectionPolicyDelete", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["ProtectionPolicyUpdate"] = SystemOnly("ProtectionPolicyUpdate", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["ContainerProtectionRead"] = Authorized("ContainerProtectionRead", ResourceTypeEnum.Container, OperationTypeEnum.Read, "container");
            d["ContainerProtectionUpdate"] = Authorized("ContainerProtectionUpdate", ResourceTypeEnum.Container, OperationTypeEnum.Update, "container");
            d["StorageJobList"] = SystemOnly("StorageRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["StorageJobRead"] = SystemOnly("StorageRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["StorageJobRetry"] = SystemOnly("StorageJobRetry", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["StorageJobCancel"] = SystemOnly("StorageJobCancel", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            foreach (string read in new string[] { "JobList", "JobRead", "JobSummary", "JobKindList", "JobScheduleList", "JobScheduleRead", "LivenessList" })
            {
                d[read] = SystemOnly("StorageRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            }
            d["JobCancel"] = SystemOnly("JobCancel", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["JobRetry"] = SystemOnly("JobRetry", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["JobScheduleUpdate"] = SystemOnly("JobScheduleUpdate", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["JobScheduleRun"] = SystemOnly("JobScheduleRun", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["RebalancePlanCreate"] = SystemOnly("RebalancePlanCreate", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["RebalancePlanList"] = SystemOnly("StorageRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["RebalancePlanRead"] = SystemOnly("StorageRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["RebalancePlanExecute"] = SystemOnly("RebalancePlanExecute", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["RebalancePlanPause"] = SystemOnly("RebalancePlanPause", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["RebalancePlanResume"] = SystemOnly("RebalancePlanResume", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["RebalancePlanCancel"] = SystemOnly("RebalancePlanCancel", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["RebalancePlanRetry"] = SystemOnly("RebalancePlanRetry", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["RebalanceMoveList"] = SystemOnly("StorageRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["FileResolve"] = Authorized("FileResolve", ResourceTypeEnum.Object, OperationTypeEnum.Read, "container");
            d["FileObjectRead"] = Authorized("FileObjectRead", ResourceTypeEnum.Object, OperationTypeEnum.Read, "container");
            d["FileAttributesUpdate"] = Authorized("FileAttributesUpdate", ResourceTypeEnum.Object, OperationTypeEnum.Update, "container");
            d["FileEntryList"] = Authorized("FileEntryEnumerate", ResourceTypeEnum.Object, OperationTypeEnum.Read, "container");
            d["FileEntryCreate"] = Authorized("FileEntryCreate", ResourceTypeEnum.Object, OperationTypeEnum.Create, "container");
            d["FileEntryDelete"] = Authorized("FileEntryDelete", ResourceTypeEnum.Object, OperationTypeEnum.Delete, "container");
            d["FileRename"] = Authorized(FileRenameRequestType, ResourceTypeEnum.Object, OperationTypeEnum.Update, "container");
            d["FileDelete"] = Authorized("FileDelete", ResourceTypeEnum.Object, OperationTypeEnum.Delete, "container");
            d["FileDeleteRead"] = Authorized("FileDeleteRead", ResourceTypeEnum.Object, OperationTypeEnum.Delete, "container");
            d["FileDeleteCancel"] = Authorized("FileDeleteCancel", ResourceTypeEnum.Object, OperationTypeEnum.Delete, "container");
            d["FileLink"] = Authorized("FileLink", ResourceTypeEnum.Object, OperationTypeEnum.Create, "container");
            d["FileDataRead"] = Authorized("FileDataRead", ResourceTypeEnum.Object, OperationTypeEnum.Read, "container");
            d["FileDataWrite"] = Authorized("FileDataWrite", ResourceTypeEnum.Object, OperationTypeEnum.Update, "container");
            d["FileCommit"] = Authorized("FileCommit", ResourceTypeEnum.Object, OperationTypeEnum.Update, "container");
            d["SmbShareList"] = SystemOnly("SmbShareRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["SmbShareRead"] = SystemOnly("SmbShareRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["SmbShareCreate"] = SystemOnly("SmbShareWrite", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["SmbShareUpdate"] = SystemOnly("SmbShareWrite", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["SmbShareDelete"] = SystemOnly("SmbShareWrite", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["SmbAccountList"] = SystemOnly("SmbAccountRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["SmbAccountRead"] = SystemOnly("SmbAccountRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["SmbAccountCreate"] = SystemOnly("SmbAccountWrite", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["SmbAccountUpdate"] = SystemOnly("SmbAccountWrite", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["SmbAccountDelete"] = SystemOnly("SmbAccountWrite", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["SmbAccountSetPassword"] = SystemOnly("SmbAccountWrite", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["FileHoldEnumerate"] = SystemOnly("FileHoldRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["FileHoldRelease"] = SystemOnly("FileHoldRelease", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["Subscribe"] = Authorized("ChannelSubscribe", ResourceTypeEnum.Channel, OperationTypeEnum.Read);
            d["Unsubscribe"] = AuthenticatedOnly("ChannelUnsubscribe");
            d["Command"] = Payload("Command", "container");
            d["Transaction"] = Payload("Transaction", "container");
            d["BackupCreate"] = Admin("BackupCreate", ResourceTypeEnum.Backup, OperationTypeEnum.Admin, "container");
            d["BackupList"] = Listing("BackupList", ResourceTypeEnum.Backup, true);
            d["BackupRead"] = Admin("BackupRead", ResourceTypeEnum.Backup, OperationTypeEnum.Read, "container");
            d["BackupDelete"] = Admin("BackupDelete", ResourceTypeEnum.Backup, OperationTypeEnum.Admin, "container");
            d["BackupRestore"] = Admin("BackupRestore", ResourceTypeEnum.Backup, OperationTypeEnum.Admin, "container");
            d["SnapshotCreate"] = Authorized("SnapshotCreate", ResourceTypeEnum.Snapshot, OperationTypeEnum.Create, "container");
            d["SnapshotList"] = Listing("SnapshotList", ResourceTypeEnum.Snapshot);
            d["SnapshotRead"] = Authorized("SnapshotRead", ResourceTypeEnum.Snapshot, OperationTypeEnum.Read, "container");
            d["SnapshotObjectList"] = Authorized("SnapshotObjectList", ResourceTypeEnum.SnapshotContent, OperationTypeEnum.Read, "container");
            d["SnapshotObjectRead"] = Authorized("SnapshotObjectRead", ResourceTypeEnum.SnapshotContent, OperationTypeEnum.Read, "container");
            d["SnapshotDelete"] = Authorized("SnapshotDelete", ResourceTypeEnum.Snapshot, OperationTypeEnum.Delete, "container");
            d["SnapshotRestore"] = Admin("SnapshotRestore", ResourceTypeEnum.Snapshot, OperationTypeEnum.Admin, "container");
            d["SnapshotSpace"] = Authorized("SnapshotSpaceRead", ResourceTypeEnum.Snapshot, OperationTypeEnum.Read, "container");
            d["SnapshotScheduleList"] = Authorized("SnapshotScheduleList", ResourceTypeEnum.Snapshot, OperationTypeEnum.Read, "container");
            d["SnapshotScheduleRead"] = Authorized("SnapshotScheduleRead", ResourceTypeEnum.Snapshot, OperationTypeEnum.Read, "container");

            // With an envelope Snapshot, Warden authorizes CloneCreate as CloneFromSnapshot instead.
            d["CloneCreate"] = Authorized(CloneFromContainerRequestType, ResourceTypeEnum.Snapshot, OperationTypeEnum.Create, "container");
            d["CloneRead"] = Authorized("CloneRead", ResourceTypeEnum.Container, OperationTypeEnum.Read, "container");
            d["ContainerLineage"] = Authorized("ContainerLineageRead", ResourceTypeEnum.Container, OperationTypeEnum.Read, "container");
            d["Memory"] = SystemOnly("NodeRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["MemoryTopKeys"] = SystemOnly("NodeRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["MemoryUpdate"] = SystemOnly("NodeUpdateMemory", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["Analytics"] = new OperationScope("Analytics", ResourceTypeEnum.Analytics, OperationTypeEnum.Read, OperationGateEnum.Authorized, false, false, "containers", true, true);
            return d;
        }

        private static Dictionary<string, OperationScope> BuildNfs()
        {
            Dictionary<string, OperationScope> d = new Dictionary<string, OperationScope>(StringComparer.Ordinal);
            d["MOUNT"] = Authorized("Nfs:MOUNT", ResourceTypeEnum.Container, OperationTypeEnum.Read, "container");
            // Everything under .snapshot, on top of the scope of the call itself (FP25).
            d["SNAPSHOT"] = Authorized("Nfs:SNAPSHOT", ResourceTypeEnum.SnapshotContent, OperationTypeEnum.Read, "container");
            foreach (string read in new string[] { "GETATTR", "LOOKUP", "LOOKUPP", "READDIR", "READ", "READLINK", "GETOWNER", "LOCKT", "LOCKU" })
                d[read] = Authorized("Nfs:" + read, ResourceTypeEnum.Object, OperationTypeEnum.Read, "container");
            foreach (string create in new string[] { "CREATE", "MKDIR", "SYMLINK", "LINK" })
                d[create] = Authorized("Nfs:" + create, ResourceTypeEnum.Object, OperationTypeEnum.Create, "container");
            foreach (string update in new string[] { "WRITE", "COMMIT", "SETATTR", "SETOWNER", "RENAME", "LOCK" })
                d[update] = Authorized("Nfs:" + update, ResourceTypeEnum.Object, OperationTypeEnum.Update, "container");
            foreach (string delete in new string[] { "REMOVE", "RMDIR" })
                d[delete] = Authorized("Nfs:" + delete, ResourceTypeEnum.Object, OperationTypeEnum.Delete, "container");
            return d;
        }

        private static Dictionary<string, OperationScope> BuildSmb()
        {
            Dictionary<string, OperationScope> d = new Dictionary<string, OperationScope>(StringComparer.Ordinal);
            d["TREE_CONNECT"] = Authorized("Smb:TREE_CONNECT", ResourceTypeEnum.Container, OperationTypeEnum.Read, "container");
            // Previous versions, on top of the scope of the call itself (FP25).
            d["SNAPSHOT"] = Authorized("Smb:SNAPSHOT", ResourceTypeEnum.SnapshotContent, OperationTypeEnum.Read, "container");
            foreach (string read in new string[] { "CREATE:Open", "READ", "QUERY_DIRECTORY", "QUERY_INFO" })
                d[read] = Authorized("Smb:" + read, ResourceTypeEnum.Object, OperationTypeEnum.Read, "container");
            d["CREATE:New"] = Authorized("Smb:CREATE:New", ResourceTypeEnum.Object, OperationTypeEnum.Create, "container");
            foreach (string update in new string[] { "CREATE:Write", "CREATE:Share", "WRITE", "FLUSH", "LOCK", "SET_INFO", "SET_INFO:Rename" })
                d[update] = Authorized("Smb:" + update, ResourceTypeEnum.Object, OperationTypeEnum.Update, "container");
            foreach (string delete in new string[] { "SET_INFO:Delete", "SET_INFO:Replace" })
                d[delete] = Authorized("Smb:" + delete, ResourceTypeEnum.Object, OperationTypeEnum.Delete, "container");
            return d;
        }

        private static Dictionary<string, OperationScope> BuildMcpMethods()
        {
            Dictionary<string, OperationScope> d = new Dictionary<string, OperationScope>(StringComparer.Ordinal);
            d["warden/authenticate"] = Anonymous("McpAuthenticate");
            d["initialize"] = AuthenticatedOnly("McpInitialize");
            d["ping"] = AuthenticatedOnly("McpPing");
            d["server/discover"] = AuthenticatedOnly("McpDiscover");
            d["tools/list"] = AuthenticatedOnly("McpToolsList");
            d["notifications/initialized"] = AuthenticatedOnly("McpNotification");
            d["notifications/cancelled"] = AuthenticatedOnly("McpNotification");
            return d;
        }

        private static Dictionary<string, OperationScope> BuildMcpTools()
        {
            Dictionary<string, OperationScope> d = new Dictionary<string, OperationScope>(StringComparer.Ordinal);
            d["pepperx_analytics"] = new OperationScope("Analytics", ResourceTypeEnum.Analytics, OperationTypeEnum.Read, OperationGateEnum.Authorized, false, false, "containers", true, true);
            d["pepperx_backup_create"] = Admin("BackupCreate", ResourceTypeEnum.Backup, OperationTypeEnum.Admin, "container");
            d["pepperx_backup_delete"] = Admin("BackupDelete", ResourceTypeEnum.Backup, OperationTypeEnum.Admin, "container");
            d["pepperx_backup_list"] = Listing("BackupList", ResourceTypeEnum.Backup, true);
            d["pepperx_backup_read"] = Admin("BackupRead", ResourceTypeEnum.Backup, OperationTypeEnum.Read, "container");
            d["pepperx_backup_restore"] = Admin("BackupRestore", ResourceTypeEnum.Backup, OperationTypeEnum.Admin, "container");
            d["pepperx_snapshot_create"] = Authorized("SnapshotCreate", ResourceTypeEnum.Snapshot, OperationTypeEnum.Create, "container");
            d["pepperx_snapshot_list"] = Listing("SnapshotList", ResourceTypeEnum.Snapshot);
            d["pepperx_snapshot_read"] = Authorized("SnapshotRead", ResourceTypeEnum.Snapshot, OperationTypeEnum.Read, "container");
            d["pepperx_snapshot_object_list"] = Authorized("SnapshotObjectList", ResourceTypeEnum.SnapshotContent, OperationTypeEnum.Read, "container");
            d["pepperx_snapshot_object_read"] = Authorized("SnapshotObjectRead", ResourceTypeEnum.SnapshotContent, OperationTypeEnum.Read, "container");
            d["pepperx_snapshot_delete"] = Authorized("SnapshotDelete", ResourceTypeEnum.Snapshot, OperationTypeEnum.Delete, "container");
            d["pepperx_snapshot_restore"] = Admin("SnapshotRestore", ResourceTypeEnum.Snapshot, OperationTypeEnum.Admin, "container");
            d["pepperx_snapshot_space"] = Authorized("SnapshotSpaceRead", ResourceTypeEnum.Snapshot, OperationTypeEnum.Read, "container");
            d["pepperx_snapshot_schedule_list"] = Authorized("SnapshotScheduleList", ResourceTypeEnum.Snapshot, OperationTypeEnum.Read, "container");
            d["pepperx_snapshot_schedule_read"] = Authorized("SnapshotScheduleRead", ResourceTypeEnum.Snapshot, OperationTypeEnum.Read, "container");

            // With a snapshot argument, Warden authorizes pepperx_clone_create as CloneFromSnapshot instead.
            d["pepperx_clone_create"] = Authorized(CloneFromContainerRequestType, ResourceTypeEnum.Snapshot, OperationTypeEnum.Create, "container");
            d["pepperx_clone_read"] = Authorized("CloneRead", ResourceTypeEnum.Container, OperationTypeEnum.Read, "container");
            d["pepperx_container_lineage"] = Authorized("ContainerLineageRead", ResourceTypeEnum.Container, OperationTypeEnum.Read, "container");
            d["pepperx_command"] = Payload("Command", "container");
            d["pepperx_transaction"] = Payload("Transaction", "container");
            d["pepperx_container_create"] = Authorized("ContainerCreate", ResourceTypeEnum.Container, OperationTypeEnum.Create);
            d["pepperx_container_delete"] = Authorized("ContainerDelete", ResourceTypeEnum.Container, OperationTypeEnum.Delete, "container");
            d["pepperx_container_enumerate"] = Listing("ContainerEnumerate", ResourceTypeEnum.Container);
            d["pepperx_container_list"] = Listing("ContainerList", ResourceTypeEnum.Container);
            d["pepperx_container_read"] = Authorized("ContainerRead", ResourceTypeEnum.Container, OperationTypeEnum.Read, "container");
            d["pepperx_container_set_retention"] = Authorized("ContainerRetentionUpdate", ResourceTypeEnum.Container, OperationTypeEnum.Update, "container");
            d["pepperx_container_set_versioning"] = Authorized("ContainerVersioningUpdate", ResourceTypeEnum.Container, OperationTypeEnum.Update, "container");
            d["pepperx_container_set_default_ttl"] = Authorized("ContainerUpdateDefaultTtl", ResourceTypeEnum.Container, OperationTypeEnum.Update, "container");
            d["pepperx_container_update_tags"] = Authorized("ContainerUpdateTags", ResourceTypeEnum.Container, OperationTypeEnum.Update, "container");
            d["pepperx_memory_stats"] = SystemOnly("NodeRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["pepperx_memory_top_keys"] = SystemOnly("NodeRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["pepperx_memory_update"] = SystemOnly("NodeUpdateMemory", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["pepperx_nodes"] = SystemOnly("NodeRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["pepperx_stats"] = SystemOnly("NodeRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["pepperx_cluster"] = SystemOnly("ClusterRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["pepperx_storage_health"] = SystemOnly("StorageRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["pepperx_storage_job_list"] = SystemOnly("StorageRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            foreach (string read in new string[] { "pepperx_job_list", "pepperx_job_get", "pepperx_job_summary", "pepperx_job_kinds", "pepperx_job_schedule_list", "pepperx_liveness_list" })
            {
                d[read] = SystemOnly("StorageRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            }
            d["pepperx_job_cancel"] = SystemOnly("JobCancel", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["pepperx_job_retry"] = SystemOnly("JobRetry", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["pepperx_job_schedule_update"] = SystemOnly("JobScheduleUpdate", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["pepperx_job_schedule_run"] = SystemOnly("JobScheduleRun", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["pepperx_storage_policy_list"] = SystemOnly("StorageRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["pepperx_object_delete"] = Authorized("ObjectDelete", ResourceTypeEnum.Object, OperationTypeEnum.Delete, "container");
            d["pepperx_object_enumerate"] = Authorized("ObjectEnumerate", ResourceTypeEnum.Object, OperationTypeEnum.Read, "container");
            d["pepperx_object_exists"] = Authorized("ObjectExists", ResourceTypeEnum.Object, OperationTypeEnum.Read, "container");
            d["pepperx_object_read_metadata"] = Authorized("ObjectReadMetadata", ResourceTypeEnum.Object, OperationTypeEnum.Read, "container");
            d["pepperx_object_read"] = Authorized("ObjectRead", ResourceTypeEnum.Object, OperationTypeEnum.Read, "container");
            d["pepperx_object_restore_version"] = Authorized("ObjectVersionRestore", ResourceTypeEnum.Object, OperationTypeEnum.Update, "container");
            d["pepperx_object_set_expiry"] = Authorized("ObjectUpdateExpiry", ResourceTypeEnum.Object, OperationTypeEnum.Update, "container");
            d["pepperx_object_versions"] = Authorized("ObjectVersionList", ResourceTypeEnum.Object, OperationTypeEnum.Read, "container");
            d["pepperx_object_update_metadata"] = Authorized("ObjectUpdateMetadata", ResourceTypeEnum.Object, OperationTypeEnum.Update, "container");
            d["pepperx_object_write"] = Authorized("ObjectWrite", ResourceTypeEnum.Object, OperationTypeEnum.Update, "container");
            d["pepperx_search"] = Listing("SearchEnumerate", ResourceTypeEnum.Object);
            d["pepperx_file_list"] = Authorized("FileEntryEnumerate", ResourceTypeEnum.Object, OperationTypeEnum.Read, "container");
            d["pepperx_file_stat"] = Authorized("FileResolve", ResourceTypeEnum.Object, OperationTypeEnum.Read, "container");
            d["pepperx_file_read"] = Authorized("FileDataRead", ResourceTypeEnum.Object, OperationTypeEnum.Read, "container");
            d["pepperx_file_write"] = Authorized("FileDataWrite", ResourceTypeEnum.Object, OperationTypeEnum.Update, "container");
            d["pepperx_file_delete"] = Authorized("FileDelete", ResourceTypeEnum.Object, OperationTypeEnum.Delete, "container");
            d["pepperx_file_delete_read"] = Authorized("FileDeleteRead", ResourceTypeEnum.Object, OperationTypeEnum.Delete, "container");
            d["pepperx_file_delete_cancel"] = Authorized("FileDeleteCancel", ResourceTypeEnum.Object, OperationTypeEnum.Delete, "container");
            d["pepperx_key_renames"] = SystemOnly("KeyRenameRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["pepperx_file_hold_list"] = SystemOnly("FileHoldRead", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["pepperx_file_hold_release"] = SystemOnly("FileHoldRelease", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            return d;
        }

        private static Dictionary<string, OperationScope> BuildAnalyticsViews()
        {
            Dictionary<string, OperationScope> d = new Dictionary<string, OperationScope>(StringComparer.OrdinalIgnoreCase);
            foreach (string view in new string[] { "series", "breakdown", "histogram", "slowRequests", "topKeys" })
            {
                d[view] = Authorized("Analytics", ResourceTypeEnum.Analytics, OperationTypeEnum.Read, "containers");
            }

            foreach (string view in new string[] { "gauges", "live", "catalog" })
            {
                d[view] = SystemOnly("NodeAnalytics", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            }

            return d;
        }

        private static Dictionary<string, OperationScope> BuildScripts()
        {
            Dictionary<string, OperationScope> d = new Dictionary<string, OperationScope>(StringComparer.Ordinal);
            foreach (string name in new string[] { "eval", "eval_ro", "evalsha", "evalsha_ro", "fcall", "fcall_ro", "script|exists", "function|list", "function|stats", "function|dump" })
            {
                d[name] = Authorized("Resp:" + name.ToUpperInvariant(), ResourceTypeEnum.Script, OperationTypeEnum.Read);
            }

            foreach (string name in new string[] { "script|load", "function|load" })
            {
                d[name] = Authorized("Resp:" + name.ToUpperInvariant(), ResourceTypeEnum.Script, OperationTypeEnum.Create);
            }

            foreach (string name in new string[] { "script|flush", "function|delete", "function|flush" })
            {
                d[name] = Authorized("Resp:" + name.ToUpperInvariant(), ResourceTypeEnum.Script, OperationTypeEnum.Delete);
            }

            foreach (string name in new string[] { "script|kill", "function|kill", "function|restore" })
            {
                d[name] = Admin("Resp:" + name.ToUpperInvariant(), ResourceTypeEnum.Script, OperationTypeEnum.Admin);
            }

            return d;
        }

        private static Dictionary<string, OperationScope> BuildRespServer()
        {
            Dictionary<string, OperationScope> d = new Dictionary<string, OperationScope>(StringComparer.Ordinal);

            // Before or around authentication (W12 answers AUTH and HELLO itself).
            d["auth"] = Anonymous("Resp:AUTH");
            d["hello"] = Anonymous("Resp:HELLO");
            d["quit"] = Anonymous("Resp:QUIT");

            // Connection housekeeping.
            foreach (string name in new string[] { "ping", "echo", "reset", "time", "lastsave", "multi", "exec", "discard", "unwatch", "unsubscribe", "punsubscribe", "sunsubscribe" })
            {
                d[name] = AuthenticatedOnly("Resp:" + name.ToUpperInvariant());
            }

            foreach (string sub in new string[] { "id", "getname", "setname", "info", "setinfo", "no-evict", "no-touch", "help" })
            {
                d["client|" + sub] = AuthenticatedOnly("Resp:CLIENT|" + sub.ToUpperInvariant());
            }

            d["client|list"] = SystemOnly("Resp:CLIENT|LIST", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["client|unblock"] = SystemOnly("Resp:CLIENT|UNBLOCK", ResourceTypeEnum.Node, OperationTypeEnum.Admin);

            d["command"] = AuthenticatedOnly("Resp:COMMAND");
            foreach (string sub in new string[] { "count", "docs", "info", "list", "getkeys", "getkeysandflags", "help" })
            {
                d["command|" + sub] = AuthenticatedOnly("Resp:COMMAND|" + sub.ToUpperInvariant());
            }

            // Container selection: the target container is the argument.
            d["select"] = Authorized("Resp:SELECT", ResourceTypeEnum.Container, OperationTypeEnum.Read, "database");
            d["pepperx.select"] = Authorized("Resp:PEPPERX.SELECT", ResourceTypeEnum.Container, OperationTypeEnum.Read, "container");

            // A snapshot session (S6): the snapshot's container is the argument; every read inside the session needs
            // RespSnapshotRead on it, and writes are answered READONLY.
            d["pepperx.snapshot.select"] = Authorized("Resp:PEPPERX.SNAPSHOT.SELECT", ResourceTypeEnum.SnapshotContent, OperationTypeEnum.Read, "container");

            // WATCH reads keys.
            d["watch"] = Authorized("Resp:WATCH", ResourceTypeEnum.Object, OperationTypeEnum.Read, "container");

            // Node-wide information and configuration (Q9).
            d["info"] = SystemOnly("Resp:INFO", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["config|get"] = SystemOnly("Resp:CONFIG|GET", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["config|set"] = SystemOnly("Resp:CONFIG|SET", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["config|resetstat"] = SystemOnly("Resp:CONFIG|RESETSTAT", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["config|help"] = AuthenticatedOnly("Resp:CONFIG|HELP");
            d["flushall"] = SystemOnly("Resp:FLUSHALL", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["ft.config|get"] = SystemOnly("Resp:FT.CONFIG|GET", ResourceTypeEnum.Node, OperationTypeEnum.Read);
            d["ft.config|set"] = SystemOnly("Resp:FT.CONFIG|SET", ResourceTypeEnum.Node, OperationTypeEnum.Admin);
            d["ft.config|help"] = AuthenticatedOnly("Resp:FT.CONFIG|HELP");

            // Pub/sub (channels are tenant-wide in v1).
            foreach (string name in new string[] { "subscribe", "psubscribe", "ssubscribe" })
            {
                d[name] = Authorized("Resp:" + name.ToUpperInvariant(), ResourceTypeEnum.Channel, OperationTypeEnum.Read);
            }

            d["publish"] = Authorized("Resp:PUBLISH", ResourceTypeEnum.Channel, OperationTypeEnum.Update);
            d["spublish"] = Authorized("Resp:SPUBLISH", ResourceTypeEnum.Channel, OperationTypeEnum.Update);
            foreach (string sub in new string[] { "channels", "numsub", "numpat", "shardchannels", "shardnumsub" })
            {
                d["pubsub|" + sub] = Authorized("Resp:PUBSUB|" + sub.ToUpperInvariant(), ResourceTypeEnum.Channel, OperationTypeEnum.Read);
            }

            d["pubsub|help"] = AuthenticatedOnly("Resp:PUBSUB|HELP");
            return d;
        }

        #endregion
    }
}
