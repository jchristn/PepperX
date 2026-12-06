namespace PepperX.Core.DataTypes
{
    using System;
    using System.Globalization;
    using System.Text;

    /// <summary>
    /// A stream entry id (<c>milliseconds-sequence</c>, both unsigned 64-bit), with Redis's parsing,
    /// ordering, increment, and generation rules.
    /// </summary>
    public readonly struct StreamId : IComparable<StreamId>, IEquatable<StreamId>
    {
        #region Public-Members

        /// <summary>
        /// Milliseconds part.
        /// </summary>
        public ulong Ms { get; }

        /// <summary>
        /// Sequence part.
        /// </summary>
        public ulong Seq { get; }

        /// <summary>
        /// 0-0.
        /// </summary>
        public static StreamId Min
        {
            get
            {
                return new StreamId(0, 0);
            }
        }

        /// <summary>
        /// The largest id.
        /// </summary>
        public static StreamId Max
        {
            get
            {
                return new StreamId(UInt64.MaxValue, UInt64.MaxValue);
            }
        }

        /// <summary>
        /// The error Redis returns for an unparsable id.
        /// </summary>
        public static string InvalidIdMessage
        {
            get
            {
                return "ERR Invalid stream ID specified as stream command argument";
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an id.
        /// </summary>
        /// <param name="ms">Milliseconds.</param>
        /// <param name="seq">Sequence.</param>
        public StreamId(ulong ms, ulong seq)
        {
            Ms = ms;
            Seq = seq;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Parse an id the way Redis's <c>streamGenericParseIDOrReply</c> does.
        /// </summary>
        /// <param name="arg">Argument bytes.</param>
        /// <param name="missingSeq">Sequence used when only milliseconds are given (0 for a start, max for an end).</param>
        /// <param name="strict">When true, <c>-</c> and <c>+</c> are not accepted.</param>
        /// <param name="allowSeqWildcard">When true, <c>ms-*</c> is accepted and reported through <paramref name="seqGiven"/>.</param>
        /// <param name="id">Parsed id.</param>
        /// <param name="seqGiven">False when the sequence was <c>*</c>.</param>
        /// <returns>True when valid.</returns>
        public static bool TryParse(ReadOnlySpan<byte> arg, ulong missingSeq, bool strict, bool allowSeqWildcard, out StreamId id, out bool seqGiven)
        {
            id = default(StreamId);
            seqGiven = true;
            if (arg.Length > 127) return false;

            if (!strict && arg.Length == 1)
            {
                if (arg[0] == '-')
                {
                    id = Min;
                    return true;
                }
                if (arg[0] == '+')
                {
                    id = Max;
                    return true;
                }
            }

            int dash = arg.IndexOf((byte)'-');
            ulong ms;
            ulong seq;
            if (dash >= 0)
            {
                if (!TryParseUInt64(arg.Slice(0, dash), out ms)) return false;
                ReadOnlySpan<byte> seqPart = arg.Slice(dash + 1);
                if (allowSeqWildcard && seqPart.Length == 1 && seqPart[0] == '*')
                {
                    seq = 0;
                    seqGiven = false;
                }
                else if (!TryParseUInt64(seqPart, out seq))
                {
                    return false;
                }
            }
            else
            {
                if (!TryParseUInt64(arg, out ms)) return false;
                seq = missingSeq;
            }

            id = new StreamId(ms, seq);
            return true;
        }

        /// <summary>
        /// Parse a canonical <c>ms-seq</c> string.
        /// </summary>
        /// <param name="text">Text.</param>
        /// <returns>Id.</returns>
        /// <exception cref="FormatException">The text is not a valid id.</exception>
        public static StreamId Parse(string text)
        {
            StreamId id;
            bool seqGiven;
            if (!TryParse(Encoding.ASCII.GetBytes(text ?? String.Empty), 0, true, false, out id, out seqGiven)) throw new FormatException("Invalid stream id '" + text + "'.");
            return id;
        }

        /// <summary>
        /// The next id (Redis <c>streamIncrID</c>).
        /// </summary>
        /// <param name="next">Incremented id.</param>
        /// <returns>False when this is the largest id.</returns>
        public bool TryIncrement(out StreamId next)
        {
            if (Seq == UInt64.MaxValue)
            {
                if (Ms == UInt64.MaxValue)
                {
                    next = this;
                    return false;
                }
                next = new StreamId(Ms + 1, 0);
                return true;
            }
            next = new StreamId(Ms, Seq + 1);
            return true;
        }

        /// <summary>
        /// The previous id (Redis <c>streamDecrID</c>).
        /// </summary>
        /// <param name="previous">Decremented id.</param>
        /// <returns>False when this is 0-0.</returns>
        public bool TryDecrement(out StreamId previous)
        {
            if (Seq == 0)
            {
                if (Ms == 0)
                {
                    previous = this;
                    return false;
                }
                previous = new StreamId(Ms - 1, UInt64.MaxValue);
                return true;
            }
            previous = new StreamId(Ms, Seq - 1);
            return true;
        }

        /// <summary>
        /// The id <c>XADD *</c> assigns (Redis <c>streamNextID</c>): the current time with sequence 0, or the
        /// last id incremented when the clock has not moved past it (including when it went backwards).
        /// </summary>
        /// <param name="last">The stream's last id.</param>
        /// <param name="nowMs">Current time in Unix milliseconds.</param>
        /// <param name="next">Assigned id.</param>
        /// <returns>False when the last id is the largest id.</returns>
        public static bool TryNext(StreamId last, ulong nowMs, out StreamId next)
        {
            if (nowMs > last.Ms)
            {
                next = new StreamId(nowMs, 0);
                return true;
            }
            return last.TryIncrement(out next);
        }

        /// <inheritdoc/>
        public int CompareTo(StreamId other)
        {
            if (Ms != other.Ms) return Ms < other.Ms ? -1 : 1;
            if (Seq != other.Seq) return Seq < other.Seq ? -1 : 1;
            return 0;
        }

        /// <inheritdoc/>
        public bool Equals(StreamId other)
        {
            return Ms == other.Ms && Seq == other.Seq;
        }

        /// <inheritdoc/>
        public override bool Equals(object? obj)
        {
            return obj is StreamId other && Equals(other);
        }

        /// <inheritdoc/>
        public override int GetHashCode()
        {
            return HashCode.Combine(Ms, Seq);
        }

        /// <summary>
        /// Canonical text, <c>ms-seq</c>.
        /// </summary>
        /// <returns>Text.</returns>
        public override string ToString()
        {
            return Ms.ToString(CultureInfo.InvariantCulture) + "-" + Seq.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Equality.
        /// </summary>
        /// <param name="a">Left.</param>
        /// <param name="b">Right.</param>
        /// <returns>True when equal.</returns>
        public static bool operator ==(StreamId a, StreamId b)
        {
            return a.Equals(b);
        }

        /// <summary>
        /// Inequality.
        /// </summary>
        /// <param name="a">Left.</param>
        /// <param name="b">Right.</param>
        /// <returns>True when different.</returns>
        public static bool operator !=(StreamId a, StreamId b)
        {
            return !a.Equals(b);
        }

        /// <summary>
        /// Ordering.
        /// </summary>
        /// <param name="a">Left.</param>
        /// <param name="b">Right.</param>
        /// <returns>True when a sorts before b.</returns>
        public static bool operator <(StreamId a, StreamId b)
        {
            return a.CompareTo(b) < 0;
        }

        /// <summary>
        /// Ordering.
        /// </summary>
        /// <param name="a">Left.</param>
        /// <param name="b">Right.</param>
        /// <returns>True when a sorts after b.</returns>
        public static bool operator >(StreamId a, StreamId b)
        {
            return a.CompareTo(b) > 0;
        }

        /// <summary>
        /// Ordering.
        /// </summary>
        /// <param name="a">Left.</param>
        /// <param name="b">Right.</param>
        /// <returns>True when a sorts at or before b.</returns>
        public static bool operator <=(StreamId a, StreamId b)
        {
            return a.CompareTo(b) <= 0;
        }

        /// <summary>
        /// Ordering.
        /// </summary>
        /// <param name="a">Left.</param>
        /// <param name="b">Right.</param>
        /// <returns>True when a sorts at or after b.</returns>
        public static bool operator >=(StreamId a, StreamId b)
        {
            return a.CompareTo(b) >= 0;
        }

        #endregion

        #region Private-Methods

        private static bool TryParseUInt64(ReadOnlySpan<byte> s, out ulong value)
        {
            // Redis string2ull: string2ll first (negative values refused), then strtoull, which skips leading
            // whitespace, takes an optional sign (a minus negates modulo 2^64), and fails on no digits,
            // trailing bytes, or overflow.
            value = 0;
            long ll;
            if (TryString2ll(s, out ll))
            {
                if (ll < 0) return false;
                value = (ulong)ll;
                return true;
            }

            int i = 0;
            while (i < s.Length && (s[i] == ' ' || (s[i] >= 9 && s[i] <= 13))) i++;
            bool negative = false;
            if (i < s.Length && (s[i] == '+' || s[i] == '-'))
            {
                negative = s[i] == '-';
                i++;
            }
            int start = i;
            ulong v = 0;
            bool overflow = false;
            while (i < s.Length && s[i] >= '0' && s[i] <= '9')
            {
                ulong digit = (ulong)(s[i] - '0');
                if (v > (UInt64.MaxValue - digit) / 10) overflow = true;
                else v = v * 10 + digit;
                i++;
            }
            if (i == start || i != s.Length || overflow) return false;
            value = negative ? unchecked(0UL - v) : v;
            return true;
        }

        private static bool TryString2ll(ReadOnlySpan<byte> s, out long value)
        {
            // Redis string2ll: "0", or an optional '-' followed by a digit 1-9 and digits, within long range.
            value = 0;
            if (s.Length == 0 || s.Length > 20) return false;
            if (s.Length == 1 && s[0] == '0') return true;
            int i = 0;
            bool negative = false;
            if (s[0] == '-')
            {
                negative = true;
                i++;
                if (i == s.Length) return false;
            }
            if (s[i] < '1' || s[i] > '9') return false;
            ulong v = 0;
            for (; i < s.Length; i++)
            {
                if (s[i] < '0' || s[i] > '9') return false;
                ulong digit = (ulong)(s[i] - '0');
                if (v > (UInt64.MaxValue - digit) / 10) return false;
                v = v * 10 + digit;
            }
            if (negative)
            {
                if (v > (ulong)Int64.MaxValue + 1) return false;
                value = unchecked(-(long)v);
            }
            else
            {
                if (v > (ulong)Int64.MaxValue) return false;
                value = (long)v;
            }
            return true;
        }

        #endregion
    }
}
