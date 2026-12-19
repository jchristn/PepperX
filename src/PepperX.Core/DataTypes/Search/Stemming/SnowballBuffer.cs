namespace PepperX.Core.DataTypes.Search.Stemming
{
    using System;

    /// <summary>
    /// The word that a stemmer changes, in one array. A <see cref="System.Text.StringBuilder"/> splits into ever more
    /// parts with each replacement, which takes minutes for a word of a megabyte.
    /// </summary>
    internal sealed class SnowballBuffer
    {
        #region Internal-Members

        /// <summary>
        /// Characters in the word.
        /// </summary>
        internal int Length { get; private set; } = 0;

        /// <summary>
        /// One character.
        /// </summary>
        /// <param name="index">Place, below <see cref="Length"/>.</param>
        internal char this[int index]
        {
            get
            {
                if ((uint)index >= (uint)Length) throw new ArgumentOutOfRangeException(nameof(index));
                return _Chars[index];
            }
        }

        #endregion

        #region Private-Members

        // An array for a longer word is not kept.
        private const int _KeptLength = 4096;

        private char[] _Chars = new char[64];

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Start with a word.
        /// </summary>
        /// <param name="word">Word.</param>
        internal void Set(string word)
        {
            if (word.Length > _Chars.Length) _Chars = new char[word.Length + 16];
            else if (_Chars.Length > _KeptLength && word.Length <= _KeptLength) _Chars = new char[_KeptLength];
            word.CopyTo(0, _Chars, 0, word.Length);
            Length = word.Length;
        }

        /// <summary>
        /// Put a text in the place of a part of the word.
        /// </summary>
        /// <param name="start">Start of the part.</param>
        /// <param name="end">End of the part, exclusive.</param>
        /// <param name="text">Text.</param>
        internal void Replace(int start, int end, string text)
        {
            if (start < 0 || end < start || end > Length) throw new ArgumentOutOfRangeException(nameof(start));
            int length = Length + text.Length - (end - start);
            if (length != Length)
            {
                if (length > _Chars.Length) Array.Resize(ref _Chars, length * 2);
                Array.Copy(_Chars, end, _Chars, start + text.Length, Length - end);
                Length = length;
            }
            text.CopyTo(0, _Chars, start, text.Length);
        }

        /// <summary>
        /// A part of the word.
        /// </summary>
        /// <param name="start">Start.</param>
        /// <param name="length">Length.</param>
        /// <returns>Text.</returns>
        internal string ToString(int start, int length)
        {
            if (start < 0 || length < 0 || start > Length - length) throw new ArgumentOutOfRangeException(nameof(start));
            return new string(_Chars, start, length);
        }

        /// <inheritdoc/>
        public override string ToString()
        {
            return new string(_Chars, 0, Length);
        }

        #endregion
    }
}
