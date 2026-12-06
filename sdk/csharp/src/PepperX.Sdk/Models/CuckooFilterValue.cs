namespace PepperX.Sdk.Models
{
    using System.Text.Json;

    /// <summary>
    /// A Cuckoo filter envelope. Opaque; see <see cref="SketchValue"/>.
    /// </summary>
    public class CuckooFilterValue : SketchValue
    {
        #region Public-Members

        /// <inheritdoc/>
        public override ValueTypeEnum Type
        {
            get
            {
                return ValueTypeEnum.CuckooFilter;
            }
        }

        /// <summary>Items inserted and not deleted, from the counters, or null.</summary>
        public long? ItemsInserted
        {
            get
            {
                if (Counters.HasValue && Counters.Value.ValueKind == JsonValueKind.Object
                    && Counters.Value.TryGetProperty("NumItems", out JsonElement items) && items.TryGetInt64(out long value))
                {
                    return value;
                }
                return null;
            }
        }

        /// <summary>Bucket size, from the parameters, or null.</summary>
        public long? BucketSize
        {
            get
            {
                double? value = Number(Parameters, "BucketSize");
                return value.HasValue ? (long)value.Value : null;
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty envelope; read one from the server to write a filter.
        /// </summary>
        public CuckooFilterValue()
        {
        }

        #endregion
    }
}
