namespace PepperX.Warden.Server.DataPlane.McpTcp
{
    using System;
    using System.Globalization;
    using System.Text;

    /// <summary>
    /// Writes JSON-RPC messages in an MCP over TCP framing (W13.1). Stateless and thread-safe.
    /// </summary>
    public static class McpTcpFraming
    {
        /// <summary>
        /// Frame one message.
        /// </summary>
        /// <param name="json">The message, serialized without line breaks.</param>
        /// <param name="framing">Framing; <see cref="McpTcpFramingEnum.Unknown"/> uses Content-Length.</param>
        /// <returns>The bytes to write. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="json"/> is null.</exception>
        public static byte[] Encode(string json, McpTcpFramingEnum framing)
        {
            ArgumentNullException.ThrowIfNull(json);
            byte[] body = Encoding.UTF8.GetBytes(json);
            if (framing == McpTcpFramingEnum.Newline)
            {
                byte[] line = new byte[body.Length + 1];
                Buffer.BlockCopy(body, 0, line, 0, body.Length);
                line[body.Length] = (byte)'\n';
                return line;
            }

            byte[] header = Encoding.ASCII.GetBytes("Content-Length: " + body.Length.ToString(CultureInfo.InvariantCulture) + "\r\n\r\n");
            byte[] frame = new byte[header.Length + body.Length];
            Buffer.BlockCopy(header, 0, frame, 0, header.Length);
            Buffer.BlockCopy(body, 0, frame, header.Length, body.Length);
            return frame;
        }
    }
}
