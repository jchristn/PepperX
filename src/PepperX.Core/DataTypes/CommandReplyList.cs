namespace PepperX.Core.DataTypes
{
    using System;
    using System.Collections;
    using System.Collections.Generic;

    /// <summary>
    /// The items of a reply, made from a result only when they are read, so that a long reply needs no object per item. The result
    /// must not change any more.
    /// </summary>
    /// <typeparam name="T">Type of the result's rows.</typeparam>
    internal sealed class CommandReplyList<T> : IReadOnlyList<CommandReply>
    {
        #region Public-Members

        /// <inheritdoc/>
        public int Count { get; }

        /// <inheritdoc/>
        public CommandReply this[int index]
        {
            get
            {
                if (_Width == 1) return _Item(_Rows[index], 0);
                return _Item(_Rows[index / _Width], index % _Width);
            }
        }

        #endregion

        #region Private-Members

        private readonly IReadOnlyList<T> _Rows;
        private readonly int _Width;
        private readonly Func<T, int, CommandReply> _Item;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="rows">Rows of the result.</param>
        /// <param name="width">Items per row.</param>
        /// <param name="item">Makes an item from a row and the item's position in the row.</param>
        internal CommandReplyList(IReadOnlyList<T> rows, int width, Func<T, int, CommandReply> item)
        {
            _Rows = rows ?? throw new ArgumentNullException(nameof(rows));
            _Item = item ?? throw new ArgumentNullException(nameof(item));
            if (width < 1) throw new ArgumentOutOfRangeException(nameof(width));
            _Width = width;
            Count = checked(rows.Count * width);
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public IEnumerator<CommandReply> GetEnumerator()
        {
            for (int i = 0; i < Count; i++) yield return this[i];
        }

        IEnumerator IEnumerable.GetEnumerator()
        {
            return GetEnumerator();
        }

        #endregion
    }
}
