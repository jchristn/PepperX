namespace PepperX.Core.S3
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// HTTP conditional request headers (<c>If-Match</c>, <c>If-None-Match</c>, <c>If-Modified-Since</c>,
    /// <c>If-Unmodified-Since</c>) and their evaluation against an object's ETag and last-modified time, in RFC 9110
    /// section 13.2.2 order with Amazon S3's precedence (S3_IMPROVEMENTS_PLAN.md S12):
    /// <list type="number">
    /// <item><c>If-Match</c>: when it does not match, <c>412</c>. When it is present, <c>If-Unmodified-Since</c> is not
    /// evaluated, so a true <c>If-Match</c> overrides a false <c>If-Unmodified-Since</c>.</item>
    /// <item>Otherwise <c>If-Unmodified-Since</c>: when the object was modified after it, <c>412</c>.</item>
    /// <item><c>If-None-Match</c>: when it matches, <see cref="S3PreconditionOutcomeEnum.NotModified"/>. When it is
    /// present, <c>If-Modified-Since</c> is not evaluated, so a false <c>If-None-Match</c> decides alone (a true
    /// <c>If-Modified-Since</c> beside it changes nothing).</item>
    /// <item>Otherwise <c>If-Modified-Since</c>: when the object was not modified after it,
    /// <see cref="S3PreconditionOutcomeEnum.NotModified"/>.</item>
    /// </list>
    /// One implementation serves <c>GetObject</c> and <c>HeadObject</c>, the <c>x-amz-copy-source-if-*</c> conditions
    /// of <c>CopyObject</c> and <c>UploadPartCopy</c> (which answer <see cref="S3PreconditionOutcomeEnum.NotModified"/>
    /// with <c>412</c>), and the conditional writes of S13 (<see cref="EvaluateAbsent"/> for a key with no object).
    /// </summary>
    public sealed class S3Preconditions
    {
        #region Public-Members

        /// <summary>
        /// Header name of <see cref="IfMatch"/>.
        /// </summary>
        public const string IfMatchHeader = "If-Match";

        /// <summary>
        /// Header name of <see cref="IfNoneMatch"/>.
        /// </summary>
        public const string IfNoneMatchHeader = "If-None-Match";

        /// <summary>
        /// Header name of <see cref="IfModifiedSince"/>.
        /// </summary>
        public const string IfModifiedSinceHeader = "If-Modified-Since";

        /// <summary>
        /// Header name of <see cref="IfUnmodifiedSince"/>.
        /// </summary>
        public const string IfUnmodifiedSinceHeader = "If-Unmodified-Since";

        /// <summary>
        /// Entity tags of <c>If-Match</c> as sent (quoted, possibly <c>W/</c>-prefixed, or <c>*</c>), or null when absent.
        /// </summary>
        public IReadOnlyList<string>? IfMatch { get; set; } = null;

        /// <summary>
        /// Entity tags of <c>If-None-Match</c> as sent, or null when absent.
        /// </summary>
        public IReadOnlyList<string>? IfNoneMatch { get; set; } = null;

        /// <summary>
        /// <c>If-Modified-Since</c> in UTC, or null when absent or not a valid HTTP date (which RFC 9110 ignores).
        /// </summary>
        public DateTime? IfModifiedSince { get; set; } = null;

        /// <summary>
        /// <c>If-Unmodified-Since</c> in UTC, or null when absent or not a valid HTTP date.
        /// </summary>
        public DateTime? IfUnmodifiedSince { get; set; } = null;

        /// <summary>
        /// True when at least one condition is present.
        /// </summary>
        public bool Any => HasTags(IfMatch) || HasTags(IfNoneMatch) || IfModifiedSince.HasValue || IfUnmodifiedSince.HasValue;

        /// <summary>
        /// True when an entity-tag condition (<c>If-Match</c> or <c>If-None-Match</c>) is present, so the caller needs
        /// the object's ETag (for a structured value, the ETag of its rendered envelope).
        /// </summary>
        public bool NeedsEtag => HasTags(IfMatch) || HasTags(IfNoneMatch);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with no conditions.
        /// </summary>
        public S3Preconditions()
        {
        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="ifMatch">If-Match entity tags, or null.</param>
        /// <param name="ifNoneMatch">If-None-Match entity tags, or null.</param>
        /// <param name="ifModifiedSince">If-Modified-Since, or null.</param>
        /// <param name="ifUnmodifiedSince">If-Unmodified-Since, or null.</param>
        public S3Preconditions(IReadOnlyList<string>? ifMatch, IReadOnlyList<string>? ifNoneMatch, DateTime? ifModifiedSince, DateTime? ifUnmodifiedSince)
        {
            IfMatch = ifMatch;
            IfNoneMatch = ifNoneMatch;
            IfModifiedSince = ifModifiedSince;
            IfUnmodifiedSince = ifUnmodifiedSince;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Evaluate the conditions against an existing object.
        /// </summary>
        /// <param name="etag">The object's ETag, quoted or not (<c>"abc"</c> or <c>abc</c>). May be null or empty when
        /// <see cref="NeedsEtag"/> is false.</param>
        /// <param name="lastModifiedUtc">The time of the object's last write. Compared at whole seconds, the resolution of
        /// an HTTP date.</param>
        /// <returns>The outcome and the header that decided it.</returns>
        public S3PreconditionResult Evaluate(string? etag, DateTime lastModifiedUtc)
        {
            DateTime modified = TruncateToSecond(lastModifiedUtc);

            if (HasTags(IfMatch))
            {
                if (!Matches(IfMatch!, etag)) return new S3PreconditionResult(S3PreconditionOutcomeEnum.PreconditionFailed, IfMatchHeader);
            }
            else if (IfUnmodifiedSince.HasValue && modified > TruncateToSecond(IfUnmodifiedSince.Value))
            {
                return new S3PreconditionResult(S3PreconditionOutcomeEnum.PreconditionFailed, IfUnmodifiedSinceHeader);
            }

            if (HasTags(IfNoneMatch))
            {
                if (Matches(IfNoneMatch!, etag)) return new S3PreconditionResult(S3PreconditionOutcomeEnum.NotModified, IfNoneMatchHeader);
            }
            else if (IfModifiedSince.HasValue && modified <= TruncateToSecond(IfModifiedSince.Value))
            {
                return new S3PreconditionResult(S3PreconditionOutcomeEnum.NotModified, IfModifiedSinceHeader);
            }

            return S3PreconditionResult.Passed;
        }

        /// <summary>
        /// Evaluate the conditions against a key that has no current object (for the conditional writes of S13):
        /// <c>If-Match</c> fails (no entity matches, not even <c>*</c>); <c>If-None-Match</c> holds, <c>*</c> included;
        /// the date conditions do not apply.
        /// </summary>
        /// <returns>The outcome and the header that decided it.</returns>
        public S3PreconditionResult EvaluateAbsent()
        {
            if (HasTags(IfMatch)) return new S3PreconditionResult(S3PreconditionOutcomeEnum.PreconditionFailed, IfMatchHeader);
            return S3PreconditionResult.Passed;
        }

        /// <summary>
        /// The entity-tag conditions of an HTTP request from its raw <c>If-Match</c> and <c>If-None-Match</c> values (for
        /// protocols other than S3, whose server parses them; REST conditional writes, S13.4). Each value is a
        /// comma-separated list of entity tags or <c>*</c>; an absent or blank value is no condition.
        /// </summary>
        /// <param name="ifMatch">Raw <c>If-Match</c>, or null.</param>
        /// <param name="ifNoneMatch">Raw <c>If-None-Match</c>, or null.</param>
        /// <returns>Conditions; empty when neither header carries a tag.</returns>
        public static S3Preconditions FromEntityTagHeaders(string? ifMatch, string? ifNoneMatch)
        {
            return new S3Preconditions(ParseEntityTags(ifMatch), ParseEntityTags(ifNoneMatch), null, null);
        }

        /// <summary>
        /// Split a raw entity-tag list header (<c>"a", W/"b"</c> or <c>*</c>) into its tags, or null when it has none.
        /// Commas inside a quoted tag are kept.
        /// </summary>
        /// <param name="header">Raw header value, or null.</param>
        /// <returns>Tags as sent (quotes kept), or null.</returns>
        public static IReadOnlyList<string>? ParseEntityTags(string? header)
        {
            if (String.IsNullOrWhiteSpace(header)) return null;
            List<string> tags = new List<string>();
            int start = 0;
            bool quoted = false;
            for (int i = 0; i <= header.Length; i++)
            {
                if (i < header.Length)
                {
                    char c = header[i];
                    if (c == '"') quoted = !quoted;
                    if (c != ',' || quoted) continue;
                }

                string tag = header.Substring(start, i - start).Trim();
                if (tag.Length > 0) tags.Add(tag);
                start = i + 1;
            }

            return tags.Count > 0 ? tags : null;
        }

        /// <summary>
        /// Whether an entity tag list matches an ETag: <c>*</c> matches any existing object; otherwise each tag is
        /// compared with its quotes and any <c>W/</c> prefix removed, ignoring case (PepperX ETags are lowercase hex).
        /// </summary>
        /// <param name="tags">Entity tags as sent.</param>
        /// <param name="etag">The object's ETag, quoted or not.</param>
        /// <returns>True on a match.</returns>
        public static bool Matches(IEnumerable<string> tags, string? etag)
        {
            if (tags == null) return false;
            string target = Unquote(etag);
            foreach (string raw in tags)
            {
                if (raw == null) continue;
                string candidate = raw.Trim();
                if (candidate == "*") return true;
                if (candidate.StartsWith("W/", StringComparison.Ordinal)) candidate = candidate.Substring(2);
                candidate = Unquote(candidate);
                if (candidate.Length > 0 && String.Equals(candidate, target, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>
        /// A time truncated to whole seconds, in UTC.
        /// </summary>
        /// <param name="value">Time; a local time is converted to UTC, an unspecified one is taken as UTC.</param>
        /// <returns>The time at second precision.</returns>
        public static DateTime TruncateToSecond(DateTime value)
        {
            DateTime utc = value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value;
            return new DateTime(utc.Ticks - (utc.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);
        }

        #endregion

        #region Private-Methods

        private static bool HasTags(IReadOnlyList<string>? tags)
        {
            return tags != null && tags.Count > 0;
        }

        private static string Unquote(string? value)
        {
            if (String.IsNullOrEmpty(value)) return String.Empty;
            return value.Trim().Trim('"');
        }

        #endregion
    }
}
