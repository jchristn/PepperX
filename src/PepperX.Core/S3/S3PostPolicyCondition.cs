namespace PepperX.Core.S3
{
    using System;
    using System.Globalization;

    /// <summary>
    /// One condition of a browser-based POST upload policy (S20): <c>eq</c> (also the object form
    /// <c>{"field": "value"}</c>), <c>starts-with</c>, or <c>content-length-range</c>. Immutable after parsing.
    /// </summary>
    public sealed class S3PostPolicyCondition
    {
        #region Public-Members

        /// <summary>Operator: <c>eq</c>, <c>starts-with</c>, or <c>content-length-range</c>. Never null.</summary>
        public string Operator { get; }

        /// <summary>Form field without its leading <c>$</c> (<c>key</c>, <c>bucket</c>, <c>Content-Type</c>); null for
        /// <c>content-length-range</c>.</summary>
        public string? Field { get; }

        /// <summary>Value for <c>eq</c> and <c>starts-with</c>; null for <c>content-length-range</c>.</summary>
        public string? Value { get; }

        /// <summary>Smallest file size for <c>content-length-range</c>, otherwise null.</summary>
        public long? Minimum { get; }

        /// <summary>Largest file size for <c>content-length-range</c>, otherwise null.</summary>
        public long? Maximum { get; }

        /// <summary>The <c>eq</c> operator.</summary>
        public const string Equal = "eq";

        /// <summary>The <c>starts-with</c> operator.</summary>
        public const string StartsWith = "starts-with";

        /// <summary>The <c>content-length-range</c> operator.</summary>
        public const string ContentLengthRange = "content-length-range";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// A field condition (<c>eq</c> or <c>starts-with</c>).
        /// </summary>
        /// <param name="op">Operator.</param>
        /// <param name="field">Field, without <c>$</c>.</param>
        /// <param name="value">Value.</param>
        /// <exception cref="ArgumentNullException"><paramref name="op"/> or <paramref name="field"/> is null.</exception>
        public S3PostPolicyCondition(string op, string field, string? value)
        {
            Operator = op ?? throw new ArgumentNullException(nameof(op));
            Field = field ?? throw new ArgumentNullException(nameof(field));
            Value = value;
        }

        /// <summary>
        /// A <c>content-length-range</c> condition.
        /// </summary>
        /// <param name="minimum">Smallest size.</param>
        /// <param name="maximum">Largest size.</param>
        public S3PostPolicyCondition(long minimum, long maximum)
        {
            Operator = ContentLengthRange;
            Minimum = minimum;
            Maximum = maximum;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The condition as Amazon S3 quotes it in a failure message, for example <c>["starts-with", "$key", "uploads/"]</c>.
        /// </summary>
        /// <returns>Text.</returns>
        public override string ToString()
        {
            if (Field == null)
            {
                return "[\"" + ContentLengthRange + "\", " + (Minimum ?? 0).ToString(CultureInfo.InvariantCulture) + ", " + (Maximum ?? 0).ToString(CultureInfo.InvariantCulture) + "]";
            }

            return "[\"" + Operator + "\", \"$" + Field + "\", \"" + Value + "\"]";
        }

        #endregion
    }
}
