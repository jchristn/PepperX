namespace PepperX.Server.Api.S3
{
    using System;
    using PepperX.Core.S3;
    using S3ServerLibrary;
    using S3ServerLibrary.S3Objects;

    /// <summary>
    /// Presigned URLs on a node with <c>S3.AllowAnonymous</c> false (S18). S3Server verifies them itself: Signature
    /// Version 4 query signing since 8.2.1 (<c>400 AuthorizationQueryParametersError</c> for malformed parameters,
    /// <c>403 AccessDenied</c> for an expired URL or one dated more than 15 minutes ahead, <c>403 SignatureDoesNotMatch</c>
    /// otherwise) and Signature Version 2 query signing since 8.2.0 (over decoded <c>response-*</c> values). One rule is
    /// left here, because S3Server (through 8.2.1) does not apply it: Amazon S3 allows one authentication mechanism per
    /// request, so a presigned URL (either version) that also carries an <c>Authorization</c> header is refused with
    /// <c>400 InvalidRequest</c>; S3Server would verify the header and ignore the query. Runs from S3Server's pre-request
    /// handler. Stateless and thread-safe.
    /// </summary>
    internal static class S3PresignedUrlGate
    {
        #region Internal-Methods

        /// <summary>
        /// Refuse a presigned request that also carries an <c>Authorization</c> header.
        /// </summary>
        /// <param name="ctx">Context.</param>
        /// <exception cref="S3Exception"><c>400 InvalidRequest</c> for a request authenticated two ways.</exception>
        internal static void RefuseMixedAuthentication(S3Context ctx)
        {
            if (ctx?.Http?.Request == null) return;
            if (String.IsNullOrEmpty(ctx.Http.Request.Headers?["Authorization"])) return;
            string rawQuery = ctx.Http.Request.Query?.Querystring ?? String.Empty;
            if (!SigV4Presign.IsPresigned(rawQuery) && !SigV2Presign.IsPresigned(rawQuery)) return;

            Error error = new Error(ErrorCode.InvalidRequest);
            error.Message = SigV2Presign.MixedAuthenticationMessage;
            throw new S3Exception(error);
        }

        #endregion
    }
}
