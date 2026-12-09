namespace PepperX.Warden.Core.Services
{
    using System;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// Thrown when an identity service refuses an operation under one of the W3.2 rules.
    /// </summary>
    public class IdentityRuleException : Exception
    {
        /// <summary>
        /// The rule that refused the operation.
        /// </summary>
        public IdentityRuleEnum Rule { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="rule">Rule.</param>
        /// <param name="message">Message safe to return to the caller.</param>
        public IdentityRuleException(IdentityRuleEnum rule, string message) : base(message)
        {
            Rule = rule;
        }
    }
}
