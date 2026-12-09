namespace PepperX.Warden.Server.Routes
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Services;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.OpenApi;

    /// <summary>
    /// Anonymous liveness and readiness routes (W1.8). This type is thread-safe.
    /// </summary>
    public sealed class HealthRoutes
    {
        private readonly DateTime _StartUtc;
        private readonly ReadinessService _Readiness;
        private readonly Func<IReadinessCheck?> _Liveness;

        /// <summary>
        /// Instantiate the routes.
        /// </summary>
        /// <param name="startUtc">Process start time.</param>
        /// <param name="readiness">Readiness service.</param>
        /// <param name="liveness">Returns the check liveness depends on (the database), or null when there is none yet.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public HealthRoutes(DateTime startUtc, ReadinessService readiness, Func<IReadinessCheck?> liveness)
        {
            ArgumentNullException.ThrowIfNull(readiness);
            ArgumentNullException.ThrowIfNull(liveness);
            _StartUtc = startUtc;
            _Readiness = readiness;
            _Liveness = liveness;
        }

        /// <summary>
        /// Register the routes.
        /// </summary>
        /// <param name="server">Web server.</param>
        /// <exception cref="ArgumentNullException"><paramref name="server"/> is null.</exception>
        public void Register(Webserver server)
        {
            ArgumentNullException.ThrowIfNull(server);

            server.Get(Constants.HealthPath, GetHealthAsync, openApi => openApi
                .WithTag("Health")
                .WithDescription("Liveness: 200 while the process serves requests and its database answers, otherwise 503. Anonymous.")
                .WithResponse(200, OpenApiResponseMetadata.Create("Alive"))
                .WithResponse(503, OpenApiResponseMetadata.Create("Database unreachable")));

            server.Get(Constants.ReadyPath, GetReadyAsync, openApi => openApi
                .WithTag("Health")
                .WithDescription("Readiness: 200 when every check passes and the instance is not draining, otherwise 503. Anonymous.")
                .WithResponse(200, OpenApiResponseMetadata.Create("Ready"))
                .WithResponse(503, OpenApiResponseMetadata.Create("Not ready")));
        }

        /// <summary>
        /// Answer a health or readiness probe, for the management port and the REST data port (W1.8).
        /// </summary>
        /// <param name="method">HTTP method.</param>
        /// <param name="path">Path without the query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The answer, or null when the request is not a <c>GET</c> on a probe path.</returns>
        public async Task<HealthAnswer?> AnswerAsync(string method, string path, CancellationToken token = default)
        {
            if (!String.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)) return null;
            if (String.Equals(path, Constants.HealthPath, StringComparison.OrdinalIgnoreCase)) return await HealthAsync(token).ConfigureAwait(false);
            if (String.Equals(path, Constants.ReadyPath, StringComparison.OrdinalIgnoreCase)) return await ReadyAsync(token).ConfigureAwait(false);
            return null;
        }

        private async Task<HealthAnswer> HealthAsync(CancellationToken token)
        {
            HealthReport report = new HealthReport();
            report.StartTimeUtc = _StartUtc;
            report.UptimeMs = Math.Max(0, (DateTime.UtcNow - _StartUtc).TotalMilliseconds);
            IReadinessCheck? check = _Liveness();
            if (check != null)
            {
                ReadinessCheckResult result = await check.CheckAsync(token).ConfigureAwait(false);
                if (!result.Ready)
                {
                    report.Status = "Unhealthy";
                    return new HealthAnswer(503, report);
                }
            }

            return new HealthAnswer(200, report);
        }

        private async Task<HealthAnswer> ReadyAsync(CancellationToken token)
        {
            ReadinessReport report = await _Readiness.CheckAsync(token).ConfigureAwait(false);
            return new HealthAnswer(report.Ready ? 200 : 503, report);
        }

        private async Task<object> GetHealthAsync(ApiRequest request)
        {
            HealthAnswer answer = await HealthAsync(request.CancellationToken).ConfigureAwait(false);
            request.Http.Response.StatusCode = answer.StatusCode;
            return answer.Body;
        }

        private async Task<object> GetReadyAsync(ApiRequest request)
        {
            HealthAnswer answer = await ReadyAsync(request.CancellationToken).ConfigureAwait(false);
            request.Http.Response.StatusCode = answer.StatusCode;
            return answer.Body;
        }
    }
}
