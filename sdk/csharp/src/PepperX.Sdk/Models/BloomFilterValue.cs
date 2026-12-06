namespace PepperX.Sdk.Models
{
    /// <summary>
    /// A scalable Bloom filter envelope. Opaque; see <see cref="SketchValue"/>.
    /// </summary>
    public class BloomFilterValue : SketchValue
    {
        #region Public-Members

        /// <inheritdoc/>
        public override ValueTypeEnum Type
        {
            get
            {
                return ValueTypeEnum.BloomFilter;
            }
        }

        /// <summary>The filter's capacity, from its info, or null.</summary>
        public long? Capacity
        {
            get
            {
                double? value = Number(Info, "Capacity");
                return value.HasValue ? (long)value.Value : null;
            }
        }

        /// <summary>Items inserted, from its info, or null.</summary>
        public long? ItemsInserted
        {
            get
            {
                double? value = Number(Info, "Number of items inserted");
                return value.HasValue ? (long)value.Value : null;
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty envelope; read one from the server to write a filter.
        /// </summary>
        public BloomFilterValue()
        {
        }

        #endregion
    }
}
