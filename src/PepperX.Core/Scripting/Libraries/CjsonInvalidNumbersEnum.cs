namespace PepperX.Core.Scripting.Libraries
{
    /// <summary>
    /// What <c>cjson.encode</c> does with NaN and infinity.
    /// </summary>
    internal enum CjsonInvalidNumbersEnum
    {
        /// <summary>Raise an error. This is the default.</summary>
        Off,

        /// <summary>Write <c>nan</c>, <c>inf</c>, or <c>-inf</c>, which is not valid JSON.</summary>
        On,

        /// <summary>Write <c>null</c>.</summary>
        Null
    }
}
