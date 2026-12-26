namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Server;
    using OpenNFS.Server.Abstractions;
    using OpenNFS.Server.Abstractions.Capabilities;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server.DataPlane.Snapshots;
    using PepperX.Warden.Server.Settings;
    using SyslogLogging;

    /// <summary>
    /// The file system Warden's NFS frontend serves (FP9.1, FP9.5): every container of the caller's tenant the caller may
    /// mount, each an export named after the container and a folder of the NFSv4 pseudo root. Every call is authenticated
    /// (<see cref="WardenNfsAuthenticator"/>), classified (<see cref="OperationScopeMap.ClassifyNfs"/>), and authorized
    /// against the container by RBAC before anything reaches the node; refusals are NFS <c>ACCES</c> and are audited. A
    /// file handle or source identifier of another tenant's container names nothing for the caller (<c>STALE</c>). Objects
    /// are read and changed through the node's filesystem API (<see cref="NfsNodeClient"/>); attributes are cached for
    /// <c>DataPlane.Nfs.AttributeCacheMs</c> and dropped when this replica changes the object and when a node
    /// reports a change (<see cref="NodeEventFeed"/>). New files are owned by the
    /// caller's POSIX ids (FP9.3); mode bits are enforced only when <c>Files.EnforceModeBits</c> is on (F10). Thread-safe.
    /// </summary>
    public sealed partial class WardenNfsFileSystem : INfsFileSystem, INfsObjectIdentity, INfsDirectoryPaging, INfsAttributeMutation, INfsIdMapper, IDisposable
    {
        /// <summary>
        /// Scheme of the stable identities of objects, which key NFS state (opens, locks) to an object across renames.
        /// </summary>
        public const string IdentityScheme = "pepperx-warden";

        /// <summary>
        /// Most containers one principal sees; past it the pseudo root and the export list stop.
        /// </summary>
        public const int MaxVisibleContainers = 4096;

        /// <summary>
        /// Counts calls by connection for the gauge and the request history, or null.
        /// </summary>
        internal WardenNfsConnections? Connections { get; set; } = null;

        private const string _Header = "[WardenNfs] ";
        private const string _AbsentId = "absent";
        private const int _DirectorySizeBytes = 4096;
        private const int _DirectoryLinks = 2;
        private const int _DefaultDirectoryMode = 493;
        private const int _DefaultFileMode = 420;
        private const int _ReadOnlyMode = 292;
        private const int _PseudoMode = 365;
        private const int _SymlinkMode = 511;
        private const int _StickyBit = 512;
        private const uint _MaxPosixId = 4294967294;
        private const int _ModeMask = 4095;
        private const int _PermissionRead = 4;
        private const int _PermissionWrite = 2;
        private const int _PermissionExecute = 1;
        private const int _MaxDirectoryBatch = 1000;
        private const int _MaxCachedObjects = 262144;
        private const int _MaxCookies = 262144;
        private const long _VisibleCacheMs = 2000;
        private const long _ContainerCacheMs = 5000;
        private const long _OwnerCacheMs = 2000;
        private const ulong _PseudoFileId = 1UL << 63;
        private readonly WardenNfsAuthenticator _Auth;
        private readonly AuthorizationEvaluator _Authorization;
        private readonly DatabaseDriverBase _Database;
        private readonly NfsNodeClient _Node;
        private readonly WardenNfsHandleCodec _Codec;
        private readonly Func<NfsListenerSettings> _Settings;
        private readonly Func<FilesSettings> _Files;
        private readonly LoggingModule? _Logging;
        private readonly DateTime _BootUtc = DateTime.UtcNow;
        private readonly WardenNfsObjectCache _Objects;
        private readonly ConcurrentDictionary<string, WardenNfsOwner> _Owners = new ConcurrentDictionary<string, WardenNfsOwner>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, WardenNfsVisible> _Visible = new ConcurrentDictionary<string, WardenNfsVisible>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, WardenNfsCachedContainer> _Containers = new ConcurrentDictionary<string, WardenNfsCachedContainer>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, long> _Permits = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, string> _Unstable = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<ulong, WardenNfsCookie> _Cookies = new ConcurrentDictionary<ulong, WardenNfsCookie>();
        private readonly ConcurrentQueue<ulong> _CookieOrder = new ConcurrentQueue<ulong>();
        private readonly ConcurrentDictionary<string, FrontendContainerName> _Names = new ConcurrentDictionary<string, FrontendContainerName>(StringComparer.Ordinal);
        private long _NextCookie = (long)NfsDirectoryPageEntry.MinimumCookie;
        private int _Epoch = 0;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="auth">Authenticator.</param>
        /// <param name="authorization">Authorization evaluator; its audit sink records refusals.</param>
        /// <param name="database">Driver, for frontend containers.</param>
        /// <param name="node">Node filesystem client.</param>
        /// <param name="codec">File handle codec.</param>
        /// <param name="settings">The NFS listener settings now.</param>
        /// <param name="files">The file settings now.</param>
        /// <param name="monitor">Authorization change monitor, or null.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <param name="events">The nodes' object events, which drop cached attributes early, or null to use their age alone.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public WardenNfsFileSystem(WardenNfsAuthenticator auth, AuthorizationEvaluator authorization, DatabaseDriverBase database, NfsNodeClient node, WardenNfsHandleCodec codec, Func<NfsListenerSettings> settings, Func<FilesSettings> files, AuthzVersionMonitor? monitor, LoggingModule? logging, NodeEventFeed? events = null)
        {
            _Auth = auth ?? throw new ArgumentNullException(nameof(auth));
            _Authorization = authorization ?? throw new ArgumentNullException(nameof(authorization));
            _Database = database ?? throw new ArgumentNullException(nameof(database));
            _Node = node ?? throw new ArgumentNullException(nameof(node));
            _Snapshots = new WardenSnapshotTree(_Node);
            _Codec = codec ?? throw new ArgumentNullException(nameof(codec));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Files = files ?? throw new ArgumentNullException(nameof(files));
            _Logging = logging;
            _Objects = new WardenNfsObjectCache(ForgetOwner);
            if (events != null)
            {
                events.Changed += (sender, evt) => _Objects.Apply(evt);
                events.Interrupted += (sender, args) => _Objects.Clear();
            }

            if (monitor != null) monitor.Changed += (sender, args) => Reset();
        }

        /// <summary>
        /// The stable identity of an object.
        /// </summary>
        /// <param name="containerId">Frontend container ID.</param>
        /// <param name="objectId">Object ID, or 0 for the root folder.</param>
        /// <returns>The identity. Never null.</returns>
        public static NfsFileHandleIdentity IdentityOf(string containerId, long objectId)
        {
            return new NfsFileHandleIdentity(IdentityScheme, containerId + "/" + Math.Max(0, objectId).ToString(CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// The object ID source identifiers use for a node object: 0 for a container's root folder.
        /// </summary>
        /// <param name="obj">The node's object.</param>
        /// <returns>The ID.</returns>
        public static long SourceObjectId(FileObject obj)
        {
            ArgumentNullException.ThrowIfNull(obj);
            return String.IsNullOrEmpty(obj.Path) ? 0 : obj.ObjectId;
        }

        /// <summary>
        /// Forget cached attributes, permits, and visible containers (after an authorization change).
        /// </summary>
        public void Reset()
        {
            Interlocked.Increment(ref _Epoch);
            _Permits.Clear();
            _Visible.Clear();
            _Containers.Clear();
            _ContainerKeys.Clear();
        }

        /// <summary>
        /// The clients that hold NLM locks, told of every call; null before the listener has started.
        /// </summary>
        internal WardenNfsLockWatch? Locks { get; set; } = null;

        /// <summary>
        /// The tenant and node name of a container some client has reached, or null.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <returns>The names, or null.</returns>
        internal FrontendContainerName? NameOf(string containerId)
        {
            return _Names.TryGetValue(containerId, out FrontendContainerName? name) ? name : null;
        }

        /// <summary>
        /// The principal of a caller, or null when it is refused.
        /// </summary>
        /// <param name="caller">Caller.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The principal, or null.</returns>
        internal async Task<WardenNfsPrincipal?> PrincipalAsync(NfsCallerContext caller, CancellationToken token)
        {
            try
            {
                return await _Auth.AuthenticateAsync(caller, token).ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>
        /// Whether a caller may still take locks in a container. Nothing is audited: the caller asked for nothing.
        /// </summary>
        /// <param name="caller">Caller.</param>
        /// <param name="tenantId">The container's tenant.</param>
        /// <param name="containerId">Container ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when it may.</returns>
        internal async Task<bool> MayLockAsync(NfsCallerContext caller, string tenantId, string containerId, CancellationToken token)
        {
            WardenNfsPrincipal? principal = await PrincipalAsync(caller, token).ConfigureAwait(false);
            if (principal == null || !String.Equals(principal.TenantId, tenantId, StringComparison.Ordinal)) return false;
            FrontendContainer? container = await ContainerAsync(principal, containerId, token).ConfigureAwait(false);
            OperationScope scope = OperationScopeMap.ClassifyNfs("LOCK");
            if (container == null || container.FileAccess.Refusal(ProtocolEnum.Nfs, scope.OperationType) != null) return false;
            RequestContext context = _Auth.ContextFor(principal, caller, "LOCK", null);
            if (context.IsAdmin || context.IsTenantAdmin) return true;
            AuthorizationDecision decision = await _Authorization.EvaluateAsync(principal.TenantId, principal.Authentication.PrincipalType ?? PrincipalTypeEnum.Credential, principal.Authentication.PrincipalId ?? String.Empty, scope.ResourceType, scope.OperationType, containerId, scope.IsAdminClass, token).ConfigureAwait(false);
            return decision.IsPermitted;
        }

        /// <summary>
        /// Stop the attribute cache.
        /// </summary>
        public void Dispose()
        {
            _Objects.Dispose();
        }

        // Run one call: authenticate, then the body; record its outcome. A lock call that may go on is recorded by the state
        // store, which decides it, so only its refusal is recorded here.
        private async Task<T> RunAsync<T>(string operation, NfsCallerContext? caller, Func<WardenNfsPrincipal, Task<T>> body, bool storeRecords = false)
        {
            long started = Stopwatch.GetTimestamp();
            WardenFileCall call = storeRecords ? default : WardenFileCall.StartedAt(ProtocolEnum.Nfs, operation, started);
            RequestOutcomeEnum outcome = RequestOutcomeEnum.Success;
            Exception? error = null;
            WardenNfsPrincipal? principal = null;
            try
            {
                principal = await AuthenticateAsync(caller, caller?.CancellationToken ?? CancellationToken.None).ConfigureAwait(false);
                Locks?.Seen(principal.Key);
                return await body(principal).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                error = ex;
                outcome = ex is UnauthorizedAccessException && principal == null ? RequestOutcomeEnum.Unauthenticated : ex is OperationCanceledException ? RequestOutcomeEnum.ClientError : WardenFileCall.OutcomeOf(ex);
                if (!(ex is UnauthorizedAccessException || ex is FileNotFoundException || ex is OperationCanceledException)) _Logging?.Debug(_Header + operation + ": " + ex.GetType().Name + ": " + ex.Message);
                throw;
            }
            finally
            {
                Connections?.Note(caller, principal, error is UnauthorizedAccessException);
                if (!storeRecords) call.End(outcome, error);
                else if (error != null) WardenFileCall.StartedAt(ProtocolEnum.Nfs, operation, started).End(outcome, error);
            }
        }

        private async Task<WardenNfsPrincipal> AuthenticateAsync(NfsCallerContext? caller, CancellationToken token)
        {
            long started = Stopwatch.GetTimestamp();
            try
            {
                return await _Auth.AuthenticateAsync(caller, token).ConfigureAwait(false);
            }
            finally
            {
                WardenFileCall.Stage(ProtocolEnum.Nfs, RequestStageEnum.Authenticate, started);
            }
        }

        // Authorize an operation of a principal on a container: RBAC through the evaluator, which audits a refusal, and the
        // container's own file access. A client may still let go of a lock in a container that was withdrawn.
        private async Task AuthorizeAsync(WardenNfsPrincipal principal, NfsCallerContext? caller, string operation, FrontendContainer container, OperationScope? scope, CancellationToken token)
        {
            OperationScope classified = scope ?? OperationScopeMap.ClassifyNfs(operation);
            string? refusal = operation == _Unlock ? null : container.FileAccess.Refusal(ProtocolEnum.Nfs, classified.OperationType);
            int epoch = Volatile.Read(ref _Epoch);
            string key = principal.Key + "|" + classified.RequestType + "|" + classified.ResourceType + ":" + classified.OperationType + "|" + container.Id;
            long now = Environment.TickCount64;
            if (refusal == null && _Permits.TryGetValue(key, out long until) && until > now) return;
            RequestContext context = _Auth.ContextFor(principal, caller, operation, container.Name);
            long started = Stopwatch.GetTimestamp();
            AuthorizationDecision decision = await _Authorization.AuthorizeAsync(context, classified, container.Id, token, refusal).ConfigureAwait(false);
            WardenFileCall.Stage(ProtocolEnum.Nfs, RequestStageEnum.Authorize, started);
            if (!decision.IsPermitted)
            {
                throw new UnauthorizedAccessException(principal.Display + " may not " + operation + " in container '" + container.Name + "'" + (decision.IsThrottled ? " (too many refused requests)" : refusal != null ? ": " + refusal : String.Empty) + ".");
            }

            if (epoch == Volatile.Read(ref _Epoch)) _Permits[key] = now + (long)WardenNfsAuthenticator.CacheTtl.TotalMilliseconds;
        }

        // A container of the principal's tenant by ID, or null: a container of another tenant is not found.
        private async Task<FrontendContainer?> ContainerAsync(WardenNfsPrincipal principal, string containerId, CancellationToken token)
        {
            string key = principal.TenantId + "/" + containerId;
            long now = Environment.TickCount64;
            if (_Containers.TryGetValue(key, out WardenNfsCachedContainer? cached) && now - cached.ReadMs < _ContainerCacheMs) return cached.Container;
            int epoch = Volatile.Read(ref _Epoch);
            FrontendContainer? container = await _Database.Containers.ReadAsync(principal.TenantId, containerId, token).ConfigureAwait(false);
            if (container != null && (!container.Active || container.State != ContainerStateEnum.Active)) container = null;
            if (container != null)
            {
                _Names[container.Id] = new FrontendContainerName(container.TenantId, container.BackendName);
                _IdsByKey[WardenNfsSnapshotSourceId.KeyOf(container.Id)] = container.Id;
            }
            if (_Containers.Count >= _MaxCachedObjects) _Containers.Clear();
            if (epoch == Volatile.Read(ref _Epoch)) _Containers[key] = new WardenNfsCachedContainer(container, now);
            return container;
        }

        // The containers a principal may mount, by name: its tenant's active containers that are offered over NFS and on
        // which it holds Container:Read.
        private async Task<SortedDictionary<string, FrontendContainer>> VisibleAsync(WardenNfsPrincipal principal, NfsCallerContext? caller, CancellationToken token)
        {
            long now = Environment.TickCount64;
            if (_Visible.TryGetValue(principal.Key, out WardenNfsVisible? cached) && now - cached.ReadMs < _VisibleCacheMs) return cached.Containers;
            int epoch = Volatile.Read(ref _Epoch);
            SortedDictionary<string, FrontendContainer> visible = new SortedDictionary<string, FrontendContainer>(StringComparer.Ordinal);
            RequestContext context = _Auth.ContextFor(principal, caller, "MOUNT", null);
            bool all = context.IsAdmin || context.IsTenantAdmin;
            OperationScope mount = OperationScopeMap.ClassifyNfs("MOUNT");
            string? continuation = null;
            while (visible.Count < MaxVisibleContainers)
            {
                PepperX.Warden.Core.Requests.EnumerationQuery query = new PepperX.Warden.Core.Requests.EnumerationQuery { MaxResults = _MaxDirectoryBatch, ContinuationToken = continuation };
                PepperX.Warden.Core.Responses.EnumerationResult<FrontendContainer> page = await _Database.Containers.EnumerateAsync(principal.TenantId, query, token).ConfigureAwait(false);
                foreach (FrontendContainer container in page.Objects)
                {
                    if (!container.Active || container.State != ContainerStateEnum.Active || !container.FileAccess.Nfs) continue;
                    if (!all)
                    {
                        AuthorizationDecision decision = await _Authorization.EvaluateAsync(principal.TenantId, principal.Authentication.PrincipalType ?? PrincipalTypeEnum.Credential, principal.Authentication.PrincipalId ?? String.Empty, mount.ResourceType, mount.OperationType, container.Id, mount.IsAdminClass, token).ConfigureAwait(false);
                        if (!decision.IsPermitted) continue;
                    }

                    visible[container.Name] = container;
                    if (visible.Count >= MaxVisibleContainers) break;
                }

                if (page.EndOfResults || String.IsNullOrEmpty(page.ContinuationToken)) break;
                continuation = page.ContinuationToken;
            }

            if (epoch == Volatile.Read(ref _Epoch)) _Visible[principal.Key] = new WardenNfsVisible(visible, now);
            return visible;
        }

        // The object a source identifier names, for a principal allowed the operation on its container. Null when stale.
        private async Task<WardenNfsTarget?> TryResolveAsync(string sourceId, WardenNfsPrincipal principal, NfsCallerContext? caller, string operation, OperationScope? scope, CancellationToken token)
        {
            if (!WardenNfsSourceId.TryParse(sourceId, out WardenNfsSourceId id) || id.IsPseudo) return null;
            FrontendContainer? container = await ContainerAsync(principal, id.ContainerId, token).ConfigureAwait(false);
            if (container == null) return null;
            await AuthorizeAsync(principal, caller, operation, container, scope, token).ConfigureAwait(false);
            FileObject? obj = await ObjectAsync(container, id.ObjectId, false, token).ConfigureAwait(false);
            if (obj == null) return null;
            return new WardenNfsTarget(container, obj, principal);
        }

        private async Task<WardenNfsTarget> ResolveAsync(string sourceId, WardenNfsPrincipal principal, NfsCallerContext? caller, string operation, CancellationToken token)
        {
            if (WardenNfsSourceId.TryParse(sourceId, out WardenNfsSourceId id) && id.IsPseudo)
                throw new UnauthorizedAccessException("The NFS root joins containers; it holds nothing of its own to change.");
            if (WardenNfsSnapshotSourceId.TryParse(sourceId, out _)) throw new UnauthorizedAccessException(_SnapshotReadOnly);
            return await TryResolveAsync(sourceId, principal, caller, operation, null, token).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The object no longer exists; look it up again.", sourceId);
        }

        private async Task<WardenNfsTarget> ResolveDirectoryAsync(string sourceId, WardenNfsPrincipal principal, NfsCallerContext? caller, string operation, CancellationToken token)
        {
            WardenNfsTarget target = await ResolveAsync(sourceId, principal, caller, operation, token).ConfigureAwait(false);
            if (!target.IsDirectory) throw new DirectoryNotFoundException("The object is not a folder.");
            return target;
        }

        // An object from the cache while it is fresh, else from the node. Null when the ID names nothing.
        private async Task<FileObject?> ObjectAsync(FrontendContainer container, long objectId, bool fresh, CancellationToken token)
        {
            int ttl = _Settings().AttributeCacheMs;
            if (!fresh && ttl > 0)
            {
                FileObject? cached = _Objects.Get(container.Id, objectId, ttl);
                if (cached != null) return cached;
            }

            long started = _Objects.Begin(container.Id, container.BackendName);
            FileObject? obj = await _Node.ReadObjectAsync(container.BackendName, objectId, token).ConfigureAwait(false);
            if (obj == null)
            {
                _Objects.Forget(container.Id, objectId);
                return null;
            }

            Remember(container, obj, started);
            return obj;
        }

        // Keep what the node answered to a request that began at started (WardenNfsObjectCache.Begin).
        private void Remember(FrontendContainer container, FileObject obj, long started)
        {
            if (_Settings().AttributeCacheMs > 0) _Objects.Put(container.Id, SourceObjectId(obj), obj, started);
        }

        private void Forget(string containerId, long objectId)
        {
            _Objects.Forget(containerId, objectId);
            ForgetOwner(containerId, objectId);
        }

        private void ForgetOwner(string containerId, long objectId)
        {
            _Owners.TryRemove(WardenNfsSourceId.ForObject(containerId, objectId), out _);
        }

        private NfsPathInfo InfoOf(FrontendContainer container, FileObject obj)
        {
            long objectId = SourceObjectId(obj);
            string sourceId = WardenNfsSourceId.ForObject(container.Id, objectId);
            PepperX.Core.Models.FileAttributes? attributes = obj.FileAttributes;
            NfsPathKind kind;
            ulong length;
            int mode;
            switch (obj.Kind)
            {
                case FileKindEnum.Directory:
                    kind = NfsPathKind.Directory;
                    length = _DirectorySizeBytes;
                    mode = ModeOf(attributes, _DefaultDirectoryMode);
                    break;
                case FileKindEnum.Symlink:
                    kind = NfsPathKind.SymbolicLink;
                    length = (ulong)Math.Max(0, obj.SizeBytes);
                    mode = ModeOf(attributes, _SymlinkMode);
                    break;
                case FileKindEnum.StructuredValue:
                    kind = NfsPathKind.File;
                    length = (ulong)Math.Max(0, obj.SizeBytes);
                    mode = ModeOf(attributes, _ReadOnlyMode);
                    break;
                default:
                    kind = NfsPathKind.File;
                    length = (ulong)Math.Max(0, obj.SizeBytes);
                    mode = ModeOf(attributes, _DefaultFileMode);
                    break;
            }

            DateTime fallback = container.CreatedUtc;
            DateTime modified = attributes?.ModifiedUtc ?? fallback;
            DateTime changed = attributes?.ChangedUtc ?? modified;
            DateTime accessed = attributes?.AccessedUtc ?? modified;
            long uid = attributes?.Uid ?? 0;
            long gid = attributes?.Gid ?? 0;
            _Owners[sourceId] = new WardenNfsOwner(uid, gid, Environment.TickCount64);
            int links = attributes?.LinkCount ?? (kind == NfsPathKind.Directory ? _DirectoryLinks : 1);
            return new NfsPathInfo(
                sourceId,
                kind,
                length,
                new DateTimeOffset(DateTime.SpecifyKind(accessed, DateTimeKind.Utc)),
                new DateTimeOffset(DateTime.SpecifyKind(modified, DateTimeKind.Utc)),
                new DateTimeOffset(DateTime.SpecifyKind(changed, DateTimeKind.Utc)),
                (uint)(mode & _ModeMask),
                IdentityOf(container.Id, objectId))
            {
                LinkCount = (uint)Math.Max(kind == NfsPathKind.Directory ? _DirectoryLinks : 1, links),
                FileId = obj.ObjectId > 0 ? (ulong)obj.ObjectId : _PseudoFileId | 1UL
            };
        }

        // The pseudo root: read-only, owned by root, its times this replica's start.
        private NfsPathInfo PseudoInfo()
        {
            DateTimeOffset boot = new DateTimeOffset(_BootUtc);
            return new NfsPathInfo(WardenNfsSourceId.PseudoRoot, NfsPathKind.Directory, _DirectorySizeBytes, boot, boot, boot, _PseudoMode, new NfsFileHandleIdentity(IdentityScheme, "pseudo"))
            {
                LinkCount = _DirectoryLinks,
                FileId = _PseudoFileId
            };
        }

        private static NfsPathInfo Missing(string sourceId)
        {
            return new NfsPathInfo(String.IsNullOrEmpty(sourceId) ? WardenNfsSourceId.PseudoRoot : sourceId);
        }

        private static int ModeOf(PepperX.Core.Models.FileAttributes? attributes, int fallback)
        {
            string? text = attributes?.Mode;
            if (String.IsNullOrEmpty(text)) return fallback;
            try
            {
                return Convert.ToInt32(text, 8) & _ModeMask;
            }
            catch (FormatException)
            {
                return fallback;
            }
        }

        private static string FormatMode(int mode)
        {
            return Convert.ToString(mode & _ModeMask, 8).PadLeft(4, '0');
        }

        private bool EnforceModeBits
        {
            get
            {
                return _Files().EnforceModeBits;
            }
        }

        // Mode bits for the caller, when Files.EnforceModeBits is on: owner, then group, then others. No caller is root.
        private void Require(WardenNfsTarget target, int want)
        {
            if (!EnforceModeBits) return;
            PepperX.Core.Models.FileAttributes? attributes = target.Object.FileAttributes;
            int mode = ModeOf(attributes, target.IsDirectory ? _DefaultDirectoryMode : _DefaultFileMode);
            long uid = attributes?.Uid ?? 0;
            long gid = attributes?.Gid ?? 0;
            int bits;
            if (target.Principal.Uid == uid) bits = (mode >> 6) & 7;
            else if (target.Principal.Gid == gid) bits = (mode >> 3) & 7;
            else bits = mode & 7;
            if ((bits & want) != want) throw new UnauthorizedAccessException("Permission denied by the mode bits (Files.EnforceModeBits).");
        }

        private static string Join(string folder, string name)
        {
            return String.IsNullOrEmpty(folder) ? name : folder + "/" + name;
        }

        private static string ParentOf(string path)
        {
            int slash = path.LastIndexOf('/');
            return slash < 0 ? String.Empty : path.Substring(0, slash);
        }

        private static bool IsName(string? name)
        {
            return !String.IsNullOrEmpty(name) && name != "." && name != ".." && name.IndexOf('/') < 0 && name.IndexOf('\0') < 0;
        }

        private static FileObject ObjectOf(FileEntry entry)
        {
            FileEntryAttributes? attributes = entry.Attributes;
            return new FileObject
            {
                ObjectId = entry.ObjectId,
                Path = entry.Path,
                Kind = entry.Kind,
                SizeBytes = attributes?.SizeBytes ?? 0,
                SymlinkTarget = attributes?.SymlinkTarget,
                ValueType = attributes?.ValueType,
                FileAttributes = attributes
            };
        }
    }
}
