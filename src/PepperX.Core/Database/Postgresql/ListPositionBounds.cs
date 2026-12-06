namespace PepperX.Core.Database.Postgresql
{
    /// <summary>
    /// A list's element count and its head and tail positions.
    /// </summary>
    public sealed class ListPositionBounds
    {
        #region Public-Members

        /// <summary>
        /// Number of elements.
        /// </summary>
        public long Count { get; }

        /// <summary>
        /// Position of the head element, or null when the list is empty.
        /// </summary>
        public long? Head { get; }

        /// <summary>
        /// Position of the tail element, or null when the list is empty.
        /// </summary>
        public long? Tail { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate bounds.
        /// </summary>
        /// <param name="count">Number of elements.</param>
        /// <param name="head">Head position.</param>
        /// <param name="tail">Tail position.</param>
        public ListPositionBounds(long count, long? head, long? tail)
        {
            Count = count;
            Head = head;
            Tail = tail;
        }

        #endregion
    }
}
