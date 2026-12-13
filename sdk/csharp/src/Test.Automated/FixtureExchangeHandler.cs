namespace PepperX.Sdk.Test.Automated
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// An HTTP handler that answers every request with one recorded exchange from <c>sdk/fixtures</c>
    /// (<c>{StatusCode, Headers, BodyText|Body}</c>) or with a status, headers, and body given directly, and records the
    /// last request it was sent (method, path and query, every header, and the body), so a test checks both what the SDK
    /// sends and what it makes of the answer.
    /// </summary>
    public sealed class FixtureExchangeHandler : HttpMessageHandler
    {
        #region Public-Members

        /// <summary>
        /// Number of requests answered.
        /// </summary>
        public int Count { get; private set; } = 0;

        /// <summary>
        /// Method of the last request, or an empty string.
        /// </summary>
        public string LastMethod { get; private set; } = String.Empty;

        /// <summary>
        /// Path and query of the last request, or an empty string.
        /// </summary>
        public string LastPathAndQuery { get; private set; } = String.Empty;

        /// <summary>
        /// Every header of the last request (request and content headers), by case-insensitive name, values joined with
        /// <c>", "</c>.
        /// </summary>
        public Dictionary<string, string> LastHeaders { get; private set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Body of the last request as UTF-8 text, or an empty string.
        /// </summary>
        public string LastBody { get; private set; } = String.Empty;

        #endregion

        #region Private-Members

        private readonly int _StatusCode;
        private readonly Dictionary<string, string> _Headers;
        private readonly byte[] _Body;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Answer with a status, headers, and body.
        /// </summary>
        /// <param name="statusCode">HTTP status code.</param>
        /// <param name="headers">Response headers, or null.</param>
        /// <param name="body">Response body, or null for none.</param>
        public FixtureExchangeHandler(int statusCode, Dictionary<string, string>? headers, string? body)
        {
            _StatusCode = statusCode;
            _Headers = headers ?? new Dictionary<string, string>();
            _Body = Encoding.UTF8.GetBytes(body ?? String.Empty);
        }

        /// <summary>
        /// Answer with a recorded exchange.
        /// </summary>
        /// <param name="folder">The fixture folder under <c>sdk/fixtures</c>, for example <c>objects</c>.</param>
        /// <param name="name">The fixture file name.</param>
        /// <returns>The handler.</returns>
        public static FixtureExchangeHandler FromFixture(string folder, string name)
        {
            using (JsonDocument doc = JsonDocument.Parse(FixtureText(folder, name)))
            {
                JsonElement root = doc.RootElement;
                Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (root.TryGetProperty("Headers", out JsonElement h))
                {
                    foreach (JsonProperty header in h.EnumerateObject()) headers[header.Name] = header.Value.GetString() ?? String.Empty;
                }

                string body = String.Empty;
                if (root.TryGetProperty("BodyText", out JsonElement text)) body = text.GetString() ?? String.Empty;
                else if (root.TryGetProperty("Body", out JsonElement json)) body = json.GetRawText();
                return new FixtureExchangeHandler(root.GetProperty("StatusCode").GetInt32(), headers, body);
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The text of a file under <c>sdk/fixtures/{folder}</c>, found by walking up from the test binary.
        /// </summary>
        /// <param name="folder">Fixture folder, for example <c>objects</c> or <c>warden</c>.</param>
        /// <param name="name">File name.</param>
        /// <returns>The file text.</returns>
        /// <exception cref="FileNotFoundException">The fixture was not found.</exception>
        public static string FixtureText(string folder, string name)
        {
            DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                string candidate = Path.Combine(dir.FullName, "sdk", "fixtures", folder, name);
                if (File.Exists(candidate)) return File.ReadAllText(candidate);
                candidate = Path.Combine(dir.FullName, "fixtures", folder, name);
                if (File.Exists(candidate)) return File.ReadAllText(candidate);
                dir = dir.Parent;
            }

            throw new FileNotFoundException("Fixture not found: " + folder + "/" + name);
        }

        #endregion

        #region Protected-Methods

        /// <summary>
        /// Record the request and answer it with the canned exchange.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>The response.</returns>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Count++;
            LastMethod = request.Method.Method;
            LastPathAndQuery = request.RequestUri!.PathAndQuery;
            Dictionary<string, string> sent = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, IEnumerable<string>> header in request.Headers) sent[header.Key] = String.Join(", ", header.Value);
            if (request.Content != null)
            {
                foreach (KeyValuePair<string, IEnumerable<string>> header in request.Content.Headers) sent[header.Key] = String.Join(", ", header.Value);
                LastBody = await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                LastBody = String.Empty;
            }

            LastHeaders = sent;

            HttpResponseMessage response = new HttpResponseMessage((HttpStatusCode)_StatusCode);
            response.RequestMessage = request;
            response.Content = new ByteArrayContent(_Body);
            foreach (KeyValuePair<string, string> header in _Headers)
            {
                if (String.Equals(header.Key, "content-length", StringComparison.OrdinalIgnoreCase)) continue;
                if (!response.Headers.TryAddWithoutValidation(header.Key, header.Value))
                    response.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            return response;
        }

        #endregion
    }
}
