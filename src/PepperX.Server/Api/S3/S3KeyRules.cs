namespace PepperX.Server.Api.S3
{
    using System;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using S3ServerLibrary;
    using S3ServerLibrary.S3Objects;

    /// <summary>
    /// Which keys S3 can carry (M24.6, M24-08). S3 sends keys as text in the request path and in XML, so a listing
    /// leaves out a key that is not valid UTF-8 or holds a character XML 1.0 cannot carry (U+0000 to U+0008, U+000B,
    /// U+000C, U+000E to U+001F, U+FFFE, U+FFFF), and the empty key; and a write refuses a key containing NUL, which
    /// also keeps the text <c>multipart_uploads.object_key</c> column safe. This type is thread-safe.
    /// </summary>
    public static class S3KeyRules
    {
        #region Public-Methods

        /// <summary>
        /// Whether a key can appear in an S3 listing.
        /// </summary>
        /// <param name="key">Key string.</param>
        /// <returns>True when the key is non-empty text that XML 1.0 can carry.</returns>
        public static bool IsListable(string key)
        {
            if (String.IsNullOrEmpty(key)) return false;
            if (!RedisKeyCodec.IsText(key)) return false;
            foreach (char c in key)
            {
                if (c < 0x20 && c != '\t' && c != '\n' && c != '\r') return false;
                if (c == '￾' || c == '￿') return false;
            }
            return true;
        }

        /// <summary>
        /// Refuse a key S3 must not write: one containing NUL (400 <c>InvalidArgument</c>), or one that cannot be a file path
        /// (400 <c>InvalidObjectName</c>, archive/FILE_PROTOCOLS_PLAN.md F15).
        /// </summary>
        /// <param name="key">Key string from the request.</param>
        /// <exception cref="S3Exception">The key contains NUL or cannot be a file path.</exception>
        public static void RequireWritable(string? key)
        {
            if (key != null && key.IndexOf('\0') >= 0) throw new S3Exception(new Error(ErrorCode.InvalidArgument, XmlSafe(key)));
            // F15: a key that cannot be a file path is refused before the body is read.
            if (key != null && KeyRules.Check(key, out string? part) is InvalidKeyReasonEnum reason) throw S3ErrorMapper.Map(new InvalidKeyException(key, reason, part), key);
        }

        /// <summary>
        /// A key as it may appear in an XML error body: as is when XML can carry it, otherwise its escaped display form.
        /// </summary>
        /// <param name="key">Key string, or null.</param>
        /// <returns>Text safe for XML, or null.</returns>
        public static string? XmlSafe(string? key)
        {
            if (key == null || key.Length == 0 || IsListable(key)) return key;
            return RedisKeyCodec.Display(key);
        }

        #endregion
    }
}
