namespace PepperX.Server.Api.S3
{
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Responses;
    using PepperX.Core.S3;
    using PepperX.Core.Services;
    using S3ServerLibrary;
    using S3ServerLibrary.S3Objects;

    /// <summary>
    /// ACLs and Object Ownership on a node (S3_IMPROVEMENTS_PLAN.md S16, D1): <c>GetBucketAcl</c>, <c>PutBucketAcl</c>,
    /// <c>GetObjectAcl</c>, <c>PutObjectAcl</c>, <c>GetBucketOwnershipControls</c>, <c>PutBucketOwnershipControls</c>,
    /// and the ACL headers of the writes that take them. Every bucket answers as an Amazon S3 bucket with Object
    /// Ownership <c>BucketOwnerEnforced</c>; <see cref="S3AccessControl"/> decides, the same rules Warden applies. The
    /// three writes and <c>GetBucketOwnershipControls</c> are S3Server callbacks (since S3Server 8.3.0): S3Server reads
    /// the body, decoding <c>aws-chunked</c>, and answers
    /// what Amazon S3 answers before the callback runs (<c>MissingSecurityHeader</c> for no body and no ACL header,
    /// <c>InvalidRequest</c> for a canned ACL with grant headers, <c>UnexpectedContent</c> for a header with a body,
    /// <c>MalformedACLError</c> for a policy without <c>Owner</c>, <c>MissingRequestBodyError</c> and <c>MalformedXML</c>
    /// for an empty or unknown ownership controls body). The callbacks then refuse what PepperX cannot honor with
    /// <c>ErrorCode.AccessControlListNotSupported</c>, checking the body S3Server decoded with
    /// <see cref="S3AccessControl.CheckPolicy"/> after verifying a signed streaming body's chunk signatures, which S3Server
    /// does not check (S19). Before 8.3.0 the writes were answered before S3Server routed them, because S3Server had no
    /// <c>AccessControlListNotSupported</c> and parsed the bodies itself without <c>aws-chunked</c> decoding.
    /// <c>GetBucketAcl</c> and <c>GetObjectAcl</c> are the <c>Bucket.ReadAcl</c> and <c>Object.ReadAcl</c> callbacks: since
    /// S3Server 8.4.0 a grantee is written as Amazon S3 writes it, <c>xmlns:xsi="..." xsi:type="CanonicalUser"</c> (probes
    /// ACL-9, ACL-10). Before that they were answered before routing, with <see cref="S3AccessControl.PolicyXml"/>, because
    /// S3Server wrote <c>p4:type</c>.
    /// </summary>
    internal sealed class S3AccessControlHandler
    {
        #region Private-Members

        private readonly ContainerService _Containers;
        private readonly ObjectReadService _Reads;
        private readonly S3VersioningHandler _Versioning;
        private readonly Func<S3Context, byte[]> _DocumentBody;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="containers">Container service.</param>
        /// <param name="reads">Read service.</param>
        /// <param name="versioning">Versioning handler, which resolves a <c>versionId</c>.</param>
        /// <param name="documentBody">The decoded body S3Server read for an XML request, with any chunk signatures verified.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        internal S3AccessControlHandler(ContainerService containers, ObjectReadService reads, S3VersioningHandler versioning, Func<S3Context, byte[]> documentBody)
        {
            _Containers = containers ?? throw new ArgumentNullException(nameof(containers));
            _Reads = reads ?? throw new ArgumentNullException(nameof(reads));
            _Versioning = versioning ?? throw new ArgumentNullException(nameof(versioning));
            _DocumentBody = documentBody ?? throw new ArgumentNullException(nameof(documentBody));
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Refuse the ACL headers of a write that asks for more than the owner's full control: <c>x-amz-acl</c> and
        /// <c>x-amz-grant-*</c> on <c>PutObject</c>, <c>CopyObject</c>, <c>CreateMultipartUpload</c>, and
        /// <c>CreateBucket</c>, and <c>x-amz-object-ownership</c> on <c>CreateBucket</c>. Runs before the operation, so a
        /// refused write stores nothing.
        /// </summary>
        /// <param name="ctx">Request.</param>
        /// <param name="operation">Operation, from <see cref="S3Operations"/>, or null.</param>
        /// <exception cref="S3Exception">An ACL PepperX cannot honor, a canned ACL or ownership value Amazon S3 does not define, or an ownership PepperX cannot honor.</exception>
        internal static void CheckWriteHeaders(S3Context ctx, string? operation)
        {
            // The caller resolves the operation only for a request with a query string; PutObject, CopyObject, and
            // CreateBucket have none.
            if (operation == null) operation = WithoutQuery(ctx);
            switch (operation)
            {
                case "PutObject":
                case "CopyObject":
                case "CreateMultipartUpload":
                    CheckAclHeaders(ctx);
                    return;
                case "CreateBucket":
                    CheckAclHeaders(ctx);
                    CheckOwnership(S3AccessControl.CheckObjectOwnership(ctx.Request.RetrieveHeaderValue(S3AccessControl.ObjectOwnershipHeader)), S3AccessControl.ObjectOwnershipHeader);
                    return;
                default:
                    return;
            }
        }

        /// <summary>
        /// <c>Bucket.ReadAcl</c> (<c>GetBucketAcl</c>): the owner's full control.
        /// </summary>
        internal async Task<AccessControlPolicy> GetBucketAclAsync(S3Context ctx)
        {
            try
            {
                await RequireBucketAsync(ctx).ConfigureAwait(false);
                return OwnerPolicy();
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex);
            }
        }

        /// <summary>
        /// <c>Bucket.WriteAcl</c>: accepted only when it asks for the owner's full control.
        /// </summary>
        internal async Task PutBucketAclAsync(S3Context ctx, AccessControlPolicy? policy)
        {
            try
            {
                await RequireBucketAsync(ctx).ConfigureAwait(false);
                CheckAclWrite(ctx, policy);
            }
            catch (Exception ex)
            {
                throw WithResource(S3ErrorMapper.Map(ex), ctx);
            }
        }

        /// <summary>
        /// <c>Object.ReadAcl</c> (<c>GetObjectAcl</c>): the owner's full control.
        /// </summary>
        internal async Task<AccessControlPolicy> GetObjectAclAsync(S3Context ctx)
        {
            try
            {
                await RequireObjectAsync(ctx).ConfigureAwait(false);
                return OwnerPolicy();
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex, ctx.Request.Key);
            }
        }

        /// <summary>
        /// <c>Object.WriteAcl</c>: accepted only when it asks for the owner's full control.
        /// </summary>
        internal async Task PutObjectAclAsync(S3Context ctx, AccessControlPolicy? policy)
        {
            try
            {
                await RequireObjectAsync(ctx).ConfigureAwait(false);
                CheckAclWrite(ctx, policy);
            }
            catch (Exception ex)
            {
                throw WithResource(S3ErrorMapper.Map(ex, ctx.Request.Key), ctx);
            }
        }

        /// <summary>
        /// <c>Bucket.ReadOwnershipControls</c>: every bucket has Object Ownership <c>BucketOwnerEnforced</c>.
        /// </summary>
        internal async Task<OwnershipControls> GetBucketOwnershipControlsAsync(S3Context ctx)
        {
            try
            {
                await RequireBucketAsync(ctx).ConfigureAwait(false);
                return new OwnershipControls(ObjectOwnershipEnum.BucketOwnerEnforced);
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex);
            }
        }

        /// <summary>
        /// <c>Bucket.WriteOwnershipControls</c>: S3Server has refused an empty body (<c>MissingRequestBodyError</c>) and one
        /// that is not a single rule with a value Amazon S3 defines (<c>MalformedXML</c>); only <c>BucketOwnerEnforced</c>
        /// is accepted.
        /// </summary>
        internal async Task PutBucketOwnershipControlsAsync(S3Context ctx, OwnershipControls ownership)
        {
            try
            {
                await RequireBucketAsync(ctx).ConfigureAwait(false);
                _DocumentBody(ctx);
                string? value = ownership?.Rules != null && ownership.Rules.Count == 1 ? ownership.Rules[0].ObjectOwnership.ToString() : null;
                if (value == null) throw new S3Exception(new Error(ErrorCode.MalformedXML));
                CheckOwnership(S3AccessControl.CheckObjectOwnership(value), "ObjectOwnership");
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex);
            }
        }

        #endregion

        #region Private-Methods

        private static void CheckAclHeaders(S3Context ctx)
        {
            CheckAcl(ctx.Request.RetrieveHeaderValue(S3AccessControl.CannedAclHeader), HeaderNames(ctx), S3AccessControl.CannedAclHeader);
        }

        #endregion

        #region Internal-Methods-Acl

        /// <summary>
        /// Refuse a canned ACL or grant that asks for more than the owner's full control: the <c>x-amz-acl</c> header of a
        /// write, or the <c>acl</c> field of a POST upload's form (S20).
        /// </summary>
        /// <param name="cannedAcl">The canned ACL, or null.</param>
        /// <param name="names">Header or form field names, for <c>x-amz-grant-*</c>.</param>
        /// <param name="source">What carried the canned ACL, as an error names it.</param>
        /// <exception cref="S3Exception">An ACL PepperX cannot honor, or a canned ACL Amazon S3 does not define.</exception>
        internal static void CheckAcl(string? cannedAcl, IEnumerable<string> names, string source)
        {
            string? offending;
            S3AclVerdictEnum verdict = S3AccessControl.CheckHeaders(cannedAcl, names, out offending);
            if (String.Equals(offending, S3AccessControl.CannedAclHeader, StringComparison.Ordinal)) offending = source;
            switch (verdict)
            {
                case S3AclVerdictEnum.Accepted:
                    return;
                case S3AclVerdictEnum.Malformed:
                    Error invalid = new Error(ErrorCode.InvalidArgument);
                    invalid.Message = "The canned ACL in '" + offending + "' is not one Amazon S3 defines.";
                    throw new S3Exception(invalid);
                default:
                    throw NotSupported(offending);
            }
        }

        #endregion

        #region Private-Methods-Ownership

        private static void CheckOwnership(S3AclVerdictEnum verdict, string source)
        {
            switch (verdict)
            {
                case S3AclVerdictEnum.Accepted:
                    return;
                case S3AclVerdictEnum.Malformed:
                    Error invalid = new Error(ErrorCode.InvalidArgument);
                    invalid.Message = "The Object Ownership in '" + source + "' is not one Amazon S3 defines.";
                    throw new S3Exception(invalid);
                default:
                    Error refused = new Error(ErrorCode.InvalidRequest);
                    refused.Message = "PepperX buckets have Object Ownership " + S3AccessControl.BucketOwnerEnforced + " (ACLs disabled); no other setting is supported.";
                    throw new S3Exception(refused);
            }
        }

        private void CheckAclWrite(S3Context ctx, AccessControlPolicy? policy)
        {
            // S3Server passes a null policy when the ACL comes from headers (and has refused a header with a body, a
            // canned ACL with grants, and neither).
            if (policy == null)
            {
                CheckAclHeaders(ctx);
                return;
            }

            S3AclVerdictEnum verdict = S3AccessControl.CheckPolicy(_DocumentBody(ctx));
            if (verdict == S3AclVerdictEnum.Malformed) throw new S3Exception(new Error(ErrorCode.MalformedACLError));
            if (verdict != S3AclVerdictEnum.Accepted) throw NotSupported("AccessControlPolicy");
        }

        /// <summary>
        /// Add the request's path as <c>Resource</c> to an <c>AccessControlListNotSupported</c> refusal, as the node has
        /// always sent it (Warden rewrites it into the client's addressing style, S17/S21).
        /// </summary>
        /// <param name="ex">The refusal.</param>
        /// <param name="ctx">Request.</param>
        /// <returns><paramref name="ex"/>.</returns>
        internal static S3Exception WithResource(S3Exception ex, S3Context ctx)
        {
            if (ex.Error == null || ex.Error.Code != ErrorCode.AccessControlListNotSupported || ex.Error.Resource != null) return ex;
            string raw = ctx.Http.Request.Url?.RawWithQuery ?? String.Empty;
            int q = raw.IndexOf('?');
            ex.Error.Resource = q < 0 ? raw : raw.Substring(0, q);
            return ex;
        }

        private static S3Exception NotSupported(string? source)
        {
            Error error = new Error(ErrorCode.AccessControlListNotSupported);
            error.Message = "The bucket does not allow ACLs (Object Ownership " + S3AccessControl.BucketOwnerEnforced + "); '" + source + "' asks for more than the owner's full control.";
            return new S3Exception(error);
        }

        /// <summary>
        /// The policy of every bucket and object: the owner, and one <c>FULL_CONTROL</c> grant to the owner as a
        /// <c>CanonicalUser</c> (the same document as <see cref="S3AccessControl.PolicyXml"/>, which Warden sends).
        /// </summary>
        private static AccessControlPolicy OwnerPolicy()
        {
            string id = S3AccessControl.NodeOwnerId;
            Grantee owner = new Grantee(id, id, null, "CanonicalUser", null);
            List<Grant> grants = new List<Grant> { new Grant(owner, PermissionEnum.FullControl) };
            return new AccessControlPolicy(new Owner(id, id), new AccessControlList(grants));
        }

        private static string? WithoutQuery(S3Context ctx)
        {
            string? raw = ctx.Http.Request.Url?.RawWithQuery;
            if (raw != null && raw.IndexOf('?') >= 0) return null;
            if (String.IsNullOrEmpty(ctx.Request.Bucket)) return null;
            S3RequestLevelEnum level = String.IsNullOrEmpty(ctx.Request.Key) ? S3RequestLevelEnum.Bucket : S3RequestLevelEnum.Object;
            bool copySource = !String.IsNullOrWhiteSpace(ctx.Request.RetrieveHeaderValue("x-amz-copy-source"));
            return S3Operations.Match(ctx.Http.Request.Method.ToString(), level, new Dictionary<string, string>(), copySource).Operation;
        }

        private static List<string> HeaderNames(S3Context ctx)
        {
            List<string> names = new List<string>();
            string?[]? keys = ctx.Http.Request.Headers?.AllKeys;
            if (keys == null) return names;
            foreach (string? key in keys)
            {
                if (!String.IsNullOrEmpty(key)) names.Add(key);
            }

            return names;
        }

        private async Task RequireBucketAsync(S3Context ctx)
        {
            ContainerResponse? container = await _Containers.ReadAsync(ctx.Request.Bucket, ctx.Http.Token).ConfigureAwait(false);
            if (container == null) throw new PepperX.Core.Exceptions.ContainerNotFoundException(ctx.Request.Bucket);
        }

        private async Task RequireObjectAsync(S3Context ctx)
        {
            await RequireBucketAsync(ctx).ConfigureAwait(false);
            string? versionId = S3VersioningHandler.RequestedVersionId(ctx);
            if (versionId != null)
            {
                PepperX.Core.Models.ObjectMetadata version = await _Versioning.RequireVersionAsync(ctx, ctx.Request.Bucket, ctx.Request.Key, versionId).ConfigureAwait(false);
                S3VersioningHandler.AddVersionHeader(ctx, version.VersionId, true);
                return;
            }

            PepperX.Core.Models.ObjectMetadata? meta = await _Reads.ReadMetadataAsync(ctx.Request.Bucket, ctx.Request.Key, ctx.Http.Token).ConfigureAwait(false);
            if (meta == null) throw await _Versioning.NotFoundAsync(ctx, ctx.Request.Bucket, ctx.Request.Key).ConfigureAwait(false);
            S3VersioningHandler.AddVersionHeader(ctx, meta.VersionId, false);
        }

        #endregion
    }
}
