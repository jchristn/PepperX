namespace PepperX.Core.DataTypes.Parsing
{
    using System;
    using System.Collections.Generic;
    using System.Runtime.InteropServices;
    using System.Text;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// A command's argument list (index 0 is the command name) with Redis's argument conversions and error texts,
    /// shared by every family parser. RESP passes its bulk strings; the command endpoints pass
    /// <c>[name, key, arguments...]</c> built from JSON (strings as UTF-8, numbers in their JSON text).
    /// Conversion methods throw <see cref="CommandException"/> with the Redis text Redis uses for that conversion.
    /// </summary>
    public sealed class CommandArguments
    {
        #region Public-Members

        /// <summary>
        /// Number of arguments, including the command name.
        /// </summary>
        public int Count => _Args.Count;

        /// <summary>
        /// The raw argument.
        /// </summary>
        /// <param name="index">Index.</param>
        /// <returns>Bytes.</returns>
        public ReadOnlyMemory<byte> this[int index] => _Args[index];

        /// <summary>
        /// The command name in upper case.
        /// </summary>
        public string Name => Text(0).ToUpperInvariant();

        /// <summary>
        /// True when each argument is a whole array that belongs to this command alone: nothing else keeps, reuses,
        /// or changes it (RESP, whose reader allocates every argument for its request). <see cref="Take"/> then
        /// hands out the array itself instead of a copy. Default false.
        /// </summary>
        public bool OwnsArrays => _OwnsArrays;

        #endregion

        #region Private-Members

        private readonly IReadOnlyList<ReadOnlyMemory<byte>> _Args;
        private readonly bool _OwnsArrays;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate over raw arguments (not copied).
        /// </summary>
        /// <param name="args">Arguments, index 0 being the command name.</param>
        public CommandArguments(IReadOnlyList<ReadOnlyMemory<byte>> args)
            : this(args, false)
        {
        }

        /// <summary>
        /// Instantiate over raw arguments (not copied).
        /// </summary>
        /// <param name="args">Arguments, index 0 being the command name.</param>
        /// <param name="ownsArrays">See <see cref="OwnsArrays"/>.</param>
        public CommandArguments(IReadOnlyList<ReadOnlyMemory<byte>> args, bool ownsArrays)
        {
            _Args = args ?? throw new ArgumentNullException(nameof(args));
            _OwnsArrays = ownsArrays;
        }

        /// <summary>
        /// Instantiate from text arguments, each converted to bytes through <see cref="RedisKeyCodec"/> (tests and
        /// JSON callers): text becomes its UTF-8, and a key string holding escaped bytes becomes those bytes.
        /// </summary>
        /// <param name="args">Arguments, index 0 being the command name.</param>
        /// <returns>Arguments.</returns>
        public static CommandArguments FromStrings(params string[] args)
        {
            if (args == null) throw new ArgumentNullException(nameof(args));
            List<ReadOnlyMemory<byte>> list = new List<ReadOnlyMemory<byte>>(args.Length);
            foreach (string a in args) list.Add(RedisKeyCodec.Encode(a ?? ""));
            return new CommandArguments(list);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The argument's bytes.
        /// </summary>
        /// <param name="index">Index.</param>
        /// <returns>Span.</returns>
        public ReadOnlySpan<byte> Span(int index)
        {
            return _Args[index].Span;
        }

        /// <summary>
        /// A copy of the argument's bytes (members, fields, values).
        /// </summary>
        /// <param name="index">Index.</param>
        /// <returns>Bytes.</returns>
        public byte[] Bytes(int index)
        {
            return _Args[index].ToArray();
        }

        /// <summary>
        /// A value to store as it is: the argument's own array when <see cref="OwnsArrays"/> is set and the argument
        /// spans a whole array, otherwise a copy (as <see cref="Bytes"/>). The caller must not change it. Used for
        /// string values, where a copy of a large value would cost as much as receiving it.
        /// </summary>
        /// <param name="index">Index.</param>
        /// <returns>Bytes.</returns>
        public byte[] Take(int index)
        {
            ReadOnlyMemory<byte> arg = _Args[index];
            if (_OwnsArrays
                && MemoryMarshal.TryGetArray(arg, out ArraySegment<byte> segment)
                && segment.Array != null && segment.Offset == 0 && segment.Count == segment.Array.Length)
                return segment.Array;
            return arg.ToArray();
        }

        /// <summary>
        /// Copies of a run of arguments.
        /// </summary>
        /// <param name="start">First index.</param>
        /// <param name="count">Number of arguments.</param>
        /// <returns>Bytes, in order.</returns>
        public List<byte[]> BytesList(int start, int count)
        {
            List<byte[]> list = new List<byte[]>(Math.Max(0, count));
            for (int i = start; i < start + count; i++) list.Add(Bytes(i));
            return list;
        }

        /// <summary>
        /// The argument as UTF-8 text (invalid bytes become U+FFFD; use for names and messages only).
        /// </summary>
        /// <param name="index">Index.</param>
        /// <returns>Text.</returns>
        public string Text(int index)
        {
            return Encoding.UTF8.GetString(_Args[index].Span);
        }

        /// <summary>
        /// The argument as a key string (<see cref="RedisKeyCodec.Decode"/>: every byte string, including the
        /// empty one, has its own key string).
        /// </summary>
        /// <param name="index">Index.</param>
        /// <returns>Key.</returns>
        public string Key(int index)
        {
            return RedisKeyCodec.Decode(_Args[index].Span);
        }

        /// <summary>
        /// A run of arguments as keys.
        /// </summary>
        /// <param name="start">First index.</param>
        /// <param name="count">Number of keys.</param>
        /// <returns>Keys, in order.</returns>
        public List<string> Keys(int start, int count)
        {
            List<string> list = new List<string>(Math.Max(0, count));
            for (int i = start; i < start + count; i++) list.Add(Key(i));
            return list;
        }

        /// <summary>
        /// Whether the argument equals an ASCII token, ignoring case (Redis <c>strcasecmp</c>).
        /// </summary>
        /// <param name="index">Index.</param>
        /// <param name="token">Upper-case ASCII token.</param>
        /// <returns>True when equal.</returns>
        public bool Is(int index, string token)
        {
            if (index < 0 || index >= _Args.Count) return false;
            ReadOnlySpan<byte> s = _Args[index].Span;
            if (s.Length != token.Length) return false;
            for (int i = 0; i < s.Length; i++)
            {
                int a = s[i];
                if (a >= 'a' && a <= 'z') a -= 32;
                int b = token[i];
                if (b >= 'a' && b <= 'z') b -= 32;
                if (a != b) return false;
            }
            return true;
        }

        /// <summary>
        /// The argument as a 64-bit integer (Redis <c>getLongLongFromObjectOrReply</c>).
        /// </summary>
        /// <param name="index">Index.</param>
        /// <param name="error">Error text, or null for <see cref="RedisErrors.NotInteger"/>.</param>
        /// <returns>Value.</returns>
        public long Long(int index, string? error = null)
        {
            long value;
            if (!TryParseLong(_Args[index].Span, out value)) throw new CommandException(error ?? RedisErrors.NotInteger);
            return value;
        }

        /// <summary>
        /// The argument as a 64-bit integer within a range (Redis <c>getRangeLongFromObjectOrReply</c>).
        /// </summary>
        /// <param name="index">Index.</param>
        /// <param name="min">Minimum.</param>
        /// <param name="max">Maximum.</param>
        /// <param name="error">Error text for a non-integer or out-of-range value, or null for
        /// <see cref="RedisErrors.NotInteger"/>.</param>
        /// <returns>Value.</returns>
        public long LongInRange(int index, long min, long max, string? error = null)
        {
            long value;
            if (!TryParseLong(_Args[index].Span, out value) || value < min || value > max) throw new CommandException(error ?? RedisErrors.NotInteger);
            return value;
        }

        /// <summary>
        /// The argument as a double (Redis <c>getDoubleFromObjectOrReply</c>, the strict <c>string2d</c> rules).
        /// </summary>
        /// <param name="index">Index.</param>
        /// <param name="error">Error text, or null for <see cref="RedisErrors.NotFloat"/>.</param>
        /// <returns>Value.</returns>
        public double Double(int index, string? error = null)
        {
            double value;
            if (!RedisDouble.TryParseStrict(_Args[index].Span, out value)) throw new CommandException(error ?? RedisErrors.NotFloat);
            return value;
        }

        /// <summary>
        /// The argument as a cursor (Redis <c>parseScanCursorOrReply</c>).
        /// </summary>
        /// <param name="index">Index.</param>
        /// <returns>Cursor.</returns>
        public ulong Cursor(int index)
        {
            ulong value;
            if (!TryParseUnsigned(_Args[index].Span, out value)) throw new CommandException(RedisErrors.InvalidCursor);
            return value;
        }

        /// <summary>
        /// Redis <c>string2ll</c>: optional <c>-</c>, then digits with no leading zero (except <c>0</c> itself), no
        /// spaces or <c>+</c>, within the 64-bit range, at most 20 characters.
        /// </summary>
        /// <param name="s">Input.</param>
        /// <param name="value">Value.</param>
        /// <returns>True when valid.</returns>
        public static bool TryParseLong(ReadOnlySpan<byte> s, out long value)
        {
            value = 0;
            if (s.Length == 0 || s.Length >= 21) return false;
            if (s.Length == 1 && s[0] == '0') return true;
            int p = 0;
            bool negative = false;
            if (s[0] == '-')
            {
                negative = true;
                p = 1;
                if (s.Length == 1) return false;
            }
            if (s[p] < '1' || s[p] > '9') return false;
            ulong v = 0;
            for (; p < s.Length; p++)
            {
                int d = s[p] - '0';
                if (d < 0 || d > 9) return false;
                if (v > (UInt64.MaxValue / 10)) return false;
                v *= 10;
                if (v > UInt64.MaxValue - (ulong)d) return false;
                v += (ulong)d;
            }
            if (negative)
            {
                if (v > (ulong)Int64.MaxValue + 1) return false;
                value = v == (ulong)Int64.MaxValue + 1 ? Int64.MinValue : -(long)v;
            }
            else
            {
                if (v > (ulong)Int64.MaxValue) return false;
                value = (long)v;
            }
            return true;
        }

        /// <summary>
        /// Redis <c>string2ull</c>: <c>string2ll</c> for non-negative values, otherwise <c>strtoull</c> over the
        /// whole argument (leading whitespace and <c>+</c> allowed, no overflow), never a negative number.
        /// </summary>
        /// <param name="s">Input.</param>
        /// <param name="value">Value.</param>
        /// <returns>True when valid.</returns>
        public static bool TryParseUnsigned(ReadOnlySpan<byte> s, out ulong value)
        {
            value = 0;
            long ll;
            if (TryParseLong(s, out ll))
            {
                if (ll < 0) return false;
                value = (ulong)ll;
                return true;
            }
            int p = 0;
            while (p < s.Length && (s[p] == ' ' || (s[p] >= '\t' && s[p] <= '\r'))) p++;
            bool negative = false;
            if (p < s.Length && (s[p] == '+' || s[p] == '-'))
            {
                negative = s[p] == '-';
                p++;
            }
            if (p >= s.Length) return false;
            ulong v = 0;
            for (; p < s.Length; p++)
            {
                int d = s[p] - '0';
                if (d < 0 || d > 9) return false;
                if (v > (UInt64.MaxValue / 10)) return false;
                v *= 10;
                if (v > UInt64.MaxValue - (ulong)d) return false;
                v += (ulong)d;
            }
            value = negative ? unchecked(0UL - v) : v;
            return true;
        }

        /// <inheritdoc/>
        public override string ToString()
        {
            List<string> parts = new List<string>();
            for (int i = 0; i < _Args.Count; i++) parts.Add(Text(i));
            return String.Join(" ", parts);
        }

        #endregion
    }
}
