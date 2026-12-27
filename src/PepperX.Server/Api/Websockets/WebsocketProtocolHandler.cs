namespace PepperX.Server.Api.Websockets
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Net;
    using System.Net.WebSockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core;
    using PepperX.Core.Analytics;
    using PepperX.Core.Database;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.FileState;
    using PepperX.Core.Events;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Jobs;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using PepperX.Core.Serialization;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using PepperX.Core.Telemetry;
    using PepperX.Server.Analytics;
    using SyslogLogging;
    using WatsonWebsocket;
    using WebsocketSettings = PepperX.Core.Settings.WebsocketSettings;

    /// <summary>
    /// Hosts the WebSocket envelope protocol, offering REST-equivalent operations over a persistent
    /// connection. Requests are handled concurrently and correlated to responses by request identifier.
    /// </summary>
    public sealed class WebsocketProtocolHandler
    {
        #region Public-Members

        /// <summary>
        /// Backup service for the backup operations (D37), set by the host before <c>Start</c>; null answers them
        /// with 501.
        /// </summary>
        public BackupService? Backups { get; set; } = null;

        /// <summary>
        /// Snapshot service for the snapshot operations (SN4.3), set by the host before <c>Start</c>; null answers them
        /// with NotImplemented.
        /// </summary>
        public SnapshotService? Snapshots { get; set; } = null;

        /// <summary>
        /// Storage administration, set by the host.
        /// </summary>
        public StorageAdminServices? Storage { get; set; } = null;

        /// <summary>
        /// The node filesystem API (FP6.6), or null when the node offers none; the File operations then answer 501.
        /// </summary>
        public FileSystemApiService? Files { get; set; } = null;

        /// <summary>
        /// NFS exports (FP7), for the NfsExport operations. Null answers them 501.
        /// </summary>
        public NfsExportService? NfsExports { get; set; } = null;

        /// <summary>
        /// SMB shares for the SmbShare operations (archive/FILE_PROTOCOLS_PLAN.md FP8.2), or null where SMB records are not kept.
        /// </summary>
        public PepperX.Core.Smb.SmbShareService? SmbShares { get; set; } = null;

        /// <summary>
        /// SMB accounts for the SmbAccount operations, or null where SMB records are not kept.
        /// </summary>
        public PepperX.Core.Smb.SmbAccountService? SmbAccounts { get; set; } = null;

        /// <summary>
        /// Returns the SMB listener, or null when SMB is off; share changes are applied to it at once.
        /// </summary>
        public Func<PepperX.Core.Smb.SmbFrontend?> SmbFrontend { get; set; } = () => null;

        /// <summary>
        /// Memory surface for the <c>Memory</c>, <c>MemoryTopKeys</c>, and <c>MemoryUpdate</c> operations (M14-02),
        /// set by the host before <c>Start</c>; null answers them with 501.
        /// </summary>
        public MemoryAdminService? Memory { get; set; } = null;

        /// <summary>
        /// The node's storage mode, reported by the <c>Health</c> operation; set by the host before <c>Start</c>.
        /// </summary>
        public PepperX.Core.Enums.ServerModeEnum Mode { get; set; } = PepperX.Core.Enums.ServerModeEnum.Durable;

        #endregion

        #region Private-Members

        private LivenessHandle? _SendersLive = null;
        private readonly PepperXSerializer _Serializer = new PepperXSerializer(true);
        private readonly ContainerService _Containers;
        private readonly ObjectWriteService _Writes;
        private readonly ObjectReadService _Reads;
        private readonly ObjectDeleteService _Deletes;
        private readonly ObjectExpiryService _Expiry;
        private readonly SearchService _Search;
        private readonly StatisticsService _Statistics;
        private readonly ObjectEventBus? _Events;
        private readonly WebsocketSettings _Settings;
        private readonly ForwardedClientResolver _Forwarded;
        private readonly ConcurrentDictionary<Guid, string> _ForwardedClients = new ConcurrentDictionary<Guid, string>();
        private readonly NotificationSettings _Notifications;
        private readonly ConcurrentDictionary<string, TaskCompletionSource<bool>> _PendingStarts = new ConcurrentDictionary<string, TaskCompletionSource<bool>>();
        private AnalyticsHost? _Analytics = null;
        private readonly ConcurrentDictionary<Guid, ConcurrentDictionary<string, ObjectEventSubscription>> _Subscriptions = new ConcurrentDictionary<Guid, ConcurrentDictionary<string, ObjectEventSubscription>>();
        private readonly string _Header = "[WebsocketProtocolHandler] ";
        private readonly LoggingModule? _Logging;
        private readonly DataTypeService? _DataTypes;

        private WatsonWsServer? _Server;
        // Requests that a connection may still start, for each connection.
        private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _Places = new ConcurrentDictionary<Guid, SemaphoreSlim>();
        private readonly ConcurrentDictionary<Guid, WsConnectionSender> _Senders = new ConcurrentDictionary<Guid, WsConnectionSender>();
        private readonly CancellationTokenSource _Stopping = new CancellationTokenSource();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the WebSocket protocol handler.
        /// </summary>
        /// <param name="containers">Container service.</param>
        /// <param name="writes">Write service.</param>
        /// <param name="reads">Read service.</param>
        /// <param name="deletes">Delete service.</param>
        /// <param name="expiry">Expiry service.</param>
        /// <param name="search">Search service.</param>
        /// <param name="statistics">Statistics service.</param>
        /// <param name="events">Event bus used for subscriptions, or null to refuse Subscribe.</param>
        /// <param name="settings">WebSocket settings.</param>
        /// <param name="notifications">Notification settings.</param>
        /// <param name="logging">Optional logging module.</param>
        /// <param name="dataTypes">Data-type service for structured values and the command interface (D12, D13), or null.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public WebsocketProtocolHandler(ContainerService containers, ObjectWriteService writes, ObjectReadService reads, ObjectDeleteService deletes, ObjectExpiryService expiry, SearchService search, StatisticsService statistics, ObjectEventBus? events, WebsocketSettings settings, NotificationSettings notifications, LoggingModule? logging, DataTypeService? dataTypes = null)
        {
            _DataTypes = dataTypes;
            _Containers = containers ?? throw new ArgumentNullException(nameof(containers));
            _Writes = writes ?? throw new ArgumentNullException(nameof(writes));
            _Reads = reads ?? throw new ArgumentNullException(nameof(reads));
            _Deletes = deletes ?? throw new ArgumentNullException(nameof(deletes));
            _Expiry = expiry ?? throw new ArgumentNullException(nameof(expiry));
            _Search = search ?? throw new ArgumentNullException(nameof(search));
            _Statistics = statistics ?? throw new ArgumentNullException(nameof(statistics));
            _Events = events;
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Forwarded = new ForwardedClientResolver(_Settings.TrustedProxies);
            _Notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
            _Logging = logging;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Start the WebSocket listener.
        /// </summary>
        public void Start()
        {
            if (_Settings.Hostname != "*")
            {
                StartWith(new List<string> { _Settings.Hostname });
                return;
            }

            // WebSocket upgrades are matched by listener prefix, so the set of bound names decides who
            // can connect at all -- and there is no single choice that works everywhere.
            //
            // "+" binds every interface, which is what a container needs: binding only the loopback
            // names left the listener unreachable from outside while REST and S3 on the same node
            // worked, because the port was published but nothing listened on the interface Docker
            // forwards to. On Windows, though, "+" requires a urlacl reservation or an elevated
            // process, and failing there would break `dotnet run` out of the box.
            //
            // So: try the wildcard, and fall back to the loopback names when the platform refuses it.
            // Both names are bound in the fallback so a local client reaches the node whichever one
            // it addresses. They cannot be combined with "+" -- that double-binds the port and the
            // listener fails with "address in use".
            try
            {
                StartWith(new List<string> { "+" });
            }
            catch (HttpListenerException ex)
            {
                _Logging?.Warn(
                    _Header + "could not bind all interfaces on port " + _Settings.Port + " (" + ex.Message +
                    "); falling back to loopback only. On Windows, reserve the prefix with: netsh http add urlacl url=http://+:" +
                    _Settings.Port + "/ user=Everyone");

                StartWith(new List<string> { "localhost", "127.0.0.1" });
            }
        }

        private void StartWith(List<string> hosts)
        {
            // Analytics connection counts (M25.5) beside the telemetry ones.
            _SendersLive ??= Storage?.Liveness.RegisterWaiting("websocket.senders", "Sends replies and notifications to the WebSocket clients.");
            _Server = new WatsonWsServer(hosts, _Settings.Port, false);
            _Server.MessageReceived += OnMessageReceived;
            _Server.ClientConnected += (_, args) =>
            {
                // Behind a trusted proxy (Websocket.TrustedProxies) the upgrade request's X-Forwarded-For names the
                // client; the connection keeps that address for its lifetime.
                RememberForwardedClient(args);
                _Senders[args.Client.Guid] = new WsConnectionSender(_Server!, args.Client.Guid, _SendersLive);
                PepperXTelemetry.WsConnectionOpened();
                _Analytics?.Recorder.ConnectionOpened(AnalyticsProtocolEnum.Websocket);
            };
            _Server.ClientDisconnected += (_, args) =>
            {
                PepperXTelemetry.WsConnectionClosed();
                _Analytics?.Recorder.ConnectionClosed(AnalyticsProtocolEnum.Websocket);
                EndSubscriptions(args.Client.Guid);
                _ForwardedClients.TryRemove(args.Client.Guid, out string? removed);
                _Places.TryRemove(args.Client.Guid, out SemaphoreSlim? places);
                _Senders.TryRemove(args.Client.Guid, out WsConnectionSender? sender);
            };
            _Server.Start();
        }

        /// <summary>
        /// Attach analytics (M25-03, M25-08): every message is recorded, and the <c>Analytics</c> operation answers.
        /// </summary>
        /// <param name="analytics">Analytics host.</param>
        public void AttachAnalytics(AnalyticsHost analytics)
        {
            _Analytics = analytics ?? throw new ArgumentNullException(nameof(analytics));
        }

        /// <summary>
        /// Event subscriptions open on this node.
        /// </summary>
        internal long SubscriptionCount
        {
            get
            {
                long count = 0;
                foreach (ConcurrentDictionary<string, ObjectEventSubscription> mine in _Subscriptions.Values) count += mine.Count;
                return count;
            }
        }

        /// <summary>
        /// Stop the WebSocket listener.
        /// </summary>
        public void Stop()
        {
            _Stopping.Cancel();
            foreach (Guid client in new List<Guid>(_Subscriptions.Keys)) EndSubscriptions(client);
            try { _Server?.Stop(); } catch (Exception) { }
            _Server?.Dispose();
            _Server = null;
        }

        #endregion

        #region Private-Methods

        private void RememberForwardedClient(ConnectionEventArgs args)
        {
            if (!_Forwarded.Enabled || args?.Client == null) return;
            try
            {
                HttpListenerRequest? request = args.HttpRequest;
                string? client;
                if (request != null
                    && _Forwarded.TryResolve(request.RemoteEndPoint?.Address?.ToString(), ForwardedClientResolver.HeaderValue(request.Headers), out client)
                    && client != null)
                {
                    _ForwardedClients[args.Client.Guid] = client;
                }
            }
            catch (Exception ex)
            {
                _Logging?.Debug(_Header + "could not read the forwarded client address: " + ex.Message);
            }
        }

        private string? ClientAddress(ClientMetadata client)
        {
            string? forwarded;
            if (_Forwarded.Enabled && _ForwardedClients.TryGetValue(client.Guid, out forwarded)) return forwarded;
            return client.IpPort;
        }

        private void OnMessageReceived(object? sender, MessageReceivedEventArgs e)
        {
            long receivedTs = Stopwatch.GetTimestamp();
            Guid clientGuid = e.Client.Guid;
            byte[] data = e.Data.ToArray();
            PepperXTelemetry.WsMessageReceived();
            string? clientIp = _Analytics != null ? ClientAddress(e.Client) : null;

            // A client that sends requests and does not read the responses would otherwise make the node hold all of them.
            SemaphoreSlim places = _Places.GetOrAdd(clientGuid, _ => new SemaphoreSlim(_Settings.MaxConcurrentRequests));
            if (!TryEnter(places)) return;

            _ = Task.Run(async () =>
            {
                WsResponseEnvelope? response = null;
                try
                {
                    response = await HandleAsync(clientGuid, data).ConfigureAwait(false);
                    byte[] json = Encoding.UTF8.GetBytes(_Serializer.SerializeJson(response, false) ?? "{}");
                    // The replies of scripts count until the client has taken the message: as the message
                    // and as the result.
                    WsConnectionSender? sender = Sender(clientGuid);
                    if (sender != null) response.Replies?.BeginSend(sender, (long)json.Length + response.Replies.Json.Length);
                    // Analytics (M25.2): first byte when the response is serialized and the send begins; total when
                    // the send returns.
                    long firstTs = Stopwatch.GetTimestamp();
                    if (sender != null) await sender.SendAsync(json).ConfigureAwait(false);
                    AnalyticsHost? analytics = _Analytics;
                    if (analytics != null && analytics.Recorder.Enabled && !String.Equals(response.AnalyticsOperation, "Analytics", StringComparison.Ordinal))
                    {
                        analytics.RecordRequest(AnalyticsProtocolEnum.Websocket, response.AnalyticsOperation ?? AnalyticsRecorder.UnknownOperation, response.StatusCode,
                            receivedTs, firstTs, Stopwatch.GetTimestamp(), data.Length, json.Length, response.AnalyticsContainer, response.AnalyticsKey, clientIp);
                    }
                }
                catch (Exception ex)
                {
                    _Logging?.Debug("[WebsocketProtocolHandler] send failed: " + ex.Message);
                }
                finally
                {
                    response?.Replies?.Dispose();
                    // A subscription's notifications start only after its Subscribe reply has been sent, so a
                    // client always learns the SubscriptionId before the first event that carries it.
                    if (response?.Result is WsSubscriptionResponse started && _PendingStarts.TryRemove(started.SubscriptionId, out TaskCompletionSource<bool>? gate))
                        gate.TrySetResult(true);
                    places.Release();
                }
            });
        }

        // Waits for a place. The library calls the handler of messages between two reads of the connection, so nothing more is read from
        // it meanwhile, and the client's sends wait. A task is waited for, because the thread pool then adds a thread for this one.
        private bool TryEnter(SemaphoreSlim places)
        {
            if (places.Wait(0)) return true;
            try
            {
                places.WaitAsync(_Stopping.Token).GetAwaiter().GetResult();
                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        private async Task<WsResponseEnvelope> HandleAsync(Guid clientGuid, byte[] data)
        {
            WsRequestEnvelope request;
            try
            {
                request = _Serializer.DeserializeJson<WsRequestEnvelope>(Encoding.UTF8.GetString(data));
                if (request == null) return Malformed("Empty request.");
                string? repeated = CommandBody.Repeated(data);
                if (repeated != null) throw new System.Text.Json.JsonException("The property '" + repeated + "' is given twice.");
            }
            catch (Exception ex)
            {
                // Answer with the request's own RequestId whenever the JSON is readable, so a client waiting on
                // that id (for example after sending an operation this node does not know) gets its error at once.
                PepperXTelemetry.RecordWs("malformed", 0.0, false);
                string? requestId;
                string? unknownOperation;
                ReadEnvelopeIds(data, out requestId, out unknownOperation);
                WsResponseEnvelope malformed = unknownOperation != null
                    ? Malformed(unknownOperation.Length == 0 ? "Operation is required." : "Unsupported operation '" + unknownOperation + "'.")
                    : Malformed("Unparseable request: " + ex.Message);
                malformed.RequestId = requestId;
                return malformed;
            }

            string operation = request.Operation.ToString();
            long startTs = Stopwatch.GetTimestamp();
            Activity? activity = PepperXTelemetry.StartActivity("ws " + operation, ActivityKind.Server);
            activity?.SetTag("pepperx.protocol", "ws");
            activity?.SetTag("pepperx.operation", operation);
            bool ok = true;

            WsResponseEnvelope response;
            try
            {
                response = await DispatchAsync(clientGuid, request).ConfigureAwait(false);
            }
            catch (PepperXException ex)
            {
                ok = false;
                if (ex.StatusCode >= 500) PepperXTelemetry.RecordException(activity, ex);
                string message = Rest.RouteHelpers.MessageOf(ex);

                // A snapshot error's message may point at a REST route; a WebSocket client gets the plain sentence.
                if (IsSnapshotOperation(request.Operation)) message = RestHint.Strip(message);
                response = Fail(request.RequestId, ex.ErrorType, ex.StatusCode, message);
                response.Error!.Context = ex.Context;
            }
            catch (NotSupportedException ex)
            {
                // A capability this node does not implement yet (for example a versioned container before the engine
                // supports it).
                ok = false;
                response = Fail(request.RequestId, ApiErrorEnum.NotImplemented, 501, ex.Message);
            }
            catch (ArgumentException ex)
            {
                ok = false;
                response = Fail(request.RequestId, ApiErrorEnum.BadRequest, 400, ClientErrorText.Of(ex));
            }
            catch (Exception ex)
            {
                ok = false;
                PepperXTelemetry.RecordException(activity, ex);
                response = Fail(request.RequestId, ApiErrorEnum.InternalError, 500, ClientErrorText.Of(ex));
            }
            finally
            {
                activity?.Dispose();
                PepperXTelemetry.RecordWs(operation, Stopwatch.GetElapsedTime(startTs).TotalSeconds, ok);
            }

            response.ScriptDenials = ScriptDenialEntry.Take(request.ScriptDenials);
            response.AnalyticsOperation = operation;
            response.AnalyticsContainer = request.Container;
            response.AnalyticsKey = request.Key;
            return response;
        }

        private async Task<WsResponseEnvelope> DispatchAsync(Guid clientGuid, WsRequestEnvelope request)
        {
            CancellationToken ct = CancellationToken.None;

            if (WsFileOperations.Handles(request.Operation))
            {
                if (Files == null) return Fail(request.RequestId, ApiErrorEnum.NotImplemented, 501, "The filesystem API is not available on this node.");
                return await new WsFileOperations(Files, _Serializer, _Settings.MaxMessageBytes).DispatchAsync(request, ct).ConfigureAwait(false);
            }

            if (WsFileHoldOperations.Handles(request.Operation))
            {
                if (Files == null) return Fail(request.RequestId, ApiErrorEnum.NotImplemented, 501, "The filesystem API is not available on this node.");
                return await new WsFileHoldOperations(Files, _Serializer).DispatchAsync(request, ct).ConfigureAwait(false);
            }

            if (WsNfsExportOperations.Handles(request.Operation))
            {
                if (NfsExports == null) return Fail(request.RequestId, ApiErrorEnum.NotImplemented, 501, "NFS export management is not available on this node.");
                return await new WsNfsExportOperations(NfsExports, _Serializer).DispatchAsync(request, ct).ConfigureAwait(false);
            }

            if (WsSmbOperations.Handles(request.Operation))
            {
                if (SmbShares == null || SmbAccounts == null) return Fail(request.RequestId, ApiErrorEnum.NotImplemented, 501, "SMB shares and accounts are not available on this node.");
                return await new WsSmbOperations(SmbShares, SmbAccounts, SmbFrontend, _Serializer).DispatchAsync(request, ct).ConfigureAwait(false);
            }

            using ShareModeScope? shares = ChecksShareModes(request.Operation) ? ShareModeScope.Begin() : null;
            switch (request.Operation)
            {
                case WsOperationEnum.Health:
                    return Ok(request, new { Name = Constants.ProductName, Version = Constants.ProductVersion, Mode = Mode.ToString() });

                case WsOperationEnum.ContainerCreate:
                    return Ok(request, await _Containers.CreateAsync(Bind<ContainerCreateRequest>(request.Body) ?? new ContainerCreateRequest(), ct).ConfigureAwait(false), 201);

                case WsOperationEnum.ContainerRead:
                {
                    ContainerResponse? container = await _Containers.ReadAsync(RequireContainer(request), ct).ConfigureAwait(false);
                    return container == null ? Fail(request.RequestId, ApiErrorEnum.NotFound, 404, "Container not found.") : Ok(request, container);
                }

                case WsOperationEnum.ContainerList:
                case WsOperationEnum.ContainerEnumerate:
                    return Ok(request, await _Containers.EnumerateAsync(BindQuery(request.Body), ct).ConfigureAwait(false));

                case WsOperationEnum.ContainerUpdateTags:
                    return Ok(request, await _Containers.UpdateTagsAsync(RequireContainer(request), Bind<System.Collections.Generic.Dictionary<string, string>>(request.Body) ?? new System.Collections.Generic.Dictionary<string, string>(), ct).ConfigureAwait(false));

                case WsOperationEnum.ContainerDelete:
                    await _Containers.DeleteAsync(RequireContainer(request), false, ct).ConfigureAwait(false);
                    return Ok(request, new { Deleted = true }, 204);

                case WsOperationEnum.ContainerExists:
                    return Ok(request, new { Exists = await _Containers.ExistsAsync(RequireContainer(request), ct).ConfigureAwait(false) });

                case WsOperationEnum.ObjectWrite:
                    return await ObjectWriteAsync(request, ct).ConfigureAwait(false);

                case WsOperationEnum.ObjectRead:
                    return await ObjectReadAsync(request, ct).ConfigureAwait(false);

                case WsOperationEnum.ObjectReadMetadata:
                {
                    // With VersionId, that version's metadata; a delete marker's is returned with IsDeleteMarker true.
                    string? versionId = ObjectVersions.Parse(request.VersionId);
                    ObjectMetadata? metadata = versionId != null
                        ? await ObjectVersions.MetadataAsync(_Reads, RequireContainer(request), RequireKey(request), versionId, ct).ConfigureAwait(false)
                        : await _Reads.ReadMetadataAsync(RequireContainer(request), RequireKey(request), ct).ConfigureAwait(false);
                    return metadata == null ? Fail(request.RequestId, ApiErrorEnum.NotFound, 404, "Object not found.") : Ok(request, metadata);
                }

                case WsOperationEnum.ObjectUpdateMetadata:
                    // With VersionId, that version: a noncurrent version takes labels and tags only (a metadata object is
                    // 400), an unknown version is 404 NoSuchVersion, and a delete marker 405.
                    return Ok(request, await ObjectVersions.UpdateMetadataAsync(_Reads, _Writes, RequireContainer(request), RequireKey(request), Bind<UpdateMetadataRequest>(request.Body) ?? new UpdateMetadataRequest(), ObjectVersions.Parse(request.VersionId), ct).ConfigureAwait(false));

                case WsOperationEnum.ObjectDelete:
                {
                    // Without VersionId: the current version (a delete marker in a versioned container). With it: that
                    // version or marker, permanently. The Result is the delete result (Deleted, VersionId,
                    // IsDeleteMarker, DeleteMarkerCreated, DeleteMarkerVersionId, PromotedVersionId).
                    string key = RequireKey(request);
                    string? versionId = ObjectVersions.Parse(request.VersionId);
                    ObjectDeleteResult result = versionId != null
                        ? await _Deletes.DeleteVersionAsync(RequireContainer(request), key, versionId, ct).ConfigureAwait(false)
                        : await _Deletes.DeleteWithResultAsync(RequireContainer(request), key, ct).ConfigureAwait(false);
                    if (result.Deleted) return Ok(request, result, 204);
                    return versionId != null
                        ? Fail(request.RequestId, ApiErrorEnum.NoSuchVersion, 404, VersionNotReadableException.Unknown(key, versionId).Message)
                        : Fail(request.RequestId, ApiErrorEnum.NotFound, 404, "Object not found.");
                }

                case WsOperationEnum.ObjectExists:
                    return Ok(request, new { Exists = await _Reads.ExistsAsync(RequireContainer(request), RequireKey(request), ct).ConfigureAwait(false) });

                case WsOperationEnum.ObjectList:
                case WsOperationEnum.ObjectEnumerate:
                    return Ok(request, await _Search.EnumerateContainerAsync(RequireContainer(request), BindQuery(request.Body), ct).ConfigureAwait(false));

                case WsOperationEnum.SearchEnumerate:
                    return Ok(request, await _Search.SearchAllAsync(BindQuery(request.Body), ct).ConfigureAwait(false));

                case WsOperationEnum.AdminStats:
                    return Ok(request, await _Statistics.GetAsync(ct).ConfigureAwait(false));

                case WsOperationEnum.AdminNodes:
                    return Ok(request, await _Statistics.GetNodesAsync(ct).ConfigureAwait(false));

                case WsOperationEnum.ObjectUpdateExpiry:
                    return Ok(request, await _Expiry.UpdateAsync(RequireContainer(request), RequireKey(request), Bind<UpdateExpiryRequest>(request.Body) ?? new UpdateExpiryRequest(), ct).ConfigureAwait(false));

                case WsOperationEnum.Subscribe:
                    return Subscribe(clientGuid, request);

                case WsOperationEnum.Unsubscribe:
                    return Unsubscribe(clientGuid, request);

                case WsOperationEnum.Command:
                {
                    CommandRequest command = BindCommand<CommandRequest>(request.Body) ?? new CommandRequest();
                    // The envelope's Key or KeyBase64 and the body's may all be given ("" is the empty key, D40); every
                    // source given must name the same bytes (M24.6).
                    command.Key = RequestKeys.Merge(RequestKeys.Resolve(request.Key, request.KeyBase64), RequestKeys.Resolve(command.Key, command.KeyBase64));
                    command.KeyBase64 = null;
                    try
                    {
                        return Keep(request, await RequireDataTypes().ExecuteJsonAsync(RequireContainer(request), command, CommandSourceEnum.WebSocket, ct).ConfigureAwait(false));
                    }
                    finally
                    {
                        request.ScriptDenials = command.ScriptDenials;
                    }
                }

                case WsOperationEnum.Transaction:
                {
                    TransactionRequest transaction = BindCommand<TransactionRequest>(request.Body) ?? new TransactionRequest();
                    try
                    {
                        return Keep(request, await RequireDataTypes().TransactionJsonAsync(RequireContainer(request), transaction, CommandSourceEnum.WebSocket, ct).ConfigureAwait(false));
                    }
                    finally
                    {
                        request.ScriptDenials = transaction.ScriptDenials;
                    }
                }

                case WsOperationEnum.BackupCreate:
                {
                    BackupCreateRequest body = Bind<BackupCreateRequest>(request.Body) ?? new BackupCreateRequest();
                    if (String.IsNullOrEmpty(body.Container) && !String.IsNullOrEmpty(request.Container)) body.Container = request.Container;
                    return Ok(request, await RequireBackups().CreateAsync(body, ct).ConfigureAwait(false), 201);
                }

                case WsOperationEnum.BackupList:
                {
                    BackupListRequest body = Bind<BackupListRequest>(request.Body) ?? new BackupListRequest();
                    if (body.MaxResults < 1 || body.MaxResults > 1000) throw new ArgumentException("MaxResults must be from 1 to 1000.");
                    return Ok(request, await RequireBackups().ListAsync(body.MaxResults, body.ContinuationToken, body.Container ?? request.Container, body.Containers, ct).ConfigureAwait(false));
                }

                case WsOperationEnum.BackupRead:
                    return Ok(request, await RequireBackups().ReadAsync(RequireBackupId(request), ct).ConfigureAwait(false));

                case WsOperationEnum.BackupDelete:
                    await RequireBackups().DeleteAsync(RequireBackupId(request), ct).ConfigureAwait(false);
                    return Ok(request, new { Deleted = true }, 204);

                case WsOperationEnum.BackupRestore:
                    return Ok(request, await RequireBackups().RestoreAsync(RequireBackupId(request), Bind<BackupRestoreRequest>(request.Body) ?? new BackupRestoreRequest(), ct).ConfigureAwait(false));

                case WsOperationEnum.SnapshotCreate:
                    return Ok(request, await RequireSnapshots().CreateAsync(RequireContainer(request), Bind<SnapshotCreateRequest>(request.Body) ?? new SnapshotCreateRequest(), ct).ConfigureAwait(false), 201);

                case WsOperationEnum.SnapshotList:
                    {
                        // Container narrows to one container; the body's Containers to several (at most 1000), as on REST.
                        SnapshotListRequest list = Bind<SnapshotListRequest>(request.Body) ?? new SnapshotListRequest();
                        CheckMaxResults(list.MaxResults);
                        string? one = !String.IsNullOrEmpty(request.Container) ? request.Container : list.Container;
                        return Ok(request, await RequireSnapshots().ListAsync(String.IsNullOrEmpty(one) ? null : one, list, list.Containers, ct).ConfigureAwait(false));
                    }

                case WsOperationEnum.SnapshotRead:
                    return Ok(request, await RequireSnapshots().ReadAsync(RequireContainer(request), RequireSnapshot(request), ct).ConfigureAwait(false));

                case WsOperationEnum.SnapshotObjectList:
                    {
                        SnapshotObjectListRequest list = Bind<SnapshotObjectListRequest>(request.Body) ?? new SnapshotObjectListRequest();
                        CheckMaxResults(list.MaxResults);
                        return Ok(request, await RequireSnapshots().ListObjectsAsync(RequireContainer(request), RequireSnapshot(request), list, ct).ConfigureAwait(false));
                    }

                case WsOperationEnum.SnapshotObjectRead:
                    return await SnapshotObjectReadAsync(request, ct).ConfigureAwait(false);

                case WsOperationEnum.SnapshotDelete:
                    await RequireSnapshots().DeleteAsync(RequireContainer(request), RequireSnapshot(request), ct).ConfigureAwait(false);
                    return Ok(request, new { Deleted = true }, 204);

                case WsOperationEnum.SnapshotRestore:
                    return Ok(request, await RequireSnapshots().RestoreAsync(RequireContainer(request), RequireSnapshot(request), Bind<SnapshotRestoreRequest>(request.Body) ?? new SnapshotRestoreRequest(), ct).ConfigureAwait(false));

                case WsOperationEnum.SnapshotSpace:
                    return Ok(request, await RequireSnapshots().ReadSpaceAsync(RequireContainer(request), ct).ConfigureAwait(false));

                case WsOperationEnum.SnapshotScheduleList:
                    {
                        SnapshotScheduleListRequest list = Bind<SnapshotScheduleListRequest>(request.Body) ?? new SnapshotScheduleListRequest();
                        CheckMaxResults(list.MaxResults);
                        if (list.Skip < 0) throw new ArgumentException("Skip must be 0 or more.");
                        return Ok(request, await RequireSnapshots().ListSchedulesAsync(RequireContainer(request), list.MaxResults, list.ContinuationToken, list.Skip, ct).ConfigureAwait(false));
                    }

                case WsOperationEnum.SnapshotScheduleRead:
                    {
                        if (String.IsNullOrEmpty(request.Key)) throw new ArgumentException("Key (the schedule's name or identifier) is required.");
                        return Ok(request, await RequireSnapshots().ReadScheduleAsync(RequireContainer(request), request.Key, ct).ConfigureAwait(false));
                    }

                case WsOperationEnum.CloneCreate:
                    {
                        // With Snapshot, a clone of that snapshot (POST .../snapshots/{s}/clone); without, of the container now (POST .../clone).
                        CloneCreateRequest body = Bind<CloneCreateRequest>(request.Body) ?? new CloneCreateRequest();
                        CloneRecord clone = await RequireSnapshots().CloneAsync(RequireContainer(request), String.IsNullOrEmpty(request.Snapshot) ? null : request.Snapshot, body, ct).ConfigureAwait(false);
                        return Ok(request, clone, clone.State == CloneStateEnum.Copying ? 202 : 201);
                    }

                case WsOperationEnum.CloneRead:
                    {
                        string container = RequireContainer(request);
                        CloneRecord? clone = await RequireSnapshots().ReadCloneAsync(container, ct).ConfigureAwait(false);
                        if (clone == null) throw new PepperXException(ApiErrorEnum.NotFound, 404, "Container '" + container + "' was not made by a clone.");
                        return Ok(request, clone);
                    }

                case WsOperationEnum.ContainerLineage:
                    return Ok(request, await RequireSnapshots().ReadLineageAsync(RequireContainer(request), ct).ConfigureAwait(false));

                case WsOperationEnum.Memory:
                    return Ok(request, RequireMemory().GetMemory());

                case WsOperationEnum.MemoryTopKeys:
                {
                    WsMemoryTopKeysRequest body = Bind<WsMemoryTopKeysRequest>(request.Body) ?? new WsMemoryTopKeysRequest();
                    return Ok(request, RequireMemory().GetTopKeys(body.Count, body.Container ?? request.Container, body.ValueType));
                }

                case WsOperationEnum.MemoryUpdate:
                    return Ok(request, RequireMemory().Update(Bind<MemoryUpdateRequest>(request.Body) ?? new MemoryUpdateRequest()));

                case WsOperationEnum.Analytics:
                {
                    if (_Analytics == null) return Fail(request.RequestId, ApiErrorEnum.NotImplemented, 501, "Analytics is not available on this node.");
                    return Ok(request, await _Analytics.Query.QueryAsync(WsAnalyticsRequest.FromBody(request.Body).ToQuery(), ct).ConfigureAwait(false));
                }

                case WsOperationEnum.ContainerVersioningRead:
                    return Ok(request, VersioningStateBody.From(await RequireContainerRecordAsync(request, ct).ConfigureAwait(false)));

                case WsOperationEnum.ContainerVersioningUpdate:
                {
                    VersioningStateBody body = Bind<VersioningStateBody>(request.Body) ?? new VersioningStateBody();
                    ContainerResponse updated = await _Containers.SetVersioningAsync(RequireContainer(request), ObjectVersions.ParseState(body.State), ct).ConfigureAwait(false);
                    return Ok(request, VersioningStateBody.From(updated));
                }

                case WsOperationEnum.ContainerRetentionRead:
                    return Ok(request, RetentionBody.From(await RequireContainerRecordAsync(request, ct).ConfigureAwait(false)));

                case WsOperationEnum.ContainerRetentionUpdate:
                {
                    RetentionBody body = Bind<RetentionBody>(request.Body) ?? new RetentionBody();
                    ContainerResponse updated = await _Containers.SetRetentionAsync(RequireContainer(request), body.ToSettings(), ct).ConfigureAwait(false);
                    return Ok(request, RetentionBody.From(updated));
                }

                case WsOperationEnum.ObjectVersionList:
                {
                    VersionListRequest body = Bind<VersionListRequest>(request.Body) ?? new VersionListRequest();
                    string? onlyKey = RequestKeys.Resolve(request.Key, request.KeyBase64);
                    if (onlyKey != null)
                    {
                        // One key's history: list with the key as the prefix and keep only that key.
                        if (onlyKey.Length == 0) throw new ArgumentException(ObjectWriteService.EmptyKeyMessage);
                        body.Prefix = onlyKey;
                        body.Delimiter = null;
                    }
                    ObjectVersionEnumerationResult page = await _Reads.EnumerateVersionsAsync(RequireContainer(request), body.ToQuery(), ct).ConfigureAwait(false);
                    return Ok(request, ObjectVersions.ToPage(page, onlyKey));
                }

                case WsOperationEnum.ObjectVersionRestore:
                {
                    string container = RequireContainer(request);
                    string key = RequireKey(request);
                    string? versionId = ObjectVersions.Parse(request.VersionId);
                    if (versionId == null) throw new ArgumentException("VersionId is required: the version to restore, or null for the null version.");
                    ObjectMetadata source = await ObjectVersions.MetadataAsync(_Reads, container, key, versionId, ct).ConfigureAwait(false);
                    if (source.IsDeleteMarker) throw VersionNotReadableException.Marker(key, versionId);
                    string restored = await _Writes.RestoreVersionAsync(container, key, versionId, ct).ConfigureAwait(false);
                    return Ok(request, RestoreVersionResult.Create(key, versionId, restored));
                }

                default:
                    return await DispatchStorageAsync(request, ct).ConfigureAwait(false);
            }
        }

        // FP6.8: operations that read, write, or delete an object. The file operations check share modes themselves.
        private static bool ChecksShareModes(WsOperationEnum operation)
        {
            return operation is WsOperationEnum.ObjectWrite or WsOperationEnum.ObjectRead or WsOperationEnum.ObjectDelete or WsOperationEnum.ObjectVersionRestore
                or WsOperationEnum.Command or WsOperationEnum.Transaction;
        }

        private async Task<WsResponseEnvelope> DispatchStorageAsync(WsRequestEnvelope request, CancellationToken ct)
        {
            if (request.Operation < WsOperationEnum.AdminCluster || request.Operation > WsOperationEnum.RebalanceMoveList) return Fail(request.RequestId, ApiErrorEnum.BadRequest, 400, "Unsupported operation.");
            StorageAdminServices storage = Storage ?? throw new PepperXException(ApiErrorEnum.NotImplemented, 501, "Storage administration is not wired on this listener.");
            switch (request.Operation)
            {
                case WsOperationEnum.AdminCluster:
                    return Ok(request, await storage.Topology.EnumerateMembersAsync(Bind<ClusterQuery>(request.Body) ?? new ClusterQuery(), ct).ConfigureAwait(false));

                case WsOperationEnum.StorageHealth:
                    return Ok(request, await storage.Health.ReadAsync(ct).ConfigureAwait(false));

                case WsOperationEnum.UnreadableObjectList:
                    return Ok(request, await storage.Health.EnumerateUnreadableAsync(Bind<UnreadableObjectQuery>(request.Body) ?? new UnreadableObjectQuery(), ct).ConfigureAwait(false));

                case WsOperationEnum.OrphanShardList:
                    return Ok(request, await storage.Jobs.EnumerateOrphansAsync(Bind<OrphanShardQuery>(request.Body) ?? new OrphanShardQuery(), ct).ConfigureAwait(false));

                case WsOperationEnum.OrphanShardPurge:
                    return Ok(request, await storage.Jobs.PurgeOrphansAsync(Bind<OrphanPurgeRequest>(request.Body) ?? new OrphanPurgeRequest(), ct).ConfigureAwait(false), 202);

                case WsOperationEnum.StorageNodeList:
                    return Ok(request, await storage.Topology.EnumerateStorageNodesAsync(Bind<StorageNodeQuery>(request.Body) ?? new StorageNodeQuery(), ct).ConfigureAwait(false));

                case WsOperationEnum.StorageNodeRead:
                    return Ok(request, await storage.Topology.ReadStorageNodeAsync(RequireStorageId(request), ct).ConfigureAwait(false));

                case WsOperationEnum.StorageNodeDrain:
                    return Ok(request, await storage.Topology.DrainStorageNodeAsync(RequireStorageId(request), ct).ConfigureAwait(false), 202);

                case WsOperationEnum.StorageNodeUndrain:
                    return Ok(request, await storage.Topology.UndrainStorageNodeAsync(RequireStorageId(request), ct).ConfigureAwait(false));

                case WsOperationEnum.StorageNodeRetire:
                    return Ok(request, await storage.Topology.RetireStorageNodeAsync(RequireStorageId(request), (Bind<StorageRetireRequest>(request.Body) ?? new StorageRetireRequest()).ConfirmDataLoss, ct).ConfigureAwait(false));

                case WsOperationEnum.StorageVolumeList:
                    return Ok(request, await storage.Topology.EnumerateVolumesAsync(Bind<StorageVolumeQuery>(request.Body) ?? new StorageVolumeQuery(), ct).ConfigureAwait(false));

                case WsOperationEnum.StorageVolumeRead:
                    return Ok(request, await storage.Topology.ReadVolumeAsync(RequireStorageId(request), ct).ConfigureAwait(false));

                case WsOperationEnum.StorageVolumeDrain:
                    return Ok(request, await storage.Topology.DrainVolumeAsync(RequireStorageId(request), ct).ConfigureAwait(false), 202);

                case WsOperationEnum.StorageVolumeUndrain:
                    return Ok(request, await storage.Topology.UndrainVolumeAsync(RequireStorageId(request), ct).ConfigureAwait(false));

                case WsOperationEnum.StorageVolumeRetire:
                    return Ok(request, await storage.Topology.RetireVolumeAsync(RequireStorageId(request), (Bind<StorageRetireRequest>(request.Body) ?? new StorageRetireRequest()).ConfirmDataLoss, ct).ConfigureAwait(false));

                case WsOperationEnum.ProtectionPolicyList:
                    return Ok(request, await storage.Policies.EnumerateAsync(Bind<ProtectionPolicyQuery>(request.Body) ?? new ProtectionPolicyQuery(), ct).ConfigureAwait(false));

                case WsOperationEnum.ProtectionPolicyCreate:
                    return Ok(request, await storage.Policies.CreateAsync(Bind<ProtectionPolicyRequest>(request.Body) ?? new ProtectionPolicyRequest(), ct).ConfigureAwait(false), 201);

                case WsOperationEnum.ProtectionPolicyRead:
                    return Ok(request, await storage.Policies.ReadAsync(RequireStorageId(request), ct).ConfigureAwait(false));

                case WsOperationEnum.ProtectionPolicyDelete:
                    await storage.Policies.DeleteAsync(RequireStorageId(request), ct).ConfigureAwait(false);
                    return Ok(request, new { Deleted = true }, 204);

                case WsOperationEnum.ProtectionPolicyUpdate:
                    return Ok(request, await storage.Policies.UpdateAsync(RequireStorageId(request), Bind<ProtectionPolicyRequest>(request.Body) ?? new ProtectionPolicyRequest(), ct).ConfigureAwait(false));

                case WsOperationEnum.ContainerProtectionRead:
                    return Ok(request, await storage.Policies.ReadContainerAsync(RequireContainer(request), ct).ConfigureAwait(false));

                case WsOperationEnum.ContainerProtectionUpdate:
                    return Ok(request, await storage.Policies.SetContainerAsync(RequireContainer(request), Bind<ContainerProtectionRequest>(request.Body) ?? throw new ArgumentException(ProtectionPolicyService.ContainerBodyRequired), ct).ConfigureAwait(false));

                case WsOperationEnum.StorageJobList:
                    return Ok(request, await storage.Jobs.EnumerateAsync(Bind<StorageJobQuery>(request.Body) ?? new StorageJobQuery(), ct).ConfigureAwait(false));

                case WsOperationEnum.StorageJobRead:
                    return Ok(request, await storage.Jobs.ReadAsync(RequireStorageId(request), ct).ConfigureAwait(false));

                case WsOperationEnum.StorageJobRetry:
                    return Ok(request, await storage.Jobs.RetryAsync(RequireStorageId(request), ct).ConfigureAwait(false), 202);

                case WsOperationEnum.StorageJobCancel:
                    return Ok(request, await storage.Jobs.CancelAsync(RequireStorageId(request), ct).ConfigureAwait(false));

                case WsOperationEnum.JobList:
                    return Ok(request, await storage.JobAdmin.EnumerateAsync(Bind<JobQuery>(request.Body) ?? new JobQuery(), ct).ConfigureAwait(false));

                case WsOperationEnum.JobRead:
                    return Ok(request, await storage.JobAdmin.ReadAsync(RequireStorageId(request), ct).ConfigureAwait(false));

                case WsOperationEnum.JobCancel:
                    return Ok(request, await storage.JobAdmin.CancelAsync(RequireStorageId(request), ct).ConfigureAwait(false));

                case WsOperationEnum.JobRetry:
                    return Ok(request, await storage.JobAdmin.RetryAsync(RequireStorageId(request), ct).ConfigureAwait(false), 202);

                case WsOperationEnum.JobSummary:
                    return Ok(request, await storage.JobAdmin.SummaryAsync(ct).ConfigureAwait(false));

                case WsOperationEnum.JobKindList:
                    return Ok(request, storage.JobAdmin.ListKinds());

                case WsOperationEnum.JobScheduleList:
                    return Ok(request, await storage.JobAdmin.ListSchedulesAsync(ct).ConfigureAwait(false));

                case WsOperationEnum.JobScheduleRead:
                    return Ok(request, await storage.JobAdmin.ReadScheduleAsync(RequireStorageId(request), ct).ConfigureAwait(false));

                case WsOperationEnum.JobScheduleUpdate:
                    return Ok(request, await storage.JobAdmin.UpdateScheduleAsync(RequireStorageId(request), Bind<JobScheduleUpdateRequest>(request.Body) ?? throw new ArgumentException("Body is required: Enabled, IntervalSeconds, Cron, or Reset."), ct).ConfigureAwait(false));

                case WsOperationEnum.JobScheduleRun:
                    return Ok(request, await storage.JobAdmin.RunScheduleNowAsync(RequireStorageId(request), ct).ConfigureAwait(false), 202);

                case WsOperationEnum.LivenessList:
                    return Ok(request, storage.JobAdmin.ListLiveness());

                case WsOperationEnum.RebalancePlanCreate:
                    return Ok(request, await storage.Jobs.CreatePlanAsync(Bind<RebalancePlanRequest>(request.Body) ?? new RebalancePlanRequest(), ct).ConfigureAwait(false), 202);

                case WsOperationEnum.RebalancePlanList:
                    return Ok(request, await storage.Jobs.EnumeratePlansAsync(Bind<RebalancePlanQuery>(request.Body) ?? new RebalancePlanQuery(), ct).ConfigureAwait(false));

                case WsOperationEnum.RebalancePlanRead:
                    return Ok(request, await storage.Jobs.ReadPlanAsync(RequireStorageId(request), ct).ConfigureAwait(false));

                case WsOperationEnum.RebalancePlanExecute:
                    return Ok(request, await storage.Jobs.ExecutePlanAsync(RequireStorageId(request), ct).ConfigureAwait(false), 202);

                case WsOperationEnum.RebalancePlanPause:
                    return Ok(request, await storage.Jobs.PausePlanAsync(RequireStorageId(request), ct).ConfigureAwait(false));

                case WsOperationEnum.RebalancePlanResume:
                    return Ok(request, await storage.Jobs.ResumePlanAsync(RequireStorageId(request), ct).ConfigureAwait(false), 202);

                case WsOperationEnum.RebalancePlanCancel:
                    return Ok(request, await storage.Jobs.CancelPlanAsync(RequireStorageId(request), ct).ConfigureAwait(false));

                case WsOperationEnum.RebalancePlanRetry:
                    return Ok(request, await storage.Jobs.RetryPlanAsync(RequireStorageId(request), ct).ConfigureAwait(false), 202);

                case WsOperationEnum.RebalanceMoveList:
                    return Ok(request, await storage.Jobs.EnumerateMovesAsync(RequireStorageId(request), Bind<RebalanceMoveQuery>(request.Body) ?? new RebalanceMoveQuery(), ct).ConfigureAwait(false));

                default:
                    return Fail(request.RequestId, ApiErrorEnum.BadRequest, 400, "Unsupported operation.");
            }
        }

        private static string RequireStorageId(WsRequestEnvelope request)
        {
            if (String.IsNullOrEmpty(request.Key)) throw new ArgumentException("Key is required: the identifier.");
            return request.Key;
        }

        private async Task<WsResponseEnvelope> ObjectWriteAsync(WsRequestEnvelope request, CancellationToken ct)
        {
            WriteObjectRequest body = Bind<WriteObjectRequest>(request.Body) ?? new WriteObjectRequest();
            // S07: user metadata and content headers (S06 fields), strings only (D9).
            ObjectAttributes? attributes = ObjectAttributeFields.FromRequest(body);
            if (body.Value != null || DataTypeService.IsEnvelopeContentType(body.ContentType))
            {
                ObjectAttributeFields.RefuseForStructured(attributes, false);
                // D12: ValueType plus Value (or an envelope in DataBase64 with the envelope content type) writes a
                // structured value.
                byte[] envelope = body.Value != null
                    ? DataTypeService.EnvelopeJson(body.ValueType, body.Value)
                    : (String.IsNullOrEmpty(body.DataBase64) ? Array.Empty<byte>() : Convert.FromBase64String(body.DataBase64));
                using (MemoryStream es = new MemoryStream(envelope, false))
                {
                    ObjectExpiry structuredExpiry = ObjectExpiry.FromRequest(body.TtlSeconds, body.ExpiresUtc, body.NoExpiry);
                    ObjectWriteResponse structured = await RequireDataTypes().WriteValueAsync(RequireContainer(request), RequireKey(request), es, body.Labels, body.Tags, body.Object, body.NoOverwrite, structuredExpiry, CommandSourceEnum.WebSocket, ct).ConfigureAwait(false);
                    return Ok(request, structured, structured.Deleted ? 200 : 201);
                }
            }

            byte[] payload = String.IsNullOrEmpty(body.DataBase64) ? Array.Empty<byte>() : Convert.FromBase64String(body.DataBase64);

            using (MemoryStream ms = new MemoryStream(payload))
            {
                ObjectExpiry expiry = ObjectExpiry.FromRequest(body.TtlSeconds, body.ExpiresUtc, body.NoExpiry);
                // S10.6: the default full-object checksum, as an S3 PutObject and a REST write store it.
                ObjectWriteResponse write = await _Writes.WriteAsync(RequireContainer(request), RequireKey(request), ms, body.ContentType, body.Labels, body.Tags, body.Object, body.NoOverwrite, ct, null, expiry, attributes, null, _Writes.DefaultChecksum()).ConfigureAwait(false);
                return Ok(request, write, 201);
            }
        }

        private async Task<WsResponseEnvelope> ObjectReadAsync(WsRequestEnvelope request, CancellationToken ct)
        {
            string container = RequireContainer(request);
            string key = RequireKey(request);
            // With VersionId, that version (a noncurrent one too); unknown is 404 NoSuchVersion, a delete marker 405.
            string? versionId = ObjectVersions.Parse(request.VersionId);
            if (versionId != null)
            {
                // A structured version (D10, V25) reads as its envelope, exactly as the current value does.
                WsObjectReadRequest versionPaging = Bind<WsObjectReadRequest>(request.Body) ?? new WsObjectReadRequest();
                StructuredValueRead? version = await ObjectVersions.ReadStructuredAsync(_Reads, _DataTypes, container, key, versionId, versionPaging.Offset ?? 0, versionPaging.Count, CommandSourceEnum.WebSocket, ct).ConfigureAwait(false);
                if (version != null) return Ok(request, StructuredReadJson(key, version, version.VersionId));
            }
            ObjectReadHandle? opened = versionId != null
                ? await ObjectVersions.OpenAsync(_Reads, container, key, versionId, null, null, ct).ConfigureAwait(false)
                : await _Reads.ReadAsync(container, key, null, null, ct).ConfigureAwait(false);
            await using (ObjectReadHandle? handle = opened)
            {
                if (handle == null) return Fail(request.RequestId, ApiErrorEnum.NotFound, 404, "Object not found.");

                if (handle.Extent.ValueType != ValueTypeEnum.String)
                {
                    // D12: a structured value reads as ValueType plus Value, the envelope REST returns, paged by the
                    // optional Offset and Count in the body.
                    WsObjectReadRequest paging = Bind<WsObjectReadRequest>(request.Body) ?? new WsObjectReadRequest();
                    StructuredValueRead? value = await RequireDataTypes().ReadValueAsync(container, key, paging.Offset ?? 0, paging.Count, CommandSourceEnum.WebSocket, ct).ConfigureAwait(false);
                    if (value == null) return Fail(request.RequestId, ApiErrorEnum.NotFound, 404, "Object not found.");
                    if (value.Body == null) return Fail(request.RequestId, ApiErrorEnum.Conflict, 409, "The value changed type during the read; retry.");
                    return Ok(request, StructuredReadJson(key, value, handle.Extent.VersionId));
                }

                using (MemoryStream ms = new MemoryStream())
                {
                    await handle.Payload.CopyToAsync(ms, ct).ConfigureAwait(false);
                    WsResponseEnvelope response = Ok(request, KeyJson.WithKey(new
                    {
                        Key = KeyJson.Text(handle.Extent.Key),
                        ExtentId = handle.Extent.Id,
                        handle.Extent.SizeBytes,
                        handle.Extent.Sha256,
                        handle.Extent.ContentType,
                        handle.Extent.ExpiresUtc,
                        ValueType = ValueTypeEnum.String.ToString(),
                        handle.Extent.Version,
                        handle.Extent.VersionId,
                        UserMetadata = handle.Extent.Attributes?.UserMetadata,
                        ContentDisposition = handle.Extent.Attributes?.ContentDisposition,
                        ContentEncoding = handle.Extent.Attributes?.ContentEncoding,
                        ContentLanguage = handle.Extent.Attributes?.ContentLanguage,
                        CacheControl = handle.Extent.Attributes?.CacheControl,
                        ExpiresHeader = handle.Extent.Attributes?.ExpiresHeader,
                        // FP4.1, FP4.7: the entity tag S3 and REST report, and the file attributes, whatever the content form.
                        Etag = S3.S3ProtocolHandler.ResolveEtag(handle.Extent.Etag, handle.Extent.Md5, handle.Extent.Sha256),
                        FileAttributes = PepperX.Core.Models.FileAttributes.From(handle.Extent)
                    }, handle.Extent.Key));
                    response.DataBase64 = Convert.ToBase64String(ms.ToArray());
                    return response;
                }
            }
        }

        private WsResponseEnvelope Subscribe(Guid clientGuid, WsRequestEnvelope request)
        {
            if (_Events == null || !_Events.Enabled)
                return Fail(request.RequestId, ApiErrorEnum.BadRequest, 400, "Object notifications are disabled on this node.");

            ConcurrentDictionary<string, ObjectEventSubscription> mine = _Subscriptions.GetOrAdd(clientGuid, _ => new ConcurrentDictionary<string, ObjectEventSubscription>());
            if (mine.Count >= _Notifications.MaxSubscriptionsPerConnection)
                return Fail(request.RequestId, ApiErrorEnum.BadRequest, 400, "This connection already has the maximum of " + _Notifications.MaxSubscriptionsPerConnection + " subscriptions.");

            ObjectEventFilter filter = Bind<ObjectEventFilter>(request.Body) ?? new ObjectEventFilter();
            ObjectEventSubscription subscription = _Events.Subscribe(filter);
            mine[subscription.Id] = subscription;
            TaskCompletionSource<bool> gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _PendingStarts[subscription.Id] = gate;
            _ = Task.Run(() => PumpSubscriptionAsync(clientGuid, subscription, gate.Task));

            return Ok(request, new WsSubscriptionResponse
            {
                SubscriptionId = subscription.Id,
                Filter = subscription.Filter,
                ClusterWide = _Events.ClusterFanout
            }, 201);
        }

        private WsResponseEnvelope Unsubscribe(Guid clientGuid, WsRequestEnvelope request)
        {
            WsUnsubscribeRequest body = Bind<WsUnsubscribeRequest>(request.Body) ?? new WsUnsubscribeRequest();
            if (!_Subscriptions.TryGetValue(clientGuid, out ConcurrentDictionary<string, ObjectEventSubscription>? mine))
                mine = new ConcurrentDictionary<string, ObjectEventSubscription>();

            if (String.IsNullOrEmpty(body.SubscriptionId))
            {
                int ended = mine.Count;
                EndSubscriptions(clientGuid);
                return Ok(request, new { Unsubscribed = ended });
            }

            if (!mine.TryRemove(body.SubscriptionId, out ObjectEventSubscription? subscription))
                return Fail(request.RequestId, ApiErrorEnum.NotFound, 404, "Subscription '" + body.SubscriptionId + "' not found on this connection.");

            subscription.Dispose();
            return Ok(request, new { Unsubscribed = 1 });
        }

        private void EndSubscriptions(Guid clientGuid)
        {
            if (!_Subscriptions.TryRemove(clientGuid, out ConcurrentDictionary<string, ObjectEventSubscription>? mine)) return;
            foreach (ObjectEventSubscription subscription in mine.Values) subscription.Dispose();
        }

        private async Task PumpSubscriptionAsync(Guid clientGuid, ObjectEventSubscription subscription, Task started)
        {
            await Task.WhenAny(started, Task.Delay(5000)).ConfigureAwait(false);
            _PendingStarts.TryRemove(subscription.Id, out _);

            // One pump per subscription delivers its queue in order. The subscription is bounded, so a client
            // that reads slowly loses events rather than growing server memory; the gap is reported once, as an
            // Overflow message, before the next event that does get through.
            try
            {
                while (await subscription.WaitToReadAsync().ConfigureAwait(false))
                {
                    while (subscription.Reader.TryRead(out ObjectEvent? evt))
                    {
                        long dropped = subscription.TakeOverflow();
                        if (dropped > 0)
                        {
                            await SendNotificationAsync(clientGuid, new WsNotificationEnvelope { Type = "Overflow", SubscriptionId = subscription.Id, DroppedEvents = dropped }).ConfigureAwait(false);
                        }

                        if (!await SendNotificationAsync(clientGuid, new WsNotificationEnvelope { Type = "Notification", SubscriptionId = subscription.Id, Event = evt }).ConfigureAwait(false))
                        {
                            subscription.Dispose();
                            return;
                        }
                    }

                    long trailing = subscription.TakeOverflow();
                    if (trailing > 0)
                    {
                        await SendNotificationAsync(clientGuid, new WsNotificationEnvelope { Type = "Overflow", SubscriptionId = subscription.Id, DroppedEvents = trailing }).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception ex)
            {
                _Logging?.Debug(_Header + "subscription " + subscription.Id + " pump ended: " + ex.Message);
                subscription.Dispose();
            }
        }

        // A connection that has gone gets one of its own, whose sends fail.
        private WsConnectionSender? Sender(Guid clientGuid)
        {
            if (_Senders.TryGetValue(clientGuid, out WsConnectionSender? sender)) return sender;
            WatsonWsServer? server = _Server;
            return server == null ? null : new WsConnectionSender(server, clientGuid, _SendersLive);
        }

        private async Task<bool> SendNotificationAsync(Guid clientGuid, WsNotificationEnvelope envelope)
        {
            WsConnectionSender? sender = Sender(clientGuid);
            if (sender == null) return false;
            try
            {
                return await sender.SendAsync(Encoding.UTF8.GetBytes(_Serializer.SerializeJson(envelope, false) ?? "{}")).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _Logging?.Debug(_Header + "notification send failed: " + ex.Message);
                return false;
            }
        }

        private T? Bind<T>(object? body) where T : class
        {
            return Bind(body, json =>
            {
                StrictJson.Check(json, typeof(T));
                return _Serializer.DeserializeJson<T>(json);
            });
        }

        private T? BindCommand<T>(object? body) where T : class
        {
            return Bind(body, json => CommandBody.Read<T>(Encoding.UTF8.GetBytes(json)));
        }

        private T? Bind<T>(object? body, Func<string, T?> read) where T : class
        {
            if (body == null) return null;
            string json = _Serializer.SerializeJson(body, false) ?? "null";
            try
            {
                return read(json);
            }
            catch (System.Text.Json.JsonException ex)
            {
                // A body of the wrong shape (an unknown enum name such as a ValueTypes entry, a string where a number
                // belongs) is the caller's error: 400, not 500.
                throw new ArgumentException("Body is not a valid " + typeof(T).Name + ": " + ex.Message, ex);
            }
        }

        private EnumerationQuery BindQuery(object? body)
        {
            EnumerationQuery query = Bind<EnumerationQuery>(body) ?? new EnumerationQuery();
            if (!query.Validate(out string? error)) throw new ArgumentException(error);
            return query;
        }

        private MemoryAdminService RequireMemory()
        {
            if (Memory == null) throw new PepperXException(ApiErrorEnum.NotImplemented, 501, "The memory surface is not available on this node.");
            return Memory;
        }

        /// <summary>
        /// The <c>ObjectRead</c> result of a structured value (D12), current or a version (D10): ValueType plus Value,
        /// the envelope REST returns.
        /// </summary>
        private static object StructuredReadJson(string key, StructuredValueRead value, string? versionId)
        {
            return KeyJson.WithKey(new
            {
                Key = KeyJson.Text(key),
                value.ExtentId,
                VersionId = versionId,
                ValueType = value.ValueType.ToString(),
                value.Version,
                value.MemberCount,
                value.Truncated,
                value.ExpiresUtc,
                ContentType = Constants.ValueEnvelopeContentType,
                Value = DataTypeService.ToElement(value.Body!)
            }, key);
        }

        private DataTypeService RequireDataTypes()
        {
            if (_DataTypes == null) throw new PepperXException(ApiErrorEnum.NotImplemented, 501, "Data types are not available on this node.");
            return _DataTypes;
        }

        private BackupService RequireBackups()
        {
            if (Backups == null) throw new PepperXException(ApiErrorEnum.NotImplemented, 501, "Backups are not wired on this listener.");
            return Backups;
        }

        private async Task<ContainerResponse> RequireContainerRecordAsync(WsRequestEnvelope request, CancellationToken ct)
        {
            string name = RequireContainer(request);
            ContainerResponse? container = await _Containers.ReadAsync(name, ct).ConfigureAwait(false);
            if (container == null) throw new PepperXException(ApiErrorEnum.NotFound, 404, "Container not found.");
            return container;
        }

        private static string RequireContainer(WsRequestEnvelope request)
        {
            if (String.IsNullOrEmpty(request.Container)) throw new ArgumentException("Container is required.");
            return request.Container;
        }

        private static string RequireKey(WsRequestEnvelope request)
        {
            // Key or KeyBase64 (M24.6); the object operations cannot address the empty key (D40).
            string? key = RequestKeys.Resolve(request.Key, request.KeyBase64);
            if (key == null) throw new ArgumentException("Key or KeyBase64 is required.");
            if (key.Length == 0) throw new ArgumentException(ObjectWriteService.EmptyKeyMessage);
            return key;
        }

        private SnapshotService RequireSnapshots()
        {
            if (Snapshots == null) throw new PepperXException(ApiErrorEnum.NotImplemented, 501, "Snapshots are not available on this node.");
            return Snapshots;
        }

        /// <summary>
        /// A list operation's page size: 1 to 1000, as BackupList and the MCP list tools take it; outside that is 400.
        /// </summary>
        private static void CheckMaxResults(int maxResults)
        {
            if (maxResults < 1 || maxResults > 1000) throw new ArgumentException("MaxResults must be from 1 to 1000.");
        }

        private static bool IsSnapshotOperation(WsOperationEnum operation)
        {
            return (operation >= WsOperationEnum.SnapshotCreate && operation <= WsOperationEnum.ContainerLineage);
        }

        private static string RequireSnapshot(WsRequestEnvelope request)
        {
            if (String.IsNullOrEmpty(request.Snapshot)) throw new ArgumentException("Snapshot (a snapshot name or identifier) is required.");
            return request.Snapshot;
        }

        private async Task<WsResponseEnvelope> SnapshotObjectReadAsync(WsRequestEnvelope request, CancellationToken ct)
        {
            SnapshotService snapshots = RequireSnapshots();
            string key = RequireKey(request);
            string? versionId = ObjectVersions.Parse(request.VersionId);
            (Snapshot snapshot, BackupObjectRecord record) = await snapshots.ReadObjectAsync(RequireContainer(request), RequireSnapshot(request), key, versionId, ct).ConfigureAwait(false);
            if (record.IsDeleteMarker) return Fail(request.RequestId, ApiErrorEnum.MethodNotAllowed, 405, "Version '" + versionId + "' is a delete marker, which has no content.");
            if (record.ValueType != ValueTypeEnum.String)
            {
                WsObjectReadRequest paging = Bind<WsObjectReadRequest>(request.Body) ?? new WsObjectReadRequest();
                StructuredValueRead value = await snapshots.RenderValueAsync(record, paging.Offset ?? 0, paging.Count, ct).ConfigureAwait(false);
                return Ok(request, StructuredReadJson(key, value, record.VersionId));
            }
            await using (ObjectReadHandle handle = await snapshots.OpenStringAsync(record, ct).ConfigureAwait(false))
            using (MemoryStream ms = new MemoryStream())
            {
                await handle.Payload.CopyToAsync(ms, ct).ConfigureAwait(false);
                WsResponseEnvelope response = Ok(request, KeyJson.WithKey(new
                {
                    Key = KeyJson.Text(record.Key),
                    SnapshotId = snapshot.Id,
                    record.SizeBytes,
                    record.Sha256,
                    record.ContentType,
                    record.ExpiresUtc,
                    ValueType = ValueTypeEnum.String.ToString(),
                    record.Version,
                    record.VersionId
                }, record.Key));
                response.DataBase64 = Convert.ToBase64String(ms.ToArray());
                return response;
            }
        }

        private static string RequireBackupId(WsRequestEnvelope request)
        {
            if (String.IsNullOrEmpty(request.Key)) throw new ArgumentException("Key (the backup id) is required.");
            return request.Key;
        }

        // The reply of a command or transaction. The replies of scripts in it count until it has been sent.
        private static WsResponseEnvelope Keep(WsRequestEnvelope request, CommandJson replies)
        {
            try
            {
                WsResponseEnvelope response = Ok(request, DataTypeService.ToElement(replies.Json));
                response.Replies = replies;
                return response;
            }
            catch (Exception)
            {
                replies.Dispose();
                throw;
            }
        }

        private static WsResponseEnvelope Ok(WsRequestEnvelope request, object? result, int statusCode = 200)
        {
            return new WsResponseEnvelope { RequestId = request.RequestId, Success = true, StatusCode = statusCode, Result = result };
        }

        private static WsResponseEnvelope Fail(string? requestId, ApiErrorEnum error, int statusCode, string message)
        {
            return new WsResponseEnvelope
            {
                RequestId = requestId,
                Success = false,
                StatusCode = statusCode,
                Error = new ApiErrorResponse(error, message, statusCode)
            };
        }

        private static void ReadEnvelopeIds(byte[] data, out string? requestId, out string? unknownOperation)
        {
            requestId = null;
            unknownOperation = null;
            try
            {
                using (System.Text.Json.JsonDocument doc = System.Text.Json.JsonDocument.Parse(data))
                {
                    if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object) return;
                    bool hasOperation = false;
                    foreach (System.Text.Json.JsonProperty p in doc.RootElement.EnumerateObject())
                    {
                        if (String.Equals(p.Name, "RequestId", StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == System.Text.Json.JsonValueKind.String)
                            requestId = p.Value.GetString();
                        if (!String.Equals(p.Name, "Operation", StringComparison.OrdinalIgnoreCase)) continue;
                        hasOperation = true;
                        if (p.Value.ValueKind == System.Text.Json.JsonValueKind.String)
                        {
                            string name = p.Value.GetString() ?? String.Empty;
                            WsOperationEnum known;
                            if (!Enum.TryParse(name, true, out known) || !Enum.IsDefined(known)) unknownOperation = name;
                        }
                    }
                    if (!hasOperation) unknownOperation = String.Empty;
                }
            }
            catch (System.Text.Json.JsonException)
            {
                // Not JSON at all: there is no id to echo.
            }
        }

        private static WsResponseEnvelope Malformed(string message)
        {
            return new WsResponseEnvelope
            {
                RequestId = null,
                Success = false,
                StatusCode = 400,
                Error = new ApiErrorResponse(ApiErrorEnum.BadRequest, message, 400)
            };
        }

        #endregion
    }
}
