namespace PepperX.Core.Memory.Engine
{
    using System;
    using System.Buffers.Text;
    using System.Globalization;
    using System.IO.Hashing;
    using System.Text;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Helpers shared by the Memory-mode string, bit, and HyperLogLog operations: writing a string value over
    /// whatever a key holds, expiry resolution, Redis number formatting, and the <c>DIGEST</c> hash.
    /// </summary>
    internal static class MemoryStringHelpers
    {
        #region Private-Members

        private static readonly byte[] _HexDigits = Encoding.ASCII.GetBytes("0123456789abcdef");
        private static readonly int _HumanDecimals = 17;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Write a string under a key: swap in place over an engine-written string, otherwise replace (any type) or
        /// insert. The caller holds the key's stripe.
        /// </summary>
        /// <param name="core">Engine core.</param>
        /// <param name="container">Container.</param>
        /// <param name="existing">The current entry, or null.</param>
        /// <param name="key">Key.</param>
        /// <param name="owned">Bytes; the engine takes ownership.</param>
        /// <param name="expiresUtc">Expiry the key has after the write, or null.</param>
        /// <param name="raw">True when the write leaves the string raw-encoded (APPEND, SETRANGE, SETBIT, BITFIELD, BITOP).</param>
        /// <param name="encodingHint">Encoding hint to record instead (<c>hyperloglog</c>), or null.</param>
        /// <param name="newValue">True when the write is a new value (<c>SET</c>, <c>MSET</c>, <c>BITOP</c>), not an
        /// in-place change: it starts with no labels, tags, metadata object, user metadata, or content headers, and the
        /// default content type. An in-place change (<c>APPEND</c>, <c>SETRANGE</c>, <c>INCR</c>) keeps them all. Both are
        /// what the Durable engine does.</param>
        /// <returns>The entry.</returns>
        internal static MemoryEntry Store(MemoryEngineCore core, MemoryContainer container, MemoryEntry? existing, string key, byte[] owned, DateTime? expiresUtc, bool raw = false, string? encodingHint = null, bool newValue = false)
        {
            MemoryStringValue value = MemoryEngineCore.StringValue(owned);
            MemoryEntry entry;
            // A versioned container keeps every string write as a new version (V2), so nothing is swapped in place.
            if (existing != null && !existing.Removed && existing.ValueType == ValueTypeEnum.String && MemoryEngineCore.CanSwap(existing) && !container.IsVersioned() && (!newValue || IsPlain(existing)))
            {
                core.SwapValue(container, existing, value);
                if (existing.ExpiresUtc != expiresUtc) core.SetExpiry(existing, expiresUtc);
                if (container.HasLinks) core.Store.MirrorLinks(container, existing);
                entry = existing;
            }
            else if (existing != null && !existing.Removed)
            {
                // A value S3 or REST wrote (it owns its payload record), or any value in a versioned container.
                entry = newValue || existing.ValueType != ValueTypeEnum.String
                    ? core.Replace(container, existing, key, value, expiresUtc)
                    : core.ReplaceChanged(container, existing, key, value, expiresUtc);
            }
            else
            {
                entry = core.Insert(container, key, value, expiresUtc);
            }

            // OBJECT ENCODING: Redis keeps a string that APPEND, SETRANGE, SETBIT, BITFIELD, or BITOP modified as raw
            // whatever its length; any other write re-encodes it.
            // HyperLogLog writes pass their own hint (shown as EncodingHint in the metadata).
            string? hint = encodingHint ?? (raw ? "raw" : null);
            if (!String.Equals(entry.Metadata.EncodingHint, hint, StringComparison.Ordinal)) entry.Metadata.EncodingHint = hint;
            core.Touched(entry);
            return entry;
        }

        /// <summary>
        /// Refuse a string longer than the store accepts.
        /// </summary>
        /// <param name="core">Engine core.</param>
        /// <param name="length">Length in bytes.</param>
        /// <exception cref="CommandException">Too long.</exception>
        internal static void CheckLength(MemoryEngineCore core, long length)
        {
            long max = core.Store.MaxObjectBytes;
            if (max > 0 && length > max) throw new CommandException(RedisErrors.StringTooLong);
        }

        /// <summary>
        /// The bytes of a string value (possibly the stored array: do not change them).
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>Bytes.</returns>
        internal static byte[] Bytes(MemoryStringValue value)
        {
            return MemoryEngineCore.StringBytes(value);
        }

        /// <summary>
        /// A writable copy of a string value's bytes, at least <paramref name="minLength"/> long (zero-padded).
        /// </summary>
        /// <param name="value">Value, or null for an empty string.</param>
        /// <param name="minLength">Minimum length.</param>
        /// <returns>New array.</returns>
        internal static byte[] CopyGrown(MemoryStringValue? value, long minLength)
        {
            long length = value != null ? value.Length : 0;
            long size = length > minLength ? length : minLength;
            byte[] copy = new byte[size];
            if (value != null && value.Payload != null && length > 0) value.Payload.Read(0, copy.AsSpan(0, (int)length));
            return copy;
        }

        /// <summary>
        /// The absolute expiry (Unix milliseconds) an expiration spec with a time names.
        /// </summary>
        /// <param name="spec">Spec (must have a time).</param>
        /// <param name="nowMs">Now, Unix milliseconds.</param>
        /// <param name="command">Command name for the error, lower case.</param>
        /// <returns>Unix milliseconds.</returns>
        /// <exception cref="CommandException">The time overflows.</exception>
        internal static long ExpiryMs(ExpirationSpec spec, long nowMs, string command)
        {
            long unixMs;
            if (!spec.TryGetUnixMs(nowMs, out unixMs)) throw new CommandException(RedisErrors.InvalidExpireTime(command));
            return unixMs;
        }

        /// <summary>
        /// Delete an entry a write just gave an expiry in the past (Redis deletes it and reports <c>del</c>).
        /// </summary>
        /// <param name="core">Engine core.</param>
        /// <param name="container">Container.</param>
        /// <param name="entry">Entry.</param>
        internal static void DeleteExpired(MemoryEngineCore core, MemoryContainer container, MemoryEntry entry)
        {
            if (core.Remove(container, entry)) core.PublishDeleted(container, entry, "del");
        }

        /// <summary>
        /// Redis <c>string2ld</c> over a stored value: no leading whitespace, the whole value a number, not NaN.
        /// </summary>
        /// <param name="s">Bytes.</param>
        /// <param name="value">Value.</param>
        /// <returns>True when valid.</returns>
        internal static bool TryParseFloat(ReadOnlySpan<byte> s, out double value)
        {
            value = 0;
            if (s.Length == 0) return false;
            byte first = s[0];
            if (first == ' ' || (first >= '\t' && first <= '\r')) return false;
            return RedisDouble.TryParseLoose(s, out value);
        }

        /// <summary>
        /// Format a 64-bit integer as ASCII digits.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>New array.</returns>
        internal static byte[] FormatLong(long value)
        {
            Span<byte> buffer = stackalloc byte[24];
            int written;
            Utf8Formatter.TryFormat(value, buffer, out written);
            return buffer.Slice(0, written).ToArray();
        }

        /// <summary>
        /// Format a double the way Redis formats <c>INCRBYFLOAT</c> results (<c>ld2string</c> in human mode): fixed
        /// notation with at most 17 decimals, trailing zeros removed. Uses the shortest round-trip digits of the
        /// double where Redis prints a long double.
        /// </summary>
        /// <param name="value">Finite value.</param>
        /// <returns>Text bytes.</returns>
        internal static byte[] FormatHuman(double value)
        {
            return Encoding.ASCII.GetBytes(HumanText(value));
        }

        /// <summary>
        /// The XXH3-64 digest of a string value as 16 lowercase hex characters.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>Digest.</returns>
        internal static string Digest(MemoryStringValue value)
        {
            ulong hash;
            MemoryPayload? payload = value.Payload;
            if (payload == null || payload.Length == 0)
            {
                hash = XxHash3.HashToUInt64(ReadOnlySpan<byte>.Empty);
            }
            else if (payload.SegmentCount == 1)
            {
                hash = XxHash3.HashToUInt64(payload.GetSegment(0).Span);
            }
            else
            {
                XxHash3 hasher = new XxHash3();
                for (int i = 0; i < payload.SegmentCount; i++) hasher.Append(payload.GetSegment(i).Span);
                hash = hasher.GetCurrentHashAsUInt64();
            }

            Span<char> text = stackalloc char[16];
            for (int i = 15; i >= 0; i--)
            {
                text[i] = (char)_HexDigits[(int)(hash & 0xF)];
                hash >>= 4;
            }

            return new string(text);
        }

        /// <summary>
        /// Whether a digest equals a comparand, ignoring the comparand's hex case.
        /// </summary>
        /// <param name="digest">Digest (lowercase).</param>
        /// <param name="comparand">Comparand bytes.</param>
        /// <returns>True when equal.</returns>
        internal static bool DigestEquals(string digest, byte[]? comparand)
        {
            if (comparand == null || comparand.Length != digest.Length) return false;
            for (int i = 0; i < digest.Length; i++)
            {
                int c = comparand[i];
                if (c >= 'A' && c <= 'Z') c += 'a' - 'A';
                if (c != digest[i]) return false;
            }

            return true;
        }

        /// <summary>
        /// Whether a string value's bytes equal a comparand.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <param name="comparand">Comparand.</param>
        /// <returns>True when equal.</returns>
        internal static bool ValueEquals(MemoryStringValue value, byte[]? comparand)
        {
            byte[] other = comparand ?? Array.Empty<byte>();
            if (value.Length != other.Length) return false;
            return Bytes(value).AsSpan().SequenceEqual(other);
        }

        #endregion

        #region Private-Methods

        /// <summary>
        /// Whether an entry has nothing a new value must not inherit.
        /// </summary>
        private static bool IsPlain(MemoryEntry entry)
        {
            return entry.Metadata.Attributes == null
                && !entry.Metadata.HasMetadataObject
                && (entry.Metadata.LabelsIfAny == null || entry.Metadata.LabelsIfAny.Count == 0)
                && (entry.Metadata.TagsIfAny == null || entry.Metadata.TagsIfAny.Count == 0)
                && String.Equals(entry.Metadata.ContentType, Constants.OctetStreamContentType, StringComparison.Ordinal);
        }

        private static string HumanText(double value)
        {
            bool negative = Double.IsNegative(value);
            if (value == 0) return negative ? "-0" : "0";

            string r = Math.Abs(value).ToString("R", CultureInfo.InvariantCulture);
            int e = r.IndexOf('E');
            string mantissa = e >= 0 ? r.Substring(0, e) : r;
            int exponent = e >= 0 ? Int32.Parse(r.Substring(e + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture) : 0;
            int dot = mantissa.IndexOf('.');
            string digits = dot >= 0 ? mantissa.Remove(dot, 1) : mantissa;
            int point = (dot >= 0 ? dot : mantissa.Length) + exponent;

            StringBuilder intPart = new StringBuilder();
            StringBuilder fracPart = new StringBuilder();
            if (point <= 0)
            {
                intPart.Append('0');
                fracPart.Append('0', -point);
                fracPart.Append(digits);
            }
            else if (point >= digits.Length)
            {
                intPart.Append(digits);
                intPart.Append('0', point - digits.Length);
            }
            else
            {
                intPart.Append(digits, 0, point);
                fracPart.Append(digits, point, digits.Length - point);
            }

            if (fracPart.Length > _HumanDecimals)
            {
                bool roundUp = fracPart[_HumanDecimals] >= '5';
                fracPart.Length = _HumanDecimals;
                if (roundUp)
                {
                    int i = fracPart.Length - 1;
                    while (i >= 0)
                    {
                        if (fracPart[i] == '9')
                        {
                            fracPart[i] = '0';
                            i--;
                            continue;
                        }

                        fracPart[i] = (char)(fracPart[i] + 1);
                        break;
                    }

                    if (i < 0)
                    {
                        int j = intPart.Length - 1;
                        while (j >= 0)
                        {
                            if (intPart[j] == '9')
                            {
                                intPart[j] = '0';
                                j--;
                                continue;
                            }

                            intPart[j] = (char)(intPart[j] + 1);
                            break;
                        }

                        if (j < 0) intPart.Insert(0, '1');
                    }
                }
            }

            int end = fracPart.Length;
            while (end > 0 && fracPart[end - 1] == '0') end--;
            fracPart.Length = end;

            StringBuilder result = new StringBuilder(intPart.Length + fracPart.Length + 2);
            if (negative) result.Append('-');
            result.Append(intPart);
            if (fracPart.Length > 0)
            {
                result.Append('.');
                result.Append(fracPart);
            }

            return result.ToString();
        }

        #endregion
    }
}
