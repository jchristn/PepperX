namespace PepperX.Core.DataTypes.Search
{
    using System;
    using PepperX.Core.DataTypes.Parsing;

    /// <summary>
    /// A port of RediSearch's <c>ArgsCursor</c> (<c>deps/rmutil/args.c</c>) over <see cref="CommandArguments"/>, so
    /// numbers, flags, and status codes behave exactly as in Redis. Offsets are absolute indexes in the command.
    /// </summary>
    internal sealed class SearchArgsCursor
    {
        #region Internal-Members

        internal const int Ok = 0;
        internal const int ErrParse = 1;
        internal const int ErrNoArg = 2;
        internal const int ErrLimit = 3;
        internal const int ErrNoEntry = 4;

        internal const int FlagGe1 = 0x100;
        internal const int FlagGe0 = 0x200;
        internal const int FlagCoalesce = 0x800;

        internal CommandArguments Args { get; }

        internal int Offset { get; private set; }

        internal int End { get; }

        internal int Start { get; }

        internal bool IsAtEnd => Offset >= End;

        internal int Remaining => End - Offset;

        internal int Count => End - Start;

        #endregion

        #region Constructors-and-Factories

        internal SearchArgsCursor(CommandArguments args, int start, int end)
        {
            Args = args ?? throw new ArgumentNullException(nameof(args));
            Start = start;
            Offset = start;
            End = end;
        }

        #endregion

        #region Internal-Methods

        internal static string Strerror(int code)
        {
            switch (code)
            {
                case Ok: return "SUCCESS";
                case ErrLimit: return "Value is outside acceptable bounds";
                case ErrNoArg: return "Expected an argument, but none provided";
                case ErrParse: return "Could not convert argument to expected type";
                case ErrNoEntry: return "Unknown argument";
                default: return "(AC: You should not be seeing this message. This is a bug)";
            }
        }

        internal string Peek()
        {
            return Args.Text(Offset);
        }

        internal string Next()
        {
            string s = Args.Text(Offset);
            Offset++;
            return s;
        }

        internal byte[] NextBytes()
        {
            byte[] b = Args.Bytes(Offset);
            Offset++;
            return b;
        }

        internal void Advance()
        {
            if (Offset < End) Offset++;
        }

        internal int AdvanceBy(int by)
        {
            if (Offset + by > End) return ErrNoArg;
            Offset += by;
            return Ok;
        }

        internal bool AdvanceIfMatch(string token)
        {
            if (IsAtEnd) return false;
            if (!AsciiEquals(Args.Text(Offset), token)) return false;
            Offset++;
            return true;
        }

        internal int GetString(out string value)
        {
            value = String.Empty;
            if (IsAtEnd) return ErrNoArg;
            value = Next();
            return Ok;
        }

        internal int GetLongLong(out long value, int flags)
        {
            value = 0;
            if (IsAtEnd) return ErrNoArg;
            long tmp;
            if (!CommandArguments.TryParseLong(Args.Span(Offset), out tmp))
            {
                if (!TryReadAsDouble(out tmp, flags)) return ErrParse;
            }
            if ((flags & FlagGe0) != 0 && tmp < 0) return ErrLimit;
            if ((flags & FlagGe1) != 0 && tmp < 1) return ErrLimit;
            Offset++;
            value = tmp;
            return Ok;
        }

        internal int GetBounded(out long value, int flags, long min, long max, bool isUnsigned)
        {
            value = 0;
            if (isUnsigned) flags |= FlagGe0;
            int start = Offset;
            long ll;
            int rv = GetLongLong(out ll, flags);
            if (rv != Ok) return rv;
            if (ll > max || ll < min)
            {
                Offset = start;
                return ErrLimit;
            }
            value = ll;
            return Ok;
        }

        internal int GetUnsigned(out long value, int flags)
        {
            return GetBounded(out value, flags, 0, UInt32.MaxValue, true);
        }

        internal int GetInt(out long value, int flags)
        {
            return GetBounded(out value, flags, Int32.MinValue, Int32.MaxValue, false);
        }

        internal int GetUnsigned64(out long value, int flags)
        {
            return GetBounded(out value, flags, 0, Int64.MaxValue, true);
        }

        internal int GetDouble(out double value, int flags, bool advance)
        {
            value = 0;
            if (IsAtEnd) return ErrNoArg;
            double d;
            if (!RedisDouble.TryParseStrict(Args.Span(Offset), out d)) return ErrParse;
            if ((flags & FlagGe0) != 0 && d < 0.0) return ErrLimit;
            if ((flags & FlagGe1) != 0 && d < 1.0) return ErrLimit;
            if (advance) Offset++;
            value = d;
            return Ok;
        }

        internal int GetSlice(out SearchArgsCursor? slice, int n)
        {
            slice = null;
            if (n > Remaining) return ErrNoArg;
            slice = new SearchArgsCursor(Args, Offset, Offset + n);
            Offset += n;
            return Ok;
        }

        internal int GetVarArgs(out SearchArgsCursor? slice)
        {
            slice = null;
            long n;
            int rv = GetUnsigned(out n, 0);
            if (rv != Ok) return rv;
            return GetSlice(out slice, (int)Math.Min(n, Int32.MaxValue));
        }

        internal static bool AsciiEquals(string a, string b)
        {
            return String.Equals(a, b, StringComparison.OrdinalIgnoreCase) && AsciiOnlyFold(a, b);
        }

        #endregion

        #region Private-Methods

        private bool TryReadAsDouble(out long value, int flags)
        {
            value = 0;
            double d;
            if (!RedisDouble.TryParseStrict(Args.Span(Offset), out d)) return false;
            if (Double.IsNaN(d)) return false;
            if ((flags & FlagCoalesce) != 0)
            {
                if (d >= 9223372036854775807.0) value = Int64.MaxValue;
                else if (d < -9223372036854775808.0) value = Int64.MinValue;
                else value = (long)d;
                return true;
            }
            if (!(d >= -9223372036854775808.0 && d < 9223372036854775807.0)) return false;
            if ((double)(long)d != d) return false;
            value = (long)d;
            return true;
        }

        private static bool AsciiOnlyFold(string a, string b)
        {
            for (int i = 0; i < a.Length; i++)
            {
                char x = a[i];
                char y = b[i];
                if (x == y) continue;
                if (x > 127 || y > 127) return false;
            }
            return true;
        }

        #endregion
    }
}
