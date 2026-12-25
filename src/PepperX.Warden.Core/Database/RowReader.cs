namespace PepperX.Warden.Core.Database
{
    using System;
    using System.Data;
    using System.Globalization;

    /// <summary>
    /// Reads typed values from result rows, the same way for every provider (SQLite returns booleans as integers
    /// and timestamps as ISO 8601 text). Timestamps are always returned as UTC. This type is thread-safe.
    /// </summary>
    public static class RowReader
    {
        /// <summary>
        /// Read a string column.
        /// </summary>
        /// <param name="row">Row.</param>
        /// <param name="column">Column name.</param>
        /// <returns>The value, or null for SQL NULL.</returns>
        public static string? GetString(DataRow row, string column)
        {
            object value = row[column];
            if (value == null || value == DBNull.Value) return null;
            return Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Read a required string column.
        /// </summary>
        /// <param name="row">Row.</param>
        /// <param name="column">Column name.</param>
        /// <returns>The value; empty for SQL NULL. Never null.</returns>
        public static string GetRequiredString(DataRow row, string column)
        {
            return GetString(row, column) ?? "";
        }

        /// <summary>
        /// Read a boolean column.
        /// </summary>
        /// <param name="row">Row.</param>
        /// <param name="column">Column name.</param>
        /// <returns>The value; false for SQL NULL.</returns>
        public static bool GetBoolean(DataRow row, string column)
        {
            object value = row[column];
            if (value == null || value == DBNull.Value) return false;
            if (value is bool b) return b;
            if (value is string s) return s == "1" || String.Equals(s, "true", StringComparison.OrdinalIgnoreCase);
            return Convert.ToInt64(value, CultureInfo.InvariantCulture) != 0;
        }

        /// <summary>
        /// Read a 32-bit integer column.
        /// </summary>
        /// <param name="row">Row.</param>
        /// <param name="column">Column name.</param>
        /// <returns>The value; 0 for SQL NULL.</returns>
        public static int GetInt32(DataRow row, string column)
        {
            object value = row[column];
            if (value == null || value == DBNull.Value) return 0;
            return Convert.ToInt32(value, CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Read a 64-bit integer column.
        /// </summary>
        /// <param name="row">Row.</param>
        /// <param name="column">Column name.</param>
        /// <returns>The value; 0 for SQL NULL.</returns>
        public static long GetInt64(DataRow row, string column)
        {
            object value = row[column];
            if (value == null || value == DBNull.Value) return 0;
            return Convert.ToInt64(value, CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Read a nullable 64-bit integer column.
        /// </summary>
        /// <param name="row">Row.</param>
        /// <param name="column">Column name.</param>
        /// <returns>The value, or null for DBNull or a missing column.</returns>
        public static long? GetNullableInt64(DataRow row, string column)
        {
            ArgumentNullException.ThrowIfNull(row);
            if (!row.Table.Columns.Contains(column)) return null;
            object value = row[column];
            if (value == null || value == DBNull.Value) return null;
            return Convert.ToInt64(value, CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Read a double column.
        /// </summary>
        /// <param name="row">Row.</param>
        /// <param name="column">Column name.</param>
        /// <returns>The value; 0 for SQL NULL.</returns>
        public static double GetDouble(DataRow row, string column)
        {
            object value = row[column];
            if (value == null || value == DBNull.Value) return 0;
            return Convert.ToDouble(value, CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Read a nullable timestamp column as UTC.
        /// </summary>
        /// <param name="row">Row.</param>
        /// <param name="column">Column name.</param>
        /// <returns>The UTC value, or null for SQL NULL.</returns>
        /// <exception cref="FormatException">A text value is not a timestamp.</exception>
        public static DateTime? GetNullableDateTime(DataRow row, string column)
        {
            object value = row[column];
            if (value == null || value == DBNull.Value) return null;
            if (value is DateTime dt) return DateTime.SpecifyKind(dt, DateTimeKind.Utc);
            if (value is DateTimeOffset dto) return dto.UtcDateTime;
            string text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
            return DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
        }

        /// <summary>
        /// Read a required timestamp column as UTC.
        /// </summary>
        /// <param name="row">Row.</param>
        /// <param name="column">Column name.</param>
        /// <returns>The UTC value; <see cref="DateTime.MinValue"/> for SQL NULL.</returns>
        public static DateTime GetDateTime(DataRow row, string column)
        {
            DateTime? value = GetNullableDateTime(row, column);
            return value ?? DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc);
        }
    }
}
