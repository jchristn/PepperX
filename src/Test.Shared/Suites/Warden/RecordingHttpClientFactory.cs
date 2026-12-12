namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Concurrent;
    using System.Net.Http;
    using System.Security.Cryptography.X509Certificates;
    using Amazon.Runtime;

    /// <summary>
    /// An AWS SDK HTTP client factory for a TLS listener with a test certificate: it trusts exactly that certificate and
    /// records the <c>x-amz-content-sha256</c> value of every request the SDK sends, so a test can tell which upload mode
    /// the SDK chose at its defaults.
    /// </summary>
    public sealed class RecordingHttpClientFactory : HttpClientFactory
    {
        /// <summary>
        /// The <c>x-amz-content-sha256</c> values sent, in order (an empty string when absent).
        /// </summary>
        public ConcurrentQueue<string> ContentSha256 { get; } = new ConcurrentQueue<string>();

        private readonly string _Thumbprint;

        /// <summary>
        /// Instantiate the factory.
        /// </summary>
        /// <param name="trusted">The only server certificate accepted.</param>
        /// <exception cref="ArgumentNullException"><paramref name="trusted"/> is null.</exception>
        public RecordingHttpClientFactory(X509Certificate2 trusted)
        {
            ArgumentNullException.ThrowIfNull(trusted);
            _Thumbprint = trusted.GetCertHashString();
        }

        /// <summary>
        /// Create the SDK's HTTP client.
        /// </summary>
        /// <param name="clientConfig">The SDK's client configuration.</param>
        /// <returns>The client.</returns>
        public override HttpClient CreateHttpClient(IClientConfig clientConfig)
        {
            SocketsHttpHandler sockets = new SocketsHttpHandler();
            string thumbprint = _Thumbprint;
            sockets.SslOptions.RemoteCertificateValidationCallback = (sender, certificate, chain, errors) => certificate != null && certificate.GetCertHashString() == thumbprint;
            RecordingHandler recording = new RecordingHandler(ContentSha256);
            recording.InnerHandler = sockets;
            return new HttpClient(recording) { Timeout = TimeSpan.FromMinutes(2) };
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
    }
}
