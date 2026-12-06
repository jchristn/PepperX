namespace PepperX.Core.DataTypes.Json
{
    /// <summary>
    /// <c>JSON.SET</c> condition.
    /// </summary>
    public enum JsonSetConditionEnum
    {
        /// <summary>
        /// Always set.
        /// </summary>
        None,

        /// <summary>
        /// <c>NX</c>: only when the path does not exist.
        /// </summary>
        NotExists,

        /// <summary>
        /// <c>XX</c>: only when the path exists.
        /// </summary>
        AlreadyExists
    }
}
