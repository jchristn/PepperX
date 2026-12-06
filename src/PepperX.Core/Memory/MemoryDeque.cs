namespace PepperX.Core.Memory
{
    using System;

    /// <summary>
    /// A growable ring-buffer deque: O(1) push and pop at both ends and O(1) indexed access, O(n) insertion
    /// and removal in the middle. Not thread-safe; the owning entry's stripe serializes access.
    /// </summary>
    /// <typeparam name="T">Element type.</typeparam>
    public sealed class MemoryDeque<T>
    {
        #region Public-Members

        /// <summary>
        /// Element count.
        /// </summary>
        public int Count
        {
            get
            {
                return _Count;
            }
        }

        /// <summary>
        /// Element at an index from the head.
        /// </summary>
        /// <param name="index">Zero-based index.</param>
        /// <returns>Element.</returns>
        /// <exception cref="ArgumentOutOfRangeException">The index is out of range.</exception>
        public T this[int index]
        {
            get
            {
                if ((uint)index >= (uint)_Count) throw new ArgumentOutOfRangeException(nameof(index));
                return _Items[Physical(index)];
            }
            set
            {
                if ((uint)index >= (uint)_Count) throw new ArgumentOutOfRangeException(nameof(index));
                _Items[Physical(index)] = value;
            }
        }

        #endregion

        #region Private-Members

        private static readonly int _InitialCapacity = 4;

        private T[] _Items;
        private int _Head = 0;
        private int _Count = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty deque.
        /// </summary>
        public MemoryDeque()
        {
            _Items = new T[_InitialCapacity];
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Add at the head.
        /// </summary>
        /// <param name="item">Item.</param>
        public void PushHead(T item)
        {
            EnsureCapacity(_Count + 1);
            _Head = (_Head - 1 + _Items.Length) % _Items.Length;
            _Items[_Head] = item;
            _Count++;
        }

        /// <summary>
        /// Add at the tail.
        /// </summary>
        /// <param name="item">Item.</param>
        public void PushTail(T item)
        {
            EnsureCapacity(_Count + 1);
            _Items[Physical(_Count)] = item;
            _Count++;
        }

        /// <summary>
        /// Remove and return the head.
        /// </summary>
        /// <returns>Item.</returns>
        /// <exception cref="InvalidOperationException">The deque is empty.</exception>
        public T PopHead()
        {
            if (_Count == 0) throw new InvalidOperationException("The deque is empty.");
            T item = _Items[_Head];
            _Items[_Head] = default!;
            _Head = (_Head + 1) % _Items.Length;
            _Count--;
            return item;
        }

        /// <summary>
        /// Remove and return the tail.
        /// </summary>
        /// <returns>Item.</returns>
        /// <exception cref="InvalidOperationException">The deque is empty.</exception>
        public T PopTail()
        {
            if (_Count == 0) throw new InvalidOperationException("The deque is empty.");
            int slot = Physical(_Count - 1);
            T item = _Items[slot];
            _Items[slot] = default!;
            _Count--;
            return item;
        }

        /// <summary>
        /// Insert before an index (an index equal to the count appends).
        /// </summary>
        /// <param name="index">Index.</param>
        /// <param name="item">Item.</param>
        public void Insert(int index, T item)
        {
            if ((uint)index > (uint)_Count) throw new ArgumentOutOfRangeException(nameof(index));
            if (index == 0)
            {
                PushHead(item);
                return;
            }

            PushTail(item);
            for (int i = _Count - 1; i > index; i--) _Items[Physical(i)] = _Items[Physical(i - 1)];
            _Items[Physical(index)] = item;
        }

        /// <summary>
        /// Remove the element at an index.
        /// </summary>
        /// <param name="index">Index.</param>
        /// <returns>The removed element.</returns>
        public T RemoveAt(int index)
        {
            if ((uint)index >= (uint)_Count) throw new ArgumentOutOfRangeException(nameof(index));
            T item = _Items[Physical(index)];
            if (index < _Count / 2)
            {
                for (int i = index; i > 0; i--) _Items[Physical(i)] = _Items[Physical(i - 1)];
                PopHead();
            }
            else
            {
                for (int i = index; i < _Count - 1; i++) _Items[Physical(i)] = _Items[Physical(i + 1)];
                PopTail();
            }

            return item;
        }

        /// <summary>
        /// Remove every element.
        /// </summary>
        public void Clear()
        {
            Array.Clear(_Items);
            _Head = 0;
            _Count = 0;
        }

        #endregion

        #region Private-Methods

        private int Physical(int index)
        {
            int slot = _Head + index;
            return slot >= _Items.Length ? slot - _Items.Length : slot;
        }

        private void EnsureCapacity(int needed)
        {
            if (needed <= _Items.Length) return;
            int capacity = _Items.Length * 2;
            if (capacity < needed) capacity = needed;
            T[] next = new T[capacity];
            for (int i = 0; i < _Count; i++) next[i] = _Items[Physical(i)];
            _Items = next;
            _Head = 0;
        }

        #endregion
    }
}
