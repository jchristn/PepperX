namespace PepperX.Warden.Server.DataPlane.S3
{
    using System;
    using PepperX.Core.S3;
    using Switchboard.Core;

    /// <summary>
    /// S19.3: what an S3 decision hands its request body filter (<see cref="S3ChunkSignatureFilter"/>) through
    /// <see cref="S3RequestState.ChunkSignatures"/>: the verifier of the upload's chunk and trailer signatures, and how a
    /// refusal is answered, audited, and counted. Built by <see cref="S3DecisionHandler"/> for a forwarded, header-signed
    /// <c>STREAMING-AWS4-HMAC-SHA256-PAYLOAD</c> or <c>-TRAILER</c> upload while
    /// <c>DataPlane.S3Protocol.VerifyChunkSignatures</c> is true. One per request; not thread-safe.
    /// </summary>
    public sealed class S3ChunkSignatureCheck
    {
        /// <summary>
        /// The verifier, chained from the verified seed signature. Never null.
        /// </summary>
        public SigV4ChunkVerifier Verifier { get; }

        /// <summary>
        /// Builds the client's answer to a refused body (status, S3 error code, message), after auditing and counting it.
        /// Never null.
        /// </summary>
        public Func<int, string, string, GatewayRequestBodyRejectedException> Reject { get; }

        /// <summary>
        /// Called once when every chunk and the trailer verified and the whole body was handed on, or null.
        /// </summary>
        public Action? Verified { get; }

        /// <summary>
        /// Called once when a chunk or the trailer signature failed, before <see cref="Reject"/>, or null.
        /// </summary>
        public Action? Failed { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="verifier">The verifier.</param>
        /// <param name="reject">Builds the refusal.</param>
        /// <param name="verified">Called when the body verified, or null.</param>
        /// <param name="failed">Called when a signature failed, or null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="verifier"/> or <paramref name="reject"/> is null.</exception>
        public S3ChunkSignatureCheck(SigV4ChunkVerifier verifier, Func<int, string, string, GatewayRequestBodyRejectedException> reject, Action? verified, Action? failed)
        {
            Verifier = verifier ?? throw new ArgumentNullException(nameof(verifier));
            Reject = reject ?? throw new ArgumentNullException(nameof(reject));
            Verified = verified;
            Failed = failed;
        }
    }
}
