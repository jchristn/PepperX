namespace PepperX.Server.Api.Websockets
{
    using System;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.Serialization;
    using PepperX.Core.Services;

    /// <summary>
    /// The open files and locks of NFS and SMB clients over WebSockets (archive/FILE_PROTOCOLS_PLAN.md FP16.6): <c>Body</c> is the REST body and
    /// <c>Result</c> the REST answer. Stateless apart from its dependencies; safe for concurrent use.
    /// </summary>
    public sealed class WsFileHoldOperations
    {
        #region Private-Members

        private readonly FileSystemApiService _Files;
        private readonly PepperXSerializer _Serializer;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="files">Filesystem API service.</param>
        /// <param name="serializer">Serializer the handler uses.</param>
        /// <exception cref="ArgumentNullException">A dependency is null.</exception>
        public WsFileHoldOperations(FileSystemApiService files, PepperXSerializer serializer)
        {
            _Files = files ?? throw new ArgumentNullException(nameof(files));
            _Serializer = serializer ?? throw new ArgumentNullException(nameof(serializer));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether an operation lists or releases open files and locks.
        /// </summary>
        /// <param name="operation">Operation.</param>
        /// <returns>True for FileHoldEnumerate and FileHoldRelease.</returns>
        public static bool Handles(WsOperationEnum operation)
        {
            return operation == WsOperationEnum.FileHoldEnumerate || operation == WsOperationEnum.FileHoldRelease;
        }

        /// <summary>
        /// Run an operation.
        /// </summary>
        /// <param name="request">Request envelope.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Response envelope.</returns>
        /// <exception cref="ArgumentException">The body is malformed.</exception>
        public async Task<WsResponseEnvelope> DispatchAsync(WsRequestEnvelope request, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            object result = request.Operation == WsOperationEnum.FileHoldRelease
                ? await _Files.ReleaseHoldsAsync(Bind<FileHoldReleaseRequest>(request.Body) ?? throw new ArgumentException("Body is required."), "WebSocket client", token).ConfigureAwait(false)
                : await _Files.EnumerateHoldsAsync(Bind<FileHoldQuery>(request.Body), token).ConfigureAwait(false);
            return new WsResponseEnvelope { RequestId = request.RequestId, Success = true, StatusCode = 200, Result = result };
        }

        #endregion

        #region Private-Methods

        private T? Bind<T>(object? body) where T : class
        {
            if (body == null) return null;
            string json = _Serializer.SerializeJson(body, false) ?? "null";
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
