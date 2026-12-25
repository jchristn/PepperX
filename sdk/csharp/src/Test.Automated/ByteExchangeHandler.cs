namespace PepperX.Sdk.Test.Automated
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// An HTTP handler that records each request line, its headers (request and content), and its raw body bytes, and
    /// answers with the response a callback builds from the request's index and the request itself.
    /// </summary>
    public sealed class ByteExchangeHandler : HttpMessageHandler
    {
        #region Public-Members

        /// <summary>
        /// Method and path with query of each request, as <c>GET /v1.0/x?a=1</c>.
        /// </summary>
        public List<string> Lines { get; } = new List<string>();

        /// <summary>
        /// Headers of each request, request and content headers together, names in any case.
        /// </summary>
        public List<Dictionary<string, string>> Headers { get; } = new List<Dictionary<string, string>>();

        /// <summary>
        /// Raw body of each request, or null when it had none.
        /// </summary>
        public List<byte[]?> Bodies { get; } = new List<byte[]?>();

        #endregion

        #region Private-Members

        private readonly Func<int, HttpRequestMessage, HttpResponseMessage> _Answer;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the handler.
        /// </summary>
        /// <param name="answer">Builds the response to the request with this index.</param>
        public ByteExchangeHandler(Func<int, HttpRequestMessage, HttpResponseMessage> answer)
        {
            _Answer = answer ?? throw new ArgumentNullException(nameof(answer));
        }

        #endregion

        #region Protected-Methods

        /// <summary>
        /// Record the request and answer it.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>The response.</returns>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            int index = Lines.Count;
            Lines.Add(request.Method.Method + " " + request.RequestUri!.PathAndQuery);
            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, IEnumerable<string>> header in request.Headers) headers[header.Key] = String.Join(", ", header.Value);
            if (request.Content != null)
            {
                foreach (KeyValuePair<string, IEnumerable<string>> header in request.Content.Headers) headers[header.Key] = String.Join(", ", header.Value);
                Bodies.Add(await request.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false));
            }
            else
            {
                Bodies.Add(null);
            }
            Headers.Add(headers);
            HttpResponseMessage response = _Answer(index, request);
            response.RequestMessage = request;
            return response;
        }

        #endregion
    }
}
