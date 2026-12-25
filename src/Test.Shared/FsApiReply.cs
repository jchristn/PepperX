namespace Test.Shared
{
    using System;
    using System.Net.Http;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A filesystem API answer: the status, the body text, and the body parsed as JSON when it is JSON.
    /// </summary>
    public sealed class FsApiReply
    {
        #region Public-Members

        /// <summary>
        /// HTTP status.
        /// </summary>
        public int Status { get; set; } = 0;

        /// <summary>
        /// Body text.
        /// </summary>
        public string Body { get; set; } = String.Empty;

        /// <summary>
        /// Body as JSON; an undefined element when the body is not JSON.
        /// </summary>
        public JsonElement Json { get; set; }

        /// <summary>
        /// The response.
        /// </summary>
        public HttpResponseMessage? Response { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FsApiReply()
        {
        }

        /// <summary>
        /// Read a response.
        /// </summary>
        /// <param name="response">Response.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Reply.</returns>
        public static async Task<FsApiReply> FromAsync(HttpResponseMessage response, CancellationToken token)
        {
            FsApiReply reply = new FsApiReply { Status = (int)response.StatusCode, Response = response };
            reply.Body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            if (reply.Body.Length > 0 && (reply.Body[0] == '{' || reply.Body[0] == '['))
            {
                using (JsonDocument doc = JsonDocument.Parse(reply.Body)) reply.Json = doc.RootElement.Clone();
            }
            return reply;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Require a status.
        /// </summary>
        /// <param name="status">Expected status.</param>
        /// <param name="what">What was asked, for the message.</param>
        /// <returns>This reply.</returns>
        public FsApiReply Expect(int status, string what)
        {
            if (Status != status) throw new InvalidOperationException(what + ": expected " + status + ", got " + Status + ": " + Body);
            return this;
        }

        /// <summary>
        /// Require an error status and code.
        /// </summary>
        /// <param name="status">Expected status.</param>
        /// <param name="error">Expected error code.</param>
        /// <param name="what">What was asked, for the message.</param>
        /// <returns>This reply.</returns>
        public FsApiReply ExpectError(int status, string error, string what)
        {
            Expect(status, what);
            string actual = Json.ValueKind == JsonValueKind.Object && Json.TryGetProperty("Error", out JsonElement e) ? e.ToString() : String.Empty;
            if (!String.Equals(actual, error, StringComparison.Ordinal)) throw new InvalidOperationException(what + ": expected error " + error + ", got " + actual + ": " + Body);
            return this;
        }

        /// <summary>
        /// A string property of the body.
        /// </summary>
        /// <param name="name">Property.</param>
        /// <returns>Value, or null.</returns>
        public string? Str(string name)
        {
            if (Json.ValueKind != JsonValueKind.Object || !Json.TryGetProperty(name, out JsonElement e) || e.ValueKind == JsonValueKind.Null) return null;
            return e.ToString();
        }

        /// <summary>
        /// A whole-number property of the body.
        /// </summary>
        /// <param name="name">Property.</param>
        /// <returns>Value.</returns>
        public long Long(string name)
        {
            return Json.GetProperty(name).GetInt64();
        }

        #endregion
    }
}
