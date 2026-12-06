namespace PepperX.Sdk.Models
{
    using System;
    using System.Text;

    /// <summary>
    /// Turns the <c>Key</c>/<c>KeyBase64</c> pair of an analytics model into bytes.
    /// </summary>
    internal static class AnalyticsKeyHelper
    {
        #region Internal-Methods

        /// <summary>
        /// The key bytes: decoded from <paramref name="keyBase64"/> when set, otherwise the UTF-8 bytes of
        /// <paramref name="key"/>; null when both are null.
        /// </summary>
        /// <param name="key">The text key, or null.</param>
        /// <param name="keyBase64">The base64 key, or null.</param>
        /// <returns>The key bytes, or null.</returns>
        internal static byte[]? ToBytes(string? key, string? keyBase64)
        {
            if (!String.IsNullOrEmpty(keyBase64)) return Convert.FromBase64String(keyBase64);
            if (key != null) return Encoding.UTF8.GetBytes(key);
            return null;
        }

        #endregion
    }
}
