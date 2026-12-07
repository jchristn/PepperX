namespace PepperX.Core.Memory
{
    using PepperX.Core.Enums;

    /// <summary>
    /// A JSON document. The engine owns the document object and reports its size after each change with
    /// <see cref="SetSize"/>. Accounted bytes: canonical text length times two plus 32 per node.
    /// </summary>
    public sealed class MemoryJsonValue : MemoryValue
    {
        #region Public-Members

        /// <summary>
        /// The value type.
        /// </summary>
        public override ValueTypeEnum ValueType => ValueTypeEnum.Json;

        /// <summary>
        /// Accounted bytes.
        /// </summary>
        public override long ValueBytes
        {
            get
            {
                return MemoryAccountant.JsonBytes(_TextLength, _NodeCount);
            }
        }

        /// <summary>
        /// Node count.
        /// </summary>
        public override long MemberCount
        {
            get
            {
                return _NodeCount;
            }
        }

        /// <summary>
        /// Canonical text length in bytes, as last reported with <see cref="SetSize"/>.
        /// </summary>
        public long TextLength
        {
            get
            {
                return _TextLength;
            }
        }

        /// <summary>
        /// The engine's document object.
        /// </summary>
        public object? Document { get; set; } = null;

        #endregion

        #region Private-Members

        private long _TextLength = 0;
        private long _NodeCount = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty JSON value.
        /// </summary>
        public MemoryJsonValue()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Report the document's size.
        /// </summary>
        /// <param name="canonicalTextLength">Canonical text length in bytes (UTF-8).</param>
        /// <param name="nodeCount">Node count.</param>
        public void SetSize(long canonicalTextLength, long nodeCount)
        {
            _TextLength = canonicalTextLength < 0 ? 0 : canonicalTextLength;
            _NodeCount = nodeCount < 0 ? 0 : nodeCount;
        }

        #endregion
    }
}
