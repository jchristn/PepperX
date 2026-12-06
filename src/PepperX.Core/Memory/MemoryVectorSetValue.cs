namespace PepperX.Core.Memory
{
    using System.Collections.Generic;
    using PepperX.Core.Enums;

    /// <summary>
    /// A vector set. The engine owns the graph object and reports each element's size with
    /// <see cref="SetElement"/>. Accounted bytes: per element, its name length, quantized vector bytes,
    /// attribute bytes, 16 per HNSW link, and 64.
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
                return _Elements.Count;
            }
        }

        /// <summary>
        /// The engine's graph object.
        /// </summary>
        public object? Graph { get; set; } = null;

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
