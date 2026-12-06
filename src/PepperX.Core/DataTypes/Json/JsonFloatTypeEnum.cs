namespace PepperX.Core.DataTypes.Json
{
    /// <summary>
    /// The <c>JSON.SET ... FPHA</c> float type for homogeneous numeric arrays.
    /// </summary>
    public enum JsonFloatTypeEnum
    {
        /// <summary>
        /// bfloat16 (<c>BF16</c>).
        /// </summary>
        BF16,

        /// <summary>
        /// IEEE half precision (<c>FP16</c>).
        /// </summary>
        FP16,

        /// <summary>
        /// Single precision (<c>FP32</c>).
        /// </summary>
        FP32,

        /// <summary>
        /// Double precision (<c>FP64</c>).
        /// </summary>
        FP64
    }
}
