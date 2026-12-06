namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;

    /// <summary>
    /// One label of a time series (<c>LABELS name value</c>), or one requested label in a reply
    /// (<c>SELECTED_LABELS</c>), whose value is null when the series does not have it.
    /// </summary>
    public sealed class TimeSeriesLabel
    {
        #region Public-Members

        /// <summary>
        /// Label name.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// Label value, or null in a reply for a selected label the series does not have.
        /// </summary>
        public string? Value { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public TimeSeriesLabel()
        {
        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="value">Value.</param>
        public TimeSeriesLabel(string name, string? value)
        {
            Name = name ?? throw new ArgumentNullException(nameof(name));
            Value = value;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override string ToString()
        {
            return Name + "=" + (Value ?? "(nil)");
        }

        #endregion
    }
}
