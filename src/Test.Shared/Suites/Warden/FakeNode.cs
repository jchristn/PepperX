namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Threading.Tasks;
    using WatsonWebserver;
    using WatsonWebserver.Core;

    /// <summary>
    /// A stand-in PepperX node that answers its health route, for Warden readiness tests.
    /// </summary>
    public sealed class FakeNode : IDisposable
    {
        /// <summary>
        /// Port the fake node listens on.
        /// </summary>
        public int Port { get; }

        private readonly Webserver _Server;
        private bool _Disposed = false;

        /// <summary>
        /// Start a fake node on a free port.
        /// </summary>
        public FakeNode()
        {
            Port = WardenTestPorts.Free();
            WebserverSettings settings = new WebserverSettings("127.0.0.1", Port, false);
            _Server = new Webserver(settings, DefaultAsync);
            _Server.Get("/v1.0/api/health", HealthAsync);
            _Server.Start();
        }

        /// <summary>
        /// Stop the node.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            _Server.Stop();
            _Server.Dispose();
        }

        private static Task<object> HealthAsync(ApiRequest request)
        {
            return Task.FromResult<object>(new { Status = "Healthy" });
        }

        private static async Task DefaultAsync(HttpContextBase context)
        {
            context.Response.StatusCode = 404;
            await context.Response.Send().ConfigureAwait(false);
        }
    }
}
