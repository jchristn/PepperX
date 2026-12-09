namespace PepperX.Warden.Core.Security
{
    using System;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// A newly issued or refreshed session token.
    /// </summary>
    public class TokenIssue
    {
        /// <summary>
        /// The token. Shown to the caller; never logged or stored.
        /// </summary>
        public string Token { get; }

        /// <summary>
        /// Token expiry (UTC).
        /// </summary>
        public DateTime ExpiresUtc { get; }

        /// <summary>
        /// The session.
        /// </summary>
        public AuthSession Session { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="token">Token.</param>
        /// <param name="expiresUtc">Expiry.</param>
        /// <param name="session">Session.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public TokenIssue(string token, DateTime expiresUtc, AuthSession session)
        {
            Token = token ?? throw new ArgumentNullException(nameof(token));
            ExpiresUtc = expiresUtc;
            Session = session ?? throw new ArgumentNullException(nameof(session));
        }
    }
}
