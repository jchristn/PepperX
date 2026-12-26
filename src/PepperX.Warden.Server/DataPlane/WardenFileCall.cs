namespace PepperX.Warden.Server.DataPlane
{
    using System;
    using System.Diagnostics;
    using System.IO;
    using OpenCIFS.Server;
    using PepperX.Core;
    using PepperX.Core.Exceptions;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Telemetry;

    /// <summary>
    /// Measures one NFS or SMB operation through Warden: a span, a request in <c>warden_requests_total</c>, and its duration in
    /// <c>warden_file_operation_duration_seconds</c>. Nothing here names a path, a tenant, or a caller.
    /// </summary>
    internal readonly struct WardenFileCall
    {
        private const int _Denied = 403;
        private const int _BadRequest = 400;
        private const int _Unavailable = 502;
        private const int _InternalError = 500;
        private readonly ProtocolEnum _Protocol;
        private readonly string _Operation;
        private readonly long _Started;
        private readonly Activity? _Span;

        private WardenFileCall(ProtocolEnum protocol, string operation, long started)
        {
            _Protocol = protocol;
            _Operation = operation;
            _Started = started;
            _Span = WardenTelemetry.StartFileOperation(protocol, operation);
        }

        /// <summary>
        /// Start measuring.
        /// </summary>
        /// <param name="protocol">Protocol.</param>
        /// <param name="operation">Operation name from the protocol's fixed set.</param>
        /// <returns>The call; end it with <see cref="End"/>.</returns>
        internal static WardenFileCall Start(ProtocolEnum protocol, string operation)
        {
            return new WardenFileCall(protocol, operation, Stopwatch.GetTimestamp());
        }

        /// <summary>
        /// Start measuring an operation that began before.
        /// </summary>
        /// <param name="protocol">Protocol.</param>
        /// <param name="operation">Operation name from the protocol's fixed set.</param>
        /// <param name="started">Timestamp the operation began at.</param>
        /// <returns>The call; end it with <see cref="End"/>.</returns>
        internal static WardenFileCall StartedAt(ProtocolEnum protocol, string operation, long started)
        {
            return new WardenFileCall(protocol, operation, started);
        }

        /// <summary>
        /// Record how long a stage took.
        /// </summary>
        /// <param name="protocol">Protocol.</param>
        /// <param name="stage">Stage.</param>
        /// <param name="started">Timestamp the stage started at.</param>
        internal static void Stage(ProtocolEnum protocol, RequestStageEnum stage, long started)
        {
            WardenTelemetry.RecordStage(protocol, stage, Stopwatch.GetElapsedTime(started).TotalSeconds);
        }

        /// <summary>
        /// The outcome of a failed operation.
        /// </summary>
        /// <param name="error">What was thrown.</param>
        /// <returns>The outcome.</returns>
        internal static RequestOutcomeEnum OutcomeOf(Exception error)
        {
            return WardenTelemetry.OutcomeOf(StatusOf(error));
        }

        /// <summary>
        /// End the measurement.
        /// </summary>
        /// <param name="outcome">Outcome.</param>
        /// <param name="error">What was thrown, or null. Only its type is recorded.</param>
        internal void End(RequestOutcomeEnum outcome, Exception? error = null)
        {
            WardenTelemetry.RecordRequest(_Protocol, outcome);
            WardenTelemetry.RecordFileOperation(_Protocol, _Operation, outcome, Stopwatch.GetElapsedTime(_Started).TotalSeconds);
            if (_Span == null) return;
            if (error != null)
            {
                _Span.SetTag("error.type", error.GetType().Name);
                if (outcome == RequestOutcomeEnum.ServerError || outcome == RequestOutcomeEnum.BackendError) _Span.SetStatus(ActivityStatusCode.Error);
            }

            _Span.Dispose();
        }

        private static int StatusOf(Exception error)
        {
            if (error is UnauthorizedAccessException) return _Denied;
            if (error is NodeRefusedException refused) return NodeStatus(refused.Status);
            if (error is PepperXException pepper) return NodeStatus(pepper.StatusCode);
            if (error is OpenCifsFileSystemException smb)
            {
                if (smb.Status == OpenCIFS.Protocol.NtStatus.AccessDenied) return _Denied;
                return smb.Status == OpenCIFS.Protocol.NtStatus.InternalError ? _InternalError : _BadRequest;
            }

            if (error is IOException || error is ArgumentException || error is NotSupportedException || error is OverflowException) return _BadRequest;
            return _InternalError;
        }

        // A node that failed or did not answer is a backend error, not one of Warden's own.
        private static int NodeStatus(int status)
        {
            return status == 0 || status >= _InternalError ? _Unavailable : status;
        }
    }
}
