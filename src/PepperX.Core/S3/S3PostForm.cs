namespace PepperX.Core.S3
{
    using System;
    using System.Collections.Specialized;
    using System.Security.Cryptography;
    using System.Text;

    /// <summary>
    /// A browser-based POST upload's form (S20, Amazon S3 <c>PostObject</c>): the fields before the file part, the file
    /// part's name and place, and the rules the node and Warden share: <c>${filename}</c> substitution and the Signature
    /// Version 4 policy signature. A node gets the form from S3Server, which streams the file; Warden parses a buffered
    /// body with <see cref="Parse"/>. Thread-safe once built.
    /// </summary>
    public sealed class S3PostForm
    {
        #region Public-Members

        /// <summary>The variable a form field may carry for the file's name.</summary>
        public const string FilenameVariable = "${filename}";

        /// <summary>The header Warden sets on a POST upload whose signature and policy it checked, so a node that trusts
        /// the sender (<c>S3.BehindWarden</c> and <c>S3.TrustedProxies</c>) does not evaluate the policy again against the backend bucket name.</summary>
        public const string PolicyVerifiedHeader = "x-pepperx-post-policy-verified";

        /// <summary>The <c>x-amz-algorithm</c> value of a Signature Version 4 form.</summary>
        public const string Algorithm = "AWS4-HMAC-SHA256";

        /// <summary>Amazon S3's limit on the form fields before the file, in bytes.</summary>
        public const long MaxFieldsBytes = 20480;

        /// <summary>Fields before the file part, in the order sent, names compared without regard to case. Never null.</summary>
        public NameValueCollection Fields { get; } = new NameValueCollection(StringComparer.OrdinalIgnoreCase);

        /// <summary>The file part's <c>filename</c>, or null.</summary>
        public string? FileName { get; private set; } = null;

        /// <summary>Offset of the file's first byte in the body.</summary>
        public int FileOffset { get; private set; } = 0;

        /// <summary>The file's size in bytes.</summary>
        public int FileLength { get; private set; } = 0;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether a request <c>Content-Type</c> is <c>multipart/form-data</c>.
        /// </summary>
        /// <param name="contentType">Content type, or null.</param>
        /// <returns>True for a form.</returns>
        public static bool IsForm(string? contentType)
        {
            return contentType != null && contentType.TrimStart().StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Parse a whole buffered form body: the fields before the file part (fields after it are ignored, as Amazon S3
        /// ignores them) and where the file's bytes are.
        /// </summary>
        /// <param name="body">Body.</param>
        /// <param name="contentType">Request content type, with its boundary.</param>
        /// <returns>The form.</returns>
        /// <exception cref="S3PostException"><c>400 MalformedPOSTRequest</c>, <c>400 MaxPostPreDataLengthExceeded</c>, or
        /// <c>400 InvalidArgument</c> for a form without a file or a <c>key</c>, with Amazon S3's messages.</exception>
        public static S3PostForm Parse(ReadOnlyMemory<byte> body, string? contentType)
        {
            string? boundary = Boundary(contentType);
            if (boundary == null) throw Malformed();

            byte[] first = Encoding.ASCII.GetBytes("--" + boundary);
            byte[] delimiter = Encoding.ASCII.GetBytes("\r\n--" + boundary);
            S3PostForm form = new S3PostForm();

            int start = IndexOf(body, first, 0);
            if (start < 0) throw Malformed();
            int position = start + first.Length;

            while (true)
            {
                if (position + 2 <= body.Length && body.Span[position] == '-' && body.Span[position + 1] == '-') throw NoFile();
                position = SkipLine(body, position);

                string? name = null;
                string? fileName = null;
                while (true)
                {
                    int end = IndexOf(body, new byte[] { (byte)'\r', (byte)'\n' }, position);
                    if (end < 0) throw Malformed();
                    string header = Encoding.UTF8.GetString(body.Span.Slice(position, end - position));
                    position = end + 2;
                    CheckFields(position);
                    if (header.Length == 0) break;
                    int colon = header.IndexOf(':');
                    if (colon < 1) continue;
                    if (String.Equals(header.Substring(0, colon).Trim(), "Content-Disposition", StringComparison.OrdinalIgnoreCase))
                    {
                        name = DispositionParameter(header.Substring(colon + 1), "name");
                        fileName = DispositionParameter(header.Substring(colon + 1), "filename");
                    }
                }

                int next = IndexOf(body, delimiter, position);
                if (next < 0) throw Malformed();
                if (name != null && String.Equals(name, "file", StringComparison.OrdinalIgnoreCase))
                {
                    form.FileName = fileName;
                    form.FileOffset = position;
                    form.FileLength = next - position;
                    break;
                }

                CheckFields(next);
                if (name != null) form.Fields.Add(name, Encoding.UTF8.GetString(body.Span.Slice(position, next - position)));
                position = next + delimiter.Length;
            }

            if (form.Fields["key"] == null)
            {
                throw new S3PostException(400, S3ErrorCodes.InvalidArgument, "Bucket POST must contain a field named 'key'.  If it is specified, please check the order of the fields.", "key");
            }

            return form;
        }

        /// <summary>
        /// The object key a form names: its <c>key</c> field with <see cref="FilenameVariable"/> replaced.
        /// </summary>
        /// <returns>Key, or null without a <c>key</c> field.</returns>
        public string? Key()
        {
            string? key = Fields["key"];
            return key == null ? null : Substitute(key, FileName);
        }

        /// <summary>
        /// A copy of a form's fields with <see cref="FilenameVariable"/> replaced in every value (<see cref="Substitute"/>),
        /// what Amazon S3 evaluates the policy against (probe POST-1: <c>["eq", "$key", "a/${filename}"]</c> fails for
        /// a <c>key</c> field <c>a/${filename}</c>, and <c>["eq", "$key", "a/x.txt"]</c> holds for it when the file is
        /// <c>x.txt</c>).
        /// </summary>
        /// <param name="fields">Fields as sent.</param>
        /// <param name="fileName">The file part's filename, or null.</param>
        /// <returns>A new collection.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="fields"/> is null.</exception>
        public static NameValueCollection Substituted(NameValueCollection fields, string? fileName)
        {
            ArgumentNullException.ThrowIfNull(fields);
            NameValueCollection copy = new NameValueCollection(StringComparer.OrdinalIgnoreCase);
            foreach (string? name in fields.AllKeys)
            {
                if (name == null) continue;
                copy.Add(name, Substitute(fields[name], fileName));
            }

            return copy;
        }

        /// <summary>
        /// Amazon S3's refusal of a Signature Version 4 form's <c>x-amz-credential</c>, or null when its shape and service
        /// are acceptable: not five <c>/</c>-separated parts with an access key is <c>400 InvalidArgument</c> "the
        /// Credential is mal-formed; ..." (probe POST-2), and a service other than <paramref name="service"/> is
        /// <c>400 InvalidArgument</c> "incorrect service ..." (probe POST-4). The region, the terminator, and the date are
        /// not checked here; Amazon S3 accepts an <c>x-amz-date</c> on another day than the scope (probe POST-3).
        /// </summary>
        /// <param name="credential">The <c>x-amz-credential</c> field, or null.</param>
        /// <param name="service">The service the scope must name, <c>s3</c>.</param>
        /// <returns>The refusal, or null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="service"/> is null.</exception>
        public static S3PostException? CredentialRefusal(string? credential, string service)
        {
            ArgumentNullException.ThrowIfNull(service);
            string[] scope = (credential ?? String.Empty).Split('/');
            if (scope.Length != 5 || String.IsNullOrEmpty(scope[0]))
            {
                return new S3PostException(400, S3ErrorCodes.InvalidArgument, "the Credential is mal-formed; expecting \"<YOUR-AKID>/YYYYMMDD/REGION/SERVICE/aws4_request\".");
            }

            if (!String.Equals(scope[3], service, StringComparison.Ordinal))
            {
                return new S3PostException(400, S3ErrorCodes.InvalidArgument, "incorrect service \"" + scope[3] + "\". This endpoint belongs to \"" + service + "\".");
            }

            return null;
        }

        /// <summary>
        /// Replace <see cref="FilenameVariable"/> in a field's value with the file's name as Amazon S3 does: only the text
        /// after the last <c>/</c> or <c>\</c> of the name the browser sent.
        /// </summary>
        /// <param name="value">Field value.</param>
        /// <param name="fileName">The file part's filename, or null (replaced with nothing).</param>
        /// <returns>The value. Null stays null.</returns>
        public static string? Substitute(string? value, string? fileName)
        {
            if (value == null || value.IndexOf(FilenameVariable, StringComparison.Ordinal) < 0) return value;
            return value.Replace(FilenameVariable, BaseName(fileName), StringComparison.Ordinal);
        }

        /// <summary>
        /// The part of a file name after its last <c>/</c> or <c>\</c>.
        /// </summary>
        /// <param name="fileName">Name, or null.</param>
        /// <returns>The base name. Never null.</returns>
        public static string BaseName(string? fileName)
        {
            if (String.IsNullOrEmpty(fileName)) return String.Empty;
            int slash = Math.Max(fileName.LastIndexOf('/'), fileName.LastIndexOf('\\'));
            return slash < 0 ? fileName : fileName.Substring(slash + 1);
        }

        /// <summary>
        /// The Signature Version 4 signature of a POST policy: HMAC-SHA256 of the base64 policy with the signing key the
        /// credential scope names.
        /// </summary>
        /// <param name="policy">The <c>policy</c> field as sent (base64).</param>
        /// <param name="secretKey">Secret key.</param>
        /// <param name="date">Scope date, <c>yyyyMMdd</c>.</param>
        /// <param name="region">Region.</param>
        /// <param name="service">Service.</param>
        /// <returns>Lowercase hex signature.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static string SignV4(string policy, string secretKey, string date, string region, string service)
        {
            ArgumentNullException.ThrowIfNull(policy);
            byte[] key = SigV4.SigningKey(secretKey, date, region, service);
            return SigV4.Hex(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(policy)));
        }

        #endregion

        #region Private-Methods

        private static string? Boundary(string? contentType)
        {
            if (!IsForm(contentType)) return null;
            foreach (string part in contentType!.Split(';'))
            {
                string trimmed = part.Trim();
                if (!trimmed.StartsWith("boundary=", StringComparison.OrdinalIgnoreCase)) continue;
                string value = trimmed.Substring(9).Trim();
                if (value.Length >= 2 && value[0] == '"' && value[value.Length - 1] == '"') value = value.Substring(1, value.Length - 2);
                return value.Length > 0 ? value : null;
            }

            return null;
        }

        private static string? DispositionParameter(string disposition, string parameter)
        {
            foreach (string part in disposition.Split(';'))
            {
                string trimmed = part.Trim();
                int eq = trimmed.IndexOf('=');
                if (eq < 1 || !String.Equals(trimmed.Substring(0, eq).Trim(), parameter, StringComparison.OrdinalIgnoreCase)) continue;
                string value = trimmed.Substring(eq + 1).Trim();
                if (value.Length >= 2 && value[0] == '"' && value[value.Length - 1] == '"') value = value.Substring(1, value.Length - 2);
                return value;
            }

            return null;
        }

        private static int SkipLine(ReadOnlyMemory<byte> body, int position)
        {
            int end = IndexOf(body, new byte[] { (byte)'\r', (byte)'\n' }, position);
            if (end < 0) throw Malformed();
            return end + 2;
        }

        private static int IndexOf(ReadOnlyMemory<byte> body, byte[] value, int start)
        {
            if (start > body.Length) return -1;
            int found = body.Span.Slice(start).IndexOf(value);
            return found < 0 ? -1 : start + found;
        }

        private static void CheckFields(int consumed)
        {
            if (consumed > MaxFieldsBytes)
            {
                throw new S3PostException(400, S3ErrorCodes.MaxPostPreDataLengthExceeded, "Your POST request fields preceeding the upload file was too large.");
            }
        }

        private static S3PostException Malformed()
        {
            return new S3PostException(400, S3ErrorCodes.MalformedPOSTRequest, "The body of your POST request is not well-formed multipart/form-data.");
        }

        private static S3PostException NoFile()
        {
            return new S3PostException(400, S3ErrorCodes.InvalidArgument, "POST requires exactly one file upload per request.", "file");
        }

        #endregion
    }
}
