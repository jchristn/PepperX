namespace PepperX.Core.DataTypes.Search
{
    /// <summary>
    /// The <c>$phonetic</c> attribute of a query node.
    /// </summary>
    public enum QueryPhoneticEnum
    {
        /// <summary>Not given: phonetic matching applies when the field is <c>PHONETIC</c>.</summary>
        Default,
        /// <summary><c>$phonetic: true</c>.</summary>
        Enabled,
        /// <summary><c>$phonetic: false</c>.</summary>
        Disabled
    }
}
