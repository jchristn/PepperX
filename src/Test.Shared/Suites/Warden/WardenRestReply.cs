namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Text.Json;

    /// <summary>
    /// One response from Warden's REST port in the W8 end-to-end suite.
    /// </summary>
    public sealed class WardenRestReply
    {
        /// <summary>
        /// HTTP status.
        /// </summary>
        public int Status { get; set; } = 0;

        /// <summary>
        /// Body as text.
        /// </summary>
        public string Body { get; set; } = String.Empty;

        /// <summary>
        /// Body as bytes.
        /// </summary>
        public byte[] Bytes { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Every response and content header, one <c>name: value</c> per line.
        /// </summary>
        public string Headers { get; set; } = String.Empty;

        /// <summary>
        /// Parse the body as JSON.
        /// </summary>
        /// <returns>The document; dispose it.</returns>
        public JsonDocument Json()
        {
            return JsonDocument.Parse(Body);
        }

        /// <summary>
        /// A short description for assertion messages.
        /// </summary>
        /// <returns>Status and the start of the body.</returns>
        public override string ToString()
        {
            return Status + " " + (Body.Length > 400 ? Body.Substring(0, 400) + "..." : Body);
        }
    }
}
