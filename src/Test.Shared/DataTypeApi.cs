namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using Touchstone.Core;

    /// <summary>
    /// Test helpers for the data-type surface (D12, D13) against the shared server of the current target: the
    /// command and transaction routes, envelope reads and writes on the object routes, and direct engine calls
    /// standing in for RESP (P13) until the RESP restructure lands.
    /// </summary>
    public static class DataTypeApi
    {
        #region Public-Members

        /// <summary>
        /// The envelope content type.
        /// </summary>
        public const string EnvelopeType = "application/vnd.pepperx.value+json";

        #endregion

        #region Public-Methods

        /// <summary>
        /// The shared server's REST client for the current target.
        /// </summary>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Client.</returns>
        public static async Task<HttpClient> ClientAsync(CancellationToken ct)
        {
            return (await SharedServer.GetAsync(ct).ConfigureAwait(false)).Client;
        }

        /// <summary>
        /// Create a uniquely named container over REST.
        /// </summary>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Container name.</returns>
        public static async Task<string> NewContainerAsync(CancellationToken ct)
        {
            string name = DbTest.NewContainerName();
            HttpClient client = await ClientAsync(ct).ConfigureAwait(false);
            using (HttpResponseMessage response = await client.PutAsync("/v1.0/containers", new StringContent("{\"Name\":\"" + name + "\"}", Encoding.UTF8, "application/json"), ct).ConfigureAwait(false))
            {
                Check.True(response.IsSuccessStatusCode, "container created: " + (int)response.StatusCode);
            }
            return name;
        }

        /// <summary>
        /// Delete a container and everything in it.
        /// </summary>
        /// <param name="name">Container name.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task DeleteContainerAsync(string name, CancellationToken ct)
        {
            HttpClient client = await ClientAsync(ct).ConfigureAwait(false);
            using (await client.DeleteAsync("/v1.0/containers/" + name + "?force=true", ct).ConfigureAwait(false)) { }
        }

        /// <summary>
        /// POST a JSON body and return the status code and the parsed response.
        /// </summary>
        /// <param name="path">Path and query.</param>
        /// <param name="json">Body.</param>
        /// <param name="expectStatus">Expected status code.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>The response body's root element.</returns>
        public static async Task<JsonElement> PostAsync(string path, string json, int expectStatus, CancellationToken ct)
        {
            HttpClient client = await ClientAsync(ct).ConfigureAwait(false);
            using (HttpResponseMessage response = await client.PostAsync(path, new StringContent(json, Encoding.UTF8, "application/json"), ct).ConfigureAwait(false))
            {
                string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.Equal(expectStatus, (int)response.StatusCode, "status of POST " + path + ": " + text);
                return Parse(text);
            }
        }

        /// <summary>
        /// Run one command over REST <c>/command</c>.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key, or null for a keyless command.</param>
        /// <param name="command">Command name.</param>
        /// <param name="arguments">Remaining arguments.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>The response body ({ "Reply": ... }).</returns>
        public static Task<JsonElement> CommandAsync(string container, string? key, string command, object?[] arguments, CancellationToken ct)
        {
            return CommandAsync(container, key, command, arguments, 200, ct);
        }

        /// <summary>
        /// Run one command over REST <c>/command</c>, expecting a status.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key, or null for a keyless command.</param>
        /// <param name="command">Command name.</param>
        /// <param name="arguments">Remaining arguments.</param>
        /// <param name="expectStatus">Expected status.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>The response body.</returns>
        public static Task<JsonElement> CommandAsync(string container, string? key, string command, object?[] arguments, int expectStatus, CancellationToken ct)
        {
            Dictionary<string, object?> body = new Dictionary<string, object?> { { "Command", command }, { "Arguments", arguments } };
            string path = "/v1.0/containers/" + container + "/command" + (key != null ? "?key=" + Uri.EscapeDataString(key) : String.Empty);
            return PostAsync(path, JsonSerializer.Serialize(body), expectStatus, ct);
        }

        /// <summary>
        /// Run a command and return its reply element.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="command">Command.</param>
        /// <param name="arguments">Arguments.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>The Reply element.</returns>
        public static async Task<JsonElement> ReplyAsync(string container, string? key, string command, object?[] arguments, CancellationToken ct)
        {
            JsonElement body = await CommandAsync(container, key, command, arguments, ct).ConfigureAwait(false);
            return body.GetProperty("Reply");
        }

        /// <summary>
        /// PUT a value envelope at a key.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="envelopeJson">Envelope JSON.</param>
        /// <param name="expectStatus">Expected status.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>The response body.</returns>
        public static async Task<JsonElement> PutEnvelopeAsync(string container, string key, string envelopeJson, int expectStatus, CancellationToken ct)
        {
            HttpClient client = await ClientAsync(ct).ConfigureAwait(false);
            StringContent content = new StringContent(envelopeJson, Encoding.UTF8);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(EnvelopeType);
            using (HttpResponseMessage response = await client.PutAsync("/v1.0/containers/" + container + "/object?key=" + Uri.EscapeDataString(key), content, ct).ConfigureAwait(false))
            {
                string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.Equal(expectStatus, (int)response.StatusCode, "envelope PUT status: " + text);
                return Parse(text);
            }
        }

        /// <summary>
        /// GET an object, returning the response (caller disposes).
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="query">Extra query string (starting with &amp;), or empty.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Response.</returns>
        public static async Task<HttpResponseMessage> GetObjectAsync(string container, string key, string query, CancellationToken ct)
        {
            HttpClient client = await ClientAsync(ct).ConfigureAwait(false);
            return await client.GetAsync("/v1.0/containers/" + container + "/object?key=" + Uri.EscapeDataString(key) + query, ct).ConfigureAwait(false);
        }

        /// <summary>
        /// GET a structured value's envelope, checking the status and content type.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="query">Extra query string, or empty.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>The envelope.</returns>
        public static async Task<JsonElement> ReadEnvelopeAsync(string container, string key, string query, CancellationToken ct)
        {
            using (HttpResponseMessage response = await GetObjectAsync(container, key, query, ct).ConfigureAwait(false))
            {
                string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.Equal(200, (int)response.StatusCode, "envelope GET status: " + text);
                Check.Equal(EnvelopeType, response.Content.Headers.ContentType?.MediaType, "envelope content type");
                return Parse(text);
            }
        }

        /// <summary>
        /// Run a command directly on the engine in a container's context (the RESP path, P13).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <param name="args">Command and arguments.</param>
        /// <returns>Reply.</returns>
        public static async Task<CommandReply> EngineAsync(string container, CancellationToken ct, params object[] args)
        {
            RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
            JsonElement meta;
            using (HttpResponseMessage response = await server.Client.GetAsync("/v1.0/containers/" + container, ct).ConfigureAwait(false))
            {
                meta = Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            }
            int? index = null;
            if (meta.TryGetProperty("RespDatabaseIndex", out JsonElement idx) && idx.ValueKind == JsonValueKind.Number) index = idx.GetInt32();
            DataTypeContext context = new DataTypeContext(new DataTypeContainer(meta.GetProperty("Id").GetString()!, container, index));
            // RESP3 (HELLO 3), the shape the JSON mapping follows.
            context.ReplyProtocol = PepperX.Core.Enums.ReplyProtocolEnum.Resp3;
            List<ReadOnlyMemory<byte>> parts = new List<ReadOnlyMemory<byte>>();
            foreach (object a in args) parts.Add(a is byte[] b ? b : Encoding.UTF8.GetBytes(Convert.ToString(a, System.Globalization.CultureInfo.InvariantCulture)!));
            DataTypeCommand command = DataTypeCommandParser.Parse(parts);
            return await command.ExecuteAsync(server.Server.DataTypes!, context, ct).ConfigureAwait(false);
        }

        /// <summary>
        /// Parse JSON text into a detached root element (an empty object for empty text).
        /// </summary>
        /// <param name="text">JSON text.</param>
        /// <returns>Root element.</returns>
        public static JsonElement Parse(string text)
        {
            if (String.IsNullOrWhiteSpace(text)) text = "{}";
            using (JsonDocument doc = JsonDocument.Parse(text))
            {
                return doc.RootElement.Clone();
            }
        }

        /// <summary>
        /// The <c>Error</c> code of an error body.
        /// </summary>
        /// <param name="body">Body.</param>
        /// <returns>Error code text.</returns>
        public static string ErrorOf(JsonElement body)
        {
            if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("Error", out JsonElement e)) return String.Empty;
            return e.ValueKind == JsonValueKind.String ? e.GetString()! : e.ToString();
        }

        /// <summary>
        /// The <c>Message</c> of an error body.
        /// </summary>
        /// <param name="body">Body.</param>
        /// <returns>Message.</returns>
        public static string MessageOf(JsonElement body)
        {
            if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("Message", out JsonElement e)) return String.Empty;
            return e.GetString() ?? String.Empty;
        }

        #endregion
    }
}
