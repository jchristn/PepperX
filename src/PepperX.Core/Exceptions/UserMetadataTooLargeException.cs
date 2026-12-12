namespace PepperX.Core.Exceptions
{
    /// <summary>
    /// Thrown when an object's user metadata exceeds <c>Storage.MaxUserMetadataBytes</c> (the UTF-8 bytes of every
    /// name and value, as Amazon S3 counts its 2 KB limit). A kind of <see cref="ObjectTooLargeException"/>, so it maps
    /// to HTTP 413 wherever no protocol-specific mapping applies; S3 reports it as <c>400 MetadataTooLarge</c>.
    /// </summary>
    public class UserMetadataTooLargeException : ObjectTooLargeException
    {
        #region Public-Members

        /// <summary>
        /// The configured limit in bytes.
        /// </summary>
        public int LimitBytes { get; }

        /// <summary>
        /// The size of the refused user metadata in bytes.
        /// </summary>
        public int ActualBytes { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="actualBytes">Size of the refused user metadata in bytes.</param>
        /// <param name="limitBytes">The configured limit in bytes.</param>
        public UserMetadataTooLargeException(int actualBytes, int limitBytes)
            : base("User metadata is " + actualBytes + " bytes; the maximum is " + limitBytes + " bytes.")
        {
            ActualBytes = actualBytes;
            LimitBytes = limitBytes;
        }

        #endregion
    }
}
