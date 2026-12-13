namespace PepperX.Server.Api.S3
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enums;
    using PepperX.Core.S3;
    using PepperX.Core.Settings;
    using S3ServerLibrary;
    using S3ServerLibrary.S3Objects;

    /// <summary>
    /// Applies <see cref="S3HeaderPolicy"/> on the S3 listener (S15 in <c>S3_IMPROVEMENTS_PLAN.md</c>): runs in the
    /// authenticated request handler, before any callback, so a refused request reads no body and changes nothing.
    /// With <see cref="S3Settings.AttestEncryptionAtRest"/>, it also marks the response of every object write and read
    /// with <c>x-amz-server-side-encryption: AES256</c>. Thread-safe.
    /// </summary>
    public static class S3HeaderCheck
    {
        #region Public-Methods

        /// <summary>
        /// Refuse a request whose headers ask for something this node cannot honor, or mark its response as encrypted
        /// at rest when the node attests to it.
        /// </summary>
        /// <param name="ctx">The request.</param>
        /// <param name="operation">Operation name, as <see cref="S3Operations.Match"/> returns it, or null. Null for a
        /// request without a query string is resolved here from the method, the path, and <c>x-amz-copy-source</c>.</param>
        /// <param name="settings">S3 settings.</param>
        /// <param name="ownerId">The owner ID this node reports, which <c>x-amz-expected-bucket-owner</c> must equal.</param>
        /// <exception cref="ArgumentNullException"><paramref name="ctx"/>, <paramref name="settings"/>, or
        /// <paramref name="ownerId"/> is null.</exception>
        /// <exception cref="S3Exception">A header is refused: <c>501 NotImplemented</c>, <c>400 InvalidStorageClass</c>,
        /// <c>400 InvalidArgument</c>, or <c>403 AccessDenied</c>.</exception>
        public static void Enforce(S3Context ctx, string? operation, S3Settings settings, string ownerId)
        {
            if (ctx == null) throw new ArgumentNullException(nameof(ctx));
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (ownerId == null) throw new ArgumentNullException(nameof(ownerId));

            if (operation == null) operation = WithoutQuery(ctx);
            S3HeaderRefusal? refusal = S3HeaderPolicy.Evaluate(operation, name => ctx.Http.Request.Headers[name], settings.AttestEncryptionAtRest, ownerId);
            if (refusal != null)
            {
                S3RequestTelemetry.Of(ctx).RefusedHeaderFamily = S3TelemetryLabels.HeaderFamily(refusal.Header);
                ErrorCode code;
                if (!Enum.TryParse<ErrorCode>(refusal.Code, false, out code)) code = ErrorCode.InvalidArgument;
                Error error = new Error(code);
                error.Message = refusal.Message;
                throw new S3Exception(error);
            }

            if (settings.AttestEncryptionAtRest && S3HeaderPolicy.ReportsEncryption(operation))
            {
                ctx.Response.Headers[S3HeaderPolicy.ServerSideEncryptionHeader] = S3HeaderPolicy.Aes256;
            }
        }

        #endregion

        #region Private-Methods

        private static string? WithoutQuery(S3Context ctx)
        {
            string? raw = ctx.Http.Request.Url?.RawWithQuery;
            if (raw != null && raw.IndexOf('?') >= 0) return null;

            S3RequestLevelEnum level = String.IsNullOrEmpty(ctx.Request.Bucket)
                ? S3RequestLevelEnum.Service
                : (String.IsNullOrEmpty(ctx.Request.Key) ? S3RequestLevelEnum.Bucket : S3RequestLevelEnum.Object);
            bool copySource = !String.IsNullOrWhiteSpace(ctx.Request.RetrieveHeaderValue("x-amz-copy-source"));
            return S3Operations.Match(ctx.Http.Request.Method.ToString(), level, new Dictionary<string, string>(), copySource).Operation;
        }

        #endregion
    }
}
