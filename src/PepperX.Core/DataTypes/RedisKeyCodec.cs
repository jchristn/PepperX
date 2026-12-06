namespace PepperX.Core.DataTypes
{
    using System;
    using System.Buffers;
    using System.Globalization;
    using System.Text;
    using System.Text.Unicode;

    /// <summary>
    /// The single conversion between a Redis key's bytes and its in-process key string (V020_PLAN.md M24.2,
    /// option C). A key string holds the key's UTF-8 text, with every byte that is not part of a well-formed
    /// UTF-8 sequence escaped as one char in U+DC80..U+DCFF (the byte plus 0xDC00, as in Python's
    /// <c>surrogateescape</c>). The mapping is a bijection: <c>Encode(Decode(b))</c> equals <c>b</c> for every
    /// byte string, and a text key (no lone surrogates) encodes to its UTF-8 and decodes back to itself. Every
    /// valid UTF-8 key has exactly the string it would have under a plain UTF-8 decoder.
    /// This type is thread-safe.
    /// </summary>
    public static class RedisKeyCodec
    {
        #region Public-Members

        /// <summary>
        /// The longest key, in bytes or chars, that the codec converts through a stack buffer; longer keys use
        /// a pooled array. Either way the conversion allocates nothing beyond its result.
        /// </summary>
        public static int StackLimit => _StackLimit;

        /// <summary>
        /// The longest <see cref="Display"/> output, in chars, before it is truncated with "...".
        /// </summary>
        public static int DisplayMaxChars => _DisplayMaxChars;

        /// <summary>
        /// The first char used for an escaped byte (U+DC80, byte 0x80). Escapes run to U+DCFF (byte 0xFF).
        /// </summary>
        public static char EscapeFirst => _EscapeFirst;

        /// <summary>
        /// The last char used for an escaped byte (U+DCFF, byte 0xFF).
        /// </summary>
        public static char EscapeLast => _EscapeLast;

        #endregion

        #region Private-Members

        private static readonly int _StackLimit = 512;
        private static readonly int _DisplayMaxChars = 256;
        private static readonly char _EscapeFirst = '\uDC80';
        private static readonly char _EscapeLast = '\uDCFF';
        private static readonly int _EscapeBase = 0xDC00;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Decode key bytes to the key string. Valid UTF-8 takes one vectorized pass into a stack buffer and
        /// allocates only the result; ill-formed bytes are escaped one byte at a time as U+DC80..U+DCFF.
        /// </summary>
        /// <param name="bytes">Key bytes, possibly empty.</param>
        /// <returns>The key string; <see cref="String.Empty"/> for no bytes.</returns>
        public static string Decode(ReadOnlySpan<byte> bytes)
        {
            if (bytes.IsEmpty) return String.Empty;

            // UTF-8 never needs more UTF-16 code units than bytes, and an escape is one char per byte.
            char[]? rented = null;
            Span<char> chars = bytes.Length <= _StackLimit ? stackalloc char[bytes.Length] : (rented = ArrayPool<char>.Shared.Rent(bytes.Length)).AsSpan(0, bytes.Length);
            try
            {
                OperationStatus status = Utf8.ToUtf16(bytes, chars, out int read, out int written, replaceInvalidSequences: false, isFinalBlock: true);
                if (status == OperationStatus.Done) return new string(chars.Slice(0, written));
                if (status != OperationStatus.InvalidData) throw new InvalidOperationException("Unexpected UTF-8 decoder status " + status + ".");
                return DecodeSlow(bytes, chars, read, written);
            }
            finally
            {
                if (rented != null) ArrayPool<char>.Shared.Return(rented);
            }
        }

        /// <summary>
        /// Encode a key string to its bytes.
        /// </summary>
        /// <param name="key">Key string.</param>
        /// <returns>The key bytes; an empty array for the empty key.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="key"/> is null.</exception>
        /// <exception cref="ArgumentException"><paramref name="key"/> holds a lone surrogate outside U+DC80..U+DCFF.</exception>
        public static byte[] Encode(string key)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (key.Length == 0) return Array.Empty<byte>();

            byte[] bytes = new byte[GetByteCount(key)];
            Encode(key, bytes);
            return bytes;
        }

        /// <summary>
        /// Encode a key string into a caller-supplied buffer, allocating nothing. Size the buffer with
        /// <see cref="GetByteCount"/>, or with three bytes per char as an upper bound.
        /// </summary>
        /// <param name="key">Key string.</param>
        /// <param name="destination">Destination buffer.</param>
        /// <returns>Bytes written.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="key"/> is null.</exception>
        /// <exception cref="ArgumentException"><paramref name="key"/> holds a lone surrogate outside U+DC80..U+DCFF, or <paramref name="destination"/> is too small.</exception>
        public static int Encode(string key, Span<byte> destination)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return Encode(key.AsSpan(), destination);
        }

        /// <summary>
        /// Count the bytes a key string encodes to.
        /// </summary>
        /// <param name="key">Key string.</param>
        /// <returns>Byte count.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="key"/> is null.</exception>
        /// <exception cref="ArgumentException"><paramref name="key"/> holds a lone surrogate outside U+DC80..U+DCFF.</exception>
        public static int GetByteCount(string key)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            ReadOnlySpan<char> chars = key.AsSpan();
            if (chars.IndexOfAnyInRange('\uD800', '\uDFFF') < 0) return Encoding.UTF8.GetByteCount(chars);

            int count = 0;
            int i = 0;
            while (i < chars.Length)
            {
                char c = chars[i];
                if (c < 0x80) { count += 1; i++; }
                else if (c < 0x800) { count += 2; i++; }
                else if (!Char.IsSurrogate(c)) { count += 3; i++; }
                else if (Char.IsHighSurrogate(c) && i + 1 < chars.Length && Char.IsLowSurrogate(chars[i + 1])) { count += 4; i += 2; }
                else if (IsEscape(c)) { count += 1; i++; }
                else throw StraySurrogate(i, c);
            }
            return count;
        }

        /// <summary>
        /// Whether a key string is text: it holds no escaped byte (and no other lone surrogate), so its bytes
        /// are valid UTF-8 and it can travel as a JSON, XML, or PostgreSQL text value as is.
        /// </summary>
        /// <param name="key">Key string.</param>
        /// <returns>True when the key is text.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="key"/> is null.</exception>
        public static bool IsText(string key)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return FirstLoneSurrogate(key.AsSpan()) < 0;
        }

        /// <summary>
        /// Refuse a key string that arrived as text (JSON, a query string, XML) if it holds a lone surrogate,
        /// which could otherwise alias an escaped byte. Valid text passes unchanged.
        /// </summary>
        /// <param name="key">Key string received as text.</param>
        /// <exception cref="ArgumentNullException"><paramref name="key"/> is null.</exception>
        /// <exception cref="ArgumentException"><paramref name="key"/> holds a lone surrogate.</exception>
        public static void ValidateText(string key)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            int index = FirstLoneSurrogate(key.AsSpan());
            if (index >= 0)
                throw new ArgumentException("Key text holds a lone surrogate U+" + ((int)key[index]).ToString("X4", CultureInfo.InvariantCulture) + " at index " + index.ToString(CultureInfo.InvariantCulture) + "; send keys that are not valid UTF-8 as base64.", nameof(key));
        }

        /// <summary>
        /// Whether a key's bytes start with a byte prefix. The prefix may end inside a multi-byte character:
        /// the bytes <c>caf\xc3</c> are a prefix of <c>café</c>.
        /// </summary>
        /// <param name="key">Key string.</param>
        /// <param name="prefix">Byte prefix.</param>
        /// <returns>True when the key's bytes start with <paramref name="prefix"/>.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="key"/> is null.</exception>
        /// <exception cref="ArgumentException"><paramref name="key"/> holds a lone surrogate outside U+DC80..U+DCFF.</exception>
        public static bool StartsWith(string key, ReadOnlySpan<byte> prefix)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (prefix.IsEmpty) return true;

            // Only the chars that can produce the prefix's bytes need encoding: each char is at least one byte.
            ReadOnlySpan<char> chars = key.AsSpan();
            int take = Math.Min(chars.Length, prefix.Length);
            if (take < chars.Length && Char.IsHighSurrogate(chars[take - 1])) take++;
            ReadOnlySpan<char> head = chars.Slice(0, take);

            int max = take * 3;
            byte[]? rented = null;
            Span<byte> buffer = max <= _StackLimit ? stackalloc byte[max] : (rented = ArrayPool<byte>.Shared.Rent(max)).AsSpan(0, max);
            try
            {
                int written = Encode(head, buffer);
                return buffer.Slice(0, written).StartsWith(prefix);
            }
            finally
            {
                if (rented != null) ArrayPool<byte>.Shared.Return(rented);
            }
        }

        /// <summary>
        /// Whether a key's bytes start with the bytes of another key string (a prefix given in key-string
        /// form, possibly ending in an escaped byte).
        /// </summary>
        /// <param name="key">Key string.</param>
        /// <param name="prefix">Prefix, as a key string.</param>
        /// <returns>True when the key's bytes start with the prefix's bytes.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        /// <exception cref="ArgumentException">An argument holds a lone surrogate outside U+DC80..U+DCFF.</exception>
        public static bool StartsWith(string key, string prefix)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (prefix == null) throw new ArgumentNullException(nameof(prefix));
            if (prefix.Length == 0) return true;

            int max = prefix.Length * 3;
            byte[]? rented = null;
            Span<byte> buffer = max <= _StackLimit ? stackalloc byte[max] : (rented = ArrayPool<byte>.Shared.Rent(max)).AsSpan(0, max);
            try
            {
                int written = Encode(prefix.AsSpan(), buffer);
                return StartsWith(key, buffer.Slice(0, written));
            }
            finally
            {
                if (rented != null) ArrayPool<byte>.Shared.Return(rented);
            }
        }

        /// <summary>
        /// The standard base64 (with padding) of a key's bytes, as carried in <c>KeyBase64</c> (M24.6).
        /// </summary>
        /// <param name="key">Key string.</param>
        /// <returns>Base64 text; empty for the empty key.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="key"/> is null.</exception>
        /// <exception cref="ArgumentException"><paramref name="key"/> holds a lone surrogate outside U+DC80..U+DCFF.</exception>
        public static string ToBase64(string key)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return Convert.ToBase64String(Encode(key));
        }

        /// <summary>
        /// Decode base64 key bytes to the key string. Accepts the standard (<c>+/</c>) and the URL-safe
        /// (<c>-_</c>) alphabets, with or without <c>=</c> padding; whitespace and any other char are refused.
        /// </summary>
        /// <param name="base64">Base64 text.</param>
        /// <returns>The key string.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="base64"/> is null.</exception>
        /// <exception cref="FormatException"><paramref name="base64"/> is not valid base64.</exception>
        public static string FromBase64(string base64)
        {
            if (base64 == null) throw new ArgumentNullException(nameof(base64));
            if (!TryFromBase64(base64, out string? key)) throw new FormatException("The value is not valid base64 (standard or URL-safe alphabet, padding optional).");
            return key!;
        }

        /// <summary>
        /// Try to decode base64 key bytes to the key string; see <see cref="FromBase64"/> for the accepted forms.
        /// </summary>
        /// <param name="base64">Base64 text.</param>
        /// <param name="key">The key string, or null when the text is not valid base64.</param>
        /// <returns>True on success.</returns>
        public static bool TryFromBase64(string? base64, out string? key)
        {
            key = null;
            byte[]? bytes = FromBase64Bytes(base64);
            if (bytes == null) return false;
            key = Decode(bytes);
            return true;
        }

        /// <summary>
        /// Render a key for logs and error messages: text as is, with a backslash doubled, each escaped byte
        /// as <c>\xHH</c>, and control, format, and separator characters as <c>\xHH</c> or <c>\u{X}</c>, so the
        /// output is always printable, one line, and unambiguous. Truncated past <see cref="DisplayMaxChars"/>.
        /// Not reversible through the codec; use <see cref="ToBase64"/> for that.
        /// </summary>
        /// <param name="key">Key string; null renders as <c>(null)</c>.</param>
        /// <returns>The display form.</returns>
        public static string Display(string? key)
        {
            if (key == null) return "(null)";
            if (!NeedsDisplayEscaping(key) && key.Length <= _DisplayMaxChars) return key;

            StringBuilder sb = new StringBuilder(Math.Min(key.Length, _DisplayMaxChars) + 8);
            int i = 0;
            while (i < key.Length)
            {
                if (sb.Length >= _DisplayMaxChars)
                {
                    sb.Append("...");
                    break;
                }

                char c = key[i];
                if (Char.IsHighSurrogate(c) && i + 1 < key.Length && Char.IsLowSurrogate(key[i + 1]))
                {
                    int scalar = Char.ConvertToUtf32(c, key[i + 1]);
                    UnicodeCategory category = CharUnicodeInfo.GetUnicodeCategory(scalar);
                    if (category == UnicodeCategory.Format || category == UnicodeCategory.PrivateUse) AppendCodePoint(sb, scalar);
                    else sb.Append(c).Append(key[i + 1]);
                    i += 2;
                    continue;
                }

                if (IsEscape(c)) sb.Append("\\x").Append((c - _EscapeBase).ToString("x2", CultureInfo.InvariantCulture));
                else if (Char.IsSurrogate(c)) AppendCodePoint(sb, c);
                else if (c == '\\') sb.Append("\\\\");
                else if (c < 0x20 || c == 0x7F) sb.Append("\\x").Append(((int)c).ToString("x2", CultureInfo.InvariantCulture));
                else if (c < 0x80) sb.Append(c);
                else if (IsUnsafeForDisplay(c)) AppendCodePoint(sb, c);
                else sb.Append(c);
                i++;
            }
            return sb.ToString();
        }

        /// <summary>
        /// Encode the chars of a key string (or of a whole-scalar slice of one) into a caller-supplied
        /// buffer, allocating nothing. Three bytes per char is always enough.
        /// </summary>
        /// <param name="chars">Key chars.</param>
        /// <param name="destination">Destination buffer.</param>
        /// <returns>Bytes written.</returns>
        /// <exception cref="ArgumentException"><paramref name="chars"/> holds a lone surrogate outside U+DC80..U+DCFF, or <paramref name="destination"/> is too small.</exception>
        public static int Encode(ReadOnlySpan<char> chars, Span<byte> destination)
        {
            int read = 0;
            int written = 0;
            while (true)
            {
                OperationStatus status = Utf8.FromUtf16(chars.Slice(read), destination.Slice(written), out int consumed, out int produced, replaceInvalidSequences: false, isFinalBlock: true);
                read += consumed;
                written += produced;
                if (status == OperationStatus.Done) return written;
                if (status == OperationStatus.DestinationTooSmall) throw new ArgumentException("The destination buffer is too small for the encoded key.", nameof(destination));
                if (status != OperationStatus.InvalidData) throw new InvalidOperationException("Unexpected UTF-16 encoder status " + status + ".");

                // A lone surrogate: an escaped byte becomes that byte; anything else is an invariant violation.
                char c = chars[read];
                if (!IsEscape(c)) throw StraySurrogate(read, c);
                if (written >= destination.Length) throw new ArgumentException("The destination buffer is too small for the encoded key.", nameof(destination));
                destination[written] = (byte)(c - _EscapeBase);
                written++;
                read++;
            }
        }

        #endregion

        #region Private-Methods

        private static string DecodeSlow(ReadOnlySpan<byte> bytes, Span<char> chars, int read, int written)
        {
            // Utf8.ToUtf16 stops at the first byte of an ill-formed sequence (Unicode Table 3-7, the same rule
            // as Rune.DecodeFromUtf8). Escape that one byte and resume the vectorized decoder after it.
            while (read < bytes.Length)
            {
                chars[written] = (char)(_EscapeBase + bytes[read]);
                written++;
                read++;
                if (read == bytes.Length) break;

                OperationStatus status = Utf8.ToUtf16(bytes.Slice(read), chars.Slice(written), out int more, out int produced, replaceInvalidSequences: false, isFinalBlock: true);
                read += more;
                written += produced;
                if (status == OperationStatus.Done) break;
                if (status != OperationStatus.InvalidData) throw new InvalidOperationException("Unexpected UTF-8 decoder status " + status + ".");
            }
            return new string(chars.Slice(0, written));
        }

        private static byte[]? FromBase64Bytes(string? base64)
        {
            if (base64 == null) return null;
            if (base64.Length == 0) return Array.Empty<byte>();

            ReadOnlySpan<char> text = base64.AsSpan();
            int dataLength = text.Length;
            while (dataLength > 0 && text[dataLength - 1] == '=') dataLength--;
            int padding = text.Length - dataLength;
            if (padding > 2) return null;
            if (padding > 0 && text.Length % 4 != 0) return null;
            if (dataLength % 4 == 1) return null;

            int paddedLength = (dataLength + 3) / 4 * 4;
            char[]? rentedChars = null;
            Span<char> normalized = paddedLength <= _StackLimit ? stackalloc char[paddedLength] : (rentedChars = ArrayPool<char>.Shared.Rent(paddedLength)).AsSpan(0, paddedLength);
            try
            {
                for (int i = 0; i < dataLength; i++)
                {
                    char c = text[i];
                    if (c == '-') c = '+';
                    else if (c == '_') c = '/';
                    else if (!((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '+' || c == '/')) return null;
                    normalized[i] = c;
                }
                for (int i = dataLength; i < paddedLength; i++) normalized[i] = '=';

                byte[] bytes = new byte[paddedLength / 4 * 3];
                if (!Convert.TryFromBase64Chars(normalized, bytes, out int count)) return null;
                if (count == bytes.Length) return bytes;
                return bytes.AsSpan(0, count).ToArray();
            }
            finally
            {
                if (rentedChars != null) ArrayPool<char>.Shared.Return(rentedChars);
            }
        }

        private static int FirstLoneSurrogate(ReadOnlySpan<char> chars)
        {
            int start = chars.IndexOfAnyInRange('\uD800', '\uDFFF');
            if (start < 0) return -1;

            int i = start;
            while (i < chars.Length)
            {
                char c = chars[i];
                if (!Char.IsSurrogate(c)) { i++; continue; }
                if (Char.IsHighSurrogate(c) && i + 1 < chars.Length && Char.IsLowSurrogate(chars[i + 1])) { i += 2; continue; }
                return i;
            }
            return -1;
        }

        private static bool IsEscape(char c)
        {
            return c >= _EscapeFirst && c <= _EscapeLast;
        }

        private static ArgumentException StraySurrogate(int index, char c)
        {
            return new ArgumentException("Key string holds a lone surrogate U+" + ((int)c).ToString("X4", CultureInfo.InvariantCulture) + " at index " + index.ToString(CultureInfo.InvariantCulture) + " that is not an escaped byte (U+DC80..U+DCFF).", "key");
        }

        private static bool NeedsDisplayEscaping(string key)
        {
            for (int i = 0; i < key.Length; i++)
            {
                char c = key[i];
                if (c < 0x20 || c == 0x7F || c == '\\') return true;
                if (c >= 0x80 && (Char.IsSurrogate(c) || IsUnsafeForDisplay(c))) return true;
            }
            return false;
        }

        private static bool IsUnsafeForDisplay(char c)
        {
            UnicodeCategory category = CharUnicodeInfo.GetUnicodeCategory(c);
            return category == UnicodeCategory.Control
                || category == UnicodeCategory.Format
                || category == UnicodeCategory.LineSeparator
                || category == UnicodeCategory.ParagraphSeparator
                || category == UnicodeCategory.PrivateUse
                || category == UnicodeCategory.OtherNotAssigned;
        }

        private static void AppendCodePoint(StringBuilder sb, int codePoint)
        {
            sb.Append("\\u{").Append(codePoint.ToString("X", CultureInfo.InvariantCulture)).Append('}');
        }

        #endregion
    }
}
