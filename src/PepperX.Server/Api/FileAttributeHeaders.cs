namespace PepperX.Server.Api
{
    using System;
    using System.Collections.Specialized;
    using System.Globalization;
    using PepperX.Core;
    using PepperX.Core.Models;

    /// <summary>
    /// File attributes on REST and S3 requests and responses (archive/FILE_PROTOCOLS_PLAN.md FP1.6, design/files/DX.md):
    /// <c>x-pepperx-object-id</c>, <c>x-pepperx-file-mode</c>, <c>-uid</c>, <c>-gid</c>, <c>-mtime</c>, and
    /// <c>x-pepperx-change-counter</c>.
    /// </summary>
    public static class FileAttributeHeaders
    {
        #region Private-Members

        private const string _TimeFormat = "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Add the response headers for an object version.
        /// </summary>
        /// <param name="headers">Response headers.</param>
        /// <param name="extent">The version, or null to add nothing.</param>
        public static void Add(NameValueCollection headers, Extent? extent)
        {
            if (extent == null) return;
            Add(headers, FileAttributes.From(extent));
        }

        /// <summary>
        /// Add the response headers for an attribute block.
        /// </summary>
        /// <param name="headers">Response headers.</param>
        /// <param name="attributes">Attributes, or null to add nothing.</param>
        public static void Add(NameValueCollection headers, FileAttributes? attributes)
        {
            if (headers == null) throw new ArgumentNullException(nameof(headers));
            if (attributes == null || !attributes.ObjectId.HasValue) return;
            try
            {
                headers.Add(Constants.ObjectIdHeader, attributes.ObjectId.Value.ToString(CultureInfo.InvariantCulture));
                if (attributes.Mode != null) headers.Add(Constants.FileModeHeader, attributes.Mode);
                if (attributes.Uid.HasValue) headers.Add(Constants.FileUidHeader, attributes.Uid.Value.ToString(CultureInfo.InvariantCulture));
                if (attributes.Gid.HasValue) headers.Add(Constants.FileGidHeader, attributes.Gid.Value.ToString(CultureInfo.InvariantCulture));
                if (attributes.ModifiedUtc.HasValue) headers.Add(Constants.FileMtimeHeader, attributes.ModifiedUtc.Value.ToUniversalTime().ToString(_TimeFormat, CultureInfo.InvariantCulture));
                if (attributes.ChangeCounter.HasValue) headers.Add(Constants.ChangeCounterHeader, attributes.ChangeCounter.Value.ToString(CultureInfo.InvariantCulture));
            }
            catch (InvalidOperationException)
            {
                // Headers already sent; the attributes are still in the metadata.
            }
        }

        /// <summary>
        /// The attributes a write's request headers set, or null when it sets none.
        /// </summary>
        /// <param name="headers">Request headers.</param>
        /// <returns>Attributes to apply, or null.</returns>
        /// <exception cref="ArgumentException">A header value is not valid; the message names it.</exception>
        public static FileAttributes? Parse(NameValueCollection headers)
        {
            if (headers == null) throw new ArgumentNullException(nameof(headers));
            string? mode = headers[Constants.FileModeHeader];
            string? uid = headers[Constants.FileUidHeader];
            string? gid = headers[Constants.FileGidHeader];
            string? mtime = headers[Constants.FileMtimeHeader];
            if (mode == null && uid == null && gid == null && mtime == null) return null;
            FileAttributes attributes = new FileAttributes();
            if (mode != null) attributes.Mode = mode.Trim();
            if (uid != null) attributes.Uid = ParseId(uid, Constants.FileUidHeader);
            if (gid != null) attributes.Gid = ParseId(gid, Constants.FileGidHeader);
            if (mtime != null)
            {
                DateTime parsed;
                if (!DateTime.TryParse(mtime.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out parsed))
                    throw new ArgumentException(Constants.FileMtimeHeader + " must be an ISO 8601 time.");
                attributes.ModifiedUtc = DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
            }
            return attributes;
        }

        #endregion

        #region Private-Methods

        private static long ParseId(string text, string header)
        {
            long value;
            if (!Int64.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value))
                throw new ArgumentException(header + " must be a number from 0 to " + PepperX.Core.Settings.FilesSettings.MaxPosixId + ".");
            return value;
        }

        #endregion
    }
}
