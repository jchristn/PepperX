namespace PepperX.Core.DataTypes.TimeSeries
{
    /// <summary>
    /// The operator of one label filter expression (<c>FILTER</c>).
    /// </summary>
    public enum LabelPredicateTypeEnum
    {
        /// <summary>
        /// <c>label=value</c>: the label equals the value.
        /// </summary>
        Equal,
        /// <summary>
        /// <c>label!=value</c>: the label is missing or differs from the value.
        /// </summary>
        NotEqual,
        /// <summary>
        /// <c>label=(v1,v2)</c>: the label equals one of the values.
        /// </summary>
        ListMatch,
        /// <summary>
        /// <c>label!=(v1,v2)</c>: the label is missing or equals none of the values.
        /// </summary>
        ListNotMatch,
        /// <summary>
        /// <c>label!=</c>: the series has the label.
        /// </summary>
        Contains,
        /// <summary>
        /// <c>label=</c>: the series does not have the label.
        /// </summary>
        NotContains
    }
}
