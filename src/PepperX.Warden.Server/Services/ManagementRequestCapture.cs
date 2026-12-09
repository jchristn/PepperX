namespace PepperX.Warden.Server.Services
{
    using System;
    using PepperX.Warden.Core;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server.Settings;
    using WatsonWebserver.Core;

    /// <summary>
    /// Builds a request history entry from a finished management request in the PostRouting hook (W6.4;
    /// <c>BACKEND_ARCHITECTURE.md</c>, Capture Middleware) and hands it to the <see cref="RequestHistoryRecorder"/>
    /// queue, so the response is never held up. The entry is built synchronously from the context. Tenant, user, and
    /// principal come from the <see cref="RequestContext"/> in <c>ctx.Metadata</c> when authentication set one. Headers
    /// and the URL are redacted; bodies are kept only when they are JSON, with sensitive properties masked (a credential
    /// secret or a token in a response never reaches the database). <c>OPTIONS</c> requests are skipped, and so are the
    /// health and readiness probes unless <see cref="WardenRequestHistorySettings.CaptureHealthChecks"/> is set.
    /// Thread-safe.
    /// </summary>
    public sealed class ManagementRequestCapture
    {
        private readonly RequestHistoryRecorder _Recorder;
        private readonly WardenRequestHistorySettings _Settings;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="recorder">Recorder.</param>
        /// <param name="settings">Request history settings.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public ManagementRequestCapture(RequestHistoryRecorder recorder, WardenRequestHistorySettings settings)
        {
            _Recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
        }

        /// <summary>
        /// Capture a finished request. Never throws.
        /// </summary>
        /// <param name="context">HTTP context.</param>
        /// <returns>True when an entry was queued.</returns>
        public bool Capture(HttpContextBase context)
        {
            if (!_Settings.Enabled || context == null) return false;
            RequestHistoryEntry? entry;
            try
            {
                entry = Build(context);
            }
            catch (Exception)
            {
                entry = null;
            }

            return entry != null && _Recorder.Enqueue(entry);
        }

        /// <summary>
        /// Build the entry for a finished request, or null when it is not recorded.
        /// </summary>
        /// <param name="context">HTTP context.</param>
        /// <returns>The entry, or null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
        public RequestHistoryEntry? Build(HttpContextBase context)
        {
            ArgumentNullException.ThrowIfNull(context);
            if (context.Request.Method == HttpMethod.OPTIONS) return null;
            string path = context.Request.Url.RawWithoutQuery ?? String.Empty;
            if (!_Settings.CaptureHealthChecks && IsProbe(path)) return null;

            RequestContext? requestContext = context.Metadata as RequestContext;
            RequestHistoryEntry entry = new RequestHistoryEntry();
            entry.Protocol = ProtocolEnum.Management;
            entry.TenantId = requestContext?.TenantId;
            entry.UserId = requestContext?.UserId;
            entry.PrincipalName = RequestHistoryState.PrincipalNameOf(requestContext);
            entry.Method = context.Request.Method.ToString();
            entry.Path = path;
            entry.Url = context.Request.Url.RawWithQuery ?? path;
            entry.StatusCode = context.Response.StatusCode;
            entry.DurationMs = context.Timestamp.TotalMs ?? 0;
            entry.SourceIp = requestContext?.SourceIp ?? context.Request.Source?.IpAddress;
            entry.RequestHeaders = RequestHistoryRedactor.Redact(context.Request.Headers);
            entry.ResponseHeaders = RequestHistoryRedactor.Redact(context.Response.Headers);
            entry.CreatedUtc = context.Timestamp.Start;
            entry.CompletedUtc = context.Timestamp.End ?? DateTime.UtcNow;

            if (context.Request.ContentLength > 0)
            {
                entry.RequestBodyBytes = context.Request.ContentLength;
                entry.RequestBody = RequestHistoryRedactor.RedactJson(SafeRequestBody(context));
            }

            string? responseBody = SafeResponseBody(context);
            if (!String.IsNullOrEmpty(responseBody))
            {
                entry.ResponseBodyBytes = System.Text.Encoding.UTF8.GetByteCount(responseBody);
                entry.ResponseBody = RequestHistoryRedactor.RedactJson(responseBody);
            }

            return entry;
        }

        private static bool IsProbe(string path)
        {
            string trimmed = path.TrimEnd('/');
            return String.Equals(trimmed, Constants.HealthPath, StringComparison.OrdinalIgnoreCase)
                || String.Equals(trimmed, Constants.ReadyPath, StringComparison.OrdinalIgnoreCase);
        }

        private static string? SafeRequestBody(HttpContextBase context)
        {
            try
            {
                return context.Request.DataAsString;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static string? SafeResponseBody(HttpContextBase context)
        {
            try
            {
                return context.Response.DataAsString;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
