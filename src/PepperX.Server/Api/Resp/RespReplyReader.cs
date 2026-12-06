namespace PepperX.Server.Api.Resp
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// Parses RESP2 or RESP3 wire bytes into a <see cref="CommandReply"/> tree. Used to load the command metadata
    /// captured from the reference Redis (<c>tests/resp/capture_command_table.py</c>), so <c>COMMAND INFO</c> and
    /// <c>COMMAND DOCS</c> keep every RESP3 type Redis sent and downgrade for RESP2 the way Redis does.
    /// </summary>
    public static class RespReplyReader
    {
        #region Public-Methods

        /// <summary>
        /// Parse one complete reply.
        /// </summary>
        /// <param name="wire">Wire bytes.</param>
        /// <returns>Reply.</returns>
        /// <exception cref="FormatException">The bytes are not one well-formed reply.</exception>
        public static CommandReply Parse(byte[] wire)
        {
            if (wire == null) throw new ArgumentNullException(nameof(wire));
            int position = 0;
            CommandReply reply = Read(wire, ref position);
            if (position != wire.Length) throw new FormatException("Trailing bytes after the reply at offset " + position + ".");
            return reply;
        }

        #endregion

        #region Private-Methods

        private static CommandReply Read(byte[] wire, ref int position)
        {
            if (position >= wire.Length) throw new FormatException("Truncated reply.");
            byte type = wire[position];
            string line = ReadLine(wire, ref position);
            switch (type)
            {
                case (byte)'+':
                    return CommandReply.Simple(line);
                case (byte)'-':
                    return CommandReply.Error(line);
                case (byte)':':
                    return CommandReply.Int(Int64.Parse(line, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture));
                case (byte)',':
                    return CommandReply.Dbl(ParseDouble(line));
                case (byte)'#':
                    return CommandReply.Bool(line == "t");
                case (byte)'_':
                    return CommandReply.Nil;
                case (byte)'(':
                    return CommandReply.BigNumber(line);
                case (byte)'$':
                case (byte)'=':
                {
                    int length = Int32.Parse(line, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
                    if (length < 0) return CommandReply.Nil;
                    byte[] payload = new byte[length];
                    Buffer.BlockCopy(wire, position, payload, 0, length);
                    position += length + 2;
                    if (type == (byte)'=') return CommandReply.Verbatim(Encoding.ASCII.GetString(payload, 0, 3), Encoding.UTF8.GetString(payload, 4, payload.Length - 4));
                    return CommandReply.Bulk(payload);
                }
                case (byte)'*':
                case (byte)'~':
                case (byte)'>':
                {
                    int count = Int32.Parse(line, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
                    if (count < 0) return CommandReply.NilArray;
                    List<CommandReply> items = new List<CommandReply>(count);
                    for (int i = 0; i < count; i++) items.Add(Read(wire, ref position));
                    if (type == (byte)'~') return CommandReply.SetOf(items);
                    if (type == (byte)'>') return CommandReply.PushOf(items);
                    return CommandReply.Arr(items);
                }
                case (byte)'%':
                {
                    int count = Int32.Parse(line, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
                    List<KeyValuePair<CommandReply, CommandReply>> entries = new List<KeyValuePair<CommandReply, CommandReply>>(count);
                    for (int i = 0; i < count; i++)
                    {
                        CommandReply key = Read(wire, ref position);
                        CommandReply value = Read(wire, ref position);
                        entries.Add(new KeyValuePair<CommandReply, CommandReply>(key, value));
                    }
                    return CommandReply.MapOf(entries);
                }
                default:
                    throw new FormatException("Unknown reply type '" + (char)type + "' at offset " + position + ".");
            }
        }

        private static string ReadLine(byte[] wire, ref int position)
        {
            int start = position + 1;
            int end = start;
            while (end + 1 < wire.Length && !(wire[end] == 13 && wire[end + 1] == 10)) end++;
            if (end + 1 >= wire.Length) throw new FormatException("Unterminated line at offset " + position + ".");
            position = end + 2;
            return Encoding.UTF8.GetString(wire, start, end - start);
        }

        private static double ParseDouble(string text)
        {
            if (text == "inf") return Double.PositiveInfinity;
            if (text == "-inf") return Double.NegativeInfinity;
            if (text == "nan") return Double.NaN;
            return Double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        #endregion
    }
}
