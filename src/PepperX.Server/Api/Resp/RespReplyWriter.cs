namespace PepperX.Server.Api.Resp
{
    using System;
    using System.Buffers;
    using System.Buffers.Text;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Writes a <see cref="CommandReply"/> as RESP2 or RESP3 wire bytes. RESP3 kinds are downgraded for RESP2
    /// exactly as Redis's networking layer does it: a map becomes a flat array of key and value pairs, a set or a
    /// push becomes an array, a double becomes a bulk string in Redis's formatting, a boolean becomes the integer
    /// 1 or 0, a big number and a verbatim string become bulk strings, and a null becomes <c>$-1</c> (or
    /// <c>*-1</c> for a null array).
    /// </summary>
    public static class RespReplyWriter
    {
        #region Private-Members

        private static readonly byte[] _Crlf = new byte[] { 13, 10 };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Render a reply to a new byte array.
        /// </summary>
        /// <param name="reply">Reply.</param>
        /// <param name="resp3">Whether the connection speaks RESP3.</param>
        /// <returns>Wire bytes.</returns>
        public static byte[] ToBytes(CommandReply reply, bool resp3)
        {
            if (reply == null) throw new ArgumentNullException(nameof(reply));
            ArrayBufferWriter<byte> buffer = new ArrayBufferWriter<byte>(64);
            Write(buffer, reply, resp3);
            return buffer.WrittenSpan.ToArray();
        }

        /// <summary>
        /// Render a reply into a buffer.
        /// </summary>
        /// <param name="buffer">Destination.</param>
        /// <param name="reply">Reply.</param>
        /// <param name="resp3">Whether the connection speaks RESP3.</param>
        public static void Write(IBufferWriter<byte> buffer, CommandReply reply, bool resp3)
        {
            if (buffer == null) throw new ArgumentNullException(nameof(buffer));
            if (reply == null) throw new ArgumentNullException(nameof(reply));

            switch (reply.Kind)
            {
                case CommandReplyKindEnum.SimpleString:
                    Line(buffer, (byte)'+', reply.Bytes!);
                    return;
                case CommandReplyKindEnum.Error:
                    Line(buffer, (byte)'-', reply.Bytes!);
                    return;
                case CommandReplyKindEnum.BulkString:
                    Bulk(buffer, (byte)'$', reply.Bytes!);
                    return;
                case CommandReplyKindEnum.Integer:
                    Header(buffer, (byte)':', reply.Integer);
                    return;
                case CommandReplyKindEnum.Double:
                    byte[] digits = System.Text.Encoding.ASCII.GetBytes(RedisDouble.Format(reply.Double));
                    if (resp3) Line(buffer, (byte)',', digits);
                    else Bulk(buffer, (byte)'$', digits);
                    return;
                case CommandReplyKindEnum.Null:
                    if (resp3) Raw(buffer, "_\r\n"u8);
                    else if (reply.NullIsArray) Raw(buffer, "*-1\r\n"u8);
                    else Raw(buffer, "$-1\r\n"u8);
                    return;
                case CommandReplyKindEnum.Boolean:
                    if (resp3) Raw(buffer, reply.Boolean ? "#t\r\n"u8 : "#f\r\n"u8);
                    else Raw(buffer, reply.Boolean ? ":1\r\n"u8 : ":0\r\n"u8);
                    return;
                case CommandReplyKindEnum.BigNumber:
                    if (resp3) Line(buffer, (byte)'(', reply.Bytes!);
                    else Bulk(buffer, (byte)'$', reply.Bytes!);
                    return;
                case CommandReplyKindEnum.Verbatim:
                    if (resp3)
                    {
                        byte[] format = System.Text.Encoding.ASCII.GetBytes(reply.VerbatimFormat + ":");
                        Header(buffer, (byte)'=', format.Length + reply.Bytes!.Length);
                        Raw(buffer, format);
                        Raw(buffer, reply.Bytes);
                        Raw(buffer, _Crlf);
                    }
                    else
                    {
                        Bulk(buffer, (byte)'$', reply.Bytes!);
                    }
                    return;
                case CommandReplyKindEnum.Array:
                case CommandReplyKindEnum.Set:
                case CommandReplyKindEnum.Push:
                    byte head = (byte)'*';
                    if (resp3 && reply.Kind == CommandReplyKindEnum.Set) head = (byte)'~';
                    if (resp3 && reply.Kind == CommandReplyKindEnum.Push) head = (byte)'>';
                    IReadOnlyList<CommandReply> items = reply.Items!;
                    Header(buffer, head, items.Count);
                    for (int i = 0; i < items.Count; i++) Write(buffer, items[i], resp3);
                    return;
                case CommandReplyKindEnum.Map:
                    IReadOnlyList<KeyValuePair<CommandReply, CommandReply>> entries = reply.Entries!;
                    if (resp3) Header(buffer, (byte)'%', entries.Count);
                    else Header(buffer, (byte)'*', entries.Count * 2L);
                    for (int i = 0; i < entries.Count; i++)
                    {
                        Write(buffer, entries[i].Key, resp3);
                        Write(buffer, entries[i].Value, resp3);
                    }
                    return;
                default:
                    throw new InvalidOperationException("Unknown reply kind " + reply.Kind + ".");
            }
        }

        #endregion

        #region Private-Methods

        private static void Raw(IBufferWriter<byte> buffer, ReadOnlySpan<byte> bytes)
        {
            Span<byte> span = buffer.GetSpan(bytes.Length);
            bytes.CopyTo(span);
            buffer.Advance(bytes.Length);
        }

        /// <summary>
        /// Write only the header of a bulk string (<c>$length\r\n</c>), for a payload the caller sends itself.
        /// </summary>
        /// <param name="buffer">Destination.</param>
        /// <param name="length">Payload length.</param>
        public static void BulkHeader(IBufferWriter<byte> buffer, long length)
        {
            Header(buffer, (byte)'$', length);
        }

        private static void Header(IBufferWriter<byte> buffer, byte type, long value)
        {
            Span<byte> span = buffer.GetSpan(24);
            span[0] = type;
            int written;
            Utf8Formatter.TryFormat(value, span.Slice(1), out written);
            span[1 + written] = 13;
            span[2 + written] = 10;
            buffer.Advance(3 + written);
        }

        private static void Line(IBufferWriter<byte> buffer, byte type, byte[] text)
        {
            Span<byte> span = buffer.GetSpan(text.Length + 3);
            span[0] = type;
            text.CopyTo(span.Slice(1));
            span[1 + text.Length] = 13;
            span[2 + text.Length] = 10;
            buffer.Advance(text.Length + 3);
        }

        private static void Bulk(IBufferWriter<byte> buffer, byte type, byte[] payload)
        {
            Header(buffer, type, payload.Length);
            Raw(buffer, payload);
            Raw(buffer, _Crlf);
        }

        #endregion
    }
}
