namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;
    using System.Text.Json;

    /// <summary>
    /// One answer of a node to <see cref="NfsNodeClient"/>: the status, the body, and the error fields of a refusal.
    /// </summary>
    public sealed class NodeAnswer
    {
        /// <summary>
        /// HTTP status; 0 when no node answered.
        /// </summary>
        public int Status { get; set; } = 0;

        /// <summary>
        /// Body bytes, or null.
        /// </summary>
        public byte[]? Bytes { get; set; } = null;

        /// <summary>
        /// The error code of a refusal (<c>StaleObject</c>, <c>AlreadyExists</c>), or null.
        /// </summary>
        public string? Error { get; set; } = null;

        /// <summary>
        /// The message of a refusal, or why no node answered.
        /// </summary>
        public string? Message { get; set; } = null;

        /// <summary>
        /// Whether the refusal carried a context object.
        /// </summary>
        public bool HasContext { get; set; } = false;

        /// <summary>
        /// Whether a refused key had a part that is too long.
        /// </summary>
        public bool LongName { get; set; } = false;

        /// <summary>
        /// The <c>x-pepperx-eof</c> header, or null.
        /// </summary>
        public string? Eof { get; set; } = null;

        /// <summary>
        /// Build from a response.
        /// </summary>
        /// <param name="status">Status.</param>
        /// <param name="bytes">Body.</param>
        /// <param name="raw">The body is data, not JSON.</param>
        /// <returns>The answer. Never null.</returns>
        public static NodeAnswer From(int status, byte[]? bytes, bool raw)
        {
            NodeAnswer answer = new NodeAnswer { Status = status, Bytes = bytes };
            if (raw || status < 400 || bytes == null || bytes.Length == 0) return answer;
            try
            {
                using (JsonDocument document = JsonDocument.Parse(bytes))
                {
                    JsonElement root = document.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) return answer;
                    JsonElement value;
                    if (root.TryGetProperty("Error", out value) && value.ValueKind == JsonValueKind.String) answer.Error = value.GetString();
                    if (root.TryGetProperty("Message", out value) && value.ValueKind == JsonValueKind.String) answer.Message = value.GetString();
                    if (root.TryGetProperty("Context", out value) && value.ValueKind == JsonValueKind.Object)
                    {
                        answer.HasContext = true;
                        JsonElement reason;
                        if (value.TryGetProperty("Reason", out reason) && reason.ValueKind == JsonValueKind.String) answer.LongName = String.Equals(reason.GetString(), "LongPart", StringComparison.OrdinalIgnoreCase);
                    }
                }
            }
            catch (JsonException)
            {
            }

            return answer;
        }
    }
}
