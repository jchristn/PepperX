namespace PepperX.Warden.Server.DataPlane.Rest
{
    using System;
    using System.Diagnostics;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Backend;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Telemetry;

    /// <summary>
    /// Warden's own calls to a node's REST API on behalf of the REST data plane (W8): enriching container lists with
    /// counts and sizes (P2), reading one container after a RESP index change, and reading a backup to learn which
    /// container it belongs to. Calls go straight to <c>Backend.NodeHostname</c>, not through the embedded proxy. Each
    /// call is counted and traced as a backend call. Thread-safe.
    /// </summary>
    public sealed class RestNodeClient : IDisposable
    {
        /// <summary>
        /// Base URL, without a trailing slash.
        /// </summary>
        public string BaseUrl { get; }

        private const string _Surface = "rest";
        private readonly HttpClient _Http;
        private bool _Disposed = false;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="baseUrl">The node's REST base URL, for example <c>http://node:8000</c>.</param>
        /// <param name="timeout">Per-call timeout, or null for 30 seconds.</param>
        /// <exception cref="ArgumentException"><paramref name="baseUrl"/> is not an absolute HTTP or HTTPS URL.</exception>
        public RestNodeClient(string baseUrl, TimeSpan? timeout = null)
        {
            ArgumentException.ThrowIfNullOrEmpty(baseUrl);
            Uri? uri;
            if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                throw new ArgumentException("The base URL must be an absolute HTTP or HTTPS URL.", nameof(baseUrl));
            }

            BaseUrl = baseUrl.TrimEnd('/');
            _Http = new HttpClient();
            _Http.Timeout = timeout ?? TimeSpan.FromSeconds(30);
        }

        /// <summary>
        /// Send one request.
        /// </summary>
        /// <param name="method">HTTP method.</param>
        /// <param name="pathAndQuery">Path and query, beginning with <c>/</c>.</param>
        /// <param name="json">JSON body, or null for none.</param>
        /// <param name="operation">Operation name for telemetry (bounded set).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The result; <see cref="BackendOutcomeEnum.Unavailable"/> when the node did not answer. Never null.</returns>
        /// <exception cref="ObjectDisposedException">The client was disposed.</exception>
        public async Task<BackendResult> SendAsync(HttpMethod method, string pathAndQuery, string? json, string operation, CancellationToken token = default)
        {
            ObjectDisposedException.ThrowIf(_Disposed, this);
            ArgumentNullException.ThrowIfNull(method);
            ArgumentException.ThrowIfNullOrEmpty(pathAndQuery);
            using (Activity? activity = WardenTelemetry.StartBackendCall("pepperx", "rest." + operation))
            using (HttpRequestMessage request = new HttpRequestMessage(method, BaseUrl + pathAndQuery))
            {
                if (json != null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
                BackendResult result;
                try
                {
                    using (HttpResponseMessage response = await _Http.SendAsync(request, token).ConfigureAwait(false))
                    {
                        string? body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                        if (body.Length == 0) body = null;
                        result = BackendResult.FromStatus((int)response.StatusCode, body);
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (OperationCanceledException)
                {
                    result = BackendResult.Unreachable("timed out");
                }
                catch (HttpRequestException ex)
                {
                    result = BackendResult.Unreachable(ex.GetType().Name + ": " + ex.Message);
                }

                activity?.SetTag("warden.outcome", result.Outcome.ToString());
                if (result.StatusCode > 0) activity?.SetTag("http.response.status_code", result.StatusCode);
                WardenTelemetry.RecordBackendCall(_Surface, operation + "_" + result.Outcome.ToString().ToLowerInvariant());
                return result;
            }
        }

        /// <summary>
        /// Release the HTTP client.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            _Http.Dispose();
        }
    }
}
