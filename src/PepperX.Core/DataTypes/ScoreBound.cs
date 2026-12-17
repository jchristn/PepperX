namespace PepperX.Core.DataTypes
{
    using System;

    /// <summary>
    /// One end of a sorted-set score range (<c>ZRANGEBYSCORE</c>, <c>ZCOUNT</c>, and the rest): a value and
    /// whether it is exclusive (written with a leading <c>(</c>).
    /// </summary>
    public readonly struct ScoreBound
    {
        #region Public-Members

        /// <summary>
        /// Bound value; may be infinite.
        /// </summary>
        public double Value { get; }

        /// <summary>
        /// Whether the bound excludes <see cref="Value"/>.
        /// </summary>
        public bool Exclusive { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a bound.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <param name="exclusive">Whether exclusive.</param>
        public ScoreBound(double value, bool exclusive)
        {
            Value = value;
            Exclusive = exclusive;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Parse a bound the way Redis's <c>zslParseRange</c> does: an optional <c>(</c>, then a number
        /// accepted by <c>strtod</c> consuming the rest of the argument, not NaN. The argument ends at a NUL, as a C string does.
        /// </summary>
        /// <param name="arg">Argument bytes.</param>
        /// <param name="bound">Parsed bound.</param>
        /// <returns>False when invalid (Redis replies <c>ERR min or max is not a float</c>).</returns>
        public static bool TryParse(ReadOnlySpan<byte> arg, out ScoreBound bound)
        {
            bound = default(ScoreBound);
            int end = arg.IndexOf((byte)0);
            if (end >= 0) arg = arg.Slice(0, end);
            bool exclusive = arg.Length > 0 && arg[0] == '(';
            ReadOnlySpan<byte> number = exclusive ? arg.Slice(1) : arg;
            double value;
            if (!RedisDouble.TryParseLoose(number, out value)) return false;
            bound = new ScoreBound(value, exclusive);
            return true;
        }

        /// <summary>
        /// Whether a score is at or above this bound used as a minimum.
        /// </summary>
        /// <param name="score">Score.</param>
        /// <returns>True when within.</returns>
        public bool AllowsAsMin(double score)
        {
            return Exclusive ? score > Value : score >= Value;
        }

        /// <summary>
        /// Whether a score is at or below this bound used as a maximum.
        /// </summary>
        /// <param name="score">Score.</param>
        /// <returns>True when within.</returns>
        public bool AllowsAsMax(double score)
        {
            return Exclusive ? score < Value : score <= Value;
        }

        /// <summary>
        /// Whether a min and max describe an empty range (Redis checks this before scanning).
        /// </summary>
        /// <param name="min">Minimum.</param>
        /// <param name="max">Maximum.</param>
        /// <returns>True when no score can satisfy both.</returns>
        public static bool IsEmptyRange(ScoreBound min, ScoreBound max)
        {
            return min.Value > max.Value || (min.Value == max.Value && (min.Exclusive || max.Exclusive));
        }

        #endregion
    }
}
