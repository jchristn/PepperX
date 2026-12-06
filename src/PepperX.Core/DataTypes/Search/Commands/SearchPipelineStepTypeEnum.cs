namespace PepperX.Core.DataTypes.Search
{
    /// <summary>
    /// The kinds of <c>FT.AGGREGATE</c> pipeline step (<c>PLN_StepType</c>).
    /// </summary>
    public enum SearchPipelineStepTypeEnum
    {
        /// <summary>
        /// <c>LOAD n field [AS name]...</c> or <c>LOAD *</c>.
        /// </summary>
        Load,

        /// <summary>
        /// <c>GROUPBY n @prop... [REDUCE f n arg... [AS name]]...</c>.
        /// </summary>
        GroupBy,

        /// <summary>
        /// <c>APPLY expr [AS name]</c>.
        /// </summary>
        Apply,

        /// <summary>
        /// <c>FILTER expr</c>.
        /// </summary>
        Filter,

        /// <summary>
        /// <c>SORTBY</c> and <c>LIMIT</c>, which share one step until the next <c>GROUPBY</c>.
        /// </summary>
        Arrange
    }
}
