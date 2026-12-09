namespace PepperX.Sdk.Warden
{
    using System;

    /// <summary>
    /// A management API response: status code, body text, and the session token the request carried.
    /// </summary>
    internal sealed class WardenReply
    {
        #region Internal-Members

        internal int StatusCode { get; }

        internal string Body { get; }

        internal string? SentToken { get; }

        #endregion

        #region Constructors-and-Factories

        internal WardenReply(int statusCode, string? body, string? sentToken)
        {
            StatusCode = statusCode;
            Body = body ?? String.Empty;
            SentToken = sentToken;
        }

        #endregion
    }
}
