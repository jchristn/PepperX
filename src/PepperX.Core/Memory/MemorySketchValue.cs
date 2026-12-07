namespace PepperX.Core.Memory
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// A probabilistic sketch (Bloom, Cuckoo, Count-Min, Top-K, or t-digest). The engine owns the sketch object
    /// and reports its allocated bytes with <see cref="SetAllocatedBytes"/>. Accounted bytes: allocated bytes
    /// plus 128.
    /// </summary>
    public sealed class MemorySketchValue : MemoryValue
    {
        #region Public-Members

        /// <summary>
        /// The value type.
        /// </summary>
        public override ValueTypeEnum ValueType
        {
            get
            {
                return _ValueType;
            }
        }

        /// <summary>
        /// Accounted bytes.
        /// </summary>
        public override long ValueBytes
        {
            get
            {
                return MemoryAccountant.SketchBytes(_AllocatedBytes);
            }
        }

        /// <summary>
        /// Always one: a sketch is one opaque member, never empty (as <c>sketch_meta</c> counts it in Durable mode), so
        /// an in-place change never deletes the key.
        /// </summary>
        public override long MemberCount => 1;

        /// <summary>
        /// The engine's sketch object.
        /// </summary>
        public object? Sketch { get; set; } = null;

        #endregion

        #region Private-Members

        private readonly ValueTypeEnum _ValueType;
        private long _AllocatedBytes = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a sketch value.
        /// </summary>
        /// <param name="valueType">One of the sketch types.</param>
        /// <exception cref="ArgumentException">The type is not a sketch type.</exception>
        public MemorySketchValue(ValueTypeEnum valueType)
        {
            if (valueType != ValueTypeEnum.BloomFilter && valueType != ValueTypeEnum.CuckooFilter && valueType != ValueTypeEnum.CountMinSketch
                && valueType != ValueTypeEnum.TopK && valueType != ValueTypeEnum.TDigest)
                throw new ArgumentException("Not a sketch type: " + valueType, nameof(valueType));
            _ValueType = valueType;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Report the sketch's allocated bytes.
        /// </summary>
        /// <param name="allocatedBytes">Allocated bytes.</param>
        public void SetAllocatedBytes(long allocatedBytes)
        {
            _AllocatedBytes = allocatedBytes < 0 ? 0 : allocatedBytes;
        }

        #endregion
    }
}
