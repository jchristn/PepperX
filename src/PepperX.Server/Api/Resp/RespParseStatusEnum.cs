namespace PepperX.Server.Api.Resp
{
    /// <summary>
    /// Outcome of parsing one request from a connection's receive buffer.
    /// </summary>
    public enum RespParseStatusEnum
    {
        /// <summary>A whole request was parsed.</summary>
        Complete,

        /// <summary>More bytes are needed.</summary>
        Incomplete,

        /// <summary>The bytes are not a valid request; the connection is answered with the error and closed.</summary>
        Error
    }
}
