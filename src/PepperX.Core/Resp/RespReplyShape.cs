namespace PepperX.Core.Resp
{
    using System;
    using System.Text;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;

    /// <summary>
    /// How a reply looks in each version of the protocol. The RESP writer and the conversion of replies for scripts share these
    /// rules, so a script sees exactly what a client of that version sees.
    /// </summary>
    public static class RespReplyShape
    {
        #region Public-Methods

        /// <summary>
        /// The kind a reply is sent as. RESP2 has fewer kinds, so a map, a set, and a push become an array (a map with its keys and
        /// values in turn), a double, a big number, and a verbatim string become a bulk string, and a boolean becomes 1 or 0.
        /// </summary>
        /// <param name="reply">Reply.</param>
        /// <param name="resp3">Whether the version is RESP3.</param>
        /// <returns>Kind.</returns>
        public static CommandReplyKindEnum WireKind(CommandReply reply, bool resp3)
        {
            ArgumentNullException.ThrowIfNull(reply);
            if (resp3) return reply.Kind;
            switch (reply.Kind)
            {
                case CommandReplyKindEnum.Map:
                case CommandReplyKindEnum.Set:
                case CommandReplyKindEnum.Push:
                    return CommandReplyKindEnum.Array;
                case CommandReplyKindEnum.Double:
                case CommandReplyKindEnum.BigNumber:
                case CommandReplyKindEnum.Verbatim:
                    return CommandReplyKindEnum.BulkString;
                case CommandReplyKindEnum.Boolean:
                    return CommandReplyKindEnum.Integer;
                default:
                    return reply.Kind;
            }
        }

        /// <summary>
        /// The bytes of a reply that is sent as text: a string, an error, a number in Redis's format, or the text of a verbatim
        /// string without its format.
        /// </summary>
        /// <param name="reply">Reply.</param>
        /// <returns>Bytes. Do not change them: they can be the stored value.</returns>
        public static byte[] Text(CommandReply reply)
        {
            ArgumentNullException.ThrowIfNull(reply);
            if (reply.Kind == CommandReplyKindEnum.Double) return Encoding.ASCII.GetBytes(RedisDouble.Format(reply.Double));
            return reply.Bytes ?? throw new InvalidOperationException("The reply is " + reply.Kind + ", not text.");
        }

        #endregion
    }
}
