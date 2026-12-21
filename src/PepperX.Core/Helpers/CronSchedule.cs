namespace PepperX.Core.Helpers
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;

    /// <summary>
    /// A five-field cron expression (minute, hour, day of month, month, day of week), evaluated in UTC, for snapshot schedules.
    /// Each field takes <c>*</c>, a number, a range <c>a-b</c>, a list <c>a,b</c>, and a step <c>*/n</c> or <c>a-b/n</c>. Day of
    /// week is 0 to 7 (0 and 7 are Sunday). As in classic cron, when both day fields are restricted a day matches either one.
    /// The shorthands <c>@hourly</c>, <c>@daily</c>, <c>@weekly</c>, and <c>@monthly</c> are accepted.
    /// </summary>
    public sealed class CronSchedule
    {
        #region Public-Members

        /// <summary>
        /// The expression as given.
        /// </summary>
        public string Expression { get; }

        #endregion

        #region Private-Members

        private readonly bool[] _Minutes = new bool[60];
        private readonly bool[] _Hours = new bool[24];
        private readonly bool[] _Days = new bool[32];
        private readonly bool[] _Months = new bool[13];
        private readonly bool[] _Weekdays = new bool[7];
        private readonly bool _DaysRestricted;
        private readonly bool _WeekdaysRestricted;

        #endregion

        #region Constructors-and-Factories

        private CronSchedule(string expression)
        {
            Expression = expression;
            string normalized = expression.Trim();
            switch (normalized.ToLowerInvariant())
            {
                case "@hourly": normalized = "0 * * * *"; break;
                case "@daily":
                case "@midnight": normalized = "0 0 * * *"; break;
                case "@weekly": normalized = "0 0 * * 0"; break;
                case "@monthly": normalized = "0 0 1 * *"; break;
            }

            string[] fields = normalized.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length != 5) throw new FormatException("A cron expression has five fields (minute hour day-of-month month day-of-week); '" + expression + "' has " + fields.Length + ".");
            Fill(fields[0], 0, 59, _Minutes, 0, "minute");
            Fill(fields[1], 0, 23, _Hours, 0, "hour");
            _DaysRestricted = Fill(fields[2], 1, 31, _Days, 0, "day of month");
            Fill(fields[3], 1, 12, _Months, 0, "month");
            bool[] weekdays = new bool[8];
            _WeekdaysRestricted = Fill(fields[4], 0, 7, weekdays, 0, "day of week");
            for (int i = 0; i < 7; i++) _Weekdays[i] = weekdays[i];
            if (weekdays[7]) _Weekdays[0] = true;
        }

        /// <summary>
        /// Parse an expression.
        /// </summary>
        /// <param name="expression">Expression.</param>
        /// <returns>Schedule.</returns>
        /// <exception cref="FormatException">The expression is not valid.</exception>
        public static CronSchedule Parse(string expression)
        {
            if (String.IsNullOrWhiteSpace(expression)) throw new FormatException("The cron expression is empty.");
            return new CronSchedule(expression);
        }

        /// <summary>
        /// Try to parse an expression.
        /// </summary>
        /// <param name="expression">Expression.</param>
        /// <param name="schedule">Schedule, when valid.</param>
        /// <param name="error">Why not, when invalid.</param>
        /// <returns>True when valid.</returns>
        public static bool TryParse(string? expression, out CronSchedule? schedule, out string? error)
        {
            schedule = null;
            error = null;
            try
            {
                schedule = Parse(expression ?? String.Empty);
                return true;
            }
            catch (FormatException ex)
            {
                error = ex.Message;
                return false;
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The first matching minute strictly after <paramref name="afterUtc"/>, or null when none comes within five years
        /// (such as February 30).
        /// </summary>
        /// <param name="afterUtc">Instant.</param>
        /// <returns>Next run, UTC, or null.</returns>
        public DateTime? Next(DateTime afterUtc)
        {
            DateTime t = afterUtc.Kind == DateTimeKind.Local ? afterUtc.ToUniversalTime() : DateTime.SpecifyKind(afterUtc, DateTimeKind.Utc);
            t = new DateTime(t.Year, t.Month, t.Day, t.Hour, t.Minute, 0, DateTimeKind.Utc).AddMinutes(1);
            DateTime limit = t.AddYears(5);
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
            return null;
        }

        /// <inheritdoc />
        public override string ToString()
        {
            return Expression;
        }

        #endregion

        #region Private-Methods

        private bool DayMatches(DateTime t)
        {
            bool dom = _Days[t.Day];
            bool dow = _Weekdays[(int)t.DayOfWeek];
            if (_DaysRestricted && _WeekdaysRestricted) return dom || dow;
            if (_DaysRestricted) return dom;
            if (_WeekdaysRestricted) return dow;
            return true;
        }

        private static bool Fill(string field, int min, int max, bool[] target, int unused, string name)
        {
            bool restricted = false;
            foreach (string part in field.Split(','))
            {
                if (part.Length == 0) throw new FormatException("The " + name + " field has an empty list entry.");
                int step = 1;
                string range = part;
                int slash = part.IndexOf('/');
                if (slash >= 0)
                {
                    range = part.Substring(0, slash);
                    if (!Int32.TryParse(part.Substring(slash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out step) || step < 1)
                        throw new FormatException("The " + name + " field has an invalid step in '" + part + "'.");
                }

                int lo;
                int hi;
                if (range == "*")
                {
                    lo = min;
                    hi = max;
                    if (step != 1) restricted = true;
                }
                else
                {
                    restricted = true;
                    int dash = range.IndexOf('-');
                    if (dash > 0)
                    {
                        lo = Number(range.Substring(0, dash), min, max, name);
                        hi = Number(range.Substring(dash + 1), min, max, name);
                        if (hi < lo) throw new FormatException("The " + name + " field has a backwards range '" + range + "'.");
                    }
                    else
                    {
                        lo = Number(range, min, max, name);
                        hi = slash >= 0 ? max : lo;
                    }
                }
                for (int v = lo; v <= hi; v += step) target[v] = true;
            }
            return restricted;
        }

        private static int Number(string text, int min, int max, string name)
        {
            if (!Int32.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value) || value < min || value > max)
                throw new FormatException("The " + name + " field takes " + min + " to " + max + "; '" + text + "' is not.");
            return value;
        }

        #endregion
    }
}
