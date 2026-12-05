namespace PepperX.Sdk
{
    using System;
    using System.Globalization;

    internal static class TimestampHelper
    {
        #region Public-Methods

        internal static string Format(DateTime value)
        {
            DateTime utc = value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);
            return utc.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);
        }

        internal static string? Format(DateTime? value)
        {
            if (!value.HasValue) return null;
            return Format(value.Value);
        }

        internal static DateTime? Parse(string? value)
        {
            if (String.IsNullOrEmpty(value)) return null;
            if (DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime parsed)) return parsed;
            return null;
        }

        #endregion
    }
}
