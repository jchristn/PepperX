namespace PepperX.Server.Api.S3
{
    using System;
    using System.Collections.Specialized;
    using System.Web;
    using S3ServerLibrary;
    using S3ServerLibrary.S3Objects;

    /// <summary>
    /// The <c>response-*</c> query parameters of a <c>GetObject</c> or <c>HeadObject</c> (S3_IMPROVEMENTS_PLAN.md
    /// S08.4): <c>response-content-type</c>, <c>response-content-language</c>, <c>response-expires</c>,
    /// <c>response-cache-control</c>, <c>response-content-disposition</c>, and <c>response-content-encoding</c>. Each one
    /// given replaces the response header of the same name, whatever the object stores. Amazon S3 honors them only on
    /// signed requests; a node does not tell signed from unsigned when <c>S3.AllowAnonymous</c> is true, so it honors
    /// them on every request, and through Warden every request is signed. Not thread safe; one instance per request.
    /// </summary>
    public sealed class S3ResponseOverrides
    {
        #region Public-Members

        /// <summary>
        /// <c>response-content-type</c>, or null when not given.
        /// </summary>
        public string? ContentType { get; set; } = null;

        /// <summary>
        /// <c>response-content-language</c>, or null when not given.
        /// </summary>
        public string? ContentLanguage { get; set; } = null;

        /// <summary>
        /// <c>response-expires</c>, sent verbatim, or null when not given.
        /// </summary>
        public string? Expires { get; set; } = null;

        /// <summary>
        /// <c>response-cache-control</c>, or null when not given.
        /// </summary>
        public string? CacheControl { get; set; } = null;

        /// <summary>
        /// <c>response-content-disposition</c>, or null when not given.
        /// </summary>
        public string? ContentDisposition { get; set; } = null;

        /// <summary>
        /// <c>response-content-encoding</c>, or null when not given.
        /// </summary>
        public string? ContentEncoding { get; set; } = null;

        /// <summary>
        /// True when no override is given.
        /// </summary>
        public bool IsEmpty
        {
            get
            {
                return ContentType == null && ContentLanguage == null && Expires == null && CacheControl == null
                    && ContentDisposition == null && ContentEncoding == null;
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with no overrides.
        /// </summary>
        public S3ResponseOverrides()
        {
        }

        /// <summary>
        /// Read the overrides from a request's query string. An empty parameter is not an override.
        /// </summary>
        /// <param name="rawUrl">The request URL, path and query (only the part after the first <c>?</c> is read), or
        /// null.</param>
        /// <param name="key">The object key, for the error.</param>
        /// <returns>The overrides. Never null.</returns>
        /// <exception cref="S3Exception">A value holds a control character (400 <c>InvalidArgument</c>, naming the
        /// parameter), which would split the response header.</exception>
        public static S3ResponseOverrides Parse(string? rawUrl, string? key)
        {
            S3ResponseOverrides result = new S3ResponseOverrides();
            if (String.IsNullOrEmpty(rawUrl)) return result;
            int mark = rawUrl.IndexOf('?');
            if (mark < 0) return result;
            string query = rawUrl.Substring(mark + 1);
            if (query.IndexOf("response-", StringComparison.OrdinalIgnoreCase) < 0) return result;
            NameValueCollection values = HttpUtility.ParseQueryString(query);
            result.ContentType = Read(values, "response-content-type", key);
            result.ContentLanguage = Read(values, "response-content-language", key);
            result.Expires = Read(values, "response-expires", key);
            result.CacheControl = Read(values, "response-cache-control", key);
            result.ContentDisposition = Read(values, "response-content-disposition", key);
            result.ContentEncoding = Read(values, "response-content-encoding", key);
            return result;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Set every given override other than the content type (which the caller sets on the object it returns) on a
        /// response's headers, replacing the stored value.
        /// </summary>
        /// <param name="headers">Response headers, changed in place.</param>
        /// <exception cref="ArgumentNullException"><paramref name="headers"/> is null.</exception>
        public void Apply(NameValueCollection headers)
        {
            ArgumentNullException.ThrowIfNull(headers);
            Set(headers, "Content-Language", ContentLanguage);
            Set(headers, "Expires", Expires);
            Set(headers, "Cache-Control", CacheControl);
            Set(headers, "Content-Disposition", ContentDisposition);
            Set(headers, "Content-Encoding", ContentEncoding);
        }

        #endregion

        #region Private-Methods

        private static string? Read(NameValueCollection values, string name, string? key)
        {
            string? value = values.Get(name);
            if (String.IsNullOrEmpty(value)) return null;
            foreach (char c in value)
            {
                if ((c < 0x20 && c != '\t') || c == 0x7F)
                {
                    Error error = new Error(ErrorCode.InvalidArgument, S3KeyRules.XmlSafe(key));
                    error.Message = "The " + name + " parameter holds a control character.";
                    error.ArgumentName = name;
                    throw new S3Exception(error);
                }
            }

            return value;
        }

        private static void Set(NameValueCollection headers, string name, string? value)
        {
            if (value == null) return;
            headers.Set(name, S3ObjectHeaders.HeaderSafe(value));
        }

        #endregion
    }
}
