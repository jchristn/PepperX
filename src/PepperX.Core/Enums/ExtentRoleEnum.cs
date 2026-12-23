namespace PepperX.Core.Enums
{
    /// <summary>
    /// What an extent file holds, as its header says (OQ9). Persisted by name in the header.
    /// </summary>
    public enum ExtentRoleEnum
    {
        /// <summary>
        /// The whole content of one object version (the single-extent form). What every header written before 0.7.0 means.
        /// </summary>
        Object,

        /// <summary>
        /// A data extent: bytes that pieces of object versions name. A rebuild never makes an object of it by itself; only a
        /// manifest record places it.
        /// </summary>
        Piece
    }
}
