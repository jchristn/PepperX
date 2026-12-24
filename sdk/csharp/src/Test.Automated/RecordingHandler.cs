namespace PepperX.Sdk.Test.Automated
{
    using System;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// An HTTP handler that records each request line, JSON body, and <c>Accept</c> header, and answers with a status,
    /// body, and content type chosen per request.
    /// </summary>
    public sealed class RecordingHandler : HttpMessageHandler
    {
        #region Public-Members

        /// <summary>
        /// Method and path with query of each request, as <c>GET /v1.0/x?a=1</c>.
        /// </summary>
        public List<string> Lines { get; } = new List<string>();

        /// <summary>
        /// JSON body of each request, or null when it had none.
        /// </summary>
        public List<JsonNode?> Bodies { get; } = new List<JsonNode?>();

        /// <summary>
        /// <c>Accept</c> header of each request, or an empty string when it had none.
        /// </summary>
        public List<string> Accepts { get; } = new List<string>();

        #endregion

        #region Private-Members

        private readonly Func<int, int> _Status;
        private readonly Func<int, string> _Body;
        private readonly string _ContentType;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the handler.
        /// </summary>
        /// <param name="status">Status of the response to the request with this index.</param>
        /// <param name="body">Body of the response to the request with this index.</param>
        /// <param name="contentType">Content type of every response.</param>
        public RecordingHandler(Func<int, int> status, Func<int, string> body, string contentType = "application/json")
        {
            _Status = status ?? throw new ArgumentNullException(nameof(status));
            _Body = body ?? throw new ArgumentNullException(nameof(body));
            _ContentType = String.IsNullOrEmpty(contentType) ? "application/json" : contentType;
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
            Bodies.Add(request.Content == null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)));
            Accepts.Add(request.Headers.Accept.ToString());
            return new HttpResponseMessage((HttpStatusCode)_Status(index))
            {
                RequestMessage = request,
                Content = new StringContent(_Body(index), Encoding.UTF8, _ContentType)
            };
        }

        #endregion
    }
}
