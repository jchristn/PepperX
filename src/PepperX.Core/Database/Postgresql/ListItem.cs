namespace PepperX.Core.Database.Postgresql
{
    using System;

    /// <summary>
    /// One list element and its sparse position.
    /// </summary>
    public sealed class ListItem
    {
        #region Public-Members

        /// <summary>
        /// Sparse position; elements are ordered by it, head first.
        /// </summary>
        public long Position { get; }

        /// <summary>
        /// Element bytes.
        /// </summary>
        public byte[] Value { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an item.
        /// </summary>
        /// <param name="position">Position.</param>
        /// <param name="value">Element bytes.</param>
        /// <exception cref="ArgumentNullException"><paramref name="value"/> is null.</exception>
        public ListItem(long position, byte[] value)
        {
            Position = position;
            Value = value ?? throw new ArgumentNullException(nameof(value));
        }

        #endregion
    }
}
