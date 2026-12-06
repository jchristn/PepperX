namespace PepperX.Sdk.Models
{
    /// <summary>
    /// A Count-min sketch envelope. Opaque; see <see cref="SketchValue"/>.
    /// </summary>
    public class CountMinSketchValue : SketchValue
    {
        #region Public-Members

        /// <inheritdoc/>
        public override ValueTypeEnum Type
        {
            get
            {
                return ValueTypeEnum.CountMinSketch;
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

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty envelope; read one from the server to write a sketch.
        /// </summary>
        public CountMinSketchValue()
        {
        }

        #endregion
    }
}
