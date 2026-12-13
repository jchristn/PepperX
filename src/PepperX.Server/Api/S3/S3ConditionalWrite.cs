namespace PepperX.Server.Api.S3
{
    using System;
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
    /// Every one of these requests is answered by its S3Server callback: a lost race is
    /// <see cref="S3ErrorMapper"/>'s <c>ErrorCode.ConditionalRequestConflict</c> (S3Server 8.3.0 and later). Before 8.3.0
    /// S3Server had no such code, so conditional writes were answered from the authenticated request handler.
    /// </summary>
    internal static class S3ConditionalWrite
    {
        #region Internal-Methods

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
