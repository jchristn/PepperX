namespace PepperX.Warden.Server.DataPlane.S3
{
    using System;
    using System.IO;
    using Switchboard.Core;

    /// <summary>
    /// The S3 surface's request body filter delegate, registered under the S3 handler key
    /// (<c>Callbacks.RequestBodyFilters</c>): the decision's <see cref="S3RequestState"/> names the check the body needs,
    /// the chunk and trailer signatures of a signed streaming upload (<see cref="S3ChunkSignatureFilter"/>, S19.3) or the
    /// signed payload hash of a body that streamed past the decision hook (<see cref="S3PayloadHashFilter"/>).
    /// Thread-safe; keeps no state between requests.
    /// </summary>
    public static class S3RequestBodyFilter
    {
        /// <summary>
        /// Wrap one request's body.
        /// </summary>
        /// <param name="context">The request, whose <see cref="GatewayRequestBodyContext.State"/> is the decision's
        /// <see cref="S3RequestState"/>.</param>
        /// <param name="inner">The client's body.</param>
        /// <returns>The filtered body.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        /// <exception cref="InvalidOperationException">The decision asked for a filter without a check (a defect;
        /// Switchboard answers 500 and forwards nothing).</exception>
        /// <exception cref="GatewayRequestBodyRejectedException">The hook buffer budget is full (<c>503 SlowDown</c>).</exception>
        public static Stream Create(GatewayRequestBodyContext context, Stream inner)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(inner);
            S3RequestState? state = context.State as S3RequestState;
            if (state?.ChunkSignatures != null) return S3ChunkSignatureFilter.Create(context, inner);
            if (state?.PayloadHash != null) return S3PayloadHashFilter.Create(context, inner, state.PayloadHash);
            throw new InvalidOperationException("The S3 decision asked for a request body filter without a check.");
        }
    }
}
