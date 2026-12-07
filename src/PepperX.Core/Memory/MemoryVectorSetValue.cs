namespace PepperX.Core.Memory
{
    using System.Collections.Generic;
    using System.Threading;
    using PepperX.Core.DataTypes.Vectors;
    using PepperX.Core.Enums;

    /// <summary>
    /// A vector set. The engine keeps the set in <see cref="Graph"/>, whose <see cref="VectorSet.AccountedBytes"/>
    /// are the value's accounted bytes: per element, its name length, quantized vector bytes, attribute bytes, and 64,
    /// plus 16 per directed HNSW link. Without a graph, sizes reported through <see cref="SetElement"/> are used.
    /// <para>
    /// Readers search the graph under <see cref="Access"/>'s read lock after releasing the key lock, so searches run
    /// concurrently; writers hold the key lock and take the write lock, which waits for searches in progress.
    /// </para>
    /// </summary>
    public sealed class MemoryVectorSetValue : MemoryValue
    {
        #region Public-Members

        /// <summary>
        /// The value type.
        /// </summary>
        public override ValueTypeEnum ValueType => ValueTypeEnum.VectorSet;

        /// <summary>
        /// Accounted bytes.
        /// </summary>
        public override long ValueBytes
        {
            get
            {
                VectorSet? set = Graph;
                return set != null ? set.AccountedBytes : _ValueBytes;
            }
        }

        /// <summary>
        /// Element count.
        /// </summary>
        public override long MemberCount
        {
            get
            {
                VectorSet? set = Graph;
                return set != null ? set.Count : _Elements.Count;
            }
        }

        /// <summary>
        /// The vector set (HNSW graph, elements, and attributes).
        /// </summary>
        public VectorSet? Graph { get; set; } = null;

        /// <summary>
        /// Reader-writer lock over <see cref="Graph"/>: searches hold the read lock, writers (under the key lock) the
        /// write lock. Never held across an await.
        /// </summary>
        public ReaderWriterLockSlim Access { get; } = new ReaderWriterLockSlim(LockRecursionPolicy.NoRecursion);

        #endregion

        #region Private-Members

        private readonly Dictionary<ByteKey, long> _Elements = new Dictionary<ByteKey, long>();
        private long _ValueBytes = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty vector set value.
        /// </summary>
        public MemoryVectorSetValue()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Add or resize an element.
        /// </summary>
        /// <param name="element">Element name.</param>
        /// <param name="vectorBytes">Quantized vector bytes.</param>
        /// <param name="attributeBytes">Attribute bytes.</param>
        /// <param name="links">Links in the graph.</param>
        /// <returns>True when the element is new.</returns>
        public bool SetElement(ByteKey element, int vectorBytes, int attributeBytes, int links)
        {
            long bytes = MemoryAccountant.VectorElementBytes(element.Length, vectorBytes, attributeBytes, links);
            long previous;
            bool existed = _Elements.TryGetValue(element, out previous);
            _Elements[element] = bytes;
            _ValueBytes += bytes - (existed ? previous : 0);
            return !existed;
        }

        /// <summary>
        /// Remove an element.
        /// </summary>
        /// <param name="element">Element name.</param>
        /// <returns>True when removed.</returns>
        public bool RemoveElement(ByteKey element)
        {
            long previous;
            if (!_Elements.TryGetValue(element, out previous)) return false;
            _Elements.Remove(element);
            _ValueBytes -= previous;
            return true;
        }

        #endregion
    }
}
