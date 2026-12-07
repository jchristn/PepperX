namespace PepperX.Core.Helpers
{
    using System;
    using System.Text;
    using PepperX.Core.Enums;

    /// <summary>
    /// Parses and formats Redis <c>notify-keyspace-events</c> flag strings exactly as the pinned Redis
    /// release does (Redis 8.12.1): the same accepted characters, the same <c>A</c> alias, the same error
    /// text, and the same canonical order for <c>CONFIG GET</c>.
    /// </summary>
    public static class KeyspaceEventFlags
    {
        #region Public-Members

        /// <summary>
        /// The error Redis returns for an unknown flag character.
        /// </summary>
        public static string InvalidCharacterMessage
        {
            get
            {
                return "Invalid event class character. Use 'Ag$lshzxeKEtmdnocaSTIV'.";
            }
        }

        #endregion

        #region Private-Members

        private static readonly char[] _OrderNonAll = new char[] { 'g', '$', 'l', 's', 'h', 'z', 'x', 'e', 't', 'd', 'b', 'a' };
        private static readonly char[] _OrderTail = new char[] { 'n', 'o', 'c', 'K', 'E', 'm', 'S', 'T', 'I', 'V' };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Parse a flag string.
        /// </summary>
        /// <param name="value">Flag string; null or empty means no notifications.</param>
        /// <param name="flags">Parsed classes.</param>
        /// <returns>True when every character is a known flag.</returns>
        public static bool TryParse(string? value, out KeyspaceEventClassEnum flags)
        {
            flags = KeyspaceEventClassEnum.None;
            if (String.IsNullOrEmpty(value)) return true;

            foreach (char c in value)
            {
                if (c == 'A')
                {
                    flags |= KeyspaceEventClassEnum.All;
                    continue;
                }

                KeyspaceEventClassEnum one = FromChar(c);
                if (one == KeyspaceEventClassEnum.None)
                {
                    flags = KeyspaceEventClassEnum.None;
                    return false;
                }
                flags |= one;
            }
            return true;
        }

        /// <summary>
        /// Format classes as Redis's <c>CONFIG GET notify-keyspace-events</c> reply does.
        /// </summary>
        /// <param name="flags">Classes.</param>
        /// <returns>Canonical flag string (empty when none).</returns>
        public static string Format(KeyspaceEventClassEnum flags)
        {
            StringBuilder sb = new StringBuilder(24);
            if ((flags & KeyspaceEventClassEnum.All) == KeyspaceEventClassEnum.All)
            {
                sb.Append('A');
            }
            else
            {
                foreach (char c in _OrderNonAll)
                {
                    if ((flags & FromChar(c)) != 0) sb.Append(c);
                }
            }

            foreach (char c in _OrderTail)
            {
                if ((flags & FromChar(c)) != 0) sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Normalize a flag string to its canonical form.
        /// </summary>
        /// <param name="value">Flag string.</param>
        /// <returns>Canonical form.</returns>
        /// <exception cref="ArgumentException">The string contains an unknown flag.</exception>
        public static string Normalize(string? value)
        {
            KeyspaceEventClassEnum flags;
            if (!TryParse(value, out flags)) throw new ArgumentException(InvalidCharacterMessage, nameof(value));
            return Format(flags);
        }

        /// <summary>
        /// Whether a flag set will publish anything: Redis needs K or E plus at least one event class.
        /// </summary>
        /// <param name="flags">Classes.</param>
        /// <returns>True when notifications are effectively on.</returns>
        public static bool IsActive(KeyspaceEventClassEnum flags)
        {
            bool channel = (flags & (KeyspaceEventClassEnum.Keyspace | KeyspaceEventClassEnum.Keyevent)) != 0;
            KeyspaceEventClassEnum classes = flags & ~(KeyspaceEventClassEnum.Keyspace | KeyspaceEventClassEnum.Keyevent);
            return channel && classes != KeyspaceEventClassEnum.None;
        }

        #endregion

        #region Private-Methods

        private static KeyspaceEventClassEnum FromChar(char c)
        {
            switch (c)
            {
                case 'K': return KeyspaceEventClassEnum.Keyspace;
                case 'E': return KeyspaceEventClassEnum.Keyevent;
                case 'g': return KeyspaceEventClassEnum.Generic;
                case '$': return KeyspaceEventClassEnum.String;
                case 'l': return KeyspaceEventClassEnum.List;
                case 's': return KeyspaceEventClassEnum.Set;
                case 'h': return KeyspaceEventClassEnum.Hash;
                case 'z': return KeyspaceEventClassEnum.SortedSet;
                case 'x': return KeyspaceEventClassEnum.Expired;
                case 'e': return KeyspaceEventClassEnum.Evicted;
                case 't': return KeyspaceEventClassEnum.Stream;
                case 'd': return KeyspaceEventClassEnum.Module;
                case 'b': return KeyspaceEventClassEnum.ClassB;
                case 'a': return KeyspaceEventClassEnum.ClassA;
                case 'n': return KeyspaceEventClassEnum.New;
                case 'o': return KeyspaceEventClassEnum.Overwritten;
                case 'c': return KeyspaceEventClassEnum.TypeChanged;
                case 'm': return KeyspaceEventClassEnum.KeyMiss;
                case 'S': return KeyspaceEventClassEnum.ClassUpperS;
                case 'T': return KeyspaceEventClassEnum.ClassUpperT;
                case 'I': return KeyspaceEventClassEnum.ClassUpperI;
                case 'V': return KeyspaceEventClassEnum.ClassUpperV;
                default: return KeyspaceEventClassEnum.None;
            }
        }

        #endregion
    }
}
