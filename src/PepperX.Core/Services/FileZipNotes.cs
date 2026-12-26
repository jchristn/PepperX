namespace PepperX.Core.Services
{
    using System;
    using System.Globalization;
    using System.Text;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// What a zip archive leaves out, and why, as the text file at its end.
    /// </summary>
    internal sealed class FileZipNotes
    {
        #region Internal-Members

        /// <summary>
        /// How many were left out.
        /// </summary>
        internal long Count { get; private set; } = 0;

        #endregion

        #region Private-Members

        private readonly StringBuilder _Lines = new StringBuilder();
        private readonly int _Most;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="most">Most lines; more are only counted.</param>
        internal FileZipNotes(int most)
        {
            _Most = most;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Note something left out.
        /// </summary>
        /// <param name="path">Its path.</param>
        /// <param name="why">Why.</param>
        internal void Add(string path, string why)
        {
            if (Count++ < _Most) _Lines.Append(RedisKeyCodec.Display(path)).Append(": ").Append(why).Append('\n');
        }

        /// <summary>
        /// The text.
        /// </summary>
        /// <returns>UTF-8.</returns>
        internal byte[] ToBytes()
        {
            StringBuilder text = new StringBuilder("These are not in this archive:\n\n").Append(_Lines);
            if (Count > _Most) text.Append("and ").Append((Count - _Most).ToString(CultureInfo.InvariantCulture)).Append(" more\n");
            return Encoding.UTF8.GetBytes(text.ToString());
        }

        #endregion
    }
}
