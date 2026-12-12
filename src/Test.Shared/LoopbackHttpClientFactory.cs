namespace Test.Shared
{
    using System;
    using System.Collections.Concurrent;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.Runtime;

    /// <summary>
    /// The test resolver for virtual-hosted-style addressing (S17): an AWS SDK HTTP client factory, and a plain
    /// <see cref="HttpClient"/>, that connect every request to <c>127.0.0.1</c> on the URL's port whatever its host
    /// (<c>bucket.s3.localhost</c>, <c>bucket.s3.tenant-a.test</c>), so the request keeps the host it was signed with
    /// without DNS for it. Records the <c>Host</c> of every request sent. Thread-safe.
    /// </summary>
    public sealed class LoopbackHttpClientFactory : HttpClientFactory
    {
        /// <summary>
        /// The <c>Host</c> (authority) of every request sent, in order.
        /// </summary>
        public ConcurrentQueue<string> Hosts { get; } = new ConcurrentQueue<string>();

        /// <summary>
        /// Create the SDK's HTTP client.
        /// </summary>
        /// <param name="clientConfig">The SDK's client configuration.</param>
        /// <returns>The client.</returns>
        public override HttpClient CreateHttpClient(IClientConfig clientConfig)
        {
            return CreateHttpClient();
        }

        /// <summary>
        /// Create a plain HTTP client that connects to loopback.
        /// </summary>
        /// <returns>The client. The caller disposes it.</returns>
        public HttpClient CreateHttpClient()
        {
            SocketsHttpHandler sockets = new SocketsHttpHandler();
            sockets.ConnectCallback = ConnectAsync;
            HostRecorder recorder = new HostRecorder(Hosts);
            recorder.InnerHandler = sockets;
            return new HttpClient(recorder) { Timeout = TimeSpan.FromMinutes(2) };
        }

        /// <summary>
        /// Never share clients between SDK clients, so each test sees its own requests.
        /// </summary>
        /// <param name="clientConfig">The SDK's client configuration.</param>
        /// <returns>False.</returns>
        public override bool UseSDKHttpClientCaching(IClientConfig clientConfig)
        {
            return false;
        }

        private static async ValueTask<System.IO.Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken token)
        {
            Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            socket.NoDelay = true;
            try
            {
                await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, context.DnsEndPoint.Port), token).ConfigureAwait(false);
                return new NetworkStream(socket, true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        private sealed class HostRecorder : DelegatingHandler
        {
            private readonly ConcurrentQueue<string> _Hosts;

            internal HostRecorder(ConcurrentQueue<string> hosts)
            {
                _Hosts = hosts;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                _Hosts.Enqueue(request.Headers.Host ?? request.RequestUri?.Authority ?? String.Empty);
                return base.SendAsync(request, cancellationToken);
            }
        }
    }
}
