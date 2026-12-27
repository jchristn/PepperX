namespace PepperX.Core.Telemetry
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Diagnostics.Metrics;

    /// <summary>
    /// The metric and span of each NFS and SMB operation (archive/FILE_PROTOCOLS_PLAN.md FP14), on
    /// <see cref="PepperXTelemetry.Meter"/> and <see cref="PepperXTelemetry.ActivitySource"/>:
    /// <list type="bullet">
    /// <item><c>pepperx.files.operation.duration</c> (s, histogram; <c>pepperx.protocol</c> nfs or smb, <c>pepperx.operation</c>
    /// READ, WRITE, LOOKUP, ..., <c>pepperx.status</c> ok, client_error, server_error): duration of each operation; its count is
    /// the operation count</item>
    /// <item>span <c>nfs READ</c>, <c>smb CREATE</c>, ...: one per operation, with namespace and content spans below it</item>
    /// </list>
    /// Labels and span attributes carry no paths, names, clients, or users: operation names are constants of the code. Safe
    /// from any thread.
    /// </summary>
    public static class FileOperationTelemetry
    {
        #region Public-Members

        /// <summary>
        /// Protocol label of NFS: <c>nfs</c>.
        /// </summary>
        public const string Nfs = "nfs";

        /// <summary>
        /// Protocol label of SMB: <c>smb</c>.
        /// </summary>
        public const string Smb = "smb";

        /// <summary>
        /// Protocol label of the filesystem API: <c>rest</c>.
        /// </summary>
        public const string Rest = "rest";

        #endregion

        #region Private-Members

        private const string _TagProtocol = "pepperx.protocol";
        private const string _TagOperation = "pepperx.operation";
        private const string _TagStatus = "pepperx.status";
        private const string _Ok = "ok";
        private const string _ClientError = "client_error";
        private const string _ServerError = "server_error";
        private const int _FirstClientError = 400;
        private const int _FirstServerError = 500;

        private static readonly Histogram<double> _Duration = PepperXTelemetry.Meter.CreateHistogram<double>(
            "pepperx.files.operation.duration", "s", "Duration of NFS and SMB operations, by operation and outcome.", null, PepperXTelemetry.SecondsAdvice);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Start the span of an operation. The library's request span, when there is one, is its parent.
        /// </summary>
        /// <param name="protocol">nfs or smb.</param>
        /// <param name="operation">Operation, such as READ. A constant, never text from a client.</param>
        /// <returns>The span, or null when nothing listens.</returns>
        public static Activity? Start(string protocol, string operation)
        {
            if (!PepperXTelemetry.ActivitySource.HasListeners()) return null;
            Activity? span = PepperXTelemetry.StartActivity(protocol + " " + operation);
            span?.SetTag(_TagProtocol, protocol);
            span?.SetTag(_TagOperation, operation);
            return span;
        }

        /// <summary>
        /// Record a finished operation, and close its span with the outcome.
        /// </summary>
        /// <param name="protocol">nfs or smb.</param>
        /// <param name="operation">Operation, as given to <see cref="Start"/>.</param>
        /// <param name="statusCode">Outcome as an HTTP-style status code.</param>
        /// <param name="elapsed">Duration.</param>
        /// <param name="span">The operation's span, or null.</param>
        /// <param name="error">The error, or null. Only its type goes on the span: messages may hold names.</param>
        public static void Record(string protocol, string operation, int statusCode, TimeSpan elapsed, Activity? span = null, Exception? error = null)
        {
            string status = statusCode >= _FirstServerError ? _ServerError : statusCode >= _FirstClientError ? _ClientError : _Ok;
            _Duration.Record(elapsed.TotalSeconds,
                new KeyValuePair<string, object?>(_TagProtocol, protocol),
                new KeyValuePair<string, object?>(_TagOperation, operation),
                new KeyValuePair<string, object?>(_TagStatus, status));
            if (span == null) return;
            span.SetTag(_TagStatus, status);
            if (error != null) span.SetTag("error.type", error.GetType().Name);
            if (statusCode >= _FirstServerError) span.SetStatus(ActivityStatusCode.Error);
            span.Dispose();
        }

        #endregion
    }
}
