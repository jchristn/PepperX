namespace PepperX.Core.S3
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Recognizes AWS Signature Version 2 query-string authentication (presigned URLs carrying <c>AWSAccessKeyId</c>,
    /// <c>Expires</c>, and <c>Signature</c>), what boto3 makes by default for a custom endpoint. S3Server verifies these
    /// URLs itself (since 8.2.0 over the decoded <c>response-*</c> values, as Amazon S3 signs them); the node only refuses
    /// one that also carries an <c>Authorization</c> header (<see cref="MixedAuthenticationMessage"/>). Stateless and
    /// thread-safe.
    /// </summary>
    public static class SigV2Presign
    {
        #region Public-Members

        /// <summary>
        /// Amazon S3's message for a request authenticated more than one way (<c>400 InvalidRequest</c>).
        /// </summary>
        public const string MixedAuthenticationMessage = "Only one auth mechanism allowed; only the X-Amz-Algorithm query parameter, Signature query string parameter or the Authorization header should be specified.";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether a query string carries Signature Version 2 query authentication: <c>AWSAccessKeyId</c> and
        /// <c>Signature</c>, and no Signature Version 4 parameters.
        /// </summary>
        /// <param name="rawQuery">Query string as received, with or without the leading <c>?</c>; null is empty.</param>
        /// <returns>True when the request is presigned with Signature Version 2.</returns>
        public static bool IsPresigned(string? rawQuery)
        {
            if (String.IsNullOrEmpty(rawQuery)) return false;
            if (SigV4Presign.IsPresigned(rawQuery)) return false;
            Dictionary<string, string> query = SigV4.QueryValues(rawQuery);
            return query.ContainsKey("AWSAccessKeyId") && query.ContainsKey("Signature");
        }

        #endregion
    }
}
