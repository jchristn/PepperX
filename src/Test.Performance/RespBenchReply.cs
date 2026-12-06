namespace Test.Performance
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;

    /// <summary>
    /// A parsed RESP reply, used by the paths that need a reply's content (consumers, subscribers, setup, INFO).
    /// </summary>
    public sealed class RespBenchReply
    {
        #region Public-Members

        /// <summary>RESP type prefix (<c>+</c>, <c>-</c>, <c>:</c>, <c>$</c>, <c>*</c>, and the RESP3 types).</summary>
        public char Type { get; set; } = '+';

        /// <summary>True for a null bulk string or null array.</summary>
        public bool IsNull { get; set; } = false;

        /// <summary>Bytes of a simple string, error, number, or bulk string.</summary>
        public byte[]? Bytes { get; set; } = null;

        /// <summary>Elements of an aggregate.</summary>
        public List<RespBenchReply>? Elements { get; set; } = null;

        /// <summary>True when the reply is an error.</summary>
        public bool IsError
        {
            get
            {
                return Type == '-' || Type == '!';
            }
        }

        /// <summary>Text of the reply (UTF-8), or null.</summary>
        public string? Text
        {
            get
            {
                return Bytes == null ? null : Encoding.UTF8.GetString(Bytes);
            }
        }

        /// <summary>Integer value of an integer or numeric bulk reply, or zero.</summary>
        public long Integer
        {
            get
            {
                string? text = Text;
                if (text == null) return 0;
                return Int64.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long v) ? v : 0;
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a reply.
        /// </summary>
        public RespBenchReply()
        {
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public override string ToString()
        {
            if (IsNull) return "(nil)";
            if (Elements != null)
            {
                StringBuilder sb = new StringBuilder("[");
                for (int i = 0; i < Elements.Count; i++)
                {
                    if (i > 0) sb.Append(", ");
                    sb.Append(Elements[i].ToString());
                }
                return sb.Append(']').ToString();
            }
            return Type + (Text ?? String.Empty);
        }

        #endregion
    }
}
