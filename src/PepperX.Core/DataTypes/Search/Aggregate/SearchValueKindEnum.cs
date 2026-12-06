namespace PepperX.Core.DataTypes.Search.Aggregate
{
    /// <summary>
    /// The type of a <see cref="SearchValue"/> (<c>RSValueType</c>; the numbers are the ones Redis prints in
    /// argument type errors).
    /// </summary>
    public enum SearchValueKindEnum
    {
        /// <summary>No value.</summary>
        Undefined = 0,
        /// <summary>A double.</summary>
        Number = 1,
        /// <summary>A string.</summary>
        String = 2,
        /// <summary>Null.</summary>
        Null = 3,
        /// <summary>An array.</summary>
        Array = 5,
        /// <summary>A map.</summary>
        Map = 8
    }
}
