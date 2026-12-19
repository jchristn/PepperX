namespace PepperX.Core.DataTypes.Search.Aggregate
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Search.Index;

    /// <summary>
    /// The APPLY function registry (<c>aggregate/functions</c>): math (<c>log floor abs ceil sqrt log2 exp</c>),
    /// date (<c>timefmt parsetime hour minute day month monthofyear year dayofmonth dayofweek dayofyear</c>),
    /// string (<c>lower upper substr format split matched_terms to_number to_str exists case startswith contains
    /// strlen</c>), and geo (<c>geodistance</c>). Names are case-insensitive.
    /// </summary>
    public static class ApplyFunctions
    {
        #region Public-Members

        /// <summary>
        /// Every function name in registration order.
        /// </summary>
        public static IReadOnlyList<string> Names { get; } = new string[]
        {
            "log", "floor", "abs", "ceil", "sqrt", "log2", "exp",
            "timefmt", "parsetime", "hour", "minute", "day", "month", "monthofyear", "year", "dayofmonth", "dayofweek", "dayofyear",
            "lower", "upper", "substr", "format", "split", "matched_terms", "to_number", "to_str", "exists", "case", "startswith", "contains", "strlen",
            "geodistance"
        };

        #endregion

        #region Private-Members

        private static readonly string[] _WeekdayShort = new string[] { "Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat" };
        private static readonly string[] _WeekdayLong = new string[] { "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday" };
        private static readonly string[] _MonthShort = new string[] { "Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec" };
        private static readonly string[] _MonthLong = new string[] { "January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December" };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Arity of a function.
        /// </summary>
        /// <param name="name">Name (case-insensitive).</param>
        /// <param name="min">Minimum arguments.</param>
        /// <param name="max">Maximum arguments.</param>
        /// <returns>True when the function exists.</returns>
        public static bool TryGetArity(string name, out int min, out int max)
        {
            min = 0;
            max = 0;
            switch ((name ?? "").ToLowerInvariant())
            {
                case "log":
                case "floor":
                case "abs":
                case "ceil":
                case "sqrt":
                case "log2":
                case "exp":
                case "hour":
                case "minute":
                case "day":
                case "month":
                case "monthofyear":
                case "year":
                case "dayofmonth":
                case "dayofweek":
                case "dayofyear":
                case "lower":
                case "upper":
                case "to_number":
                case "to_str":
                case "exists":
                case "strlen":
                    min = 1; max = 1; return true;
                case "timefmt": min = 1; max = 2; return true;
                case "parsetime": min = 2; max = 2; return true;
                case "substr": min = 3; max = 3; return true;
                case "format": min = 1; max = 65535; return true;
                case "split": min = 1; max = 3; return true;
                case "matched_terms": min = 0; max = 1; return true;
                case "case": min = 3; max = 3; return true;
                case "startswith":
                case "contains":
                    min = 2; max = 2; return true;
                case "geodistance": min = 2; max = 4; return true;
                default: return false;
            }
        }

        /// <summary>
        /// Call a function with evaluated arguments.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="argv">Arguments.</param>
        /// <param name="row">Row (for <c>matched_terms</c>).</param>
        /// <param name="error">Error text (with Redis's code prefix), or null.</param>
        /// <returns>Result.</returns>
        public static SearchValue Invoke(string name, IReadOnlyList<SearchValue> argv, AggregateRow row, out string? error)
        {
            error = null;
            string n = name.ToLowerInvariant();
            switch (n)
            {
                case "log": return Math1(argv, Math.Log);
                case "floor": return Math1(argv, Math.Floor);
                case "abs": return Math1(argv, Math.Abs);
                case "ceil": return Math1(argv, Math.Ceiling);
                case "sqrt": return Math1(argv, Math.Sqrt);
                case "log2": return Math1(argv, Math.Log2);
                case "exp": return Math1(argv, Math.Exp);
                case "timefmt": return TimeFormat(argv, out error);
                case "parsetime": return ParseTime(argv, out error);
                case "hour": return DateRound(argv, 0);
                case "minute": return Minute(argv);
                case "day": return DateRound(argv, 1);
                case "month": return DateRound(argv, 2);
                case "monthofyear": return DatePart(argv, 0);
                case "year": return DatePart(argv, 1);
                case "dayofmonth": return DatePart(argv, 2);
                case "dayofweek": return DatePart(argv, 3);
                case "dayofyear": return DatePart(argv, 4);
                case "lower": return Case(argv, false);
                case "upper": return Case(argv, true);
                case "substr": return Substr(argv, out error);
                case "format": return Format(argv, out error);
                case "split": return Split(argv, out error);
                case "matched_terms": return MatchedTerms(argv, row);
                case "to_number": return ToNumber(argv, out error);
                case "to_str": return ToStr(argv);
                case "exists": return SearchValue.FromNumber(argv[0].Kind != SearchValueKindEnum.Null ? 1 : 0);
                case "startswith": return StartsWith(argv, out error);
                case "contains": return Contains(argv, out error);
                case "strlen": return Strlen(argv, out error);
                case "geodistance": return GeoDistance(argv, out error);
                default:
                    error = "SEARCH_EXPR Unknown function name '" + name + "'";
                    return SearchValue.NullValue;
            }
        }

        #endregion

        #region Private-Methods-Math-String

        private static SearchValue Math1(IReadOnlyList<SearchValue> argv, Func<double, double> f)
        {
            double d;
            if (!argv[0].TryToNumber(out d)) return SearchValue.FromNumber(ApplyExpression.PositiveNaN);
            double r = f(d);
            if (Double.IsNaN(r) && !Double.IsNaN(d)) r = ApplyExpression.NegativeNaN;
            return SearchValue.FromNumber(r);
        }

        private static string TypeError(string fname, int idx, SearchValue v, string verifier, string varg)
        {
            return "SEARCH_PARSE_ARGS Invalid type (" + ((int)v.Kind).ToString(CultureInfo.InvariantCulture) + ") for argument " + idx.ToString(CultureInfo.InvariantCulture)
                + " in function '" + fname + "'. " + verifier + "(v, " + varg + ") was false.";
        }

        private static bool RequireString(string fname, IReadOnlyList<SearchValue> argv, int idx, out string? error)
        {
            error = null;
            if (argv[idx].Kind == SearchValueKindEnum.String) return true;
            error = TypeError(fname, idx, argv[idx], "VALIDATE_ARG__STRING", "0");
            return false;
        }

        private static SearchValue Case(IReadOnlyList<SearchValue> argv, bool upper)
        {
            if (argv[0].Kind != SearchValueKindEnum.String) return SearchValue.NullValue;
            char[] chars = argv[0].Text!.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                char c = chars[i];
                if (upper && c >= 'a' && c <= 'z') chars[i] = (char)(c - 32);
                else if (!upper && c >= 'A' && c <= 'Z') chars[i] = (char)(c + 32);
            }
            return SearchValue.FromString(new string(chars));
        }

        private static SearchValue Substr(IReadOnlyList<SearchValue> argv, out string? error)
        {
            error = null;
            if (argv[1].Kind != SearchValueKindEnum.Number)
            {
                error = TypeError("substr", 1, argv[1], "VALIDATE_ARG__TYPE", "RSValueType_Number");
                return SearchValue.NullValue;
            }
            if (argv[2].Kind != SearchValueKindEnum.Number)
            {
                error = TypeError("substr", 2, argv[2], "VALIDATE_ARG__TYPE", "RSValueType_Number");
                return SearchValue.NullValue;
            }
            if (argv[0].Kind != SearchValueKindEnum.String)
            {
                error = "SEARCH_PARSE_ARGS Invalid type for substr. Expected string";
                return SearchValue.NullValue;
            }
            byte[] str = Encoding.UTF8.GetBytes(argv[0].Text!);
            int sz = str.Length;
            int offset = DoubleToInt(argv[1].Number);
            int len = DoubleToInt(argv[2].Number);
            if (offset < 0) offset = sz + offset;
            offset = Math.Max(0, Math.Min(offset, sz));
            if (len < 0) len = Math.Max(0, (sz - offset) + len);
            if ((long)offset + len > sz) len = sz - offset;
            return SearchValue.FromString(Encoding.UTF8.GetString(str, offset, len));
        }

        private static int DoubleToInt(double d)
        {
            if (Double.IsNaN(d)) return Int32.MinValue;
            if (d >= 2147483647.0) return Int32.MinValue;
            if (d <= -2147483649.0) return Int32.MinValue;
            return (int)d;
        }

        private static SearchValue Format(IReadOnlyList<SearchValue> argv, out string? error)
        {
            if (!RequireString("format", argv, 0, out error)) return SearchValue.NullValue;
            string fmt = argv[0].Text!;
            StringBuilder sb = new StringBuilder();
            int argix = 1;
            for (int i = 0; i < fmt.Length; i++)
            {
                char c = fmt[i];
                if (c != '%')
                {
                    sb.Append(c);
                    continue;
                }
                if (i == fmt.Length - 1)
                {
                    error = "SEARCH_PARSE_ARGS Bad format string!";
                    return SearchValue.NullValue;
                }
                char type = fmt[++i];
                if (type == '%')
                {
                    sb.Append('%');
                    continue;
                }
                if (argix == argv.Count)
                {
                    error = "SEARCH_PARSE_ARGS Not enough arguments for format";
                    return SearchValue.NullValue;
                }
                SearchValue arg = argv[argix++];
                if (type == 's')
                {
                    if (arg.Kind == SearchValueKindEnum.Null) sb.Append("(null)");
                    else if (arg.Kind == SearchValueKindEnum.String)
                    {
                        CommandBudget.Hold(2L * arg.Text!.Length);
                        sb.Append(arg.Text);
                    }
                    else if (arg.Kind == SearchValueKindEnum.Number) sb.Append(SearchValue.FormatNumber(arg.Number));
                }
                else
                {
                    error = "SEARCH_PARSE_ARGS Unknown format specifier passed";
                    return SearchValue.NullValue;
                }
            }
            return SearchValue.FromString(sb.ToString());
        }

        private static SearchValue Split(IReadOnlyList<SearchValue> argv, out string? error)
        {
            if (!RequireString("split", argv, 0, out error)) return SearchValue.NullValue;
            string sep = ",";
            string strip = " ";
            if (argv.Count >= 2)
            {
                if (!RequireString("split", argv, 1, out error)) return SearchValue.NullValue;
                sep = argv[1].Text!;
            }
            if (argv.Count == 3)
            {
                if (!RequireString("split", argv, 2, out error)) return SearchValue.NullValue;
                strip = argv[2].Text!;
            }
            string str = argv[0].Text!;
            List<SearchValue> items = new List<SearchValue>();
            int tok = 0;
            while (items.Count < 1024 && tok < str.Length)
            {
                int next = sep.Length == 0 ? -1 : str.IndexOfAny(sep.ToCharArray(), tok);
                int sl = next >= 0 ? next - tok : str.Length - tok;
                if (sl > 0)
                {
                    int sp = tok;
                    int ep = tok + sl - 1;
                    while (sp <= ep && strip.IndexOf(str[sp]) >= 0) sp++;
                    while (ep > sp && strip.IndexOf(str[ep]) >= 0) ep--;
                    int outlen = sp > ep ? 0 : ep - sp + 1;
                    if (outlen > 0) items.Add(SearchValue.FromString(str.Substring(sp, outlen)));
                }
                if (next < 0) break;
                tok = next + 1;
            }
            return SearchValue.FromArray(items);
        }

        private static SearchValue MatchedTerms(IReadOnlyList<SearchValue> argv, AggregateRow row)
        {
            int maxTerms = 100;
            double d;
            if (argv.Count == 1 && argv[0].TryToNumber(out d) && d >= 1 && d <= 100) maxTerms = (int)d;
            if (row.Result == null) return SearchValue.NullValue;
            List<string> terms = new List<string>();
            CollectTerms(row.Result, terms, maxTerms);
            if (terms.Count == 0) return SearchValue.NullValue;
            List<SearchValue> items = new List<SearchValue>();
            foreach (string t in terms) items.Add(SearchValue.FromString(t));
            return SearchValue.FromArray(items);
        }

        private static void CollectTerms(SearchIndexResult r, List<string> terms, int max)
        {
            if (terms.Count >= max) return;
            if (r.Kind == SearchResultKindEnum.Term)
            {
                if (r.Term != null && !terms.Contains(r.Term)) terms.Add(r.Term);
                return;
            }
            foreach (SearchIndexResult c in r.Children) CollectTerms(c, terms, max);
        }

        private static SearchValue ToNumber(IReadOnlyList<SearchValue> argv, out string? error)
        {
            error = null;
            double d;
            if (!argv[0].TryToNumber(out d))
            {
                string shown = argv[0].Kind == SearchValueKindEnum.String ? argv[0].Text! : "(null)";
                error = "SEARCH_PARSE_ARGS to_number: cannot convert string '" + shown + "'";
                return SearchValue.NullValue;
            }
            return SearchValue.FromNumber(d);
        }

        private static SearchValue ToStr(IReadOnlyList<SearchValue> argv)
        {
            SearchValue v = argv[0];
            if (v.Kind == SearchValueKindEnum.String) return v;
            if (v.Kind == SearchValueKindEnum.Number) return SearchValue.FromString(SearchValue.FormatNumber(v.Number));
            return SearchValue.FromString("");
        }

        private static SearchValue StartsWith(IReadOnlyList<SearchValue> argv, out string? error)
        {
            if (!RequireString("startswith", argv, 0, out error)) return SearchValue.NullValue;
            if (!RequireString("startswith", argv, 1, out error)) return SearchValue.NullValue;
            byte[] s = Encoding.UTF8.GetBytes(argv[0].Text!);
            byte[] p = Encoding.UTF8.GetBytes(argv[1].Text!);
            bool match = true;
            for (int i = 0; i < p.Length; i++)
            {
                if (i >= s.Length || s[i] != p[i])
                {
                    match = false;
                    break;
                }
            }
            return SearchValue.FromNumber(match ? 1 : 0);
        }

        private static SearchValue Contains(IReadOnlyList<SearchValue> argv, out string? error)
        {
            if (!RequireString("contains", argv, 0, out error)) return SearchValue.NullValue;
            if (!RequireString("contains", argv, 1, out error)) return SearchValue.NullValue;
            byte[] s = Encoding.UTF8.GetBytes(argv[0].Text!);
            byte[] p = Encoding.UTF8.GetBytes(argv[1].Text!);
            if (p.Length == 0) return SearchValue.FromNumber(s.Length + 1);
            int count = 0;
            for (int i = 0; i + p.Length <= s.Length; i++)
            {
                bool m = true;
                for (int j = 0; j < p.Length; j++)
                {
                    if (s[i + j] != p[j])
                    {
                        m = false;
                        break;
                    }
                }
                if (m) count++;
            }
            return SearchValue.FromNumber(count);
        }

        private static SearchValue Strlen(IReadOnlyList<SearchValue> argv, out string? error)
        {
            if (!RequireString("strlen", argv, 0, out error)) return SearchValue.NullValue;
            return SearchValue.FromNumber(Encoding.UTF8.GetByteCount(argv[0].Text!));
        }

        private static SearchValue GeoDistance(IReadOnlyList<SearchValue> argv, out string? error)
        {
            error = null;
            double[] a = new double[2];
            double[] b = new double[2];
            bool ok;
            double dummy;
            switch (argv.Count)
            {
                case 2:
                    ok = ParseGeoField(argv[0], a, ref error) && ParseGeoField(argv[1], b, ref error);
                    break;
                case 4:
                    ok = argv[0].TryToNumber(out a[0]) && argv[1].TryToNumber(out a[1]) && argv[2].TryToNumber(out b[0]) && argv[3].TryToNumber(out b[1]);
                    break;
                default:
                    if (argv[0].TryToNumber(out dummy)) ok = argv[0].TryToNumber(out a[0]) && argv[1].TryToNumber(out a[1]) && ParseGeoField(argv[2], b, ref error);
                    else ok = ParseGeoField(argv[0], a, ref error) && argv[1].TryToNumber(out b[0]) && argv[2].TryToNumber(out b[1]);
                    break;
            }
            if (!ok) return SearchValue.FromNumber(ApplyExpression.PositiveNaN);
            double distance = GeoMath.Distance(a[0], a[1], b[0], b[1]);
            distance = Math.Round(distance * 100, MidpointRounding.AwayFromZero) / 100;
            return SearchValue.FromNumber(distance);
        }

        private static bool ParseGeoField(SearchValue v, double[] geo, ref string? error)
        {
            if (v.Kind == SearchValueKindEnum.String)
            {
                string s = v.Text!;
                int i = s.IndexOfAny(new char[] { ',', ' ' });
                if (i < 0)
                {
                    error = "SEARCH_PARSE_ARGS Invalid geo string: missing separator";
                    return false;
                }
                double[] parsed = new double[2];
                string[] parts = new string[] { s.Substring(0, i).Trim(), s.Substring(i + 1).Trim() };
                for (int k = 0; k < 2; k++)
                {
                    if (!SearchValue.TryParseNumber(parts[k], out parsed[k]))
                    {
                        error = "SEARCH_PARSE_ARGS Invalid geo string \"" + parts[k] + "\": "
                            + (parts[k].Length == 0 ? "cannot parse float from empty string" : "invalid float literal");
                        return false;
                    }
                    if (Double.IsInfinity(parsed[k]) || Double.IsNaN(parsed[k]))
                    {
                        error = "SEARCH_PARSE_ARGS Geo coordinates must be finite";
                        return false;
                    }
                }
                geo[0] = parsed[0];
                geo[1] = parsed[1];
                return true;
            }
            if (v.Kind == SearchValueKindEnum.Number)
            {
                double lon;
                double lat;
                GeoHash.Decode((ulong)v.Number, out lon, out lat);
                geo[0] = lon;
                geo[1] = lat;
                return true;
            }
            return false;
        }

        #endregion

        #region Private-Methods-Date

        private static bool ToTm(double d, out DateTime tm)
        {
            tm = DateTime.MinValue;
            if (!(d >= -9.2233720368547758E+18 && d < 9.2233720368547758E+18)) return false;
            long ts = (long)d;
            long days = ts >= 0 ? ts / 86400 : -((-ts + 86399) / 86400);
            if (days > 2932896 || days < -719162) return false;
            tm = DateTime.UnixEpoch.AddSeconds(ts);
            return true;
        }

        private static long FastTimegm(int tmYear, int yday, int hour, int min, int sec)
        {
            long years = tmYear - 70;
            long leaps = (years + 1) / 4;
            long days = yday + (years * 365) + leaps;
            return (days * 86400) + (hour * 3600) + (min * 60) + sec;
        }

        private static SearchValue DateRound(IReadOnlyList<SearchValue> argv, int mode)
        {
            double d;
            DateTime tm;
            if (!argv[0].TryToNumber(out d) || d < 0 || !ToTm(d, out tm)) return SearchValue.NullValue;
            int tmYear = tm.Year - 1900;
            int yday = tm.DayOfYear - 1;
            long ts;
            if (mode == 0) ts = FastTimegm(tmYear, yday, tm.Hour, 0, 0);
            else if (mode == 1) ts = FastTimegm(tmYear, yday, 0, 0, 0);
            else ts = FastTimegm(tmYear, yday - (tm.Day - 1), 0, 0, 0);
            return SearchValue.FromNumber(ts);
        }

        private static SearchValue Minute(IReadOnlyList<SearchValue> argv)
        {
            double d;
            if (!argv[0].TryToNumber(out d) || d < 0) return SearchValue.NullValue;
            return SearchValue.FromNumber(Math.Floor(d - (d % 60)));
        }

        private static SearchValue DatePart(IReadOnlyList<SearchValue> argv, int part)
        {
            double d;
            DateTime tm;
            if (!argv[0].TryToNumber(out d) || d < 0 || !ToTm(d, out tm)) return SearchValue.NullValue;
            switch (part)
            {
                case 0: return SearchValue.FromNumber(tm.Month - 1);
                case 1: return SearchValue.FromNumber(tm.Year);
                case 2: return SearchValue.FromNumber(tm.Day);
                case 3: return SearchValue.FromNumber((int)tm.DayOfWeek);
                default: return SearchValue.FromNumber(tm.DayOfYear - 1);
            }
        }

        private static SearchValue TimeFormat(IReadOnlyList<SearchValue> argv, out string? error)
        {
            error = null;
            string fmt = "%FT%TZ";
            if (argv.Count == 2)
            {
                if (!RequireString("time", argv, 1, out error)) return SearchValue.NullValue;
                fmt = argv[1].Text!;
            }
            double n;
            DateTime tm;
            if (!argv[0].TryToNumber(out n) || !ToTm(n, out tm)) return SearchValue.NullValue;
            string s = Strftime(fmt, tm, (long)n);
            if (s.Length == 0 || Encoding.UTF8.GetByteCount(s) >= 1024) return SearchValue.NullValue;
            return SearchValue.FromString(s);
        }

        /// <summary>
        /// glibc <c>strftime</c> in the C locale for a UTC time.
        /// </summary>
        internal static string Strftime(string fmt, DateTime tm, long epoch)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < fmt.Length; i++)
            {
                char c = fmt[i];
                if (c != '%' || i + 1 >= fmt.Length)
                {
                    sb.Append(c);
                    continue;
                }
                char f = fmt[++i];
                switch (f)
                {
                    case 'Y': sb.Append(tm.Year.ToString(CultureInfo.InvariantCulture)); break;
                    case 'C': sb.Append((tm.Year / 100).ToString("00", CultureInfo.InvariantCulture)); break;
                    case 'y': sb.Append((tm.Year % 100).ToString("00", CultureInfo.InvariantCulture)); break;
                    case 'm': sb.Append(tm.Month.ToString("00", CultureInfo.InvariantCulture)); break;
                    case 'd': sb.Append(tm.Day.ToString("00", CultureInfo.InvariantCulture)); break;
                    case 'e': sb.Append(tm.Day.ToString(CultureInfo.InvariantCulture).PadLeft(2, ' ')); break;
                    case 'H': sb.Append(tm.Hour.ToString("00", CultureInfo.InvariantCulture)); break;
                    case 'I': sb.Append((tm.Hour % 12 == 0 ? 12 : tm.Hour % 12).ToString("00", CultureInfo.InvariantCulture)); break;
                    case 'M': sb.Append(tm.Minute.ToString("00", CultureInfo.InvariantCulture)); break;
                    case 'S': sb.Append(tm.Second.ToString("00", CultureInfo.InvariantCulture)); break;
                    case 'p': sb.Append(tm.Hour < 12 ? "AM" : "PM"); break;
                    case 'j': sb.Append(tm.DayOfYear.ToString("000", CultureInfo.InvariantCulture)); break;
                    case 'a': sb.Append(_WeekdayShort[(int)tm.DayOfWeek]); break;
                    case 'A': sb.Append(_WeekdayLong[(int)tm.DayOfWeek]); break;
                    case 'b':
                    case 'h': sb.Append(_MonthShort[tm.Month - 1]); break;
                    case 'B': sb.Append(_MonthLong[tm.Month - 1]); break;
                    case 'u': sb.Append(((int)tm.DayOfWeek == 0 ? 7 : (int)tm.DayOfWeek).ToString(CultureInfo.InvariantCulture)); break;
                    case 'w': sb.Append(((int)tm.DayOfWeek).ToString(CultureInfo.InvariantCulture)); break;
                    case 'F': sb.Append(Strftime("%Y-%m-%d", tm, epoch)); break;
                    case 'T': sb.Append(Strftime("%H:%M:%S", tm, epoch)); break;
                    case 'D': sb.Append(Strftime("%m/%d/%y", tm, epoch)); break;
                    case 'R': sb.Append(Strftime("%H:%M", tm, epoch)); break;
                    case 'r': sb.Append(Strftime("%I:%M:%S %p", tm, epoch)); break;
                    case 'c': sb.Append(Strftime("%a %b %e %H:%M:%S %Y", tm, epoch)); break;
                    case 'x': sb.Append(Strftime("%m/%d/%y", tm, epoch)); break;
                    case 'X': sb.Append(Strftime("%H:%M:%S", tm, epoch)); break;
                    case 's': sb.Append(epoch.ToString(CultureInfo.InvariantCulture)); break;
                    case 'Z': sb.Append("GMT"); break;
                    case 'z': sb.Append("+0000"); break;
                    case 'n': sb.Append('\n'); break;
                    case 't': sb.Append('\t'); break;
                    case '%': sb.Append('%'); break;
                    default:
                        sb.Append('%').Append(f);
                        break;
                }
            }
            return sb.ToString();
        }

        private static SearchValue ParseTime(IReadOnlyList<SearchValue> argv, out string? error)
        {
            if (!RequireString("parsetime", argv, 0, out error)) return SearchValue.NullValue;
            if (!RequireString("parsetime", argv, 1, out error)) return SearchValue.NullValue;
            long ts;
            if (!Strptime(argv[0].Text!, argv[1].Text!, out ts)) return SearchValue.NullValue;
            return SearchValue.FromNumber(ts);
        }

        /// <summary>
        /// A <c>strptime</c> (C locale) followed by <c>timegm</c> on a zeroed <c>struct tm</c>.
        /// </summary>
        internal static bool Strptime(string val, string fmt, out long ts)
        {
            ts = 0;
            int year = 0;
            int mon = 0;
            int mday = 0;
            int hour = 0;
            int min = 0;
            int sec = 0;
            int yday = -1;
            bool pm = false;
            bool hasPm = false;
            long? epoch = null;
            int vi = 0;
            for (int fi = 0; fi < fmt.Length; fi++)
            {
                char fc = fmt[fi];
                if (Char.IsWhiteSpace(fc))
                {
                    while (vi < val.Length && Char.IsWhiteSpace(val[vi])) vi++;
                    continue;
                }
                if (fc != '%' || fi + 1 >= fmt.Length)
                {
                    if (vi >= val.Length || val[vi] != fc) return false;
                    vi++;
                    continue;
                }
                char f = fmt[++fi];
                int v;
                switch (f)
                {
                    case 'Y': if (!ReadInt(val, ref vi, 4, true, out v)) return false; year = v - 1900; break;
                    case 'y': if (!ReadInt(val, ref vi, 2, false, out v)) return false; year = v < 69 ? v + 100 : v; break;
                    case 'm': if (!ReadInt(val, ref vi, 2, false, out v) || v < 1 || v > 12) return false; mon = v - 1; break;
                    case 'd':
                    case 'e': SkipSpace(val, ref vi); if (!ReadInt(val, ref vi, 2, false, out v) || v < 1 || v > 31) return false; mday = v; break;
                    case 'H': if (!ReadInt(val, ref vi, 2, false, out v) || v > 23) return false; hour = v; break;
                    case 'I': if (!ReadInt(val, ref vi, 2, false, out v) || v < 1 || v > 12) return false; hour = v % 12; hasPm = true; break;
                    case 'M': if (!ReadInt(val, ref vi, 2, false, out v) || v > 59) return false; min = v; break;
                    case 'S': if (!ReadInt(val, ref vi, 2, false, out v) || v > 61) return false; sec = v; break;
                    case 'j': if (!ReadInt(val, ref vi, 3, false, out v) || v < 1 || v > 366) return false; yday = v - 1; break;
                    case 'p':
                        if (MatchWord(val, ref vi, "AM")) pm = false;
                        else if (MatchWord(val, ref vi, "PM")) pm = true;
                        else return false;
                        break;
                    case 'b':
                    case 'B':
                    case 'h':
                        {
                            int m = MatchName(val, ref vi, _MonthLong, _MonthShort);
                            if (m < 0) return false;
                            mon = m;
                            break;
                        }
                    case 'a':
                    case 'A':
                        if (MatchName(val, ref vi, _WeekdayLong, _WeekdayShort) < 0) return false;
                        break;
                    case 's':
                        {
                            int start = vi;
                            if (vi < val.Length && val[vi] == '-') vi++;
                            while (vi < val.Length && Char.IsDigit(val[vi])) vi++;
                            long e;
                            if (!Int64.TryParse(val.Substring(start, vi - start), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out e)) return false;
                            epoch = e;
                            break;
                        }
                    case 'F':
                        {
                            long sub;
                            if (!StrptimeInto(val, ref vi, "%Y-%m-%d", ref year, ref mon, ref mday)) return false;
                            sub = 0;
                            ts = sub;
                            break;
                        }
                    case 'T':
                        if (!ReadInt(val, ref vi, 2, false, out hour) || !Expect(val, ref vi, ':') || !ReadInt(val, ref vi, 2, false, out min) || !Expect(val, ref vi, ':')
                            || !ReadInt(val, ref vi, 2, false, out sec)) return false;
                        break;
                    case 'R':
                        if (!ReadInt(val, ref vi, 2, false, out hour) || !Expect(val, ref vi, ':') || !ReadInt(val, ref vi, 2, false, out min)) return false;
                        break;
                    case 'D':
                        if (!ReadInt(val, ref vi, 2, false, out v)) return false;
                        mon = v - 1;
                        if (!Expect(val, ref vi, '/') || !ReadInt(val, ref vi, 2, false, out mday) || !Expect(val, ref vi, '/') || !ReadInt(val, ref vi, 2, false, out v)) return false;
                        year = v < 69 ? v + 100 : v;
                        break;
                    case 'z':
                        {
                            if (vi < val.Length && val[vi] == 'Z')
                            {
                                vi++;
                                break;
                            }
                            if (vi >= val.Length || (val[vi] != '+' && val[vi] != '-')) return false;
                            vi++;
                            int digits = 0;
                            while (vi < val.Length && (Char.IsDigit(val[vi]) || val[vi] == ':') && digits < 5)
                            {
                                vi++;
                                digits++;
                            }
                            break;
                        }
                    case 'Z':
                        while (vi < val.Length && Char.IsLetter(val[vi])) vi++;
                        break;
                    case 'n':
                    case 't':
                        SkipSpace(val, ref vi);
                        break;
                    case '%':
                        if (vi >= val.Length || val[vi] != '%') return false;
                        vi++;
                        break;
                    default:
                        return false;
                }
            }
            if (epoch.HasValue)
            {
                ts = epoch.Value;
                return true;
            }
            if (hasPm && pm) hour += 12;
            DateTime baseDate = new DateTime(1900, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddYears(year);
            DateTime date = baseDate.AddMonths(mon).AddDays(mday - 1);
            if (yday >= 0 && mday == 0 && mon == 0) date = baseDate.AddDays(-1);
            date = date.AddHours(hour).AddMinutes(min).AddSeconds(sec);
            ts = (long)(date - DateTime.UnixEpoch).TotalSeconds;
            return true;
        }

        private static bool StrptimeInto(string val, ref int vi, string fmt, ref int year, ref int mon, ref int mday)
        {
            int v;
            if (!ReadInt(val, ref vi, 4, true, out v)) return false;
            year = v - 1900;
            if (!Expect(val, ref vi, '-') || !ReadInt(val, ref vi, 2, false, out v)) return false;
            mon = v - 1;
            if (!Expect(val, ref vi, '-') || !ReadInt(val, ref vi, 2, false, out v)) return false;
            mday = v;
            return fmt.Length > 0;
        }

        private static bool Expect(string val, ref int vi, char c)
        {
            if (vi >= val.Length || val[vi] != c) return false;
            vi++;
            return true;
        }

        private static void SkipSpace(string val, ref int vi)
        {
            while (vi < val.Length && Char.IsWhiteSpace(val[vi])) vi++;
        }

        private static bool ReadInt(string val, ref int vi, int maxDigits, bool signed, out int value)
        {
            value = 0;
            int start = vi;
            bool neg = false;
            if (signed && vi < val.Length && (val[vi] == '-' || val[vi] == '+'))
            {
                neg = val[vi] == '-';
                vi++;
            }
            int digits = 0;
            while (vi < val.Length && digits < maxDigits && val[vi] >= '0' && val[vi] <= '9')
            {
                value = value * 10 + (val[vi] - '0');
                vi++;
                digits++;
            }
            if (digits == 0)
            {
                vi = start;
                return false;
            }
            if (neg) value = -value;
            return true;
        }

        private static bool MatchWord(string val, ref int vi, string word)
        {
            if (vi + word.Length <= val.Length && String.Compare(val, vi, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) == 0)
            {
                vi += word.Length;
                return true;
            }
            return false;
        }

        private static int MatchName(string val, ref int vi, string[] longNames, string[] shortNames)
        {
            for (int i = 0; i < longNames.Length; i++)
            {
                if (MatchWord(val, ref vi, longNames[i])) return i;
            }
            for (int i = 0; i < shortNames.Length; i++)
            {
                if (MatchWord(val, ref vi, shortNames[i])) return i;
            }
            return -1;
        }

        #endregion
    }
}
