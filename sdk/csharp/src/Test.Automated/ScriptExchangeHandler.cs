namespace PepperX.Sdk.Test.Automated
{
    using System;
    using System.Net;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// An HTTP handler that checks each request against the next exchange of a case in <c>sdk/fixtures/scripts</c> and answers with it.
    /// </summary>
    public sealed class ScriptExchangeHandler : HttpMessageHandler
    {
        #region Public-Members

        /// <summary>
        /// Exchanges answered so far.
        /// </summary>
        public int Count { get; private set; } = 0;

        #endregion

        #region Private-Members

        private readonly JsonElement _Exchanges;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the handler.
        /// </summary>
        /// <param name="exchanges">The case's <c>Exchanges</c> array.</param>
        public ScriptExchangeHandler(JsonElement exchanges)
        {
            _Exchanges = exchanges;
        }

        #endregion

        #region Protected-Methods

        /// <summary>
        /// Check the request and answer it.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>The response.</returns>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            SdkSuites.Assert(Count < _Exchanges.GetArrayLength(), "no more requests than the fixture has");
            JsonElement exchange = _Exchanges[Count];
            Count++;
            SdkSuites.AssertEqual("/v1.0/containers/box/command", request.RequestUri!.PathAndQuery, "route");
            JsonObject sent = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken).ConfigureAwait(false))!.AsObject();
            SdkSuites.Assert(sent["Key"] == null && sent["KeyBase64"] == null, "a script has no key");
            SdkSuites.Assert(JsonNode.DeepEquals(JsonNode.Parse(exchange.GetProperty("Request").GetProperty("Arguments").GetRawText()), sent["Arguments"]), "arguments: " + sent.ToJsonString());
            SdkSuites.AssertEqual(exchange.GetProperty("Request").GetProperty("Command").GetString()!, sent["Command"]!.GetValue<string>(), "command");
            HttpResponseMessage response = new HttpResponseMessage((HttpStatusCode)exchange.GetProperty("StatusCode").GetInt32());
            response.RequestMessage = request;
            response.Content = new StringContent(exchange.GetProperty("Body").GetRawText(), Encoding.UTF8, "application/json");
            return response;
        }

        #endregion
    }
}
