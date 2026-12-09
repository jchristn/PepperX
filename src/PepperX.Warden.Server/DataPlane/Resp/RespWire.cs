namespace PepperX.Warden.Server.DataPlane.Resp
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Writes the RESP frames Warden produces itself: replies it rebuilds after a rewrite (pub/sub pushes and
    /// <c>PUBSUB</c> replies), and its own answers. RESP3 kinds are written as RESP2 equivalents on a RESP2 connection,
    /// as Redis does: a push or set becomes an array, a map a flat array, a verbatim string a bulk string, a null
    /// <c>$-1</c> (or <c>*-1</c>). Stateless and thread-safe.
    /// </summary>
    public static class RespWire
    {
        /// <summary>
        /// Write a reply.
        /// </summary>
        /// <param name="output">Destination.</param>
        /// <param name="reply">Reply.</param>
        /// <param name="resp3">Whether the connection speaks RESP3.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static void Write(RespOutputBuffer output, CommandReply reply, bool resp3)
        {
            ArgumentNullException.ThrowIfNull(output);
            ArgumentNullException.ThrowIfNull(reply);
            switch (reply.Kind)
            {
                case CommandReplyKindEnum.SimpleString:
                    output.Append("+"u8);
                    output.Append(reply.Bytes ?? Array.Empty<byte>());
                    output.AppendCrlf();
                    return;
                case CommandReplyKindEnum.Error:
                    output.Append("-"u8);
                    output.Append(reply.Bytes ?? Array.Empty<byte>());
                    output.AppendCrlf();
                    return;
                case CommandReplyKindEnum.BulkString:
                    output.AppendBulk(reply.Bytes ?? Array.Empty<byte>());
                    return;
                case CommandReplyKindEnum.Integer:
                    output.AppendHeader((byte)':', reply.Integer);
                    return;
                case CommandReplyKindEnum.Null:
                    if (resp3) output.Append("_\r\n"u8);
                    else if (reply.NullIsArray) output.Append("*-1\r\n"u8);
                    else output.Append("$-1\r\n"u8);
                    return;
                case CommandReplyKindEnum.Boolean:
                    if (resp3) output.Append(reply.Boolean ? "#t\r\n"u8 : "#f\r\n"u8);
                    else output.Append(reply.Boolean ? ":1\r\n"u8 : ":0\r\n"u8);
                    return;
                case CommandReplyKindEnum.Double:
                    string number = reply.Double.ToString("R", CultureInfo.InvariantCulture);
                    if (resp3) output.AppendLine((byte)',', number);
                    else output.AppendBulk(number);
                    return;
                case CommandReplyKindEnum.BigNumber:
                    if (resp3)
                    {
                        output.Append("("u8);
                        output.Append(reply.Bytes ?? Array.Empty<byte>());
                        output.AppendCrlf();
                    }
                    else
                    {
                        output.AppendBulk(reply.Bytes ?? Array.Empty<byte>());
                    }

                    return;
                case CommandReplyKindEnum.Verbatim:
                    WriteVerbatim(output, reply.VerbatimFormat ?? "txt", reply.Bytes ?? Array.Empty<byte>(), resp3);
                    return;
                case CommandReplyKindEnum.Map:
                    IReadOnlyList<KeyValuePair<CommandReply, CommandReply>> entries = reply.Entries ?? Array.Empty<KeyValuePair<CommandReply, CommandReply>>();
                    if (resp3) output.AppendHeader((byte)'%', entries.Count);
                    else output.AppendHeader((byte)'*', entries.Count * 2L);
                    foreach (KeyValuePair<CommandReply, CommandReply> entry in entries)
                    {
                        Write(output, entry.Key, resp3);
                        Write(output, entry.Value, resp3);
                    }

                    return;
                default:
                    IReadOnlyList<CommandReply> items = reply.Items ?? Array.Empty<CommandReply>();
                    byte type = (byte)'*';
                    if (resp3 && reply.Kind == CommandReplyKindEnum.Push) type = (byte)'>';
                    else if (resp3 && reply.Kind == CommandReplyKindEnum.Set) type = (byte)'~';
                    output.AppendHeader(type, items.Count);
                    foreach (CommandReply item in items) Write(output, item, resp3);
                    return;
            }
        }

        /// <summary>
        /// Write a verbatim string (RESP3 <c>=</c>) or, on RESP2, a bulk string with the same text.
        /// </summary>
        /// <param name="output">Destination.</param>
        /// <param name="format">Three-letter format, such as <c>txt</c>.</param>
        /// <param name="text">Text bytes.</param>
        /// <param name="resp3">Whether the connection speaks RESP3.</param>
        public static void WriteVerbatim(RespOutputBuffer output, string format, ReadOnlySpan<byte> text, bool resp3)
        {
            ArgumentNullException.ThrowIfNull(output);
            if (!resp3)
            {
                output.AppendBulk(text);
                return;
            }

            byte[] head = Encoding.ASCII.GetBytes(format + ":");
            output.AppendHeader((byte)'=', head.Length + text.Length);
            output.Append(head);
            output.Append(text);
            output.AppendCrlf();
        }

        /// <summary>
        /// Write a command as an array of bulk strings.
        /// </summary>
        /// <param name="output">Destination.</param>
        /// <param name="parts">Command and arguments.</param>
        public static void WriteCommand(RespOutputBuffer output, IReadOnlyList<byte[]> parts)
        {
            ArgumentNullException.ThrowIfNull(output);
            ArgumentNullException.ThrowIfNull(parts);
            output.AppendHeader((byte)'*', parts.Count);
            foreach (byte[] part in parts) output.AppendBulk(part);
        }

        /// <summary>
        /// Render one error line (<c>-text\r\n</c>) to a new array, CR and LF replaced by spaces.
        /// </summary>
        /// <param name="text">Error text including its code, such as <c>NOPERM ...</c>.</param>
        /// <returns>Wire bytes.</returns>
        public static byte[] Error(string text)
        {
            RespOutputBuffer buffer = new RespOutputBuffer();
            buffer.AppendLine((byte)'-', text);
            return buffer.Memory.ToArray();
        }
    }
}
