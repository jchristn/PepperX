namespace PepperX.Core.DataTypes.Search
{
    using System;

    /// <summary>
    /// Double Metaphone as RediSearch 8.12.1 uses it for <c>PHONETIC dm:*</c> fields (<c>deps/phonetics</c>), and
    /// RediSearch's phonetic term form: the code with a leading <see cref="PhoneticPrefix"/>
    /// (<c>PhoneticManager_ExpandPhonetics</c>).
    /// </summary>
    public static class DoubleMetaphone
    {
        #region Public-Members

        /// <summary>
        /// The prefix of a phonetic term in the index and in an expanded query (<c>PHONETIC_PREFIX</c>).
        /// </summary>
        public static char PhoneticPrefix { get; } = '<';

        #endregion

        #region Public-Methods

        /// <summary>
        /// Encode a word.
        /// </summary>
        /// <param name="word">Word.</param>
        /// <param name="primary">Primary code (possibly empty).</param>
        /// <param name="secondary">Secondary code (possibly empty).</param>
        public static void Encode(string word, out string primary, out string secondary)
        {
            if (word == null) throw new ArgumentNullException(nameof(word));
            throw new NotImplementedException("DoubleMetaphone is being built (M11E-03).");
        }

        /// <summary>
        /// The primary phonetic term for a word as RediSearch indexes and expands it (<c>&lt;</c> plus the
        /// primary code), or null when there is none.
        /// </summary>
        /// <param name="word">Word.</param>
        /// <returns>Phonetic term or null.</returns>
        public static string? PrimaryTerm(string word)
        {
            string primary;
            string secondary;
            Encode(word, out primary, out secondary);
            return PhoneticPrefix + primary;
        }

        #endregion
    }
}
