namespace PepperX.Core.DataTypes.Rdb
{
    using System;
    using System.Globalization;
    using System.Text;

    /// <summary>
    /// One decoded listpack element: either a string or an integer (listpack stores decimal strings that fit a
    /// signed 64-bit integer as integers).
    /// </summary>
    public sealed class ListpackEntry
    {
        #region Public-Members

        /// <summary>
        /// Whether the element is an integer.
        /// </summary>
        public bool IsInteger { get; }

        /// <summary>
        /// The integer, when <see cref="IsInteger"/>.
        /// </summary>
        public long Integer { get; }

        /// <summary>
        /// The string bytes, when not <see cref="IsInteger"/>.
        /// </summary>
        public byte[]? Bytes { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// An integer element.
        /// </summary>
        /// <param name="value">Value.</param>
        public ListpackEntry(long value)
        {
            IsInteger = true;
            Integer = value;
        }

        /// <summary>
        /// A string element.
        /// </summary>
        /// <param name="value">Bytes.</param>
        public ListpackEntry(byte[] value)
        {
            Bytes = value ?? throw new ArgumentNullException(nameof(value));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The element as bytes: an integer as its decimal text, as Redis returns it.
        /// </summary>
        /// <returns>Bytes.</returns>
        public byte[] ToBytes()
        {
            if (!IsInteger) return Bytes!;
            return Encoding.ASCII.GetBytes(Integer.ToString(CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// The element as an integer: the integer itself, or a string that is a strict decimal integer.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>True when the element is an integer.</returns>
        public bool TryGetInteger(out long value)
        {
            if (IsInteger)
            {
                value = Integer;
                return true;
            }
            return ListpackCodec.TryParseInteger(Bytes!, out value);
        }

        /// <inheritdoc/>
        public override string ToString()
        {
            return IsInteger ? Integer.ToString(CultureInfo.InvariantCulture) : Encoding.UTF8.GetString(Bytes!);
        }

        #endregion
    }
}
