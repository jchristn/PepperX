namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;

    /// <summary>
    /// One reply parsed from the raw wire text <see cref="RawResp"/> returns: its type character, its header line,
    /// its scalar text, its children (for aggregates), and the exact wire text it came from. Used to compare replies
    /// structurally (unordered, or with numeric tolerance) where byte equality is too strict.
    /// </summary>
    public sealed class RespWireNode
    {
        #region Public-Members

        /// <summary>
        /// The RESP type character (<c>+</c>, <c>-</c>, <c>:</c>, <c>$</c>, <c>*</c>, <c>%</c>, <c>~</c>, <c>,</c>, ...).
        /// </summary>
        public char Type { get; }

        /// <summary>
        /// The scalar value: the line after the type for simple types, the payload for bulk types, empty for aggregates.
        /// </summary>
        public string Text { get; }

        /// <summary>
        /// Children of an aggregate, in wire order (map entries flattened as key, value, key, value).
        /// </summary>
        public IReadOnlyList<RespWireNode> Children { get; }

        /// <summary>
        /// The node's exact wire text.
        /// </summary>
        public string Wire { get; }

        /// <summary>
        /// True for arrays, sets, maps, pushes, and attributes.
        /// </summary>
        public bool IsAggregate => Type == '*' || Type == '~' || Type == '%' || Type == '>' || Type == '|';

        #endregion

        #region Constructors-and-Factories

        private RespWireNode(char type, string text, IReadOnlyList<RespWireNode> children, string wire)
        {
            Type = type;
            Text = text;
            Children = children;
            Wire = wire;
        }

        /// <summary>
        /// Parse one complete reply.
        /// </summary>
        /// <param name="wire">Wire text, as <see cref="RawResp.CommandAsync(string[])"/> returns it.</param>
        /// <returns>The parsed node.</returns>
        public static RespWireNode Parse(string wire)
        {
            if (wire == null) throw new ArgumentNullException(nameof(wire));
            int pos = 0;
            return ParseAt(wire, ref pos);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The scalar as a double, when it is an integer, a double, or a bulk string holding a number.
        /// </summary>
        /// <param name="value">The number.</param>
        /// <returns>True when the scalar is numeric.</returns>
        public bool TryNumber(out double value)
        {
            value = 0;
            if (IsAggregate || Type == '-' || Type == '!' || Type == '_') return false;
            if (Type == '$' && Text.Length == 0) return false;
            return Double.TryParse(Text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        #endregion

        #region Private-Methods

        private static RespWireNode ParseAt(string wire, ref int pos)
        {
            int start = pos;
            int eol = wire.IndexOf("\r\n", pos, StringComparison.Ordinal);
            if (eol < 0) throw new FormatException("truncated reply at " + pos);
            char type = wire[pos];
            string line = wire.Substring(pos + 1, eol - pos - 1);
            pos = eol + 2;
            switch (type)
            {
                case '$':
                case '=':
                case '!':
                {
                    int len = Int32.Parse(line, CultureInfo.InvariantCulture);
                    if (len < 0) return new RespWireNode(type, String.Empty, Array.Empty<RespWireNode>(), wire.Substring(start, pos - start));
                    string payload = wire.Substring(pos, len);
                    pos += len + 2;
                    return new RespWireNode(type, payload, Array.Empty<RespWireNode>(), wire.Substring(start, pos - start));
                }
                case '*':
                case '~':
                case '>':
                case '%':
                case '|':
                {
                    int count = Int32.Parse(line, CultureInfo.InvariantCulture);
                    if (count < 0) return new RespWireNode(type, String.Empty, Array.Empty<RespWireNode>(), wire.Substring(start, pos - start));
                    int items = type == '%' || type == '|' ? count * 2 : count;
                    List<RespWireNode> children = new List<RespWireNode>(items);
                    for (int i = 0; i < items; i++) children.Add(ParseAt(wire, ref pos));
                    if (type == '|') children.Add(ParseAt(wire, ref pos));
                    return new RespWireNode(type, String.Empty, children, wire.Substring(start, pos - start));
                }
                default:
                    return new RespWireNode(type, line, Array.Empty<RespWireNode>(), wire.Substring(start, pos - start));
            }
        }

        #endregion
    }
}
