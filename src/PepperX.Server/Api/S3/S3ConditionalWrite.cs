namespace PepperX.Server.Api.S3
{
    using System;
    using PepperX.Core.Exceptions;
    using PepperX.Core.S3;
    using S3ServerLibrary;
    using S3ServerLibrary.S3Objects;

    /// <summary>
    /// Conditional writes and deletes (S3_IMPROVEMENTS_PLAN.md S13): <c>PutObject</c>, <c>CompleteMultipartUpload</c>, and
    /// <c>CopyObject</c> (its destination) with <c>If-None-Match: *</c> or <c>If-Match</c>, and <c>DeleteObject</c> with
    /// <c>If-Match</c>. The conditions are evaluated by
    /// <see cref="PepperX.Core.Services.ObjectWriteService.ResolveConditionAsync"/> and held until the commit under the key
    /// lock (<see cref="PepperX.Core.Models.ObjectWriteCondition"/>):
    /// <list type="bullet">
    /// <item>A condition that does not hold is <c>412 PreconditionFailed</c> naming the header; <c>If-Match</c> on a key
    /// with no current object is <c>404 NoSuchKey</c>.</item>
    /// <item>A request whose condition held but that lost a race with another write or delete of the key is
    /// <c>409 ConditionalRequestConflict</c>.</item>
    /// </list>
    /// S3Server 8.1.5 has no <c>ConditionalRequestConflict</c> error code and sends a callback's success response itself,
    /// so a request carrying <c>If-Match</c> or <c>If-None-Match</c> on one of these operations is answered from the
    /// authenticated request handler (<see cref="Applies"/>), where the <c>409</c> can be written as an S3 XML error; every
    /// other request still goes to its S3Server callback. When S3Server can express the code, these requests can return
    /// to their callbacks.
    /// </summary>
    internal static class S3ConditionalWrite
    {
        #region Internal-Members

        /// <summary>
        /// The S3 error code of a conditional request that lost a race (<c>409</c>).
        /// </summary>
        internal const string ConflictCode = "ConditionalRequestConflict";

        #endregion

        #region Internal-Methods

        /// <summary>
        /// True when the request is a <c>PutObject</c>, <c>CopyObject</c>, <c>CompleteMultipartUpload</c>, or
        /// <c>DeleteObject</c> carrying <c>If-Match</c> or <c>If-None-Match</c>.
        /// </summary>
        /// <param name="ctx">Context.</param>
        /// <returns>True when the request is a conditional write or delete.</returns>
        internal static bool Applies(S3Context ctx)
        {
            if (ctx?.Request == null) return false;
            switch (ctx.Request.RequestType)
            {
                case S3RequestType.ObjectWrite:
                case S3RequestType.ObjectCopy:
                case S3RequestType.ObjectCompleteMultipartUpload:
                case S3RequestType.ObjectDelete:
                    return HasHeader(ctx, S3Preconditions.IfMatchHeader) || HasHeader(ctx, S3Preconditions.IfNoneMatchHeader);
                default:
                    return false;
            }
        }

        /// <summary>
        /// Map an exception of a conditional write or delete: a lost race becomes the <c>409 ConditionalRequestConflict</c>
        /// S3 error (an <see cref="S3CodedException"/>), anything else what <see cref="S3ErrorMapper.Map"/> makes of it.
        /// </summary>
        /// <param name="ex">Exception.</param>
        /// <param name="key">Object key, for the error.</param>
        /// <returns>The exception to throw.</returns>
        internal static Exception Map(Exception ex, string? key)
        {
            if (ex is ConditionalWriteConflictException)
                return new S3CodedException(409, ConflictCode, "A conflicting operation occurred. If using PutObject you can retry the request. If using multipart upload you should initiate another CreateMultipartUpload request and re-upload each part.");
            return S3ErrorMapper.Map(ex, key);
        }

        /// <summary>
        /// Refuse a <c>DeleteObject</c> condition PepperX does not evaluate: <c>If-None-Match</c>, which Amazon S3 does not
        /// define on a delete, and <c>If-Match</c> together with a version ID.
        /// </summary>
        /// <param name="ctx">Context.</param>
        /// <param name="versionId">The request's version ID, or null.</param>
        /// <exception cref="S3Exception"><c>501 NotImplemented</c>.</exception>
        internal static void RefuseUnsupportedDeleteConditions(S3Context ctx, string? versionId)
        {
            if (HasHeader(ctx, S3Preconditions.IfNoneMatchHeader))
            {
                Error error = new Error(ErrorCode.NotImplemented);
                error.Message = "DeleteObject does not support If-None-Match.";
                throw new S3Exception(error);
            }

            if (versionId != null && HasHeader(ctx, S3Preconditions.IfMatchHeader))
            {
                Error error = new Error(ErrorCode.NotImplemented);
                error.Message = "DeleteObject with a versionId does not support If-Match.";
                throw new S3Exception(error);
            }
        }

        #endregion

        #region Private-Methods

        private static bool HasHeader(S3Context ctx, string name)
        {
            return !String.IsNullOrWhiteSpace(ctx.Request.RetrieveHeaderValue(name));
        }

        #endregion
    }
}
