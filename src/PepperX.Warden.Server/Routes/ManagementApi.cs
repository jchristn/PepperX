namespace PepperX.Warden.Server.Routes
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Helpers;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server.DataPlane;
    using PepperX.Warden.Server.Serialization;
    using PepperX.Warden.Server.Settings;
    using SyslogLogging;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.OpenApi;

    /// <summary>
    /// What every management route registrar (W15.2) shares: the services, the request context that PreRouting
    /// authenticated and authorized (W15.1, W15.3), body and query parsing, error mapping, the authorization version
    /// publish after identity and RBAC writes (W5.8), audit, and route registration that records each route so startup
    /// can check every one is in the operation scope map. Built once by <c>WardenServer</c>; thread-safe after
    /// construction.
    /// </summary>
    public sealed class ManagementApi
    {
        /// <summary>
        /// Live settings. Never null.
        /// </summary>
        public WardenSettings Settings { get; }

        /// <summary>
        /// Warden's database. Never null.
        /// </summary>
        public DatabaseDriverBase Database { get; }

        /// <summary>
        /// Authorization. Never null.
        /// </summary>
        public AuthorizationEvaluator Authorization { get; }

        /// <summary>
        /// Identity options (password hashing). Never null.
        /// </summary>
        public IdentityOptions Identity { get; }

        /// <summary>
        /// Protects credential secrets. Never null.
        /// </summary>
        public SecretProtector Secrets { get; }

        /// <summary>
        /// Audit service, or null.
        /// </summary>
        public AuditService? Audit { get; set; } = null;

        /// <summary>
        /// Authorization version monitor, or null.
        /// </summary>
        public AuthzVersionMonitor? Versions { get; set; } = null;

        /// <summary>
        /// Logging, or null.
        /// </summary>
        public LoggingModule? Logging { get; set; } = null;

        /// <summary>
        /// Container namespace (W7), or null when the container services are not built.
        /// </summary>
        public ContainerNamespaceService? Namespace { get; set; } = null;

        /// <summary>
        /// Container provisioning (W7), or null.
        /// </summary>
        public ContainerProvisioningService? Provisioning { get; set; } = null;

        /// <summary>
        /// RESP index mappings (W7.5), or null.
        /// </summary>
        public RespIndexService? RespIndexes { get; set; } = null;

        /// <summary>
        /// Protection policies published to tenants, or null when the container services are not available.
        /// </summary>
        public ProtectionPublicationService? Publications { get; set; } = null;

        /// <summary>
        /// Tenant file-protocol settings (FP9.2b), or null before the server builds it.
        /// </summary>
        public FileProtocolService? FileProtocols { get; set; } = null;

        /// <summary>
        /// Open files and locks of a tenant's NFS and SMB clients, or null without nodes.
        /// </summary>
        public FileHoldService? FileHolds { get; set; } = null;

        /// <summary>
        /// POSIX id allocation (FP9.3), or null before the server builds it.
        /// </summary>
        public PosixIdService? PosixIds { get; set; } = null;

        /// <summary>
        /// The reconciler (W7.4), or null.
        /// </summary>
        public ContainerReconciler? Reconciler { get; set; } = null;

        /// <summary>
        /// The tenant nuke, or null when the container services are not built (the route then answers 503).
        /// </summary>
        public TenantNukeService? TenantNuke { get; set; } = null;

        /// <summary>
        /// Removes a deleted tenant's scripts and function libraries from the nodes, or null when Warden serves no RESP.
        /// </summary>
        public IScriptScopeCleaner? Scripts { get; set; } = null;

        /// <summary>
        /// The user nuke. Never null after construction.
        /// </summary>
        public UserNukeService UserNuke { get; }

        /// <summary>
        /// The embedded data plane, or null; settings changes are applied to it live.
        /// </summary>
        public SwitchboardHost? DataPlane { get; set; } = null;

        /// <summary>
        /// Proxy status and node drain (W14.5), or null when not available (the proxy routes then answer 503).
        /// </summary>
        public ProxyControl? Proxy { get; set; } = null;

        /// <summary>
        /// Where settings changes are saved, or null to keep them in memory only.
        /// </summary>
        public string? SettingsFilePath { get; set; } = null;

        /// <summary>
        /// Called by the restart route to drain and exit, or null when restart is not available.
        /// </summary>
        public Action? RequestRestart { get; set; } = null;

        /// <summary>
        /// Every route registered through this instance, as <c>METHOD /path</c>. Never null.
        /// </summary>
        public IReadOnlyList<string> Registered
        {
            get
            {
                lock (_Lock)
                {
                    return new List<string>(_Registered);
                }
            }
        }

        private const string _Header = "[ManagementApi] ";
        private static readonly WardenSerializer _Serializer = new WardenSerializer();
        private readonly object _Lock = new object();
        private readonly List<string> _Registered = new List<string>();

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="settings">Live settings.</param>
        /// <param name="database">Database.</param>
        /// <param name="authorization">Authorization.</param>
        /// <param name="identity">Identity options.</param>
        /// <param name="secrets">Secret protector.</param>
        /// <param name="audit">Audit service, or null.</param>
        /// <param name="versions">Authorization version monitor, or null.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public ManagementApi(WardenSettings settings, DatabaseDriverBase database, AuthorizationEvaluator authorization, IdentityOptions identity, SecretProtector secrets, AuditService? audit, AuthzVersionMonitor? versions, LoggingModule? logging)
        {
            Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            Database = database ?? throw new ArgumentNullException(nameof(database));
            Authorization = authorization ?? throw new ArgumentNullException(nameof(authorization));
            Identity = identity ?? throw new ArgumentNullException(nameof(identity));
            Secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
            Audit = audit;
            Versions = versions;
            Logging = logging;
            UserNuke = new UserNukeService(database, audit, versions, logging);
        }

        /// <summary>
        /// Register a GET route.
        /// </summary>
        /// <param name="server">Server.</param>
        /// <param name="path">Path template.</param>
        /// <param name="handler">Handler.</param>
        /// <param name="openApi">OpenAPI metadata.</param>
        public void Get(Webserver server, string path, Func<ApiRequest, Task<object>> handler, Action<OpenApiRouteMetadata> openApi)
        {
            Track("GET", path);
            server.Get(path, handler, openApi);
        }

        /// <summary>
        /// Register a POST route.
        /// </summary>
        /// <param name="server">Server.</param>
        /// <param name="path">Path template.</param>
        /// <param name="handler">Handler.</param>
        /// <param name="openApi">OpenAPI metadata.</param>
        public void Post(Webserver server, string path, Func<ApiRequest, Task<object>> handler, Action<OpenApiRouteMetadata> openApi)
        {
            Track("POST", path);
            server.Post(path, handler, openApi);
        }

        /// <summary>
        /// Register a PUT route.
        /// </summary>
        /// <param name="server">Server.</param>
        /// <param name="path">Path template.</param>
        /// <param name="handler">Handler.</param>
        /// <param name="openApi">OpenAPI metadata.</param>
        public void Put(Webserver server, string path, Func<ApiRequest, Task<object>> handler, Action<OpenApiRouteMetadata> openApi)
        {
            Track("PUT", path);
            server.Put(path, handler, openApi);
        }

        /// <summary>
        /// Register a DELETE route.
        /// </summary>
        /// <param name="server">Server.</param>
        /// <param name="path">Path template.</param>
        /// <param name="handler">Handler.</param>
        /// <param name="openApi">OpenAPI metadata.</param>
        public void Delete(Webserver server, string path, Func<ApiRequest, Task<object>> handler, Action<OpenApiRouteMetadata> openApi)
        {
            Track("DELETE", path);
            server.Delete(path, handler, openApi);
        }

        /// <summary>
        /// Register the standard collection routes: <c>GET</c> list, <c>POST .../enumerate</c>, <c>PUT</c> create, and
        /// <c>GET</c>, <c>PUT</c>, <c>DELETE</c> on one record. A null handler leaves that route out.
        /// </summary>
        /// <param name="server">Server.</param>
        /// <param name="basePath">Collection path.</param>
        /// <param name="idParameter">Record ID parameter name.</param>
        /// <param name="tag">OpenAPI tag.</param>
        /// <param name="schema">Record schema name.</param>
        /// <param name="requestSchema">Create and update body schema name, or null.</param>
        /// <param name="enumerate">Lists a page (both list routes), or null.</param>
        /// <param name="create">Creates a record, or null.</param>
        /// <param name="read">Reads a record, or null.</param>
        /// <param name="update">Updates a record, or null.</param>
        /// <param name="delete">Deletes a record, or null.</param>
        /// <param name="createResponseSchema">Response schema of the create route when it differs from
        /// <paramref name="schema"/>, or null.</param>
        /// <param name="listFilters">Extra query parameters the list routes accept (name to description), or null.</param>
        /// <param name="writeNotes">A sentence added to the create and update descriptions (such as a uniqueness rule), or
        /// null.</param>
        public void Collection(
            Webserver server,
            string basePath,
            string idParameter,
            string tag,
            string schema,
            string? requestSchema,
            Func<RequestContext, ApiRequest, EnumerationQuery, Task<object>>? enumerate,
            Func<RequestContext, ApiRequest, Task<object>>? create,
            Func<RequestContext, ApiRequest, string, Task<object>>? read,
            Func<RequestContext, ApiRequest, string, Task<object>>? update,
            Func<RequestContext, ApiRequest, string, Task<object>>? delete,
            string? createResponseSchema = null,
            IReadOnlyDictionary<string, string>? listFilters = null,
            string? writeNotes = null)
        {
            string notes = String.IsNullOrEmpty(writeNotes) ? String.Empty : " " + writeNotes;
            string item = basePath + "/{" + idParameter + "}";
            string article = ManagementOpenApi.Article(schema);
            if (enumerate != null)
            {
                Get(server, basePath, r => HandleAsync(r, c => enumerate(c, r, QueryParameters.Enumeration(r))), o => ManagementOpenApi.Filters(ManagementOpenApi.List(o, tag, "List " + schema + " records as an EnumerationResult (at most 1000 per page).", schema), listFilters));
                Post(server, basePath + "/enumerate", r => HandleAsync(r, c => enumerate(c, r, ReadBody<EnumerationQuery>(r))), o => ManagementOpenApi.Filters(ManagementOpenApi.Enumerate(o, tag, "List " + schema + " records with the EnumerationQuery in the body.", schema), listFilters));
            }

            if (create != null)
            {
                Put(server, basePath, r => HandleAsync(r, c => create(c, r)), o => ManagementOpenApi.Write(o, tag, "Create " + article + " " + schema + "." + notes, requestSchema, createResponseSchema ?? schema, 201));
            }

            if (read != null)
            {
                Get(server, item, r => HandleAsync(r, c => read(c, r, Parameter(r, idParameter))), o => ManagementOpenApi.Read(o, tag, "Read " + article + " " + schema + ".", idParameter, schema));
            }

            if (update != null)
            {
                Put(server, item, r => HandleAsync(r, c => update(c, r, Parameter(r, idParameter))), o => ManagementOpenApi.Write(ManagementOpenApi.Path(o, idParameter), tag, "Update " + article + " " + schema + "; fields left out keep their values." + notes, requestSchema, schema, 200));
            }

            if (delete != null)
            {
                Delete(server, item, r => HandleAsync(r, c => delete(c, r, Parameter(r, idParameter))), o => ManagementOpenApi.NoContent(ManagementOpenApi.Path(o, idParameter), tag, "Delete " + article + " " + schema + "."));
            }
        }

        /// <summary>
        /// Run a route body with the authenticated request context and map failures to <see cref="ErrorResponse"/>
        /// bodies: <see cref="IdentityRuleException"/> to 404, 409, 400, or 403; <see cref="ManagementException"/> to its
        /// status; malformed input to 400. Authorization already ran in PreRouting.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="body">Route body.</param>
        /// <returns>The response body.</returns>
        public async Task<object> HandleAsync(ApiRequest request, Func<RequestContext, Task<object>> body)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(body);
            RequestContext? context = request.Http.Metadata as RequestContext;
            try
            {
                if (context == null || !context.IsAuthenticated) return Error(request, context, 401, "NotAuthorized", "Authentication is required.");
                return await body(context).ConfigureAwait(false);
            }
            catch (IdentityRuleException ex)
            {
                switch (ex.Rule)
                {
                    case IdentityRuleEnum.NotFound:
                        return Error(request, context, 404, "NotFound", ex.Message);
                    case IdentityRuleEnum.Conflict:
                        return Error(request, context, 409, "Conflict", ex.Message);
                    case IdentityRuleEnum.Protected:
                        return Error(request, context, 409, "Protected", ex.Message);
                    case IdentityRuleEnum.BuiltIn:
                        return Error(request, context, 409, "BuiltIn", ex.Message);
                    case IdentityRuleEnum.Forbidden:
                        return Error(request, context, 403, "Forbidden", ex.Message);
                    default:
                        return Error(request, context, 400, "BadRequest", ex.Message);
                }
            }
            catch (ManagementException ex)
            {
                ErrorResponse error = (ErrorResponse)Error(request, context, ex.StatusCode, ex.Code, ex.Message);
                error.Details = ex.Details;
                return error;
            }
            catch (EnumerationQueryException ex)
            {
                return Error(request, context, 400, "BadRequest", ErrorText.Of(ex));
            }
            catch (JsonException ex)
            {
                return Error(request, context, 400, "BadRequest", "The body is not valid JSON: " + ex.Message);
            }
            catch (ArgumentException ex)
            {
                return Error(request, context, 400, "BadRequest", ErrorText.Of(ex));
            }
            catch (OperationCanceledException)
            {
                return Error(request, context, 499, "Cancelled", "The request was cancelled.");
            }
        }

        /// <summary>
        /// Build an error body and set the status code.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="context">Request context, or null.</param>
        /// <param name="status">Status code.</param>
        /// <param name="code">Error code.</param>
        /// <param name="message">Message.</param>
        /// <returns>The body.</returns>
        public static object Error(ApiRequest request, RequestContext? context, int status, string code, string message)
        {
            request.Http.Response.StatusCode = status;
            ErrorResponse error = new ErrorResponse(code, message, context?.RequestId);
            error.TraceId = context?.TraceId;
            return error;
        }

        /// <summary>
        /// Answer 204 with no body.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>Null, for the route to return.</returns>
        public static object NoContent(ApiRequest request)
        {
            request.Http.Response.StatusCode = 204;
            return null!;
        }

        /// <summary>
        /// Answer 201 with a body.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="body">Body.</param>
        /// <returns>The body.</returns>
        public static object Created(ApiRequest request, object body)
        {
            request.Http.Response.StatusCode = 201;
            return body;
        }

        /// <summary>
        /// A route parameter, URL-decoded.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="name">Name.</param>
        /// <returns>The value. Never null.</returns>
        /// <exception cref="ArgumentException">The parameter is missing.</exception>
        public static string Parameter(ApiRequest request, string name)
        {
            string? value = request.Parameters[name];
            if (String.IsNullOrEmpty(value)) throw new ArgumentException("The route parameter " + name + " is required.");
            return Uri.UnescapeDataString(value);
        }

        /// <summary>
        /// Deserialize the JSON body; an empty body is a new instance.
        /// </summary>
        /// <typeparam name="T">Body type.</typeparam>
        /// <param name="request">Request.</param>
        /// <returns>The body. Never null.</returns>
        /// <exception cref="JsonException">The body is not valid JSON for the type.</exception>
        public static T ReadBody<T>(ApiRequest request) where T : class, new()
        {
            string? text = request.Http.Request.DataAsString;
            if (String.IsNullOrWhiteSpace(text)) return new T();
            return _Serializer.DeserializeJson<T>(text) ?? new T();
        }

        /// <summary>
        /// Deserialize the JSON body, and refuse members that neither the request nor the answer has (<see cref="RequestBodyCheck"/>).
        /// </summary>
        /// <typeparam name="T">Body type.</typeparam>
        /// <typeparam name="TAnswer">Type that the route answers; its read-only members are ignored.</typeparam>
        /// <param name="request">Request.</param>
        /// <returns>The body. Never null.</returns>
        /// <exception cref="JsonException">The body is not valid JSON for the type.</exception>
        /// <exception cref="ArgumentException">A member is unknown, or a value is not one of the names.</exception>
        public static T ReadBody<T, TAnswer>(ApiRequest request) where T : class, new()
        {
            RequestBodyCheck.Check(request.Http.Request.DataAsString, typeof(T), typeof(TAnswer));
            return ReadBody<T>(request);
        }

        /// <summary>
        /// The tenant a tenant-scoped route acts in: the route's <c>tenantGuid</c>, which authentication already checked
        /// against the caller.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>Tenant ID. Never null.</returns>
        /// <exception cref="ArgumentException">The route has no tenant.</exception>
        public static string Tenant(ApiRequest request)
        {
            return Parameter(request, "tenantGuid");
        }

        /// <summary>
        /// Publish an identity or RBAC write (W5.8) so every replica drops cached permission sets. Never throws.
        /// </summary>
        /// <param name="tenantId">Tenant, or null for a global write.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        public async Task NotifyAsync(string? tenantId, CancellationToken token)
        {
            AuthzVersionMonitor? versions = Versions;
            if (versions == null) return;
            try
            {
                await versions.NotifyWriteAsync(String.IsNullOrEmpty(tenantId) ? AuthzScopes.Global : tenantId, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Logging?.Warn(_Header + "authorization version publish failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Record a control-plane event (W6.2). Never throws.
        /// </summary>
        /// <param name="eventType">Event type.</param>
        /// <param name="context">Request context.</param>
        /// <param name="tenantId">Tenant the event belongs to, or null for a system event.</param>
        /// <param name="resourceType">Resource type.</param>
        /// <param name="resourceId">Resource ID, or null.</param>
        /// <param name="description">Short description; never a secret.</param>
        /// <param name="statusCode">Status code returned.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The stored record's ID, or null.</returns>
        public async Task<string?> AuditAsync(AuditEventTypeEnum eventType, RequestContext context, string? tenantId, ResourceTypeEnum resourceType, string? resourceId, string description, int statusCode, CancellationToken token)
        {
            AuditService? audit = Audit;
            if (audit == null) return null;
            AuditRecord record = AuditRecordFactory.FromContext(eventType, context);
            record.TenantId = tenantId;
            record.ResourceType = EnumText.Of(resourceType);
            record.ResourceId = resourceId;
            record.StatusCode = statusCode;
            record.StatusDescription = description;
            return await audit.RecordAsync(record, token).ConfigureAwait(false) ? record.Id : null;
        }

        /// <summary>
        /// Every registered route that the operation scope map does not cover, as <c>METHOD /path</c>. Startup refuses
        /// to serve when any exists (D6: a route without a row could never be authorized).
        /// </summary>
        /// <returns>The unmapped routes. Never null.</returns>
        public List<string> UnmappedRoutes()
        {
            List<string> unmapped = new List<string>();
            foreach (string route in Registered)
            {
                int space = route.IndexOf(' ');
                string method = route.Substring(0, space);
                string path = route.Substring(space + 1).Replace("{", "x", StringComparison.Ordinal).Replace("}", "", StringComparison.Ordinal);
                OperationScope scope = OperationScopeMap.ClassifyManagement(method, path, out Dictionary<string, string>? _);
                if (!scope.IsMapped) unmapped.Add(route);
            }

            return unmapped;
        }

        private void Track(string method, string path)
        {
            lock (_Lock)
            {
                _Registered.Add(method + " " + path);
            }
        }
    }
}
