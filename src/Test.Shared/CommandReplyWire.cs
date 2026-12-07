namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Renders a <see cref="CommandReply"/> as the exact RESP2 or RESP3 wire text Redis would send, in the same
    /// form <see cref="RawResp"/> returns (bulk payloads as Latin-1, so every byte survives), so tests compare a
    /// reply mapper's output with the reference Redis byte for byte. A test stand-in for the Server's
    /// <c>RespReplyWriter</c> (M9), following the same downgrade rules.
    /// </summary>
    public static class CommandReplyWire
    {
        /// <summary>
        /// Render a reply.
        /// </summary>
        /// <param name="reply">Reply.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Wire text.</returns>
        public static string Render(CommandReply reply, ReplyProtocolEnum protocol)
        {
            StringBuilder sb = new StringBuilder();
            Write(sb, reply, protocol == ReplyProtocolEnum.Resp3);
            return sb.ToString();
        }

        /// <summary>
        /// Render a reply as escaped single-line text for messages (CR and LF shown as \r and \n).
        /// </summary>
        /// <param name="wire">Wire text.</param>
        /// <returns>Escaped text.</returns>
        public static string Escape(string wire)
        {
            return wire.Replace("\r", "\\r").Replace("\n", "\\n");
        }

        private static void Write(StringBuilder sb, CommandReply r, bool resp3)
        {
            switch (r.Kind)
            {
                case CommandReplyKindEnum.SimpleString:
                    sb.Append('+').Append(Latin(r.Bytes!)).Append("\r\n");
                    return;
                case CommandReplyKindEnum.Error:
                    sb.Append('-').Append(Latin(r.Bytes!)).Append("\r\n");
                    return;
                case CommandReplyKindEnum.BulkString:
                    Bulk(sb, r.Bytes!);
                    return;
                case CommandReplyKindEnum.Integer:
                    sb.Append(':').Append(r.Integer.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
                    return;
                case CommandReplyKindEnum.Double:
                    if (resp3) sb.Append(',').Append(RedisDouble.Format(r.Double)).Append("\r\n");
                    else Bulk(sb, Encoding.ASCII.GetBytes(RedisDouble.Format(r.Double)));
                    return;
                case CommandReplyKindEnum.Null:
                    if (resp3) sb.Append("_\r\n");
                    else sb.Append(r.NullIsArray ? "*-1\r\n" : "$-1\r\n");
                    return;
                case CommandReplyKindEnum.Boolean:
                    if (resp3) sb.Append(r.Boolean ? "#t\r\n" : "#f\r\n");
                    else sb.Append(r.Boolean ? ":1\r\n" : ":0\r\n");
                    return;
                case CommandReplyKindEnum.BigNumber:
                    if (resp3) sb.Append('(').Append(Latin(r.Bytes!)).Append("\r\n");
                    else Bulk(sb, r.Bytes!);
                    return;
                case CommandReplyKindEnum.Verbatim:
                    if (resp3)
                    {
                        byte[] payload = Encoding.ASCII.GetBytes(r.VerbatimFormat + ":");
                        byte[] all = new byte[payload.Length + r.Bytes!.Length];
                        Buffer.BlockCopy(payload, 0, all, 0, payload.Length);
                        Buffer.BlockCopy(r.Bytes, 0, all, payload.Length, r.Bytes.Length);
                        sb.Append('=').Append(all.Length.ToString(CultureInfo.InvariantCulture)).Append("\r\n").Append(Latin(all)).Append("\r\n");
                    }
                    else
                    {
                        Bulk(sb, r.Bytes!);
                    }
                    return;
                case CommandReplyKindEnum.Array:
                case CommandReplyKindEnum.Set:
                case CommandReplyKindEnum.Push:
                    char head = '*';
                    if (resp3 && r.Kind == CommandReplyKindEnum.Set) head = '~';
                    if (resp3 && r.Kind == CommandReplyKindEnum.Push) head = '>';
                    sb.Append(head).Append(r.Items!.Count.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
                    foreach (CommandReply item in r.Items) Write(sb, item, resp3);
                    return;
                case CommandReplyKindEnum.Map:
                    IReadOnlyList<KeyValuePair<CommandReply, CommandReply>> entries = r.Entries!;
                    if (resp3) sb.Append('%').Append(entries.Count.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
                    else sb.Append('*').Append((entries.Count * 2).ToString(CultureInfo.InvariantCulture)).Append("\r\n");
                    foreach (KeyValuePair<CommandReply, CommandReply> e in entries)
                    {
                        Write(sb, e.Key, resp3);
                        Write(sb, e.Value, resp3);
                    }
                    return;
                default:
                    throw new InvalidOperationException("Unknown reply kind " + r.Kind);
            }
        }

        private static void Bulk(StringBuilder sb, byte[] bytes)
        {
            sb.Append('$').Append(bytes.Length.ToString(CultureInfo.InvariantCulture)).Append("\r\n").Append(Latin(bytes)).Append("\r\n");
        }

        private static string Latin(byte[] bytes)
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }
}
