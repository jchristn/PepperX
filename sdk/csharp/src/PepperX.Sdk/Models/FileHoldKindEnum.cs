namespace PepperX.Sdk.Models
{
    /// <summary>
    /// What a client of a file protocol holds.
    /// </summary>
    public enum FileHoldKindEnum
    {
        /// <summary>
        /// A file the client has open.
        /// </summary>
        Open,

        /// <summary>
        /// The byte ranges one lock owner of the client has locked in one file.
        /// </summary>
        Lock
    }
}
