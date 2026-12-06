namespace PepperX.Core.Memory
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// A list: a ring-buffer deque of elements. Accounted bytes: the sum of element length plus 32.
    /// </summary>
    public sealed class MemoryListValue : MemoryValue
    {
        #region Public-Members

        /// <summary>
        /// The value type.
        /// </summary>
        public override ValueTypeEnum ValueType => ValueTypeEnum.List;

        /// <summary>
        /// Accounted bytes.
        /// </summary>
        public override long ValueBytes
        {
            get
            {
                return _ValueBytes;
            }
        }

        /// <summary>
        /// Element count.
        /// </summary>
        public override long MemberCount
        {
            get
            {
                return _Items.Count;
            }
        }

        /// <summary>
        /// Element count as an integer.
        /// </summary>
        public int Count
        {
            get
            {
                return _Items.Count;
            }
        }

        #endregion

        /// <summary>
        /// Whether the list is held as a <c>quicklist</c>. It becomes one when it outgrows a listpack node and returns to
        /// <c>listpack</c> only when a shrinking command leaves it under half a node, as in Redis (M10-06).
        /// </summary>
        public bool IsQuicklist { get; set; } = false;

        #region Private-Members

        private readonly MemoryDeque<byte[]> _Items = new MemoryDeque<byte[]>();
        private long _ValueBytes = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty list.
        /// </summary>
        public MemoryListValue()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Element at an index from the head.
        /// </summary>
        /// <param name="index">Index.</param>
        /// <returns>Element.</returns>
        public byte[] Get(int index)
        {
            return _Items[index];
        }

        /// <summary>
        /// Replace the element at an index.
        /// </summary>
        /// <param name="index">Index.</param>
        /// <param name="element">Element.</param>
        public void Set(int index, byte[] element)
        {
            if (element == null) throw new ArgumentNullException(nameof(element));
            byte[] existing = _Items[index];
            _Items[index] = element;
            _ValueBytes += element.Length - existing.Length;
        }

        /// <summary>
        /// Add at the head.
        /// </summary>
        /// <param name="element">Element.</param>
        public void PushHead(byte[] element)
        {
            if (element == null) throw new ArgumentNullException(nameof(element));
            _Items.PushHead(element);
            _ValueBytes += MemoryAccountant.ListElementBytes(element.Length);
        }

        /// <summary>
        /// Add at the tail.
        /// </summary>
        /// <param name="element">Element.</param>
        public void PushTail(byte[] element)
        {
            if (element == null) throw new ArgumentNullException(nameof(element));
            _Items.PushTail(element);
            _ValueBytes += MemoryAccountant.ListElementBytes(element.Length);
        }

        /// <summary>
        /// Remove and return the head.
        /// </summary>
        /// <returns>Element.</returns>
        public byte[] PopHead()
        {
            byte[] element = _Items.PopHead();
            _ValueBytes -= MemoryAccountant.ListElementBytes(element.Length);
            return element;
        }

        /// <summary>
        /// Remove and return the tail.
        /// </summary>
        /// <returns>Element.</returns>
        public byte[] PopTail()
        {
            byte[] element = _Items.PopTail();
            _ValueBytes -= MemoryAccountant.ListElementBytes(element.Length);
            return element;
        }

        /// <summary>
        /// Insert before an index.
        /// </summary>
        /// <param name="index">Index (equal to the count appends).</param>
        /// <param name="element">Element.</param>
        public void Insert(int index, byte[] element)
        {
            if (element == null) throw new ArgumentNullException(nameof(element));
            _Items.Insert(index, element);
            _ValueBytes += MemoryAccountant.ListElementBytes(element.Length);
        }

        /// <summary>
        /// Remove the element at an index.
        /// </summary>
        /// <param name="index">Index.</param>
        /// <returns>The removed element.</returns>
        public byte[] RemoveAt(int index)
        {
            byte[] element = _Items.RemoveAt(index);
            _ValueBytes -= MemoryAccountant.ListElementBytes(element.Length);
            return element;
        }

        #endregion
    }
}
