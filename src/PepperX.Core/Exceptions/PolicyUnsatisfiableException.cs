namespace PepperX.Core.Exceptions
{
    using System.Collections.Generic;
    using PepperX.Core.Enums;

    /// <summary>
    /// The storage nodes that exist cannot hold a protection policy. Maps to HTTP 409.
    /// </summary>
    public class PolicyUnsatisfiableException : PepperXException
    {
        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="message">Human-readable message that says what to do.</param>
        /// <param name="context">The policy, and how many failure domains it needs and has.</param>
        public PolicyUnsatisfiableException(string message, Dictionary<string, object>? context = null)
            : base(ApiErrorEnum.PolicyUnsatisfiable, 409, message)
        {
            Context = context;
        }

        /// <summary>
        /// The numbers of a policy that does not fit.
        /// </summary>
        /// <param name="policyName">Policy.</param>
        /// <param name="level">What its shards must not share.</param>
        /// <param name="required">Failure domains that it needs.</param>
        /// <param name="available">Failure domains that there are.</param>
        /// <returns>Context.</returns>
        public static Dictionary<string, object> ContextOf(string policyName, FailureDomainLevelEnum level, int required, int available)
        {
            return new Dictionary<string, object> { ["PolicyName"] = policyName, ["FailureDomainLevel"] = level.ToString(), ["RequiredDomains"] = required, ["AvailableDomains"] = available };
        }
    }
}
