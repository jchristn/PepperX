namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Globalization;
    using System.Security.Cryptography;
    using System.Text;
    using PepperX.Core.Models;

    /// <summary>
    /// Frontend and backend container name rules (W7, W7.6): PepperX's naming rules for both, the reserved names, and
    /// fresh backend names (<c>wx-</c> plus a 20-character lowercase K-sortable ID, valid as an S3 bucket name).
    /// Thread-safe.
    /// </summary>
    public static class ContainerNameRules
    {
        /// <summary>
        /// Length of the ID after the backend prefix.
        /// </summary>
        public const int BackendIdLength = 20;

        private const string _Alphabet = "0123456789abcdefghijklmnopqrstuvwxyz";
        private const int _TimeLength = 9;

        /// <summary>
        /// Whether a name follows PepperX's container naming rules (3 to 63 characters,
        /// <c>^[a-z0-9]([a-z0-9-]*[a-z0-9])?$</c>).
        /// </summary>
        /// <param name="name">Name, or null.</param>
        /// <returns>True when valid.</returns>
        public static bool IsValidName(string? name)
        {
            return Container.IsValidName(name);
        }

        /// <summary>
        /// Whether a name is reserved (W7.6): it starts with <see cref="NamespaceOptions.SystemPrefix"/> or the
        /// configured backend prefix followed by <c>system-</c>, or it is in <see cref="NamespaceOptions.ReservedNames"/>.
        /// Reserved names cannot be created as frontend names or adopted as backend names.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="options">Options.</param>
        /// <returns>True when reserved.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="options"/> is null.</exception>
        public static bool IsReserved(string? name, NamespaceOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            if (String.IsNullOrEmpty(name)) return false;
            string lower = name.ToLowerInvariant();
            if (lower.StartsWith(NamespaceOptions.SystemPrefix, StringComparison.Ordinal)) return true;
            if (lower.StartsWith(options.BackendPrefix + "system-", StringComparison.Ordinal)) return true;
            foreach (string reserved in options.ReservedNames)
            {
                if (String.Equals(reserved, lower, StringComparison.Ordinal)) return true;
            }

            return false;
        }

        /// <summary>
        /// Whether a backend name carries Warden's backend prefix, so Warden created it (adoption accepts only names
        /// without it).
        /// </summary>
        /// <param name="backendName">Backend name.</param>
        /// <param name="options">Options.</param>
        /// <returns>True when the name starts with <see cref="NamespaceOptions.BackendPrefix"/>.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="options"/> is null.</exception>
        public static bool HasBackendPrefix(string? backendName, NamespaceOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            return !String.IsNullOrEmpty(backendName) && backendName.StartsWith(options.BackendPrefix, StringComparison.Ordinal);
        }

        /// <summary>
        /// A fresh backend name: the prefix plus 9 base-36 characters of the current Unix time in milliseconds and 11
        /// random base-36 characters, all lowercase, so names sort by creation time and are valid S3 bucket names.
        /// </summary>
        /// <param name="prefix">Backend prefix, for example <c>wx-</c>.</param>
        /// <returns>The name. Never null.</returns>
        /// <exception cref="ArgumentException"><paramref name="prefix"/> is null or empty.</exception>
        public static string NewBackendName(string prefix)
        {
            ArgumentException.ThrowIfNullOrEmpty(prefix);
            StringBuilder sb = new StringBuilder(prefix.Length + BackendIdLength);
            sb.Append(prefix);
            long millis = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            char[] time = new char[_TimeLength];
            for (int i = _TimeLength - 1; i >= 0; i--)
            {
                time[i] = _Alphabet[(int)(millis % 36)];
                millis /= 36;
            }

            sb.Append(time);
            for (int i = 0; i < BackendIdLength - _TimeLength; i++)
            {
                sb.Append(_Alphabet[RandomNumberGenerator.GetInt32(36)]);
            }

            return sb.ToString();
        }

        /// <summary>
        /// The default container name for a RESP database index in a tenant's namespace (<c>resp</c> plus the index).
        /// </summary>
        /// <param name="index">Index; not negative.</param>
        /// <param name="options">Options.</param>
        /// <returns>The frontend name.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="options"/> is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is negative.</exception>
        public static string RespContainerName(int index, NamespaceOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            return options.RespContainerPrefix + index.ToString(CultureInfo.InvariantCulture);
        }
    }
}
