namespace PepperX.Warden.Core.Services
{
    using System;
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// The outcome of issuing or refreshing a token, with the token when it succeeded.
    /// </summary>
    public class TokenResult
    {
        /// <summary>
        /// Outcome.
        /// </summary>
        public AuthenticationOutcome Outcome { get; }

        /// <summary>
        /// The token, or null on failure.
        /// </summary>
        public TokenIssue? Issue { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="outcome">Outcome.</param>
        /// <param name="issue">Token, or null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="outcome"/> is null.</exception>
        public TokenResult(AuthenticationOutcome outcome, TokenIssue? issue)
        {
            Outcome = outcome ?? throw new ArgumentNullException(nameof(outcome));
            Issue = issue;
        }
    }
}
