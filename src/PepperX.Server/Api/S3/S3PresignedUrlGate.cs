namespace PepperX.Server.Api.S3
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Runtime.CompilerServices;
    using System.Security;
    using System.Threading.Tasks;
    using PepperX.Core.S3;
    using S3ServerLibrary;

    /// <summary>
    /// Verifies presigned URLs on a node with <c>S3.AllowAnonymous</c> false (S18). S3Server checks only signatures in
    /// the <c>Authorization</c> header and SigV2 query signing (and that one signs <c>response-*</c> overrides wrongly),
    /// so this runs as its pre-request handler, before S3Server's own check: a presigned request is verified against the
    /// static credential with the shared <see cref="SigV4Presign"/> rules, or <see cref="SigV2Presign"/> for SigV2 query
    /// signing, a refused one is answered here, and an accepted one has its presign
    /// parameters taken off the parsed request and is marked, so S3Server treats it as an anonymous request that
    /// <see cref="IsVerified"/> allows. Thread-safe.
    /// </summary>
    internal sealed class S3PresignedUrlGate
    {
        #region Private-Members

        private readonly Func<string, string?> _SecretFor;
        private readonly Func<DateTime> _Clock;
        private readonly ConditionalWeakTable<S3Context, object> _Verified = new ConditionalWeakTable<S3Context, object>();
        private static readonly object _Mark = new object();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="secretFor">Returns the secret key for an access key, or null when it is unknown.</param>
        /// <param name="clock">UTC clock, or null for <see cref="DateTime.UtcNow"/>.</param>
        /// <exception cref="ArgumentNullException"><paramref name="secretFor"/> is null.</exception>
        internal S3PresignedUrlGate(Func<string, string?> secretFor, Func<DateTime>? clock = null)
        {
            _SecretFor = secretFor ?? throw new ArgumentNullException(nameof(secretFor));
            _Clock = clock ?? (() => DateTime.UtcNow);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// S3Server pre-request handler. Returns false for a request that is not presigned (Signature Version 4 or 2),
        /// and for an accepted presigned request; returns true after answering a refused one.
        /// </summary>
        /// <param name="ctx">Context.</param>
        /// <returns>True when the request was answered.</returns>
        internal async Task<bool> PreRequestAsync(S3Context ctx)
        {
            if (ctx == null || ctx.Http == null || ctx.Request == null) return false;
            string rawQuery = ctx.Http.Request.Query?.Querystring ?? String.Empty;
            bool v4 = SigV4Presign.IsPresigned(rawQuery);
            bool v2 = !v4 && SigV2Presign.IsPresigned(rawQuery);
            if (!v4 && !v2) return false;

            SigV4Request signed = new SigV4Request();
            signed.Method = ctx.Http.Request.Method.ToString().ToUpperInvariant();
            signed.RawPath = ctx.Http.Request.Url.RawWithoutQuery;
            signed.RawQuery = rawQuery;
            signed.Headers = Headers(ctx.Http.Request.Headers);

            if (v4)
            {
                SigV4ParseResult result = SigV4Presign.Verify(signed, _SecretFor, _Clock());
                if (!result.IsValid)
                {
                    await SendErrorAsync(ctx, result.StatusCode, result.ErrorCode ?? S3ErrorCodes.AccessDenied, result.Message ?? "Access Denied.").ConfigureAwait(false);
                    return true;
                }
            }
            else
            {
                // S17: Signature Version 2 signs the path-style resource (/bucket/key) whatever the addressing style, so a
                // virtual-hosted request's bucket, which is in its host, is put back in front of the path.
                if (ctx.Request.RequestStyle == S3RequestStyle.VirtualHostedStyle && !String.IsNullOrEmpty(ctx.Request.Bucket))
                {
                    string path = signed.RawPath ?? "/";
                    signed.RawPath = "/" + ctx.Request.Bucket + (path.StartsWith("/", StringComparison.Ordinal) ? path : "/" + path);
                }

                // SigV2 query signing: S3Server 8.1.2 verifies it, but signs response-* overrides URL-encoded, so a link
                // with response-content-disposition (S08) was refused. Verified here with the decoded values instead.
                SigV2PresignResult result = SigV2Presign.Verify(signed, _SecretFor, _Clock());
                if (!result.IsValid)
                {
                    await SendErrorAsync(ctx, result.StatusCode, result.ErrorCode ?? S3ErrorCodes.AccessDenied, result.Message ?? "Access Denied.").ConfigureAwait(false);
                    return true;
                }
            }

            // Accepted: S3Server would treat the presign parameters as authentication material it cannot verify.
            NameValueCollection? elements = ctx.Http.Request.Query?.Elements;
            if (elements != null)
            {
                foreach (string name in v4 ? SigV4Presign.QueryParameters : SigV2Presign.QueryParameters) elements.Remove(name);
            }

            ctx.Request.Authorization = null;
            ctx.Request.AccessKey = null;
            ctx.Request.Signature = null;
            ctx.Request.Expires = null;
            _Verified.AddOrUpdate(ctx, _Mark);
            return false;
        }

        /// <summary>
        /// Whether <see cref="PreRequestAsync"/> accepted the request's presigned URL.
        /// </summary>
        /// <param name="ctx">Context.</param>
        /// <returns>True when verified.</returns>
        internal bool IsVerified(S3Context ctx)
        {
            if (ctx == null) return false;
            return _Verified.TryGetValue(ctx, out object? _);
        }

        #endregion

        #region Private-Methods

        private static Dictionary<string, string> Headers(NameValueCollection? headers)
        {
            Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (headers == null) return result;
            foreach (string? name in headers.AllKeys)
            {
                if (String.IsNullOrEmpty(name)) continue;
                string[]? values = headers.GetValues(name);
                result[name] = values == null ? String.Empty : String.Join(",", values);
            }

            return result;
        }

        private static async Task SendErrorAsync(S3Context ctx, int status, string code, string message)
        {
            string requestId = SecurityElement.Escape(ctx.Request.RequestId ?? String.Empty) ?? String.Empty;
            string xml = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>"
                + "<Error><Code>" + SecurityElement.Escape(code) + "</Code><Message>" + SecurityElement.Escape(message) + "</Message>"
                + "<RequestId>" + requestId + "</RequestId></Error>";
            ctx.Response.StatusCode = status;
            ctx.Response.ContentType = "application/xml";
            await ctx.Response.Send(xml).ConfigureAwait(false);
        }

        #endregion
    }
}
