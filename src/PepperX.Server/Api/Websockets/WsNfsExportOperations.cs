namespace PepperX.Server.Api.Websockets
{
    using System;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Serialization;
    using PepperX.Core.Services;

    /// <summary>
    /// NFS export management over WebSockets (archive/FILE_PROTOCOLS_PLAN.md FP7): the same operations and bodies as
    /// <c>/v1.0/admin/nfs/exports</c>, with the export ID in <c>Body.Id</c>. Safe for concurrent use.
    /// </summary>
    public sealed class WsNfsExportOperations
    {
        #region Private-Members

        private const string _IdField = "Id";
        private readonly NfsExportService _Exports;
        private readonly PepperXSerializer _Serializer;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="exports">NFS export service.</param>
        /// <param name="serializer">Serializer the handler uses.</param>
        /// <exception cref="ArgumentNullException">A dependency is null.</exception>
        public WsNfsExportOperations(NfsExportService exports, PepperXSerializer serializer)
        {
            _Exports = exports ?? throw new ArgumentNullException(nameof(exports));
            _Serializer = serializer ?? throw new ArgumentNullException(nameof(serializer));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether an operation is an NFS export operation.
        /// </summary>
        /// <param name="operation">Operation.</param>
        /// <returns>True for NfsExportList to NfsExportDelete.</returns>
        public static bool Handles(WsOperationEnum operation)
        {
            switch (operation)
            {
                case WsOperationEnum.NfsExportList:
                case WsOperationEnum.NfsExportCreate:
                case WsOperationEnum.NfsExportRead:
                case WsOperationEnum.NfsExportUpdate:
                case WsOperationEnum.NfsExportDelete:
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Run an NFS export operation.
        /// </summary>
        /// <param name="request">Request envelope.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Response envelope.</returns>
        /// <exception cref="ArgumentException">The body is malformed.</exception>
        public async Task<WsResponseEnvelope> DispatchAsync(WsRequestEnvelope request, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            JsonObject body = BodyOf(request.Body);
            switch (request.Operation)
            {
                case WsOperationEnum.NfsExportList:
                    return Ok(request, await _Exports.EnumerateAsync(Bind<NfsExportQuery>(body) ?? new NfsExportQuery(), token).ConfigureAwait(false));
                case WsOperationEnum.NfsExportCreate:
                    return Ok(request, await _Exports.CreateAsync(Bind<NfsExportRequest>(body) ?? throw new ArgumentException("Body is required."), token).ConfigureAwait(false), 201);
                case WsOperationEnum.NfsExportRead:
                    return Ok(request, await _Exports.ReadAsync(IdOf(body), token).ConfigureAwait(false));
                case WsOperationEnum.NfsExportUpdate:
                {
                    string id = IdOf(body);
                    return Ok(request, await _Exports.UpdateAsync(id, Bind<NfsExportRequest>(body) ?? throw new ArgumentException("Body is required."), token).ConfigureAwait(false));
                }
                case WsOperationEnum.NfsExportDelete:
                    await _Exports.DeleteAsync(IdOf(body), token).ConfigureAwait(false);
                    return Ok(request, null, 204);
                default:
                    throw new ArgumentException("Not an NFS export operation: " + request.Operation + ".");
            }
        }

        #endregion

        #region Private-Methods

        private static WsResponseEnvelope Ok(WsRequestEnvelope request, object? result, int statusCode = 200)
        {
            return new WsResponseEnvelope { RequestId = request.RequestId, Success = true, StatusCode = statusCode, Result = result };
        }

        private JsonObject BodyOf(object? body)
        {
            if (body == null) return new JsonObject();
            string json = _Serializer.SerializeJson(body, false) ?? "null";
            JsonNode? node;
            try
            {
                node = JsonNode.Parse(json);
            }
            catch (JsonException ex)
            {
                throw new ArgumentException("Body is not valid JSON: " + ex.Message, ex);
            }
            if (node == null) return new JsonObject();
            return node as JsonObject ?? throw new ArgumentException("Body must be a JSON object.");
        }

        // The export ID, removed from the body so the rest binds strictly.
        private static string IdOf(JsonObject body)
        {
            JsonNode? node = body[_IdField];
            body.Remove(_IdField);
            if (node is JsonValue value && value.TryGetValue(out string? id) && !String.IsNullOrEmpty(id)) return id;
            throw new ArgumentException("Id is required (the export ID, nfx_...).");
        }

        private T? Bind<T>(JsonObject body) where T : class
        {
            if (body.Count == 0) return null;
            string json = body.ToJsonString();
            try
            {
                StrictJson.Check(json, typeof(T));
                return _Serializer.DeserializeJson<T>(json);
            }
            catch (JsonException ex)
            {
                throw new ArgumentException("Body is not a valid " + typeof(T).Name + ": " + ex.Message, ex);
            }
        }

        #endregion
    }
}
