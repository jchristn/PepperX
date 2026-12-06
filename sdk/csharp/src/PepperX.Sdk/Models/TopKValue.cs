namespace PepperX.Sdk.Models
{
    /// <summary>
    /// A Top-K sketch envelope. Opaque; see <see cref="SketchValue"/>.
    /// </summary>
    public class TopKValue : SketchValue
    {
        #region Public-Members

        /// <inheritdoc/>
        public override ValueTypeEnum Type
        {
            get
            {
                return ValueTypeEnum.TopK;
            }
        }

        /// <summary>K, from the parameters, or null.</summary>
        public long? K
        {
            get
            {
                double? value = Number(Parameters, "K");
                return value.HasValue ? (long)value.Value : null;
            }
        }

        /// <summary>Width, from the parameters, or null.</summary>
        public long? Width
        {
            get
            {
                double? value = Number(Parameters, "Width");
                return value.HasValue ? (long)value.Value : null;
            }
        }

        /// <summary>Depth, from the parameters, or null.</summary>
        public long? Depth
        {
            get
            {
                double? value = Number(Parameters, "Depth");
                return value.HasValue ? (long)value.Value : null;
            }
        }

        /// <summary>Decay, from the parameters, or null.</summary>
        public double? Decay
        {
            get
            {
                return Number(Parameters, "Decay");
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty envelope; read one from the server to write a sketch.
        /// </summary>
        public TopKValue()
        {
        }

        #endregion
    }
}
