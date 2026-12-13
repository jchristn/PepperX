namespace PepperX.Core.S3
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Text.RegularExpressions;

    /// <summary>
    /// <c>ListBuckets</c> paging as Amazon S3 defines it (S3_IMPROVEMENTS_PLAN.md S04), shared by the node and Warden:
    /// the <c>max-buckets</c> argument (1 to 10,000; without it every bucket is returned) and the opaque
    /// <c>continuation-token</c>. Buckets are listed in name order (UTF-8 byte order), and a token resumes after the last
    /// bucket of the previous page. A token is bound to a scope (the tenant through Warden, empty on a node), so a token
    /// issued in one scope is refused in another with Amazon S3's <c>400 InvalidArgument</c>. Thread-safe.
    /// </summary>
    public static class S3BucketListing
    {
        #region Public-Members

        /// <summary>
        /// Name of the page size argument.
        /// </summary>
        public const string MaxBucketsArgument = "max-buckets";

        /// <summary>
        /// Name of the continuation token argument.
        /// </summary>
        public const string ContinuationTokenArgument = "continuation-token";

        /// <summary>
        /// Name of the prefix argument.
        /// </summary>
        public const string PrefixArgument = "prefix";

        /// <summary>
        /// Name of the region filter argument.
        /// </summary>
        public const string BucketRegionArgument = "bucket-region";

        /// <summary>
        /// The largest <c>max-buckets</c> Amazon S3 accepts: 10,000.
        /// </summary>
        public const int MaxBucketsLimit = 10000;

        /// <summary>
        /// Amazon S3's message for a continuation token it did not issue.
        /// </summary>
        public const string InvalidTokenMessage = "The continuation token provided is incorrect";

        /// <summary>
        /// Amazon S3's message for a <c>max-buckets</c> outside 1 to 10,000.
        /// </summary>
        public const string MaxBucketsRangeMessage = "Argument max-buckets must be an integer between 1 and 10000";

        /// <summary>
        /// Amazon S3's message for a <c>max-buckets</c> that is not an integer.
        /// </summary>
        public const string MaxBucketsFormatMessage = "Provided max-buckets not an integer or within integer range";

        /// <summary>
        /// Amazon S3's message for a <c>bucket-region</c> naming a valid region other than the endpoint's (observed
        /// 2026-12-12, S01.4: <c>eu-west-3</c> sent to the <c>us-west-1</c> endpoint).
        /// </summary>
        public const string OtherRegionMessage = "Requests with bucket-region specified must be made to the corresponding regional endpoint";

        /// <summary>
        /// The pattern a <c>bucket-region</c> must match to be taken as an AWS region name: two lowercase letters, one or
        /// more lowercase words, and a number, each joined by a hyphen (<c>us-west-1</c>, <c>us-gov-west-1</c>,
        /// <c>ap-southeast-2</c>, <c>eu-central-1</c>). PepperX keeps no list of AWS regions, so a name of this shape
        /// that is not the endpoint's region is answered as another region, and anything else as an invalid one.
        /// </summary>
        public const string RegionNamePattern = @"^[a-z]{2}(-[a-z]+)+-\d+$";

        #endregion

        #region Private-Members

        private const string _Version = "b1";

        private static readonly Regex _RegionName = new Regex(RegionNamePattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

        #endregion

        #region Public-Methods

        /// <summary>
        /// Amazon S3's message for a <c>bucket-region</c> that is not an AWS region name (observed 2026-12-12, S01.4).
        /// </summary>
        /// <param name="value">The argument as sent.</param>
        /// <returns>The message.</returns>
        public static string InvalidRegionMessage(string value)
        {
            return "Argument value " + value + " is not a valid AWS Region";
        }

        /// <summary>
        /// Check <c>bucket-region</c> against the regions this endpoint answers for. Amazon S3 serves a
        /// <c>bucket-region</c> listing only at that region's endpoint (S01.4).
        /// </summary>
        /// <param name="filter">The <c>bucket-region</c> argument, or null when absent.</param>
        /// <param name="endpointRegions">The endpoint's regions: <c>S3.Region</c> on a node, the
        /// <c>DataPlane.S3Protocol.Regions</c> entries through Warden.</param>
        /// <returns>Null when absent, empty, or one of <paramref name="endpointRegions"/> (case-sensitive); otherwise
        /// the <c>400 InvalidArgument</c> message: <see cref="OtherRegionMessage"/> for a name that matches
        /// <see cref="RegionNamePattern"/>, <see cref="InvalidRegionMessage"/> for anything else.</returns>
        public static string? CheckBucketRegion(string? filter, IEnumerable<string> endpointRegions)
        {
            ArgumentNullException.ThrowIfNull(endpointRegions);
            if (String.IsNullOrEmpty(filter)) return null;
            foreach (string region in endpointRegions)
            {
                if (String.Equals(filter, region, StringComparison.Ordinal)) return null;
            }

            return _RegionName.IsMatch(filter) ? OtherRegionMessage : InvalidRegionMessage(filter);
        }

        /// <summary>
        /// True when a <c>ListBuckets</c> request carries any of <c>prefix</c>, <c>max-buckets</c>,
        /// <c>continuation-token</c>, or <c>bucket-region</c>. Amazon S3 includes <c>BucketRegion</c> on every bucket of
        /// such a response and omits it from a request with none of them (observed 2026-12-12, S01.4).
        /// </summary>
        /// <param name="prefix">The <c>prefix</c> argument, or null.</param>
        /// <param name="maxBuckets">The <c>max-buckets</c> argument as sent, or null.</param>
        /// <param name="continuationToken">The <c>continuation-token</c> argument, or null.</param>
        /// <param name="bucketRegion">The <c>bucket-region</c> argument, or null.</param>
        /// <returns>True when <c>BucketRegion</c> is returned.</returns>
        public static bool IsParameterized(string? prefix, string? maxBuckets, string? continuationToken, string? bucketRegion)
        {
            return !String.IsNullOrEmpty(prefix)
                || !String.IsNullOrEmpty(maxBuckets)
                || !String.IsNullOrEmpty(continuationToken)
                || !String.IsNullOrEmpty(bucketRegion);
        }

        /// <summary>
        /// Parse <c>max-buckets</c>.
        /// </summary>
        /// <param name="raw">The argument as sent, or null when absent.</param>
        /// <param name="value">The page size, or null when the argument is absent (every bucket).</param>
        /// <returns>Null when valid; otherwise Amazon S3's <c>InvalidArgument</c> message.</returns>
        public static string? ParseMaxBuckets(string? raw, out int? value)
        {
            value = null;
            if (raw == null) return null;
            if (!Int32.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int parsed)) return MaxBucketsFormatMessage;
            if (parsed < 1 || parsed > MaxBucketsLimit) return MaxBucketsRangeMessage;
            value = parsed;
            return null;
        }

        /// <summary>
        /// Build the continuation token that resumes after a bucket.
        /// </summary>
        /// <param name="scope">The scope the token is valid in: the tenant ID through Warden, empty on a node.</param>
        /// <param name="lastName">The last bucket name returned.</param>
        /// <returns>The opaque token (base64url).</returns>
        /// <exception cref="ArgumentException"><paramref name="lastName"/> is null or empty.</exception>
        public static string EncodeToken(string? scope, string lastName)
        {
            ArgumentException.ThrowIfNullOrEmpty(lastName);
            string plain = _Version + "\n" + (scope ?? String.Empty) + "\n" + lastName;
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(plain)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        /// <summary>
        /// Read a continuation token.
        /// </summary>
        /// <param name="token">The token as sent.</param>
        /// <param name="scope">The scope of this request: the tenant ID through Warden, empty on a node.</param>
        /// <param name="lastName">The bucket name to resume after, when the token is valid.</param>
        /// <returns>True when the token was issued by <see cref="EncodeToken"/> in the same scope.</returns>
        public static bool TryDecodeToken(string? token, string? scope, out string lastName)
        {
            lastName = String.Empty;
            if (String.IsNullOrEmpty(token) || token.Length > 2048) return false;
            string plain;
            try
            {
                string b64 = token.Replace('-', '+').Replace('_', '/');
                switch (b64.Length % 4)
                {
                    case 1: return false;
                    case 2: b64 += "=="; break;
                    case 3: b64 += "="; break;
                }

                plain = new UTF8Encoding(false, true).GetString(Convert.FromBase64String(b64));
            }
            catch (Exception ex) when (ex is FormatException || ex is ArgumentException)
            {
                return false;
            }

            int first = plain.IndexOf('\n', StringComparison.Ordinal);
            if (first < 0 || !String.Equals(plain.Substring(0, first), _Version, StringComparison.Ordinal)) return false;
            int second = plain.IndexOf('\n', first + 1);
            if (second < 0) return false;
            if (!String.Equals(plain.Substring(first + 1, second - first - 1), scope ?? String.Empty, StringComparison.Ordinal)) return false;
            string name = plain.Substring(second + 1);
            if (name.Length == 0 || name.IndexOf('\n', StringComparison.Ordinal) >= 0) return false;
            lastName = name;
            return true;
        }

        /// <summary>
        /// True when a bucket in <paramref name="bucketRegion"/> matches the <c>bucket-region</c> filter.
        /// </summary>
        /// <param name="filter">The <c>bucket-region</c> argument, or null when absent.</param>
        /// <param name="bucketRegion">The bucket's region.</param>
        /// <returns>True when there is no filter or the regions are equal (case-sensitive, as AWS compares them).</returns>
        public static bool RegionMatches(string? filter, string bucketRegion)
        {
            return String.IsNullOrEmpty(filter) || String.Equals(filter, bucketRegion, StringComparison.Ordinal);
        }

        #endregion
    }
}
