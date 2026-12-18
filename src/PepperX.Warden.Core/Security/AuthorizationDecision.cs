namespace PepperX.Warden.Core.Security
{
    using System;
    using System.Collections.Generic;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// The outcome of one authorization check (W5.4, W5.5, W5.9). Immutable and thread-safe.
    /// </summary>
    public sealed class AuthorizationDecision
    {
        /// <summary>
        /// Reason of the decision for a throttled caller (<see cref="Throttle"/>).
        /// </summary>
        public const string ThrottledReason = "too many refused requests; try again later";

        /// <summary>
        /// Result: <see cref="AuthorizationResultEnum.Permitted"/>, <see cref="AuthorizationResultEnum.DeniedExplicit"/>,
        /// <see cref="AuthorizationResultEnum.DeniedImplicit"/>, <see cref="AuthorizationResultEnum.NotFound"/>, or
        /// <see cref="AuthorizationResultEnum.Conflict"/>.
        /// </summary>
        public AuthorizationResultEnum Result { get; }

        /// <summary>
        /// Short reason, safe to return to the caller and to log (never the evaluated permissions). Never null.
        /// </summary>
        public string Reason { get; }

        /// <summary>
        /// The bypass that permitted the request (<c>Administrator</c>, <c>IsAdmin</c>, <c>IsTenantAdmin</c>), or null.
        /// </summary>
        public string? Bypass { get; }

        /// <summary>
        /// IDs of the permissions that decided the outcome: the denies for an explicit denial, the permits for a
        /// permit. For the audit store only. Never null.
        /// </summary>
        public IReadOnlyList<string> MatchedPermissions { get; }

        /// <summary>
        /// The caller was throttled after too many refusals: the request was refused without being evaluated.
        /// </summary>
        public bool IsThrottled { get; private set; } = false;

        /// <summary>
        /// Seconds until the throttle of a throttled caller ends, or null.
        /// </summary>
        public int? RetryAfterSeconds { get; private set; } = null;

        /// <summary>
        /// Whether the request may proceed.
        /// </summary>
        public bool IsPermitted
        {
            get
            {
                return Result == AuthorizationResultEnum.Permitted;
            }
        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="result">Result.</param>
        /// <param name="reason">Reason.</param>
        /// <param name="bypass">Bypass, or null.</param>
        /// <param name="matchedPermissions">Matched permission IDs, or null.</param>
        public AuthorizationDecision(AuthorizationResultEnum result, string? reason, string? bypass, IEnumerable<string>? matchedPermissions)
        {
            Result = result;
            Reason = reason ?? String.Empty;
            Bypass = bypass;
            MatchedPermissions = matchedPermissions != null ? new List<string>(matchedPermissions) : new List<string>();
        }

        /// <summary>
        /// A permit with no matched permissions (anonymous, authenticated-only, or self).
        /// </summary>
        /// <param name="reason">Reason.</param>
        /// <returns>The decision.</returns>
        public static AuthorizationDecision Permit(string reason)
        {
            return new AuthorizationDecision(AuthorizationResultEnum.Permitted, reason, null, null);
        }

        /// <summary>
        /// A permit through a bypass rule.
        /// </summary>
        /// <param name="bypass">Bypass name.</param>
        /// <returns>The decision.</returns>
        public static AuthorizationDecision ByBypass(string bypass)
        {
            return new AuthorizationDecision(AuthorizationResultEnum.Permitted, "bypass: " + bypass, bypass, null);
        }

        /// <summary>
        /// A denial.
        /// </summary>
        /// <param name="result">Denial result.</param>
        /// <param name="reason">Reason.</param>
        /// <param name="matched">Matched permission IDs, or null.</param>
        /// <returns>The decision.</returns>
        public static AuthorizationDecision Deny(AuthorizationResultEnum result, string reason, IEnumerable<string>? matched = null)
        {
            return new AuthorizationDecision(result, reason, null, matched);
        }

        /// <summary>
        /// Refuse a request of a throttled caller without evaluating it.
        /// </summary>
        /// <param name="retryAfterSeconds">Seconds until the throttle ends.</param>
        /// <returns>The decision. Never null.</returns>
        public static AuthorizationDecision Throttle(int retryAfterSeconds)
        {
            AuthorizationDecision decision = new AuthorizationDecision(AuthorizationResultEnum.DeniedImplicit, ThrottledReason, null, null);
            decision.IsThrottled = true;
            decision.RetryAfterSeconds = retryAfterSeconds;
            return decision;
        }

        /// <inheritdoc />
        public override string ToString()
        {
            return Result + (Bypass != null ? " (" + Bypass + ")" : "") + (Reason.Length > 0 ? ": " + Reason : "");
        }
    }
}
