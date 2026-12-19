namespace PepperX.Server.Api.Resp
{
    using System;
    using System.Buffers;
    using System.Buffers.Text;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Resp;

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
        // A longer payload goes in pieces, so that a buffer that is sent when it is full stays small.
        private const int _PieceBytes = 64 * 1024;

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

            CommandReplyKindEnum kind = RespReplyShape.WireKind(reply, resp3);
            switch (kind)
            {
                case CommandReplyKindEnum.SimpleString:
                    Line(buffer, (byte)'+', reply.Bytes!);
                    return;
                case CommandReplyKindEnum.Error:
                    Line(buffer, (byte)'-', reply.Bytes!);
                    return;
                case CommandReplyKindEnum.BulkString:
                    Bulk(buffer, (byte)'$', RespReplyShape.Text(reply));
                    return;
                case CommandReplyKindEnum.Integer:
                    Header(buffer, (byte)':', reply.AsInteger());
                    return;
                case CommandReplyKindEnum.Double:
                    Line(buffer, (byte)',', RespReplyShape.Text(reply));
                    return;
                case CommandReplyKindEnum.Null:
                    if (resp3) Raw(buffer, "_\r\n"u8);
                    else if (reply.NullIsArray) Raw(buffer, "*-1\r\n"u8);
                    else Raw(buffer, "$-1\r\n"u8);
                    return;
                case CommandReplyKindEnum.Boolean:
                    Raw(buffer, reply.Boolean ? "#t\r\n"u8 : "#f\r\n"u8);
                    return;
                case CommandReplyKindEnum.BigNumber:
                    Line(buffer, (byte)'(', reply.Bytes!);
                    return;
                case CommandReplyKindEnum.Verbatim:
                    byte[] format = System.Text.Encoding.ASCII.GetBytes(reply.VerbatimFormat + ":");
                    Header(buffer, (byte)'=', format.Length + reply.Bytes!.Length);
                    Raw(buffer, format);
                    Raw(buffer, reply.Bytes);
                    Raw(buffer, _Crlf);
                    return;
                case CommandReplyKindEnum.Array when reply.Kind == CommandReplyKindEnum.Map:
                    Header(buffer, (byte)'*', reply.Entries!.Count * 2L);
                    WriteEntries(buffer, reply.Entries!, resp3);
                    return;
                case CommandReplyKindEnum.Map:
                    Header(buffer, (byte)'%', reply.Entries!.Count);
                    WriteEntries(buffer, reply.Entries!, resp3);
                    return;
                case CommandReplyKindEnum.Array:
                case CommandReplyKindEnum.Set:
                case CommandReplyKindEnum.Push:
                    byte head = (byte)'*';
                    if (kind == CommandReplyKindEnum.Set) head = (byte)'~';
                    if (kind == CommandReplyKindEnum.Push) head = (byte)'>';
                    IReadOnlyList<CommandReply> items = reply.Items!;
                    Header(buffer, head, items.Count);
                    for (int i = 0; i < items.Count; i++) Write(buffer, items[i], resp3);
                    return;
                default:
                    throw new InvalidOperationException("Unknown reply kind " + reply.Kind + ".");
            }
        }

        #endregion

        #region Private-Methods

        private static void WriteEntries(IBufferWriter<byte> buffer, IReadOnlyList<KeyValuePair<CommandReply, CommandReply>> entries, bool resp3)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                Write(buffer, entries[i].Key, resp3);
                Write(buffer, entries[i].Value, resp3);
            }
        }

        private static void Raw(IBufferWriter<byte> buffer, ReadOnlySpan<byte> bytes)
        {
            while (bytes.Length > _PieceBytes)
            {
                bytes.Slice(0, _PieceBytes).CopyTo(buffer.GetSpan(_PieceBytes));
                buffer.Advance(_PieceBytes);
                bytes = bytes.Slice(_PieceBytes);
            }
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
            if (payload.Length > _PieceBytes)
            {
                Header(buffer, type, payload.Length);
                Raw(buffer, payload);
                Raw(buffer, _Crlf);
                return;
            }
            // Most replies are lists of short strings: ask the buffer once for each.
            Span<byte> span = buffer.GetSpan(payload.Length + 26);
            span[0] = type;
            int written;
            Utf8Formatter.TryFormat(payload.Length, span.Slice(1), out written);
            int at = 1 + written;
            span[at] = 13;
            span[at + 1] = 10;
            payload.CopyTo(span.Slice(at + 2));
            at += 2 + payload.Length;
            span[at] = 13;
            span[at + 1] = 10;
            buffer.Advance(at + 2);
        }

        #endregion
    }
}
