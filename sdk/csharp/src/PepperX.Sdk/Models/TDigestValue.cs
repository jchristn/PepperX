namespace PepperX.Sdk.Models
{
    /// <summary>
    /// A t-digest sketch envelope. Opaque; see <see cref="SketchValue"/>.
    /// </summary>
    public class TDigestValue : SketchValue
    {
        #region Public-Members

        /// <inheritdoc/>
        public override ValueTypeEnum Type
        {
            get
            {
                return ValueTypeEnum.TDigest;
            }
        }

        /// <summary>Compression, from the parameters, or null.</summary>
        public double? Compression
        {
            get
            {
                return Number(Parameters, "Compression");
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty envelope; read one from the server to write a sketch.
        /// </summary>
        public TDigestValue()
        {
        }

        #endregion
    }
}
