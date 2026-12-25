namespace PepperX.Core.Enums
{
    /// <summary>
    /// What a request wants to do with a file that another client may have open with a share mode against it.
    /// </summary>
    public enum FileShareAccessEnum
    {
        /// <summary>
        /// Read its data.
        /// </summary>
        Read = 1,

        /// <summary>
        /// Write its data or change its size.
        /// </summary>
        Write = 2,

        /// <summary>
        /// Remove, rename, or replace it.
        /// </summary>
        Delete = 4
    }
}
