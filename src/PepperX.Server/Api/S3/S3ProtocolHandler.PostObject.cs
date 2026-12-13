namespace PepperX.Server.Api.S3
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.IO;
    using System.Net;
    using System.Threading.Tasks;
    using PepperX.Core.S3;
    using PepperX.Core.Services;
    using S3ServerLibrary;
    using S3ServerLibrary.S3Objects;

    /// <summary>
    /// Browser-based POST uploads (S20, Amazon S3 <c>PostObject</c>): a <c>multipart/form-data</c> <c>POST</c> to a bucket,
    /// as an HTML form or a presigned POST (boto3 <c>generate_presigned_post</c>, the AWS SDKs' presigned POST) sends it.
    /// S3Server reads the fields before the file into <see cref="S3Request.PostFields"/>, verifies the policy signature
    /// with the static credential when <c>S3.AllowAnonymous</c> is false (an unsigned form is then <c>403</c>), streams the
    /// file part, and answers with <c>success_action_redirect</c> (303) or <c>success_action_status</c> (200, 201 with a
    /// <c>PostResponse</c> body, otherwise 204).
    /// <para>Before the callback, from the authenticated request handler (<see cref="CheckPostForm"/>): the policy is
    /// evaluated with <see cref="S3PostPolicy"/> whether or not a signature was verified (expiration, <c>eq</c> and
    /// <c>starts-with</c> conditions, extra fields), unless a trusted proxy (<c>S3.TrustedProxies</c>, Warden) says it
    /// verified the form (<see cref="S3PostForm.PolicyVerifiedHeader"/>); <c>${filename}</c> is replaced in every field
    /// with the file's base name; the fields get the header rules of <c>PutObject</c> (S15 <see cref="S3HeaderPolicy"/>,
    /// S16 ACLs); and a structured value's envelope content type is refused (D9).</para>
    /// <para>The callback (<see cref="PostObjectAsync"/>) stores the file with the form's <c>Content-Type</c>, content
    /// headers and <c>x-amz-meta-*</c> (S08), <c>tagging</c> XML, PepperX expiry metadata, <c>Content-MD5</c> (S09), and
    /// checksum (S10), and enforces <c>content-length-range</c> as the file streams, so a refused file stores
    /// nothing.</para>
    /// </summary>
    public sealed partial class S3ProtocolHandler
    {
        #region Private-Members

        private const string ChecksumAlgorithmField = "x-amz-checksum-algorithm";
        private const string DefaultPostContentType = "binary/octet-stream";

        #endregion

        #region Private-Methods-Post-Object

        /// <summary>
        /// The checks a POST upload's form gets before anything is stored. Runs in the authenticated request handler, so a
        /// refusal S3Server cannot express (<c>AccessControlListNotSupported</c>) is answered there.
        /// </summary>
        private void CheckPostForm(S3Context ctx)
        {
            NameValueCollection fields = ctx.Request.PostFields;
            bool viaProxy = PolicyVerifiedByProxy(ctx);

            // ${filename} counts in every field (Amazon S3), and the policy is evaluated after it is replaced (probe
            // POST-1).
            string? fileName = ctx.Request.PostFileName;
            foreach (string? name in fields.AllKeys)
            {
                if (name == null) continue;
                string? value = fields[name];
                string? substituted = S3PostForm.Substitute(value, fileName);
                if (!ReferenceEquals(value, substituted)) fields.Set(name, substituted);
            }

            try
            {
                if (!viaProxy)
                {
                    string? policy = fields["policy"];
                    if (!String.IsNullOrEmpty(policy)) S3PostPolicy.Parse(policy).Evaluate(fields, ctx.Request.Bucket ?? String.Empty, DateTime.UtcNow);
                }
            }
            catch (S3PostException ex)
            {
                throw S3ErrorMapper.Map(ex, ctx.Request.Key);
            }

            ctx.Request.Key = fields["key"] ?? ctx.Request.Key;

            // Through Warden the expected bucket owner was checked against the tenant GUID, not this node's owner ID.
            S3HeaderRefusal? refusal = S3HeaderPolicy.Evaluate("PostObject", name => fields[name], _Settings.AttestEncryptionAtRest, viaProxy ? null : _Owner.ID);
            if (refusal != null)
            {
                ErrorCode code;
                if (!Enum.TryParse<ErrorCode>(refusal.Code, false, out code)) code = ErrorCode.InvalidArgument;
                Error error = new Error(code);
                error.Message = refusal.Message;
                throw new S3Exception(error);
            }

            S3AccessControlHandler.CheckAcl(fields[S3AccessControl.FormAclField], FieldNames(fields), S3AccessControl.FormAclField);

            if (_DataTypes != null && DataTypeService.IsEnvelopeContentType(fields["Content-Type"]))
            {
                Error structured = new Error(ErrorCode.InvalidArgument, S3KeyRules.XmlSafe(ctx.Request.Key));
                structured.Message = "Structured values cannot be written with a POST upload; use PutObject with the envelope content type.";
                structured.ArgumentName = "Content-Type";
                throw new S3Exception(structured);
            }
        }

        /// <summary>
        /// Before S3Server verifies a signed form (pre-request handler, <c>S3.AllowAnonymous</c> false): a Signature Version
        /// 4 <c>x-amz-credential</c> that is malformed or names another service is <c>400 InvalidArgument</c> with Amazon
        /// S3's message (probes POST-2, POST-4); S3Server 8.2.1 answers the first <c>403 AccessDenied</c> and accepts the
        /// second.
        /// </summary>
        private static void CheckPostCredential(S3Context ctx)
        {
            if (ctx.Request.RequestType != S3RequestType.ObjectPost) return;
            NameValueCollection? fields = ctx.Request.PostFields;
            if (fields == null) return;
            string? credential = fields["x-amz-credential"];
            if (String.IsNullOrEmpty(credential) && String.IsNullOrEmpty(fields["x-amz-algorithm"]) && String.IsNullOrEmpty(fields["x-amz-signature"])) return;
            S3PostException? refused = S3PostForm.CredentialRefusal(credential, "s3");
            if (refused != null) throw S3ErrorMapper.Map(refused);
        }

        /// <summary>
        /// The <c>Object.Post</c> callback: store the file part as the form describes.
        /// </summary>
        private async Task<PostObjectResult> PostObjectAsync(S3Context ctx)
        {
            try
            {
                NameValueCollection fields = ctx.Request.PostFields;
                S3KeyRules.RequireWritable(ctx.Request.Key);
                Dictionary<string, string>? tags = ParseFormTagging(fields["tagging"]);
                PepperX.Core.Models.ObjectExpiry expiry = Api.Rest.RouteHelpers.ParseExpiry(
                    fields[PepperX.Core.Constants.S3TtlSecondsMetadata],
                    fields[PepperX.Core.Constants.S3ExpiresUtcMetadata],
                    fields[PepperX.Core.Constants.S3NoExpiryMetadata]);

                PepperX.Core.Models.ObjectAttributes? attributes;
                try
                {
                    attributes = _Writes.NormalizeAttributes(S3ObjectHeaders.FromRequest(fields));
                }
                catch (PepperX.Core.Exceptions.UserMetadataTooLargeException)
                {
                    throw new S3Exception(new Error(ErrorCode.MetadataTooLarge, S3KeyRules.XmlSafe(ctx.Request.Key)));
                }
                catch (ArgumentException ex)
                {
                    Error invalid = new Error(ErrorCode.InvalidArgument, S3KeyRules.XmlSafe(ctx.Request.Key));
                    invalid.Message = ex.Message;
                    throw new S3Exception(invalid);
                }

                byte[]? expectedMd5 = ContentMd5.Parse(fields[ContentMd5.HeaderName]);
                Stream payload = ctx.Request.PostFile ?? Stream.Null;

                // content-length-range, as the file streams. A trusted proxy (Warden) checked it on the whole form.
                if (!PolicyVerifiedByProxy(ctx) && !String.IsNullOrEmpty(fields["policy"]))
                {
                    S3PostPolicy policy = S3PostPolicy.Parse(fields["policy"]);
                    if (policy.MinimumLength != null || policy.MaximumLength != null) payload = new S3PostLengthStream(payload, policy.MinimumLength, policy.MaximumLength);
                }

                S3PayloadChecksum? checksum = TrackChecksum(ctx, () => FormChecksum(fields, payload));
                // A form without a Content-Type field stores binary/octet-stream, whatever the file part says (Amazon
                // S3, probe POST-5).
                string contentType = String.IsNullOrEmpty(fields["Content-Type"]) ? DefaultPostContentType : fields["Content-Type"]!;
                PepperX.Core.Responses.ObjectWriteResponse written = await _Writes.WriteAsync(ctx.Request.Bucket, ctx.Request.Key, payload, contentType, null, tags, null, false, ctx.Http.Token, null, expiry, attributes, expectedMd5, checksum, null).ConfigureAwait(false);
                S3VersioningHandler.AddVersionHeader(ctx, written.VersionId, false);
                if (checksum != null && checksum.Value != null)
                {
                    ctx.Response.Headers.Set(S3ChecksumAlgorithm.HeaderName(checksum.Algorithm), checksum.Value);
                    ctx.Response.Headers.Set(S3FlexibleChecksum.TypeHeader, S3FlexibleChecksum.TypeName(PepperX.Core.Enums.ChecksumTypeEnum.FullObject));
                }

                PostObjectResult result = new PostObjectResult();
                result.ETag = "\"" + ResolveEtag(null, written.Md5, written.Sha256) + "\"";
                return result;
            }
            catch (Exception ex)
            {
                throw S3ConditionalWrite.Map(ex, ctx.Request.Key);
            }
        }

        /// <summary>
        /// Whether a trusted proxy (an <c>S3.TrustedProxies</c> peer, Warden) says it verified this form's signature and
        /// policy, which named the bucket by the name its client used rather than the node's.
        /// </summary>
        private bool PolicyVerifiedByProxy(S3Context ctx)
        {
            if (!String.Equals(ctx.Http.Request.Headers[S3PostForm.PolicyVerifiedHeader], "true", StringComparison.OrdinalIgnoreCase)) return false;
            IPAddress? peer;
            if (!IPAddress.TryParse(ctx.Http.Request.Source?.IpAddress, out peer)) return false;
            return _Forwarded.IsTrusted(peer);
        }

        /// <summary>
        /// The checksum a form names (an <c>x-amz-checksum-*</c> field, or <c>x-amz-checksum-algorithm</c> alone to have
        /// the node compute that algorithm), or the node's default (D6).
        /// </summary>
        private S3PayloadChecksum? FormChecksum(NameValueCollection fields, Stream payload)
        {
            string? named = fields[ChecksumAlgorithmField];
            S3ChecksumAlgorithmEnum algorithm = S3ChecksumAlgorithmEnum.None;
            if (named != null && !S3ChecksumAlgorithm.TryParse(named.Trim(), out algorithm))
            {
                throw new PepperX.Core.Exceptions.InvalidChecksumException("Value for " + ChecksumAlgorithmField + " header is invalid.");
            }

            S3PayloadChecksum? sent = S3FlexibleChecksum.FromRequest(fields, payload, S3ChecksumAlgorithmEnum.None);
            if (sent != null)
            {
                if (algorithm != S3ChecksumAlgorithmEnum.None && algorithm != sent.Algorithm)
                {
                    throw new PepperX.Core.Exceptions.InvalidChecksumException("Value for " + ChecksumAlgorithmField + " header is invalid.");
                }

                return sent;
            }

            if (algorithm != S3ChecksumAlgorithmEnum.None) return S3PayloadChecksum.Compute(algorithm);
            return _Settings.DefaultChecksumAlgorithm == S3ChecksumAlgorithmEnum.None ? null : S3PayloadChecksum.Compute(_Settings.DefaultChecksumAlgorithm);
        }

        private static Dictionary<string, string>? ParseFormTagging(string? xml)
        {
            if (String.IsNullOrWhiteSpace(xml)) return null;
            Tagging tagging;
            try
            {
                tagging = SerializationHelper.DeserializeXml<Tagging>(xml);
            }
            catch (Exception)
            {
                throw new S3Exception(new Error(ErrorCode.MalformedXML));
            }

            if (tagging == null) throw new S3Exception(new Error(ErrorCode.MalformedXML));
            Dictionary<string, string> tags = FromTagging(tagging);
            return tags.Count > 0 ? tags : null;
        }

        private static List<string> FieldNames(NameValueCollection fields)
        {
            List<string> names = new List<string>();
            foreach (string? name in fields.AllKeys)
            {
                if (name != null) names.Add(name);
            }

            return names;
        }

        #endregion
    }
}
