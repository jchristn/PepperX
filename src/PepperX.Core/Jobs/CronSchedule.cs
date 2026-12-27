namespace PepperX.Core.Jobs
{
    using System;
    using System.Globalization;

    /// <summary>
    /// A five-field cron expression in UTC (archive/FILE_PROTOCOLS_PLAN.md F27): minute (0-59), hour (0-23), day of month (1-31), month
    /// (1-12), and day of week (0-7, 0 and 7 both Sunday). Each field is <c>*</c>, a number, a range <c>a-b</c>, any of those with a
    /// step <c>/n</c>, or a comma-separated list of them. When both day fields are restricted, a day matching either matches (as
    /// in classic cron). Thread-safe once parsed.
    /// </summary>
    public sealed class CronSchedule
    {
        #region Private-Members

        private const int _Fields = 5;
        private const int _MinutesInHour = 60;
        private const int _HoursInDay = 24;
        private const int _DaysInMonthMax = 31;
        private const int _MonthsInYear = 12;
        private const int _DaysInWeek = 7;
        private const int _SundayAlias = 7;
        private const int _SearchYears = 5;

        private readonly bool[] _Minutes = new bool[_MinutesInHour];
        private readonly bool[] _Hours = new bool[_HoursInDay];
        private readonly bool[] _Days = new bool[_DaysInMonthMax + 1];
        private readonly bool[] _Months = new bool[_MonthsInYear + 1];
        private readonly bool[] _Weekdays = new bool[_DaysInWeek];
        private bool _DayRestricted = false;
        private bool _WeekdayRestricted = false;

        #endregion

        #region Public-Members

        /// <summary>
        /// The expression as given.
        /// </summary>
        public string Expression { get; }

        #endregion

        #region Constructors-and-Factories

        private CronSchedule(string expression)
        {
            Expression = expression;
        }

        /// <summary>
        /// Parse an expression.
        /// </summary>
        /// <param name="expression">Expression.</param>
        /// <param name="schedule">The schedule, when valid.</param>
        /// <param name="error">Why it is not valid, when it is not.</param>
        /// <returns>True when valid.</returns>
        public static bool TryParse(string? expression, out CronSchedule? schedule, out string? error)
        {
            schedule = null;
            error = null;
            if (String.IsNullOrWhiteSpace(expression))
            {
                error = "A cron expression is required.";
                return false;
            }
            string[] parts = expression.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != _Fields)
            {
                error = "A cron expression has five fields (minute hour day-of-month month day-of-week); '" + expression + "' has " + parts.Length + ".";
                return false;
            }
            CronSchedule parsed = new CronSchedule(expression.Trim());
            bool[] weekdays = new bool[_DaysInWeek + 1];
            if (!ParseField(parts[0], 0, _MinutesInHour - 1, parsed._Minutes, "minute", out _, out error)) return false;
            if (!ParseField(parts[1], 0, _HoursInDay - 1, parsed._Hours, "hour", out _, out error)) return false;
            if (!ParseField(parts[2], 1, _DaysInMonthMax, parsed._Days, "day of month", out parsed._DayRestricted, out error)) return false;
            if (!ParseField(parts[3], 1, _MonthsInYear, parsed._Months, "month", out _, out error)) return false;
            if (!ParseField(parts[4], 0, _SundayAlias, weekdays, "day of week", out parsed._WeekdayRestricted, out error)) return false;
            for (int i = 0; i < _DaysInWeek; i++) parsed._Weekdays[i] = weekdays[i];
            if (weekdays[_SundayAlias]) parsed._Weekdays[0] = true;
            schedule = parsed;
            return true;
        }

        /// <summary>
        /// Parse an expression, throwing on an invalid one.
        /// </summary>
        /// <param name="expression">Expression.</param>
        /// <returns>The schedule.</returns>
        /// <exception cref="ArgumentException">The expression is not valid.</exception>
        public static CronSchedule Parse(string expression)
        {
            if (!TryParse(expression, out CronSchedule? schedule, out string? error)) throw new ArgumentException(error);
            return schedule!;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The first time strictly after a time that the expression names, to the minute, in UTC.
        /// </summary>
        /// <param name="afterUtc">The time.</param>
        /// <returns>The next time.</returns>
        /// <exception cref="InvalidOperationException">The expression names no time within five years (for example, 30 February).</exception>
        public DateTime Next(DateTime afterUtc)
        {
            DateTime t = new DateTime(afterUtc.Year, afterUtc.Month, afterUtc.Day, afterUtc.Hour, afterUtc.Minute, 0, DateTimeKind.Utc).AddMinutes(1);
            DateTime limit = t.AddYears(_SearchYears);
            while (t < limit)
            {
                if (!_Months[t.Month])
                {
                    t = new DateTime(t.Year, t.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(1);
                    continue;
                }
                if (!DayMatches(t))
                {
                    t = new DateTime(t.Year, t.Month, t.Day, 0, 0, 0, DateTimeKind.Utc).AddDays(1);
                    continue;
                }
                if (!_Hours[t.Hour])
                {
                    t = new DateTime(t.Year, t.Month, t.Day, t.Hour, 0, 0, DateTimeKind.Utc).AddHours(1);
                    continue;
                }
                if (!_Minutes[t.Minute])
                {
                    t = t.AddMinutes(1);
                    continue;
                }
                return t;
            }
            throw new InvalidOperationException("The cron expression '" + Expression + "' names no time within " + _SearchYears + " years.");
        }

        #endregion

        #region Private-Methods

        private bool DayMatches(DateTime t)
        {
            bool day = _Days[t.Day];
            bool weekday = _Weekdays[(int)t.DayOfWeek];
            if (_DayRestricted && _WeekdayRestricted) return day || weekday;
            if (_DayRestricted) return day;
            if (_WeekdayRestricted) return weekday;
            return true;
        }

        private static bool ParseField(string field, int min, int max, bool[] set, string name, out bool restricted, out string? error)
        {
            restricted = !String.Equals(field, "*", StringComparison.Ordinal);
            error = null;
            foreach (string item in field.Split(','))
            {
                if (item.Length == 0)
                {
                    error = "The " + name + " field '" + field + "' has an empty list item.";
                    return false;
                }
                string range = item;
                int step = 1;
                int slash = item.IndexOf('/');
                if (slash >= 0)
                {
                    range = item.Substring(0, slash);
                    if (!Int32.TryParse(item.Substring(slash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out step) || step < 1)
                    {
                        error = "The " + name + " field's step in '" + item + "' must be a whole number of 1 or more.";
                        return false;
                    }
                }
                int lo;
                int hi;
                if (String.Equals(range, "*", StringComparison.Ordinal))
                {
                    lo = min;
                    hi = max;
                }
                else
                {
                    int dash = range.IndexOf('-');
                    string first = dash >= 0 ? range.Substring(0, dash) : range;
                    if (!Int32.TryParse(first, NumberStyles.None, CultureInfo.InvariantCulture, out lo))
                    {
                        error = "The " + name + " field's '" + item + "' is not a number, a range, or '*'.";
                        return false;
                    }
                    hi = lo;
                    if (dash >= 0 && !Int32.TryParse(range.Substring(dash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out hi))
                    {
                        error = "The " + name + " field's range '" + item + "' is not valid.";
                        return false;
                    }
                    if (slash >= 0 && dash < 0) hi = max;
                }
                if (lo < min || hi > max || lo > hi)
                {
                    error = "The " + name + " field's '" + item + "' is outside " + min + " to " + max + ".";
                    return false;
                }
                for (int v = lo; v <= hi; v += step) set[v] = true;
            }
            return true;
        }

        #endregion
    }
}
