namespace PepperX.Core.Enums
{
    /// <summary>
    /// How <c>LMOVEM</c> places several moved elements.
    /// </summary>
    public enum ListMoveOrderEnum
    {
        /// <summary>
        /// <c>OBO</c>: as if moved one at a time with <c>LMOVE</c> (the default for one element).
        /// </summary>
        OneByOne,

        /// <summary>
        /// <c>BULK</c>: as one block, keeping their order.
        /// </summary>
        Bulk
    }
}
