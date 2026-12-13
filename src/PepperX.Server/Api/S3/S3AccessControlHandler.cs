namespace PepperX.Server.Api.S3
{
    using System;
    using System.Collections.Generic;
    using System.IO;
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
    /// Ownership <c>BucketOwnerEnforced</c>; <see cref="S3AccessControl"/> decides. <c>GetBucketOwnershipControls</c> is
    /// S3Server's <c>Bucket.ReadOwnershipControls</c> callback. The other five are answered by
    /// <see cref="S3ProtocolHandler"/> before S3Server routes the request, as the lifecycle operations are, because
    /// S3Server (through 8.2.0) cannot express what they answer: its <c>ErrorCode</c> has no
    /// <c>AccessControlListNotSupported</c> (the answer to an ACL that grants more than the owner's full control); it
    /// parses the <c>PutBucketAcl</c>, <c>PutObjectAcl</c>, and <c>PutBucketOwnershipControls</c> bodies itself, before the
    /// callback, from the raw body (an <c>aws-chunked</c> body is not decoded), refusing an empty body or an unknown
    /// <c>ObjectOwnership</c> with <c>MalformedXML</c> where Amazon S3 answers <c>MissingRequestBodyError</c> or
    /// <c>InvalidArgument</c>.
    /// </summary>
    internal sealed class S3AccessControlHandler
    {
        #region Private-Members

        private const int MaxDocumentBytes = 1024 * 1024;

        private readonly ContainerService _Containers;
        private readonly ObjectReadService _Reads;
        private readonly S3VersioningHandler _Versioning;
        private readonly Func<S3Context, Stream> _RequestPayload;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="containers">Container service.</param>
        /// <param name="reads">Read service.</param>
        /// <param name="versioning">Versioning handler, which resolves a <c>versionId</c>.</param>
        /// <param name="requestPayload">Opens a request's payload (decoding aws-chunked bodies).</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        internal S3AccessControlHandler(ContainerService containers, ObjectReadService reads, S3VersioningHandler versioning, Func<S3Context, Stream> requestPayload)
        {
            _Containers = containers ?? throw new ArgumentNullException(nameof(containers));
            _Reads = reads ?? throw new ArgumentNullException(nameof(reads));
            _Versioning = versioning ?? throw new ArgumentNullException(nameof(versioning));
            _RequestPayload = requestPayload ?? throw new ArgumentNullException(nameof(requestPayload));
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
        /// <exception cref="S3CodedException">An ACL PepperX cannot honor.</exception>
        /// <exception cref="S3Exception">A canned ACL or ownership value Amazon S3 does not define, or an ownership PepperX cannot honor.</exception>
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

        internal async Task<bool> GetBucketAclAsync(S3Context ctx)
        {
            try
            {
                await RequireBucketAsync(ctx).ConfigureAwait(false);
                await SendXmlAsync(ctx, S3AccessControl.PolicyXml(S3AccessControl.NodeOwnerId, S3AccessControl.NodeOwnerId)).ConfigureAwait(false);
                return true;
            }
            catch (S3CodedException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex);
            }
        }

        internal async Task<bool> PutBucketAclAsync(S3Context ctx)
        {
            try
            {
                await RequireBucketAsync(ctx).ConfigureAwait(false);
                await CheckAclWriteAsync(ctx).ConfigureAwait(false);
                await SendEmptyAsync(ctx).ConfigureAwait(false);
                return true;
            }
            catch (S3CodedException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex);
            }
        }

        internal async Task<bool> GetObjectAclAsync(S3Context ctx)
        {
            try
            {
                await RequireObjectAsync(ctx).ConfigureAwait(false);
                await SendXmlAsync(ctx, S3AccessControl.PolicyXml(S3AccessControl.NodeOwnerId, S3AccessControl.NodeOwnerId)).ConfigureAwait(false);
                return true;
            }
            catch (S3CodedException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex, ctx.Request.Key);
            }
        }

        internal async Task<bool> PutObjectAclAsync(S3Context ctx)
        {
            try
            {
                await RequireObjectAsync(ctx).ConfigureAwait(false);
                await CheckAclWriteAsync(ctx).ConfigureAwait(false);
                await SendEmptyAsync(ctx).ConfigureAwait(false);
                return true;
            }
            catch (S3CodedException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex, ctx.Request.Key);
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

        internal async Task<bool> PutBucketOwnershipControlsAsync(S3Context ctx)
        {
            try
            {
                await RequireBucketAsync(ctx).ConfigureAwait(false);
                byte[] body = await ReadBodyAsync(ctx).ConfigureAwait(false);
                if (body.Length == 0) throw new S3Exception(new Error(ErrorCode.MissingRequestBodyError));
                S3AclVerdictEnum verdict = S3AccessControl.CheckOwnershipControls(body);
                if (verdict == S3AclVerdictEnum.Malformed) throw new S3Exception(new Error(ErrorCode.MalformedXML));
                CheckOwnership(verdict, "ObjectOwnership");
                await SendEmptyAsync(ctx).ConfigureAwait(false);
                return true;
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
        /// <exception cref="S3CodedException">An ACL PepperX cannot honor.</exception>
        /// <exception cref="S3Exception">A canned ACL Amazon S3 does not define.</exception>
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

        private async Task CheckAclWriteAsync(S3Context ctx)
        {
            // PutBucketAcl and PutObjectAcl take a canned ACL or grant headers, or a policy body, not both.
            bool headers = S3AccessControl.HasAclHeaders(HeaderNames(ctx));
            byte[] body = await ReadBodyAsync(ctx).ConfigureAwait(false);
            if (headers)
            {
                if (body.Length > 0) throw new S3Exception(new Error(ErrorCode.UnexpectedContent));
                CheckAclHeaders(ctx);
                return;
            }

            if (body.Length == 0) throw new S3Exception(new Error(ErrorCode.MissingRequestBodyError));
            S3AclVerdictEnum verdict = S3AccessControl.CheckPolicy(body);
            if (verdict == S3AclVerdictEnum.Malformed) throw new S3Exception(new Error(ErrorCode.MalformedACLError));
            if (verdict != S3AclVerdictEnum.Accepted) throw NotSupported("AccessControlPolicy");
        }

        private static S3CodedException NotSupported(string? source)
        {
            return new S3CodedException(400, S3ErrorCodes.AccessControlListNotSupported, "The bucket does not allow ACLs (Object Ownership " + S3AccessControl.BucketOwnerEnforced + "); '" + source + "' asks for more than the owner's full control.");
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

        private async Task<byte[]> ReadBodyAsync(S3Context ctx)
        {
            using (Stream payload = _RequestPayload(ctx))
            using (MemoryStream buffer = new MemoryStream())
            {
                byte[] chunk = new byte[8192];
                int read;
                while ((read = await payload.ReadAsync(chunk, 0, chunk.Length, ctx.Http.Token).ConfigureAwait(false)) > 0)
                {
                    buffer.Write(chunk, 0, read);
                    if (buffer.Length > MaxDocumentBytes) throw new S3Exception(new Error(ErrorCode.MalformedXML));
                }

                return buffer.ToArray();
            }
        }

        private static async Task SendXmlAsync(S3Context ctx, string xml)
        {
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "application/xml";
            await ctx.Response.Send(xml).ConfigureAwait(false);
        }

        private static async Task SendEmptyAsync(S3Context ctx)
        {
            ctx.Response.StatusCode = 200;
            await ctx.Response.Send().ConfigureAwait(false);
        }

        #endregion
    }
}
