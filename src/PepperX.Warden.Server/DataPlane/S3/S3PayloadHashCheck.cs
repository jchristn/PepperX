namespace PepperX.Warden.Server.DataPlane.S3
{
    using System;
    using Switchboard.Core;

    /// <summary>
    /// What an S3 decision hands <see cref="S3PayloadHashFilter"/> through <see cref="S3RequestState.PayloadHash"/>: the
    /// signed payload hash of a forwarded upload whose body streams past the decision hook, and how a refusal is answered,
    /// audited, and counted. One per request; not thread-safe.
    /// </summary>
    public sealed class S3PayloadHashCheck
    {
        /// <summary>
        /// The client's <c>x-amz-content-sha256</c>, lowercase hex. Never null.
        /// </summary>
        public string ExpectedHash { get; }

        /// <summary>
        /// Builds the client's answer to a refused body (status, S3 error code, message), after auditing and counting it.
        /// Never null.
        /// </summary>
        public Func<int, string, string, GatewayRequestBodyRejectedException> Reject { get; }

        /// <summary>
        /// Called once when the whole body matched its hash, or null.
        /// </summary>
        public Action? Verified { get; }

        /// <summary>
        /// Called once when the body did not match its hash, before <see cref="Reject"/>, or null.
        /// </summary>
        public Action? Failed { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="expectedHash">The signed payload hash, 64 hexadecimal digits in either case.</param>
        /// <param name="reject">Builds the refusal.</param>
        /// <param name="verified">Called when the body matched, or null.</param>
        /// <param name="failed">Called when it did not, or null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="expectedHash"/> or <paramref name="reject"/> is null.</exception>
        public S3PayloadHashCheck(string expectedHash, Func<int, string, string, GatewayRequestBodyRejectedException> reject, Action? verified, Action? failed)
        {
            ArgumentNullException.ThrowIfNull(expectedHash);
            ExpectedHash = expectedHash.ToLowerInvariant();
            Reject = reject ?? throw new ArgumentNullException(nameof(reject));
            Verified = verified;
            Failed = failed;
        }
    }
}
