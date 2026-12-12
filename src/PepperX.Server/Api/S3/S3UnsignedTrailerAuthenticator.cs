namespace PepperX.Server.Api.S3
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Runtime.CompilerServices;
    using PepperX.Core.S3;
    using PepperX.Core.Settings;
    using S3ServerLibrary;
    using S3ServerLibrary.S3Objects;

    /// <summary>
    /// Verifies Signature Version 4 header signatures of <c>STREAMING-UNSIGNED-PAYLOAD-TRAILER</c> uploads on a node with
    /// <c>S3.AllowAnonymous</c> false (S05). S3Server 8.1.5 knows the other streaming modes but checks this one as if the
    /// payload hash were the SHA-256 of the body, so every such upload (<c>aws s3 cp</c> at its defaults, and every SDK
    /// over HTTPS) failed with <c>403 SignatureDoesNotMatch</c>. The signature is checked here instead, with the shared
    /// verifier Warden uses (<see cref="SigV4"/>), from S3Server's pre-request handler; a request that passes has its
    /// authentication fields cleared so S3Server treats it as anonymous, and <see cref="IsVerified"/> lets
    /// <c>Service.IsAnonymousRequestAllowed</c> accept exactly those. A request that fails gets the same answers S3Server
    /// gives: <c>403 AccessDenied</c> for an unknown access key, <c>403 SignatureDoesNotMatch</c> for a wrong signature.
    /// This mode has no chunk or trailer signatures; the signed streaming modes' are verified while the body is read
    /// (<see cref="SigV4ChunkVerifier"/>, S19). Thread-safe.
    /// </summary>
    public sealed class S3UnsignedTrailerAuthenticator
    {
        #region Private-Members

        private readonly S3Settings _Settings;
        private readonly ConditionalWeakTable<S3Context, object> _Verified = new ConditionalWeakTable<S3Context, object>();
        private static readonly object _Marker = new object();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the authenticator.
        /// </summary>
        /// <param name="settings">S3 settings (the static credential).</param>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> is null.</exception>
        public S3UnsignedTrailerAuthenticator(S3Settings settings)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether a request is one this class verifies: authentication is on, the request is signed with Signature
        /// Version 4 in the <c>Authorization</c> header, and its payload mode is
        /// <c>STREAMING-UNSIGNED-PAYLOAD-TRAILER</c>.
        /// </summary>
        /// <param name="ctx">Request context.</param>
        /// <returns>True when <see cref="Verify"/> should run.</returns>
        public bool Applies(S3Context ctx)
        {
            if (_Settings.AllowAnonymous || ctx?.Http?.Request?.Headers == null) return false;
            NameValueCollection headers = ctx.Http.Request.Headers;
            string? authorization = headers["Authorization"];
            if (String.IsNullOrEmpty(authorization) || !authorization.TrimStart().StartsWith(SigV4.Algorithm + " ", StringComparison.Ordinal)) return false;
            return S3PayloadMode.Parse(headers[S3PayloadMode.ContentSha256Header]) == S3PayloadModeEnum.StreamingUnsignedTrailer;
        }

        /// <summary>
        /// Verify the request's signature against the static credential. On success the request is marked verified and
        /// its parsed authentication fields are cleared, so S3Server's own check (which cannot verify this mode) treats
        /// it as anonymous and asks <see cref="IsVerified"/>.
        /// </summary>
        /// <param name="ctx">Request context.</param>
        /// <exception cref="ArgumentNullException"><paramref name="ctx"/> is null.</exception>
        /// <exception cref="S3Exception">The signature is malformed, names another access key, or does not match.</exception>
        public void Verify(S3Context ctx)
        {
            ArgumentNullException.ThrowIfNull(ctx);
            SigV4Request request = Build(ctx);
            SigV4ParseResult parsed = SigV4.Parse(request);
            if (!parsed.IsValid || parsed.Signature == null || parsed.Signature.IsPresigned)
            {
                throw Refuse(parsed.ErrorCode, parsed.Message);
            }

            SigV4Signature signature = parsed.Signature;
            if (String.IsNullOrEmpty(_Settings.StaticSecretKey) || !String.Equals(signature.AccessKey, _Settings.StaticAccessKey, StringComparison.Ordinal))
            {
                throw new S3Exception(new Error(ErrorCode.AccessDenied));
            }

            if (!SigV4.Matches(SigV4.Compute(request, signature, _Settings.StaticSecretKey), signature.Signature))
            {
                throw new S3Exception(new Error(ErrorCode.SignatureDoesNotMatch));
            }

            _Verified.AddOrUpdate(ctx, _Marker);
            ctx.Request.Authorization = null;
            ctx.Request.AccessKey = null;
            ctx.Request.Signature = null;
        }

        /// <summary>
        /// Whether <see cref="Verify"/> accepted this request.
        /// </summary>
        /// <param name="ctx">Request context.</param>
        /// <returns>True when verified here.</returns>
        public bool IsVerified(S3Context ctx)
        {
            return ctx != null && _Verified.TryGetValue(ctx, out _);
        }

        /// <summary>
        /// The request as the shared Signature Version 4 code sees it: method, raw path and query, and headers.
        /// </summary>
        /// <param name="ctx">Request context.</param>
        /// <returns>The request.</returns>
        internal static SigV4Request Build(S3Context ctx)
        {
            SigV4Request request = new SigV4Request();
            request.Method = ctx.Http.Request.Method.ToString().ToUpperInvariant();
            request.RawPath = ctx.Http.Request.Url?.RawWithoutQuery ?? "/";
            request.RawQuery = ctx.Http.Request.Query?.Querystring ?? String.Empty;
            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            NameValueCollection source = ctx.Http.Request.Headers;
            foreach (string? name in source.AllKeys)
            {
                if (String.IsNullOrEmpty(name)) continue;
                string? value = source[name];
                if (value != null) headers[name] = value;
            }

            request.Headers = headers;
            return request;
        }

        #endregion

        #region Private-Methods

        private static S3Exception Refuse(string? code, string? message)
        {
            ErrorCode parsed;
            if (String.IsNullOrEmpty(code) || !Enum.TryParse<ErrorCode>(code, out parsed)) parsed = ErrorCode.AccessDenied;
            Error error = new Error(parsed);
            if (!String.IsNullOrEmpty(message)) error.Message = message;
            return new S3Exception(error);
        }

        #endregion
    }
}
