namespace PepperX.Core.Enums
{
    /// <summary>
    /// A set algebra operation (sets and sorted sets).
    /// </summary>
    public enum SetOperationEnum
    {
        /// <summary>
        /// Union (<c>SUNION</c>, <c>ZUNION</c>).
        /// </summary>
        Union,

        /// <summary>
        /// Intersection (<c>SINTER</c>, <c>ZINTER</c>).
        /// </summary>
        Intersect,

        /// <summary>
        /// Members of the first input in none of the others (<c>SDIFF</c>, <c>ZDIFF</c>).
        /// </summary>
        Difference
    }
}
