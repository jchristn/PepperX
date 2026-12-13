namespace PepperX.Server.Api.S3
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Text;
    using PepperX.Core.Models;
    using PepperX.Core.S3;

    /// <summary>
    /// S3 user metadata and content headers on the wire (S3_IMPROVEMENTS_PLAN.md S08): reads them from a
    /// <c>PutObject</c>, <c>CreateMultipartUpload</c>, or <c>CopyObject</c> (<c>REPLACE</c>) request into
    /// <see cref="ObjectAttributes"/>, and writes a stored object's back onto a <c>GetObject</c> or <c>HeadObject</c>
    /// response. The content headers are <c>Cache-Control</c>, <c>Content-Disposition</c>, <c>Content-Encoding</c>,
    /// <c>Content-Language</c>, and <c>Expires</c>; user metadata is every <c>x-amz-meta-*</c> header other than
    /// PepperX's own (<c>x-amz-meta-pepperx-ttl-seconds</c>, <c>-expires-utc</c>, <c>-no-expiry</c>, which set the
    /// object's expiry, and <c>-value-type</c>, which is output only). Thread safe (stateless).
    /// </summary>
    public static class S3ObjectHeaders
    {
        #region Public-Members

        /// <summary>
        /// The user metadata header prefix, <c>x-amz-meta-</c>.
        /// </summary>
        public static string UserMetadataPrefix
        {
            get
            {
                return "x-amz-meta-";
            }
        }

        #endregion

        #region Private-Members

        private static readonly string[] _ReservedMetadataHeaders = new string[]
        {
            PepperX.Core.Constants.S3TtlSecondsMetadata,
            PepperX.Core.Constants.S3ExpiresUtcMetadata,
            PepperX.Core.Constants.S3NoExpiryMetadata,
            PepperX.Core.Constants.S3ValueTypeMetadata
        };

        private static readonly string[] _ContentHeaders = new string[]
        {
            "Cache-Control",
            "Content-Disposition",
            "Content-Encoding",
            "Content-Language",
            "Expires"
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read the user metadata and content headers of a write request. Names are passed on as sent (the write path
        /// lowercases and checks them, <see cref="PepperX.Core.Helpers.ObjectAttributesRules.Normalize"/>). The
        /// <c>aws-chunked</c> coding, which describes only the request body's framing, is removed from
        /// <c>Content-Encoding</c>, as Amazon S3 does; an encoding with nothing else is not stored.
        /// </summary>
        /// <param name="headers">Request headers. Null reads as none.</param>
        /// <returns>The attributes, or null when the request carries none.</returns>
        public static ObjectAttributes? FromRequest(NameValueCollection? headers)
        {
            if (headers == null) return null;
            ObjectAttributes attributes = new ObjectAttributes();
            foreach (string? name in headers.AllKeys)
            {
                if (!IsUserMetadataHeader(name)) continue;
                if (attributes.UserMetadata == null) attributes.UserMetadata = new Dictionary<string, string>(StringComparer.Ordinal);
                // The collection ignores case, so a name sent twice arrives once, its values joined by commas.
                attributes.UserMetadata[name!.Substring(UserMetadataPrefix.Length)] = headers.Get(name) ?? String.Empty;
            }

            attributes.CacheControl = Value(headers, "Cache-Control");
            attributes.ContentDisposition = Value(headers, "Content-Disposition");
            attributes.ContentEncoding = AwsChunkedStream.WithoutAwsChunked(Value(headers, "Content-Encoding"));
            attributes.ContentLanguage = Value(headers, "Content-Language");
            attributes.ExpiresHeader = Value(headers, "Expires");
            return ObjectAttributes.NullIfEmpty(attributes);
        }

        /// <summary>
        /// The name of the first header in a request that would set user metadata or a content header, as sent, or
        /// null when there is none. A structured value takes none of them (D9), so a structured write names it in its
        /// refusal. <c>Cache-Control</c> and <c>Expires</c> are not named: HTTP clients send them as request directives
        /// on their own (Postman and Newman send <c>Cache-Control: no-cache</c> on every request), so a structured write
        /// ignores them, neither refusing nor storing them.
        /// </summary>
        /// <param name="headers">Request headers. Null reads as none.</param>
        /// <returns>A header name, or null.</returns>
        public static string? FirstAttributeHeader(NameValueCollection? headers)
        {
            if (headers == null) return null;
            foreach (string? name in headers.AllKeys)
            {
                if (IsUserMetadataHeader(name)) return name;
            }

            foreach (string name in _ContentHeaders)
            {
                if (IsRequestDirective(name)) continue;
                string? value = Value(headers, name);
                if (String.Equals(name, "Content-Encoding", StringComparison.Ordinal)) value = AwsChunkedStream.WithoutAwsChunked(value);
                if (value != null) return name;
            }

            return null;
        }

        /// <summary>
        /// True for the content headers HTTP clients also send as request directives (<c>Cache-Control</c>,
        /// <c>Expires</c>), which a structured write ignores.
        /// </summary>
        private static bool IsRequestDirective(string name)
        {
            return String.Equals(name, "Cache-Control", StringComparison.OrdinalIgnoreCase)
                || String.Equals(name, "Expires", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Set a stored object's content headers and user metadata on a response, user metadata as lowercase
        /// <c>x-amz-meta-*</c> headers. A value that is not printable US-ASCII is sent RFC 2047 encoded
        /// (<c>=?UTF-8?B?...?=</c>), as Amazon S3 sends it; a value the client sent already encoded is returned as sent.
        /// </summary>
        /// <param name="headers">Response headers, changed in place.</param>
        /// <param name="attributes">Stored attributes, or null for none.</param>
        /// <exception cref="ArgumentNullException"><paramref name="headers"/> is null.</exception>
        public static void AddToResponse(NameValueCollection headers, ObjectAttributes? attributes)
        {
            ArgumentNullException.ThrowIfNull(headers);
            if (attributes == null) return;
            SetIfPresent(headers, "Cache-Control", attributes.CacheControl);
            SetIfPresent(headers, "Content-Disposition", attributes.ContentDisposition);
            SetIfPresent(headers, "Content-Encoding", attributes.ContentEncoding);
            SetIfPresent(headers, "Content-Language", attributes.ContentLanguage);
            SetIfPresent(headers, "Expires", attributes.ExpiresHeader);
            if (attributes.UserMetadata == null) return;
            foreach (KeyValuePair<string, string> entry in attributes.UserMetadata)
            {
                headers.Set(UserMetadataPrefix + entry.Key.ToLowerInvariant(), HeaderSafe(entry.Value));
            }

            // S20.3: a response to an S3.CorsOrigins origin exposes the user metadata names to the page.
            PepperX.Core.S3.S3Cors.ExposeUserMetadata(headers);
        }

        /// <summary>
        /// A header value as it can be sent: unchanged when it is printable US-ASCII (tab allowed), otherwise RFC 2047
        /// encoded as UTF-8 base64.
        /// </summary>
        /// <param name="value">Value. Null reads as empty.</param>
        /// <returns>The value to send. Never null.</returns>
        public static string HeaderSafe(string? value)
        {
            if (String.IsNullOrEmpty(value)) return String.Empty;
            foreach (char c in value)
            {
                if ((c < 0x20 && c != '\t') || c > 0x7E) return "=?UTF-8?B?" + Convert.ToBase64String(Encoding.UTF8.GetBytes(value)) + "?=";
            }

            return value;
        }

        /// <summary>
        /// The text of a header value that is wholly RFC 2047 encoded words (<c>=?charset?B?...?=</c> or
        /// <c>=?charset?Q?...?=</c>, separated by whitespace) in UTF-8, US-ASCII, or ISO-8859-1, as the AWS SDKs and
        /// <see cref="HeaderSafe"/> encode a value that is not US-ASCII. Any other value, including a malformed or
        /// partly encoded one, is returned unchanged. The reverse of <see cref="HeaderSafe"/>.
        /// </summary>
        /// <param name="value">Header value, or null.</param>
        /// <returns>The decoded value, the value unchanged, or null for null.</returns>
        public static string? HeaderDecode(string? value)
        {
            if (value == null) return null;
            string trimmed = value.Trim();
            if (!trimmed.StartsWith("=?", StringComparison.Ordinal) || !trimmed.EndsWith("?=", StringComparison.Ordinal)) return value;
            StringBuilder decoded = new StringBuilder();
            int position = 0;
            while (position < trimmed.Length)
            {
                if (position > 0)
                {
                    int start = position;
                    while (position < trimmed.Length && (trimmed[position] == ' ' || trimmed[position] == '\t')) position++;
                    if (position == start || position >= trimmed.Length) return value;
                }

                string? word = DecodeWord(trimmed, ref position);
                if (word == null) return value;
                decoded.Append(word);
            }

            return decoded.ToString();
        }

        #endregion

        #region Private-Methods

        private static string? DecodeWord(string text, ref int position)
        {
            if (String.CompareOrdinal(text, position, "=?", 0, 2) != 0) return null;
            int charsetEnd = text.IndexOf('?', position + 2);
            if (charsetEnd < 0 || charsetEnd + 2 >= text.Length || text[charsetEnd + 2] != '?') return null;
            int textEnd = text.IndexOf("?=", charsetEnd + 3, StringComparison.Ordinal);
            if (textEnd < 0) return null;
            string charset = text.Substring(position + 2, charsetEnd - position - 2);
            int language = charset.IndexOf('*');
            if (language >= 0) charset = charset.Substring(0, language);
            char mode = Char.ToUpperInvariant(text[charsetEnd + 1]);
            string encoded = text.Substring(charsetEnd + 3, textEnd - charsetEnd - 3);
            position = textEnd + 2;

            Encoding encoding;
            if (String.Equals(charset, "UTF-8", StringComparison.OrdinalIgnoreCase)) encoding = new UTF8Encoding(false, true);
            else if (String.Equals(charset, "US-ASCII", StringComparison.OrdinalIgnoreCase)) encoding = Encoding.ASCII;
            else if (String.Equals(charset, "ISO-8859-1", StringComparison.OrdinalIgnoreCase)) encoding = Encoding.Latin1;
            else return null;

            byte[] bytes;
            try
            {
                if (mode == 'B') bytes = Convert.FromBase64String(encoded);
                else if (mode == 'Q') bytes = QDecode(encoded);
                else return null;
                return encoding.GetString(bytes);
            }
            catch (FormatException)
            {
                return null;
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        private static byte[] QDecode(string encoded)
        {
            List<byte> bytes = new List<byte>(encoded.Length);
            for (int i = 0; i < encoded.Length; i++)
            {
                char c = encoded[i];
                if (c == '_') bytes.Add(0x20);
                else if (c == '=')
                {
                    if (i + 2 >= encoded.Length) throw new FormatException("Truncated Q escape.");
                    bytes.Add(Convert.ToByte(encoded.Substring(i + 1, 2), 16));
                    i += 2;
                }
                else if (c > 0x20 && c < 0x7F && c != '?') bytes.Add((byte)c);
                else throw new FormatException("Character not allowed in a Q encoded word.");
            }

            return bytes.ToArray();
        }

        private static bool IsUserMetadataHeader(string? name)
        {
            if (name == null || name.Length <= UserMetadataPrefix.Length) return false;
            if (!name.StartsWith(UserMetadataPrefix, StringComparison.OrdinalIgnoreCase)) return false;
            foreach (string reserved in _ReservedMetadataHeaders)
            {
                if (String.Equals(name, reserved, StringComparison.OrdinalIgnoreCase)) return false;
            }

            return true;
        }

        private static string? Value(NameValueCollection headers, string name)
        {
            string? value = headers.Get(name);
            if (value == null) return null;
            value = value.Trim();
            return value.Length == 0 ? null : value;
        }

        private static void SetIfPresent(NameValueCollection headers, string name, string? value)
        {
            if (String.IsNullOrEmpty(value)) return;
            headers.Set(name, HeaderSafe(value));
        }

        #endregion
    }
}
