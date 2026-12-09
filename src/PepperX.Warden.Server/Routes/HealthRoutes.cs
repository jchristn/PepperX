namespace PepperX.Warden.Server.Routes
{
    using System;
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

        /// <summary>
        /// Instantiate the routes.
        /// </summary>
        /// <param name="startUtc">Process start time.</param>
        /// <param name="readiness">Readiness service.</param>
        /// <exception cref="ArgumentNullException"><paramref name="readiness"/> is null.</exception>
        public HealthRoutes(DateTime startUtc, ReadinessService readiness)
        {
            ArgumentNullException.ThrowIfNull(readiness);
            _StartUtc = startUtc;
            _Readiness = readiness;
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
                .WithDescription("Liveness: 200 while the process serves requests. Anonymous.")
                .WithResponse(200, OpenApiResponseMetadata.Create("Alive")));

            server.Get(Constants.ReadyPath, GetReadyAsync, openApi => openApi
                .WithTag("Health")
                .WithDescription("Readiness: 200 when every check passes and the instance is not draining, otherwise 503. Anonymous.")
                .WithResponse(200, OpenApiResponseMetadata.Create("Ready"))
                .WithResponse(503, OpenApiResponseMetadata.Create("Not ready")));
        }

        private Task<object> GetHealthAsync(ApiRequest request)
        {
            HealthReport report = new HealthReport();
            report.StartTimeUtc = _StartUtc;
            report.UptimeMs = Math.Max(0, (DateTime.UtcNow - _StartUtc).TotalMilliseconds);
            return Task.FromResult<object>(report);
        }

        private async Task<object> GetReadyAsync(ApiRequest request)
        {
            ReadinessReport report = await _Readiness.CheckAsync(request.CancellationToken).ConfigureAwait(false);
            request.Http.Response.StatusCode = report.Ready ? 200 : 503;
            return report;
        }
    }
}
