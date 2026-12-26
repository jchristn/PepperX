namespace PepperX.Sdk.Models
{
    /// <summary>
    /// What an open does with a file, or does not let others do with it.
    /// </summary>
    public enum FileShareModeEnum
    {
        /// <summary>
        /// Nothing.
        /// </summary>
        None,

        /// <summary>
        /// Reading.
        /// </summary>
        Read,

        /// <summary>
        /// Writing.
        /// </summary>
        Write,

        /// <summary>
        /// Reading and writing.
        /// </summary>
        Both
    }
}
