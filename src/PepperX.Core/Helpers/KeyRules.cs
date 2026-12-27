namespace PepperX.Core.Helpers
{
    using System;
    using System.Text;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// The rules every key meets so that it is also a file path (archive/FILE_PROTOCOLS_PLAN.md F15): no empty part, no leading
    /// slash, no '.' or '..' part, no NUL byte, and no part over <see cref="MaxPartBytes"/> bytes. A key ending in '/' is a
    /// folder and holds no content. The checks that need the namespace (a folder that is a file, a name taken by a folder)
    /// are made where the key's entry is created. This type is thread-safe.
    /// </summary>
    public static class KeyRules
    {
        #region Public-Members

        /// <summary>
        /// The longest part of a key, in UTF-8 bytes: the name limit of NFS and SMB clients.
        /// </summary>
        public const int MaxPartBytes = 255;

        #endregion

        #region Private-Members

        // A UTF-16 char encodes to at most three UTF-8 bytes (a surrogate pair is two chars and four bytes), so a part of
        // fewer chars than this bound cannot be over the limit and is not encoded.
        private const int _MaxUtf8BytesPerChar = 3;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether the key names a folder (ends in '/' after at least one other char).
        /// </summary>
        /// <param name="key">Key.</param>
        /// <returns>True for a folder key.</returns>
        public static bool IsFolderKey(string key)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return key.Length > 1 && key[key.Length - 1] == '/';
        }

        /// <summary>
        /// Check a key's form. Returns null when the key can be a file path.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="part">The offending part, when one is to blame.</param>
        /// <returns>The reason, or null.</returns>
        public static InvalidKeyReasonEnum? Check(string key, out string? part)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            part = null;
            if (key.Length == 0) return InvalidKeyReasonEnum.EmptyPart;
            if (key[0] == '/') return InvalidKeyReasonEnum.LeadingSlash;
            if (key.IndexOf('\0') >= 0) return InvalidKeyReasonEnum.NulByte;
            int end = IsFolderKey(key) ? key.Length - 1 : key.Length;
            int start = 0;
            while (start <= end)
            {
                int slash = key.IndexOf('/', start, end - start);
                int stop = slash < 0 ? end : slash;
                int length = stop - start;
                if (length == 0) return InvalidKeyReasonEnum.EmptyPart;
                if ((length == 1 && key[start] == '.') || (length == 2 && key[start] == '.' && key[start + 1] == '.'))
                {
                    part = key.Substring(start, length);
                    return InvalidKeyReasonEnum.DotPart;
                }
                if (length * _MaxUtf8BytesPerChar > MaxPartBytes)
                {
                    string candidate = key.Substring(start, length);
                    if (RedisKeyCodec.Encode(candidate).Length > MaxPartBytes)
                    {
                        part = candidate;
                        return InvalidKeyReasonEnum.LongPart;
                    }
                }
                if (slash < 0) break;
                start = slash + 1;
            }
            return null;
        }

        /// <summary>
        /// Throw <see cref="InvalidKeyException"/> when the key cannot be a file path, or when a folder key would hold
        /// content.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="hasContent">Whether the write stores content (bytes, or a structured value).</param>
        public static void Validate(string key, bool hasContent)
        {
            InvalidKeyReasonEnum? reason = Check(key, out string? part);
            if (reason.HasValue) throw new InvalidKeyException(key, reason.Value, part);
            if (hasContent && IsFolderKey(key)) throw new InvalidKeyException(key, InvalidKeyReasonEnum.FolderContent, null);
        }

        /// <summary>
        /// Fold a name for comparison in a case-insensitive container (F14): Unicode simple lowercase of each code point, as the
        /// database's builtin collation does. A name holding a byte that is not UTF-8 (an escaped char) is compared as it is.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <returns>Folded name.</returns>
        public static string Fold(string name)
        {
            if (name == null) throw new ArgumentNullException(nameof(name));
            StringBuilder? folded = null;
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (Char.IsHighSurrogate(c) && i + 1 < name.Length && Char.IsLowSurrogate(name[i + 1]))
                {
                    Rune lower = Rune.ToLowerInvariant(new Rune(c, name[i + 1]));
                    folded ??= new StringBuilder(name, 0, i, name.Length);
                    folded.Append(lower.ToString());
                    i++;
                    continue;
                }
                if (Char.IsSurrogate(c)) return name;
                Rune single = Rune.ToLowerInvariant(new Rune(c));
                if (folded == null && single.Value != c) folded = new StringBuilder(name, 0, i, name.Length);
                folded?.Append(single.ToString());
            }
            return folded == null ? name : folded.ToString();
        }

        /// <summary>
        /// The reason text of the message: what is wrong, and what to write instead.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="reason">Reason.</param>
        /// <param name="part">The offending part, or the path for the folder and file reasons; may be null.</param>
        /// <returns>Text.</returns>
        public static string Describe(string key, InvalidKeyReasonEnum reason, string? part)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            switch (reason)
            {
                case InvalidKeyReasonEnum.EmptyPart:
                    return key.Length == 0 ? "it is empty; name the object" : "it has an empty part between two slashes; write 'a/b' or name the part";
                case InvalidKeyReasonEnum.LeadingSlash:
                    return "it starts with '/'; keys are relative, write 'a/b'";
                case InvalidKeyReasonEnum.DotPart:
                    return "a part is '.' or '..'";
                case InvalidKeyReasonEnum.NulByte:
                    return "it contains a NUL byte";
                case InvalidKeyReasonEnum.LongPart:
                    string p = part ?? String.Empty;
                    return "part '" + RedisKeyCodec.Display(p) + "' is " + RedisKeyCodec.Encode(p).Length + " bytes, over the " + MaxPartBytes + "-byte limit";
                case InvalidKeyReasonEnum.ParentIsFile:
                    return "'" + RedisKeyCodec.Display(part ?? key) + "' is a file, so nothing can be inside it";
                case InvalidKeyReasonEnum.IsFolder:
                    return "'" + RedisKeyCodec.Display(part ?? key) + "' is a folder, so it cannot also be a file";
                case InvalidKeyReasonEnum.IsFile:
                    return "'" + RedisKeyCodec.Display(part ?? key) + "' is a file, so it cannot also be a folder";
                case InvalidKeyReasonEnum.IsLink:
                    return "'" + RedisKeyCodec.Display(part ?? key) + "' is a link; write the file it points to";
                case InvalidKeyReasonEnum.FolderContent:
                    return "a key ending in '/' is a folder and cannot hold content";
                default:
                    return reason.ToString();
            }
        }

        #endregion
    }
}
