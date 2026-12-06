namespace PepperX.Core.Enums
{
    /// <summary>
    /// The kind of a <see cref="PepperX.Core.DataTypes.CommandReply"/>, one per RESP3 reply type. RESP2 writers
    /// downgrade as Redis does (a map becomes a flat array, a double a bulk string, a boolean an integer).
    /// </summary>
    public enum CommandReplyKindEnum
    {
        /// <summary>Simple string (<c>+OK</c>).</summary>
        SimpleString,

        /// <summary>Bulk string.</summary>
        BulkString,

        /// <summary>Error (<c>-ERR ...</c>).</summary>
        Error,

        /// <summary>Integer.</summary>
        Integer,

        /// <summary>Double (RESP3 <c>,</c>; RESP2 bulk string).</summary>
        Double,

        /// <summary>Null (RESP3 <c>_</c>; RESP2 null bulk or null array).</summary>
        Null,

        /// <summary>Boolean (RESP3 <c>#</c>; RESP2 integer 1 or 0).</summary>
        Boolean,

        /// <summary>Array.</summary>
        Array,

        /// <summary>Map (RESP3 <c>%</c>; RESP2 flat array of key, value).</summary>
        Map,

        /// <summary>Set (RESP3 <c>~</c>; RESP2 array).</summary>
        Set,

        /// <summary>Big number (RESP3 <c>(</c>; RESP2 bulk string).</summary>
        BigNumber,

        /// <summary>Verbatim string (RESP3 <c>=</c>; RESP2 bulk string).</summary>
        Verbatim,

        /// <summary>Push (RESP3 <c>&gt;</c>; RESP2 array).</summary>
        Push
    }
}
