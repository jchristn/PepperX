namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Records the <c>x-amz-content-sha256</c> header of every request passing through, for
    /// <see cref="RecordingHttpClientFactory"/>.
    /// </summary>
    public sealed class RecordingHandler : DelegatingHandler
    {
        private readonly ConcurrentQueue<string> _Seen;

        /// <summary>
        /// Instantiate the handler.
        /// </summary>
        /// <param name="seen">Where the values go.</param>
        /// <exception cref="ArgumentNullException"><paramref name="seen"/> is null.</exception>
        public RecordingHandler(ConcurrentQueue<string> seen)
        {
            _Seen = seen ?? throw new ArgumentNullException(nameof(seen));
        }

        /// <summary>
        /// Record the header and send the request.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>The response.</returns>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            IEnumerable<string>? values;
            _Seen.Enqueue(request.Headers.TryGetValues("x-amz-content-sha256", out values) ? String.Join(",", values) : String.Empty);
            return base.SendAsync(request, cancellationToken);
        }
    }
}
