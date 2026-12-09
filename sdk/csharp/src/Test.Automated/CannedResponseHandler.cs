namespace PepperX.Sdk.Test.Automated
{
    using System;
    using System.Net;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// An HTTP handler that answers every request with one status code and body, for error-mapping tests.
    /// </summary>
    public sealed class CannedResponseHandler : HttpMessageHandler
    {
        #region Private-Members

        private readonly int _StatusCode;
        private readonly string _Body;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the handler.
        /// </summary>
        /// <param name="statusCode">HTTP status code of every response.</param>
        /// <param name="body">Body of every response (JSON or not).</param>
        public CannedResponseHandler(int statusCode, string body)
        {
            _StatusCode = statusCode;
            _Body = body ?? String.Empty;
        }

        #endregion

        #region Protected-Methods

        /// <summary>
        /// Answer the request with the canned response.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>The response.</returns>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            HttpResponseMessage response = new HttpResponseMessage((HttpStatusCode)_StatusCode);
            response.RequestMessage = request;
            response.Content = new StringContent(_Body, Encoding.UTF8, "application/json");
            return Task.FromResult(response);
        }

        #endregion
    }
}
