namespace PepperX.Core.Resp
{
    /// <summary>
    /// Outcome of parsing one request (<see cref="RespRequestParser"/>) or one reply (<see cref="RespReplyReader"/>)
    /// from the bytes received so far.
    /// </summary>
    public enum RespParseStatusEnum
    {
        /// <summary>A whole request or reply was parsed.</summary>
        Complete,

        /// <summary>More bytes are needed.</summary>
        Incomplete,

        /// <summary>The bytes are not a valid request or reply. PepperX answers a malformed request with the error and
        /// closes the connection.</summary>
        Error
    }
}
