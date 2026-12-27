namespace Test.Shared
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One measurement seen by <see cref="TelemetryCapture"/>.
    /// </summary>
    public sealed class TelemetryMeasurement
    {
        #region Public-Members

        /// <summary>
        /// Instrument name.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Instrument unit, or null.
        /// </summary>
        public string? Unit { get; }

        /// <summary>
        /// Value.
        /// </summary>
        public double Value { get; }

        /// <summary>
        /// Tags as text.
        /// </summary>
        public IReadOnlyDictionary<string, string> Tags { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="name">Instrument name.</param>
        /// <param name="unit">Unit.</param>
        /// <param name="value">Value.</param>
        /// <param name="tags">Tags.</param>
        public TelemetryMeasurement(string name, string? unit, double value, IReadOnlyDictionary<string, string> tags)
        {
            Name = name;
            Unit = unit;
            Value = value;
            Tags = tags;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether the tags include every key and value pair given as alternating arguments.
        /// </summary>
        /// <param name="pairs">Key, value, key, value, ...</param>
        /// <returns>True when all match.</returns>
        public bool Matches(params string[] pairs)
        {
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                string? value;
                if (!Tags.TryGetValue(pairs[i], out value) || !String.Equals(value, pairs[i + 1], StringComparison.Ordinal)) return false;
            }
            return true;
        }

        #endregion
    }
}
